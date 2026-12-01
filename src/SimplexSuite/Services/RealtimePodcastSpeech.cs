using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace SimplexSuite.Services;

internal sealed class RealtimePodcastSpeech(string key, string model, string language,
    IProgress<LiveSpeechLine> lines, IProgress<string> errors) : ILivePodcastSpeech
{
    private readonly ConcurrentDictionary<int, MicSession> _sessions = new();
    private readonly CancellationTokenSource _stop = new();
    private int _dropped;
    public int Dropped => Volatile.Read(ref _dropped);

    private sealed record AudioPacket(byte[] Bytes, double Offset, double Energy);
    private sealed record Turn(string Id, double Offset);
    private sealed class MicSession
    {
        public Channel<AudioPacket> Audio { get; } = Channel.CreateBounded<AudioPacket>(new BoundedChannelOptions(140)
            { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        public Task Work { get; set; } = Task.CompletedTask;
        public ConcurrentQueue<Turn> Pending { get; } = new();
        public volatile Turn? Active;
        public int FinalCount;
    }

    public void Add(int slot, string name, byte[] pcm, int count, double at)
    {
        var mic = _sessions.GetOrAdd(slot, _ =>
        {
            var created = new MicSession();
            created.Work = Task.Run(() => RunAsync(created, slot, name, _stop.Token));
            return created;
        });
        var packet = new byte[count / 4 * 2];
        if (packet.Length == 0) return;
        double energy = 0;
        for (int i = 0; i < packet.Length; i += 2)
        {
            var value = (short)((BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * 2, 2)) +
                BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * 2 + 2, 2))) / 2);
            BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(i, 2), value);
            energy += (double)value * value;
        }
        if (!mic.Audio.Writer.TryWrite(new AudioPacket(packet, at, Math.Sqrt(energy / (packet.Length / 2)))))
            Interlocked.Increment(ref _dropped);
    }

    private async Task RunAsync(MicSession mic, int slot, string name, CancellationToken ct)
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + key);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = linked.Token;
        Task receiver = Task.CompletedTask;
        try
        {
            await socket.ConnectAsync(new Uri("wss://api.openai.com/v1/realtime?intent=transcription"), token);
            var transcription = new Dictionary<string, object> { ["model"] = model };
            if (language != "auto")
            {
                if (model == "gpt-live-transcribe") transcription["languages"] = new[] { language };
                else transcription["language"] = language;
            }
            await SendAsync(socket, new { type = "session.update", session = new { type = "transcription",
                audio = new { input = new { format = new { type = "audio/pcm", rate = 24000 },
                    transcription, turn_detection = (object?)null } } } }, token);
            receiver = ReadAsync(socket, mic, name, token);
            _ = receiver.ContinueWith(_ => linked.Cancel(), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            int next = 0, bytes = 0;
            double quiet = 0;
            int sent = 0;
            var lead = new Queue<AudioPacket>();

            await foreach (var packet in mic.Audio.Reader.ReadAllAsync(token))
            {
                if (mic.Active == null)
                {
                    if (packet.Energy < 220)
                    {
                        lead.Enqueue(packet);
                        while (lead.Count > 10) lead.Dequeue();
                        continue;
                    }
                    mic.Active = new Turn($"{slot}:{++next}", lead.Count > 0 ? lead.Peek().Offset : packet.Offset);
                    while (lead.TryDequeue(out var before)) await AppendAsync(before);
                }
                await AppendAsync(packet);
                quiet = packet.Energy < 220 ? quiet + packet.Bytes.Length / 48000d : 0;
                if (quiet >= 0.65 || bytes >= 48000 * 20) await CommitAsync();
            }
            if (bytes >= 4800) await CommitAsync();
            for (int i = 0; i < 80 && Volatile.Read(ref mic.FinalCount) < sent; i++) await Task.Delay(100, token);
            if (Volatile.Read(ref mic.FinalCount) < sent) errors.Report($"{name}: OpenAI hat den letzten Abschnitt nicht rechtzeitig bestätigt.");

            async Task AppendAsync(AudioPacket packet)
            {
                bytes += packet.Bytes.Length;
                await SendAsync(socket, new { type = "input_audio_buffer.append", audio = Convert.ToBase64String(packet.Bytes) }, token);
            }

            async Task CommitAsync()
            {
                mic.Pending.Enqueue(mic.Active!);
                ++sent;
                await SendAsync(socket, new { type = "input_audio_buffer.commit" }, token);
                mic.Active = null;
                quiet = bytes = 0;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (receiver.Exception?.GetBaseException() is { } err) errors.Report($"{name}: {err.Message}");
        }
        catch (Exception ex) { errors.Report($"{name}: {ex.Message}"); }
        finally
        {
            mic.Audio.Writer.TryComplete();
            linked.Cancel();
            try { await receiver; } catch { }
        }
    }

    private async Task ReadAsync(ClientWebSocket socket, MicSession mic, string speaker, CancellationToken ct)
    {
        byte[] buffer = new byte[8192];
        var turns = new Dictionary<string, Turn>();
        var draft = new Dictionary<string, StringBuilder>();
        while (!ct.IsCancellationRequested)
        {
            using var data = new MemoryStream();
            ValueWebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer.AsMemory(), ct);
                if (result.MessageType == WebSocketMessageType.Close) throw new IOException("OpenAI hat die Live-Verbindung beendet.");
                data.Write(buffer, 0, result.Count);
                if (data.Length > 262144) throw new InvalidDataException("OpenAI hat ein zu großes Live-Ereignis gesendet.");
            } while (!result.EndOfMessage);

            data.Position = 0;
            using var document = await JsonDocument.ParseAsync(data, cancellationToken: ct);
            var root = document.RootElement;
            string type = root.GetProperty("type").GetString() ?? "";
            if (type is "error" or "conversation.item.input_audio_transcription.failed")
                throw new IOException("OpenAI konnte den Live-Abschnitt nicht verarbeiten. Prüfe Modellzugriff, Schlüssel und API-Guthaben.");
            if (!root.TryGetProperty("item_id", out var property) || property.GetString() is not { } id) continue;
            if (type == "input_audio_buffer.committed")
            {
                if (mic.Pending.TryDequeue(out var pending)) turns[id] = pending;
                continue;
            }
            bool final = type == "conversation.item.input_audio_transcription.completed";
            if (!final && type != "conversation.item.input_audio_transcription.delta") continue;
            if (!turns.TryGetValue(id, out var turn))
            {
                if (!mic.Pending.TryPeek(out turn)) turn = mic.Active;
                if (turn == null) continue;
                turns[id] = turn;
            }
            if (final)
            {
                var text = root.GetProperty("transcript").GetString() ?? "";
                lines.Report(new LiveSpeechLine(speaker, turn.Offset, text, turn.Id));
                draft.Remove(id);
                turns.Remove(id);
                Interlocked.Increment(ref mic.FinalCount);
            }
            else
            {
                if (!draft.TryGetValue(id, out var text)) draft[id] = text = new StringBuilder();
                text.Append(root.GetProperty("delta").GetString());
                lines.Report(new LiveSpeechLine(speaker, turn.Offset, text.ToString(), turn.Id, true));
            }
        }
    }

    private static Task SendAsync(ClientWebSocket socket, object item, CancellationToken ct) =>
        socket.SendAsync(new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(item)), WebSocketMessageType.Text, true, ct);

    public async Task CompleteAsync()
    {
        foreach (var mic in _sessions.Values) mic.Audio.Writer.TryComplete();
        _stop.CancelAfter(TimeSpan.FromSeconds(15));
        await Task.WhenAll(_sessions.Values.Select(m => m.Work));
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await Task.WhenAll(_sessions.Values.Select(m => m.Work));
        _stop.Dispose();
    }
}

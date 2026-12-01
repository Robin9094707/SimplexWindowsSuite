using System.Buffers.Binary;
using System.Threading.Channels;
using SimplexSuite.Core.Transcription;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Services;

internal sealed record LiveSpeechLine(string Speaker, double At, string Text, string? PendingId = null, bool IsPending = false);

internal interface ILivePodcastSpeech : IAsyncDisposable
{
    int Dropped { get; }
    void Add(int slot, string name, byte[] pcm, int count, double at);
    Task CompleteAsync();
}

internal sealed class LivePodcastSpeech : ILivePodcastSpeech
{
    private const int SourceRate = 48000;
    private const int Rate = 16000;
    private const int SilenceLimit = Rate * 2 / 5;
    private const int PreRoll = Rate / 8;
    private readonly int _chunkSamples;
    private readonly Channel<AudioChunk> _chunks = Channel.CreateBounded<AudioChunk>(new BoundedChannelOptions(8)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
    });
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, MicBuffer> _mics = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private int _dropped;
    public int Dropped => Volatile.Read(ref _dropped);

    private sealed record AudioChunk(string Speaker, double At, short[] Samples, int Length);
    private sealed class MicBuffer
    {
        public required short[] Active;
        public int Count, Sum, Pending, QuietSamples;
        public double At;
        public bool HasVoice;
        public string Speaker = "";
    }

    public LivePodcastSpeech(string? key, TranscriptionOptions? local, string language,
        IProgress<LiveSpeechLine> lines, IProgress<string> failures, string cloudModel = PodcastOpenAi.TranscriptionModel)
    {
        _chunkSamples = local == null ? Rate * 6 : Rate * 7 / 2;
        _worker = Task.Run(async () =>
        {
            try
            {
                await using var model = local == null ? null : new SegmentedWhisper(local);
                await foreach (var chunk in _chunks.Reader.ReadAllAsync(_stop.Token))
                {
                    var samples = new float[chunk.Length];
                    for (int i = 0; i < samples.Length; i++) samples[i] = chunk.Samples[i] / 32768f;
                    using var wav = new MemoryStream(44 + chunk.Length * 2);
                    SimplexSuite.Core.Audio.AudioIO.WriteWav16(wav, samples, Rate, 1);
                    wav.Position = 0;
                    string text = model != null
                        ? string.Join(" ", (await model.ProcessAsync(wav, _stop.Token)).Words.Select(w => w.Text))
                        : await PodcastOpenAi.TranscribeAsync(key!, wav, language, _stop.Token, cloudModel);
                    if (!string.IsNullOrWhiteSpace(text)) lines.Report(new LiveSpeechLine(chunk.Speaker, chunk.At, text));
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (Exception ex) { failures.Report(ex.Message); }
            finally { _chunks.Writer.TryComplete(); }
        });
    }

    // Runs on each device's capture thread. Never waits for recognition or the network.
    public void Add(int slot, string name, byte[] pcm, int count, double at)
    {
        var mic = _mics.GetOrAdd(slot, _ => new MicBuffer { Speaker = name, At = at, Active = new short[_chunkSamples + Rate] });
        double energy = 0;
        int packetSamples = 0;
        for (int i = 0; i + 1 < count; i += 2)
        {
            mic.Sum += BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i, 2));
            if (++mic.Pending != SourceRate / Rate) continue;
            var value = (short)(mic.Sum / mic.Pending);
            mic.Sum = mic.Pending = 0;
            if (mic.Count == mic.Active.Length)
            {
                mic.HasVoice |= packetSamples > 0 && energy / packetSamples >= 220 * 220;
                Queue(mic);
                energy = 0;
                packetSamples = 0;
            }
            mic.Active[mic.Count++] = value;
            energy += (double)value * value;
            packetSamples++;
        }
        bool voiced = packetSamples > 0 && energy / packetSamples >= 220 * 220;
        mic.HasVoice |= voiced;
        mic.QuietSamples = voiced ? 0 : mic.QuietSamples + packetSamples;
        if (mic.HasVoice && (mic.Count >= _chunkSamples || mic.QuietSamples >= SilenceLimit && mic.Count >= Rate / 3))
            Queue(mic);
        else if (!mic.HasVoice && mic.Count > PreRoll)
        {
            int remove = mic.Count - PreRoll;
            Array.Copy(mic.Active, remove, mic.Active, 0, PreRoll);
            mic.Count = PreRoll;
            mic.At += (double)remove / Rate;
        }
    }

    private void Queue(MicBuffer mic)
    {
        if (mic.HasVoice && mic.Count >= Rate / 4)
        {
            if (!_chunks.Writer.TryWrite(new AudioChunk(mic.Speaker, mic.At, mic.Active, mic.Count)))
                Interlocked.Increment(ref _dropped);
            else mic.Active = new short[_chunkSamples + Rate];
        }
        mic.At += (double)mic.Count / Rate;
        mic.Count = mic.QuietSamples = 0;
        mic.HasVoice = false;
    }

    public async Task CompleteAsync()
    {
        foreach (var mic in _mics.Values) Queue(mic);
        _chunks.Writer.TryComplete();
        _stop.CancelAfter(TimeSpan.FromSeconds(15));
        await _worker;
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _chunks.Writer.TryComplete();
        await _worker;
        _stop.Dispose();
    }
}

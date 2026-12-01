using System.Buffers.Binary;
using System.Text;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Video;

namespace SimplexSuite.Core.Podcast;

public sealed record IsolationInput(MediaItem Media, double Offset);

/// <summary>Vergleicht Mikrofone eines Takes in 20-ms-Fenstern und senkt übersprechende Spuren weich ab.</summary>
public static class MicrophoneIsolation
{
    private const int Rate = 48000;
    private const int Frame = Rate / 50;

    public static async Task ProcessAsync(PodcastProjects store, Guid project, IReadOnlyList<IsolationInput> inputs,
        CancellationToken ct = default)
    {
        if (inputs.Count < 2) return;
        var work = AppPaths.NewTempDir();
        var outputs = inputs.Select(_ => store.NewMedia(project, ".wav")).ToArray();
        var readers = new List<FileStream>();
        var writers = new List<FileStream>();
        try
        {
            double length = inputs.Max(i => i.Offset + i.Media.Duration);
            var positions = inputs.Select(i => (long)Math.Round(i.Offset * Rate)).ToArray();
            for (int i = 0; i < inputs.Count; i++)
            {
                var raw = Path.Combine(work, $"{i}.pcm");
                await PodcastMedia.RunAsync(new[] { "-i", inputs[i].Media.Path, "-vn", "-ac", "1", "-ar",
                    Rate.ToString(), "-f", "s16le", raw }, ct).ConfigureAwait(false);
                var stream = File.OpenRead(raw);
                readers.Add(stream);
                if (stream.Length > uint.MaxValue - 36) throw new InvalidDataException("Diese Spur ist zu lang zum Entkoppeln.");
                var output = File.Create(outputs[i]);
                writers.Add(output);
                WriteHeader(output, (uint)stream.Length);
            }

            Filter(readers, writers, positions, length, ct);
            // Dauer des Audioprobes ist gerundet. Verbleibende Samples in der letzten Leseeinheit beibehalten.
            for (int i = 0; i < inputs.Count; i++)
            {
                readers[i].CopyTo(writers[i]);
                writers[i].Dispose();
            }
            for (int i = 0; i < inputs.Count; i++) inputs[i].Media.IsolatedPath = outputs[i];
        }
        catch
        {
            foreach (var writer in writers) writer.Dispose();
            foreach (var output in outputs) { try { File.Delete(output); } catch (IOException) { } }
            throw;
        }
        finally
        {
            foreach (var writer in writers) writer.Dispose();
            foreach (var reader in readers) reader.Dispose();
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    private static void Filter(List<FileStream> readers, List<FileStream> writers, long[] positions,
        double length, CancellationToken ct)
    {
        var blocks = readers.Select(_ => new byte[Frame * 2]).ToArray();
        var counts = new int[readers.Count];
        var starts = new int[readers.Count];
        var envelopes = new double[readers.Count];
        var gain = Enumerable.Repeat(1d, readers.Count).ToArray();
        for (long position = 0; position < length * Rate; position += Frame)
        {
            ct.ThrowIfCancellationRequested();
            double strongest = 0;
            for (int i = 0; i < readers.Count; i++)
            {
                starts[i] = (int)Math.Clamp(positions[i] - position, 0, Frame);
                counts[i] = readers[i].ReadAtLeast(blocks[i].AsSpan(0, (Frame - starts[i]) * 2), (Frame - starts[i]) * 2, false);
                envelopes[i] = 0.65 * Rms(blocks[i], counts[i]) + 0.35 * envelopes[i];
                strongest = Math.Max(strongest, envelopes[i]);
            }

            for (int i = 0; i < readers.Count; i++)
            {
                // Nebenmikrofone nur bei deutlichem Pegelunterschied absenken.
                double relative = strongest > 0.004 ? envelopes[i] / strongest : 1;
                double target = 0.16 + 0.84 * Math.Clamp((relative - 0.15) / 0.45, 0, 1);
                double next = gain[i] + (target - gain[i]) * (target < gain[i] ? 0.42 : 0.75);
                for (int pos = 0; pos + 1 < counts[i]; pos += 2)
                {
                    var span = blocks[i].AsSpan(pos, 2);
                    double envelope = gain[i] + (next - gain[i]) * (pos * 0.5 + starts[i]) / Frame;
                    var sample = (short)(BinaryPrimitives.ReadInt16LittleEndian(span) * envelope);
                    BinaryPrimitives.WriteInt16LittleEndian(span, sample);
                }
                gain[i] = next;
                writers[i].Write(blocks[i], 0, counts[i]);
            }
        }
    }

    private static double Rms(byte[] buffer, int count)
    {
        double energy = 0;
        for (int i = 0; i + 1 < count; i += 2)
        {
            double value = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(i, 2)) / 32768d;
            energy += value * value;
        }
        return count == 0 ? 0 : Math.Sqrt(energy / (count / 2));
    }

    private static void WriteHeader(Stream stream, uint size)
    {
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(size + 36);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write(Rate);
        writer.Write(Rate * 2);
        writer.Write((ushort)2);
        writer.Write((ushort)16);
        writer.Write("data"u8);
        writer.Write(size);
    }
}

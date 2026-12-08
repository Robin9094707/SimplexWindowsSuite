using SimplexSuite.Core.Audio;

namespace SimplexSuite.Core.Transcription;

/// <summary>Ein Sprechabschnitt in Sekunden.</summary>
public readonly record struct SpeechRegion(double Start, double End)
{
    public double Length => End - Start;
}

/// <summary>
/// Gemeinsame lokale Spracherkennung für Whisper (whisper.cpp) und NVIDIA Parakeet (sherpa-onnx).
/// Vor der Erkennung werden Sprechabschnitte bestimmt (Silero-VAD oder Pegel): Pausen erzeugen dadurch keinen erfundenen Text,
/// leere Mikrofonspuren werden übersprungen und lange Aufnahmen bleiben speicherschonend.
/// </summary>
public abstract class SpeechSession : IAsyncDisposable
{
    public const int Rate = 16000;
    protected readonly TranscriptionOptions Options;
    private readonly Whisper.net.WhisperVadFactory? _vadFactory;
    private readonly Whisper.net.WhisperVadProcessor? _vad;

    protected SpeechSession(TranscriptionOptions options)
    {
        Options = options;
        var vadPath = options.VadModelPath ?? WhisperModels.Vad.LocalPath;
        if (options.UseVad && File.Exists(vadPath))
        {
            try
            {
                _vadFactory = Whisper.net.WhisperVadFactory.FromPath(vadPath);
                _vad = _vadFactory.CreateBuilder()
                    .WithThreads(Math.Clamp(options.Threads, 1, 4))
                    .WithThreshold(0.45f)
                    .WithMinSpeechDuration(TimeSpan.FromMilliseconds(200))
                    .WithMinSilenceDuration(TimeSpan.FromMilliseconds(450))
                    .WithMaxSpeechDuration(TimeSpan.FromSeconds(MaxChunkSeconds))
                    .WithSpeechPadding(TimeSpan.FromMilliseconds(220))
                    .Build();
            }
            catch
            {
                _vad?.Dispose();
                _vadFactory?.Dispose();
                _vad = null;
                _vadFactory = null;
            }
        }
    }

    /// <summary>Längster Abschnitt, den die Engine in einem Durchgang verarbeitet.</summary>
    protected virtual double MaxChunkSeconds => 28;
    public bool UsesVad => _vad != null;
    public abstract string EngineName { get; }

    /// <summary>Öffnet die passende Engine für <see cref="TranscriptionOptions.ModelPath"/>.</summary>
    public static SpeechSession Open(TranscriptionOptions options)
    {
        if (ParakeetSession.IsModelFolder(options.ModelPath))
        {
            if (!WhisperModels.SupportsLanguage(WhisperModels.Parakeet, options.Language))
                throw new NotSupportedException("Parakeet v3 erkennt 25 europäische Sprachen. Für diese Sprache bitte ein Whisper-Modell wählen.");
            return new ParakeetSession(options);
        }
        if (!File.Exists(options.ModelPath))
            throw new FileNotFoundException("Sprachmodell nicht gefunden. Bitte in den Einstellungen herunterladen.", options.ModelPath);
        return new WhisperSession(options);
    }

    public async Task<Transcript> ProcessAsync(string wav, CancellationToken ct)
    {
        await using var stream = File.OpenRead(wav);
        return await ProcessAsync(stream, ct).ConfigureAwait(false);
    }

    public Task<Transcript> ProcessAsync(Stream wav, CancellationToken ct) => ProcessAsync(ReadWav16k(wav), ct);

    /// <param name="samples">16 kHz Mono</param>
    public Task<Transcript> ProcessAsync(float[] samples, CancellationToken ct, IProgress<double>? progress = null) =>
        ProcessRegionsAsync(samples, Chunks(DetectSpeech(samples), MaxChunkSeconds, 0.6), ct, progress);

    /// <summary>
    /// Transkribiert eine lange Datei in Blöcken. Blockgrenzen werden in Sprechpausen gelegt, damit kein Wort zerschnitten wird.
    /// </summary>
    /// <param name="read">Liest (Start, Länge) in Sekunden als 16-kHz-Mono.</param>
    public async Task<Transcript> ProcessLongAsync(Func<double, double, CancellationToken, Task<float[]>> read, double duration,
        IProgress<double>? progress, CancellationToken ct, double batchSeconds = 300, TranscriptionCheckpoint? resume = null,
        Action<TranscriptionCheckpoint>? checkpoint = null, Action<TranscriptionPiece>? onText = null)
    {
        var result = new Transcript { Language = Options.Language };
        double offset = 0;
        if (resume != null && resume.Offset > 0 && resume.Offset < duration)
        {
            offset = resume.Offset;
            result.Words.AddRange(resume.Words.Select(w => w.Clone()));
            progress?.Report(Math.Min(1, offset / duration));
        }
        while (offset < duration - 0.05)
        {
            double length = Math.Min(batchSeconds + 30, duration - offset);
            bool last = offset + length >= duration - 0.05;
            var samples = await read(offset, length, ct).ConfigureAwait(false);
            var chunks = Chunks(DetectSpeech(samples), MaxChunkSeconds, 0.6);
            // Nur vollständig gelesene Abschnitte übernehmen; der Rest beginnt den nächsten Block.
            var taken = last ? chunks : chunks.Where(c => c.Start < batchSeconds && c.End < length - 0.3).ToArray();
            double consumed = last ? length : taken.Count < chunks.Count ? chunks[taken.Count].Start - 0.05 : Math.Min(batchSeconds, length);
            double batchStart = offset, batchEnd = offset + Math.Max(1, consumed);
            var part = await ProcessRegionsAsync(samples, taken, ct, null, (region, words) =>
            {
                // Fortschritt innerhalb des Blocks: bis zum Ende des gerade erkannten Abschnitts.
                double position = Math.Min(batchEnd, batchStart + region.End);
                progress?.Report(Math.Min(1, position / duration));
                if (onText != null && words.Count > 0)
                    onText(new TranscriptionPiece(batchStart + region.Start, position,
                        words.Select(w => new TranscriptWord { Start = w.Start + batchStart, End = w.End + batchStart, Text = w.Text, Probability = w.Probability }).ToArray()));
            }).ConfigureAwait(false);
            foreach (var word in part.Words)
            {
                word.Start += offset;
                word.End = Math.Min(duration, word.End + offset);
                result.Words.Add(word);
            }
            offset += Math.Max(1, consumed);
            progress?.Report(Math.Min(1, offset / duration));
            if (!last && checkpoint != null)
                checkpoint(new TranscriptionCheckpoint { Offset = offset, Words = result.Words.Select(w => w.Clone()).ToList() });
        }
        return result;
    }

    public Task<Transcript> ProcessRegionsAsync(float[] samples, IReadOnlyList<SpeechRegion> regions, CancellationToken ct,
        IProgress<double>? progress) => ProcessRegionsAsync(samples, regions, ct, progress, null);

    private async Task<Transcript> ProcessRegionsAsync(float[] samples, IReadOnlyList<SpeechRegion> regions, CancellationToken ct,
        IProgress<double>? progress, Action<SpeechRegion, IReadOnlyList<TranscriptWord>>? regionDone)
    {
        var transcript = new Transcript { Language = Options.Language };
        double total = regions.Sum(r => r.Length), done = 0;
        foreach (var region in regions)
        {
            ct.ThrowIfCancellationRequested();
            int start = Math.Clamp((int)(region.Start * Rate), 0, samples.Length);
            int end = Math.Clamp((int)Math.Ceiling(region.End * Rate), start, samples.Length);
            if (end - start < Rate / 10) continue;
            var part = samples.AsMemory(start, end - start);
            var words = await RecognizeAsync(part, ct).ConfigureAwait(false);
            int first = transcript.Words.Count;
            foreach (var word in words)
            {
                word.Start = Math.Min(region.End, word.Start + region.Start);
                word.End = Math.Min(region.End, Math.Max(word.End + region.Start, word.Start + 0.05));
                if (transcript.Words.Count > 0 && word.Text.Length <= 2 && word.Text.All(char.IsPunctuation))
                {
                    transcript.Words[^1].Text += word.Text;
                    continue;
                }
                transcript.Words.Add(word);
            }
            done += region.Length;
            progress?.Report(total <= 0 ? 1 : done / total);
            regionDone?.Invoke(region, transcript.Words.Skip(first).ToArray());
        }
        progress?.Report(1);
        return transcript;
    }

    /// <summary>Erkennt einen Abschnitt; Zeitangaben relativ zum Abschnittsbeginn.</summary>
    protected abstract Task<IReadOnlyList<TranscriptWord>> RecognizeAsync(ReadOnlyMemory<float> samples, CancellationToken ct);

    public IReadOnlyList<SpeechRegion> DetectSpeech(float[] samples)
    {
        if (samples.Length == 0) return Array.Empty<SpeechRegion>();
        if (_vad != null)
        {
            try
            {
                var found = _vad.DetectSpeech(samples);
                return found.Select(s => new SpeechRegion(Math.Max(0, s.Start.TotalSeconds),
                        Math.Min((double)samples.Length / Rate, s.End.TotalSeconds)))
                    .Where(r => r.Length > 0.05).ToArray();
            }
            catch { /* Pegel als Rückfallebene */ }
        }
        return EnergyRegions(samples, Rate);
    }

    /// <summary>Pegelbasierte Sprecherkennung mit adaptivem Grundrauschen.</summary>
    public static IReadOnlyList<SpeechRegion> EnergyRegions(float[] samples, int rate)
    {
        int frame = rate * 30 / 1000;
        int frames = samples.Length / frame;
        if (frames == 0) return samples.Length > 0 ? new[] { new SpeechRegion(0, (double)samples.Length / rate) } : Array.Empty<SpeechRegion>();
        var rms = new double[frames];
        for (int f = 0; f < frames; f++)
        {
            double sum = 0;
            for (int i = f * frame; i < (f + 1) * frame; i++) sum += samples[i] * samples[i];
            rms[f] = Math.Sqrt(sum / frame);
        }
        var sorted = rms.OrderBy(v => v).ToArray();
        double floor = sorted[(int)(sorted.Length * 0.2)];
        double threshold = Math.Max(0.006, floor * 3.2);
        var regions = new List<SpeechRegion>();
        int hang = 12, pad = 7; // 360 ms Nachlauf, 210 ms Rand
        int? begin = null;
        int quiet = 0;
        for (int f = 0; f < frames; f++)
        {
            if (rms[f] >= threshold)
            {
                begin ??= f;
                quiet = 0;
            }
            else if (begin != null && ++quiet > hang)
            {
                regions.Add(Region(begin.Value, f - quiet + 1));
                begin = null;
                quiet = 0;
            }
        }
        if (begin != null) regions.Add(Region(begin.Value, frames));
        return regions.Where(r => r.Length >= 0.25).ToArray();

        SpeechRegion Region(int first, int endFrame) => new(Math.Max(0, (first - pad) * frame / (double)rate),
            Math.Min((double)samples.Length / rate, (endFrame + pad) * frame / (double)rate));
    }

    /// <summary>Fasst nahe Sprechabschnitte zu Erkennungsblöcken zusammen und teilt überlange Abschnitte.</summary>
    public static IReadOnlyList<SpeechRegion> Chunks(IEnumerable<SpeechRegion> regions, double maxSeconds, double joinGap)
    {
        var result = new List<SpeechRegion>();
        foreach (var region in regions.OrderBy(r => r.Start))
        {
            for (double s = region.Start; s < region.End - 0.01; s += maxSeconds)
            {
                var piece = new SpeechRegion(s, Math.Min(region.End, s + maxSeconds));
                if (result.Count > 0 && piece.Start - result[^1].End <= joinGap && piece.End - result[^1].Start <= maxSeconds)
                    result[^1] = new SpeechRegion(result[^1].Start, Math.Max(result[^1].End, piece.End));
                else if (result.Count > 0 && piece.Start < result[^1].End)
                    result.Add(new SpeechRegion(result[^1].End, piece.End));
                else result.Add(piece);
            }
        }
        return result.Where(r => r.Length > 0.05).ToArray();
    }

    public static float[] ReadWav16k(Stream stream)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        if (new string(reader.ReadChars(4)) != "RIFF") throw new InvalidDataException("Keine WAV-Datei.");
        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE") throw new InvalidDataException("Keine WAV-Datei.");
        int channels = 1, bits = 16, rate = Rate;
        while (stream.Position + 8 <= stream.Length)
        {
            var id = new string(reader.ReadChars(4));
            int size = reader.ReadInt32();
            if (id == "fmt ")
            {
                int format = reader.ReadInt16();
                channels = reader.ReadInt16();
                rate = reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadInt16();
                bits = reader.ReadInt16();
                if (size > 16) reader.ReadBytes(size - 16);
                if (format != 1 || bits != 16) throw new InvalidDataException("Erwartet wird 16-Bit-PCM.");
            }
            else if (id == "data")
            {
                long available = Math.Min(size < 0 ? long.MaxValue : size, stream.Length - stream.Position);
                int frames = (int)(available / (2 * channels));
                var mono = new float[frames];
                var bytes = reader.ReadBytes(frames * 2 * channels);
                for (int i = 0; i < frames; i++)
                {
                    float sum = 0;
                    for (int c = 0; c < channels; c++) sum += BitConverter.ToInt16(bytes, (i * channels + c) * 2) / 32768f;
                    mono[i] = sum / channels;
                }
                return rate == Rate ? mono : AudioIO.ToMono16k(mono, rate, 1);
            }
            else stream.Seek(size + (size & 1), SeekOrigin.Current);
        }
        throw new InvalidDataException("Die WAV-Datei enthält keine Audiodaten.");
    }

    protected virtual ValueTask DisposeEngineAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await DisposeEngineAsync().ConfigureAwait(false);
        _vad?.Dispose();
        _vadFactory?.Dispose();
        GC.SuppressFinalize(this);
    }
}

internal sealed class WhisperSession : SpeechSession
{
    private readonly Whisper.net.WhisperFactory _factory;
    private readonly Whisper.net.WhisperProcessor _processor;

    public WhisperSession(TranscriptionOptions options) : base(options)
    {
        _factory = Whisper.net.WhisperFactory.FromPath(options.ModelPath);
        try
        {
            var builder = _factory.CreateBuilder()
                .WithLanguage(string.IsNullOrEmpty(options.Language) ? "auto" : options.Language)
                .WithThreads(Math.Clamp(options.Threads, 1, 8))
                .WithTokenTimestamps()
                .SplitOnWord()
                .WithMaxSegmentLength(1)
                .WithNoSpeechThreshold(0.6f);
            if (options.Translate) builder = builder.WithTranslate();
            var prompt = options.Prompt;
            if (options.Verbatim && string.IsNullOrEmpty(prompt))
                prompt = options.Language == "en" ? "Umm, so, uh, I mean, like, you know." : "Ähm, also, äh, ich meine, ja, hm.";
            if (!string.IsNullOrEmpty(prompt)) builder = builder.WithPrompt(prompt);
            _processor = builder.Build();
        }
        catch { _factory.Dispose(); throw; }
    }

    public override string EngineName => "Whisper";

    protected override async Task<IReadOnlyList<TranscriptWord>> RecognizeAsync(ReadOnlyMemory<float> samples, CancellationToken ct)
    {
        var words = new List<TranscriptWord>();
        await foreach (var segment in _processor.ProcessAsync(samples, ct).ConfigureAwait(false))
        {
            var text = segment.Text.Trim();
            if (text.Length == 0 || (text.StartsWith('[') && text.EndsWith(']')) || (text.StartsWith('(') && text.EndsWith(')'))) continue;
            words.Add(new TranscriptWord
            {
                Text = text, Start = segment.Start.TotalSeconds,
                End = Math.Max(segment.End.TotalSeconds, segment.Start.TotalSeconds + 0.05),
                Probability = segment.Probability,
            });
        }
        return words;
    }

    protected override ValueTask DisposeEngineAsync()
    {
        _processor.Dispose();
        _factory.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>NVIDIA Parakeet TDT über sherpa-onnx: Wortzeiten aus den Token-Zeitstempeln.</summary>
internal sealed class ParakeetSession : SpeechSession
{
    private readonly SherpaOnnx.OfflineRecognizer _recognizer;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public static bool IsModelFolder(string? path) =>
        !string.IsNullOrEmpty(path) && Directory.Exists(path) && File.Exists(Path.Combine(path, "encoder.int8.onnx")) &&
        File.Exists(Path.Combine(path, "tokens.txt"));

    public ParakeetSession(TranscriptionOptions options) : base(options)
    {
        var config = new SherpaOnnx.OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = Rate;
        config.FeatConfig.FeatureDim = 128;
        config.ModelConfig.Transducer.Encoder = Path.Combine(options.ModelPath, "encoder.int8.onnx");
        config.ModelConfig.Transducer.Decoder = Path.Combine(options.ModelPath, "decoder.int8.onnx");
        config.ModelConfig.Transducer.Joiner = Path.Combine(options.ModelPath, "joiner.int8.onnx");
        config.ModelConfig.Tokens = Path.Combine(options.ModelPath, "tokens.txt");
        config.ModelConfig.ModelType = "nemo_transducer";
        config.ModelConfig.NumThreads = Math.Clamp(options.Threads, 1, 8);
        config.ModelConfig.Provider = "cpu";
        config.DecodingMethod = "greedy_search";
        _recognizer = new SherpaOnnx.OfflineRecognizer(config);
    }

    protected override double MaxChunkSeconds => 24;
    public override string EngineName => "Parakeet";

    protected override async Task<IReadOnlyList<TranscriptWord>> RecognizeAsync(ReadOnlyMemory<float> samples, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var stream = _recognizer.CreateStream();
                stream.AcceptWaveform(Rate, samples.ToArray());
                _recognizer.Decode(stream);
                var result = stream.Result;
                return Words(result.Tokens, result.Timestamps, result.Durations, samples.Length / (double)Rate);
            }, ct).ConfigureAwait(false);
        }
        finally { _lock.Release(); }
    }

    /// <summary>Setzt SentencePiece-Token zu Wörtern zusammen (Leerzeichen bzw. ▁ beginnt ein neues Wort).</summary>
    public static IReadOnlyList<TranscriptWord> Words(string[]? tokens, float[]? starts, float[]? durations, double length)
    {
        var words = new List<TranscriptWord>();
        if (tokens == null || starts == null) return words;
        TranscriptWord? current = null;
        for (int i = 0; i < tokens.Length && i < starts.Length; i++)
        {
            var token = tokens[i].Replace('▁', ' ');
            if (token.Length == 0 || (token.StartsWith('<') && token.EndsWith('>'))) continue;
            double start = starts[i];
            double end = durations != null && i < durations.Length && durations[i] > 0
                ? start + durations[i]
                : i + 1 < starts.Length ? starts[i + 1] : Math.Min(length, start + 0.3);
            bool newWord = current == null || char.IsWhiteSpace(token[0]);
            var text = token.Trim();
            if (text.Length == 0) continue;
            if (newWord && !(current != null && text.All(char.IsPunctuation)))
            {
                current = new TranscriptWord { Text = text, Start = start, End = Math.Max(end, start + 0.05) };
                words.Add(current);
            }
            else
            {
                current!.Text += text;
                current.End = Math.Max(current.End, end);
            }
        }
        // Wortende höchstens bis zum nächsten Wortbeginn.
        // TDT-Dauern sind framegenau knapp: kurze Lücken schließen, sonst etwas Nachlauf geben.
        for (int i = 0; i < words.Count; i++)
        {
            double next = i + 1 < words.Count ? words[i + 1].Start : length;
            double end = next - words[i].End < 0.25 ? next : Math.Min(next, words[i].End + 0.08);
            words[i].End = Math.Max(words[i].Start + 0.05, end);
        }
        return words;
    }

    protected override ValueTask DisposeEngineAsync()
    {
        _recognizer.Dispose();
        _lock.Dispose();
        return ValueTask.CompletedTask;
    }
}

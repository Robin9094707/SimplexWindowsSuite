using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Services;

internal sealed record StudioDevice(string Id, string Name, bool Available = true)
{
    public override string ToString() => Available ? Name : $"{Name} (getrennt)";
}

internal sealed record CapturedMedia(string Key, string Name, string Path, double Offset, MediaInfo Info, bool Voice);

internal sealed class PodcastCapture
{
    private readonly Stopwatch _clock = new();
    private readonly List<MicCapture> _mics = new();
    private readonly List<CameraCapture> _cameras = new();
    private readonly List<string> _errors = new();
    public Guid Id { get; } = Guid.NewGuid();
    public double Elapsed => _clock.Elapsed.TotalSeconds;
    public IReadOnlyList<string> Errors => _errors;

    public static IReadOnlyList<StudioDevice> Microphones()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
        var list = new List<StudioDevice>();
        foreach (var device in devices)
        {
            using (device) list.Add(new StudioDevice(device.ID, device.FriendlyName));
        }
        return list;
    }

    public static async Task<IReadOnlyList<StudioDevice>> CamerasAsync(CancellationToken ct)
    {
        var result = await Ffmpeg.RunAsync(new[] { "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy" }, ct);
        if (!result.StdErr.Contains("dshow", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("FFmpeg konnte die Windows-Kameras nicht abfragen.");
        var cameras = new List<StudioDevice>();
        string? pending = null;
        foreach (var line in result.StdErr.Split('\n'))
        {
            var name = Regex.Match(line, "\"(.+)\" \\(video\\)");
            if (name.Success) { pending = name.Groups[1].Value; continue; }
            var id = Regex.Match(line, "Alternative name \"(.+)\"");
            if (pending != null && id.Success)
            {
                cameras.Add(new StudioDevice(id.Groups[1].Value, pending));
                pending = null;
            }
        }
        return cameras;
    }

    public float Peak(int slot) => _mics.FirstOrDefault(m => m.Slot == slot)?.Peak ?? 0;
    /// <summary>Anzahl übersteuerter Samples seit Aufnahmebeginn.</summary>
    public int Clips(int slot) => _mics.FirstOrDefault(m => m.Slot == slot)?.ClippedSamples ?? 0;
    /// <summary>Datenrate aller laufenden Aufnahmen in Byte pro Sekunde (Kameras grob geschätzt).</summary>
    public long BytesPerSecond => _mics.Sum(m => (long)m.BytesPerSecond) + _cameras.Count * 1_500_000L;
    public bool IsSpeaking(int slot) => _mics.Any(m => m.Slot == slot && m.Speaking);
    public bool LimitReached => _mics.Count == 1 && _mics[0].LimitReached;
    public bool Missing(int slot) => _mics.Any(m => m.Slot == slot && m.Failed);
    public bool CameraFailed => _cameras.Any(c => c.Failed);
    public void Mute(int slot, bool muted)
    {
        var capture = _mics.FirstOrDefault(m => m.Slot == slot);
        if (capture != null) capture.Muted = muted;
    }

    public void Start(PodcastProjects store, Guid project, IReadOnlyList<MicrophoneSlot> settings,
        IReadOnlyList<StudioDevice?> cameras, bool highQuality, ILivePodcastSpeech? live = null, double? durationLimit = null, int bitDepth = 16)
    {
        using var enumerator = new MMDeviceEnumerator();
        _clock.Start();
        for (int i = 0; i < settings.Count; i++)
        {
            var mic = settings[i];
            if (mic.DeviceId == null) continue;
            try
            {
                var recording = new MicCapture(i, mic, enumerator.GetDevice(mic.DeviceId), store.NewMedia(project, ".wav"), _clock, live, durationLimit, bitDepth);
                try { recording.Start(); }
                catch { recording.Dispose(); throw; }
                _mics.Add(recording);
            }
            catch (Exception ex) { _errors.Add($"{mic.Name}: {ex.Message}"); }
        }

        for (int i = 0; i < cameras.Count; i++)
        {
            var camera = cameras[i];
            if (camera == null) continue;
            try { _cameras.Add(new CameraCapture(i, camera, store.NewMedia(project, ".mkv"), _clock, highQuality)); }
            catch (Exception ex) { _errors.Add($"{camera.Name}: {ex.Message}"); }
        }
        if (_mics.Count == 0 && _cameras.Count == 0)
            throw new InvalidOperationException(_errors.Count > 0
                ? string.Join("\n", _errors)
                : "Wähle mindestens ein Mikrofon oder eine Kamera aus.");
    }

    /// <summary>Absturzsicherung: welche Dateien gerade beschrieben werden und wo sie im Take beginnen.</summary>
    public RecordingJournal Journal(Guid project, double takeBase, bool voiceClarity, IEnumerable<double> markers) => new()
    {
        ProjectId = project, TakeId = Id, TakeBase = takeBase, VoiceClarity = voiceClarity, Elapsed = Elapsed,
        Markers = markers.ToList(),
        Files = _mics.Select(m => new JournalFile { Key = "mic:" + m.DeviceId, Name = m.Name, Path = m.FilePath, Voice = true, Offset = m.Offset, Device = m.DeviceName })
            .Concat(_cameras.Select(c => new JournalFile { Key = $"cam:{c.Slot}", Name = c.Name, Path = c.FilePath, Offset = c.Offset }))
            .ToList(),
    };

    public async Task<IReadOnlyList<CapturedMedia>> StopAsync()
    {
        var tracks = new List<CapturedMedia>();
        var micTasks = _mics.Select(m => m.StopAsync()).ToArray();
        var cameraTasks = _cameras.Select(c => c.StopAsync()).ToArray();
        foreach (var task in micTasks.Concat(cameraTasks))
        {
            try
            {
                var track = await task;
                if (track != null) tracks.Add(track);
            }
            catch (Exception ex) { _errors.Add(ex.Message); }
        }
        foreach (var mic in _mics.Where(m => m.Failed)) _errors.Add($"{mic.Name}: Das Mikrofon wurde während der Aufnahme getrennt oder meldete einen Fehler.");
        _clock.Stop();
        return tracks;
    }

    /// <summary>
    /// Soundcheck: hört alle gewählten Mikrofone gleichzeitig für einige Sekunden ab (ohne zu speichern)
    /// und bewertet Pegel, Grundrauschen und Übersteuerung.
    /// </summary>
    public static async Task<IReadOnlyDictionary<int, LevelReport>> CheckLevelsAsync(IReadOnlyList<(int Slot, string DeviceId)> devices,
        TimeSpan length, IProgress<(int Slot, float Peak, double Progress)>? progress, CancellationToken ct)
    {
        var meters = new Dictionary<int, LevelMeter>();
        var captures = new List<(int Slot, WasapiCapture Capture, MMDevice Device)>();
        var failures = new Dictionary<int, LevelReport>();
        using var enumerator = new MMDeviceEnumerator();
        try
        {
            foreach (var (slot, id) in devices)
            {
                try
                {
                    var device = enumerator.GetDevice(id);
                    var capture = new WasapiCapture(device, false, 40) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1) };
                    var meter = meters[slot] = new LevelMeter();
                    capture.DataAvailable += (_, e) =>
                    {
                        lock (meter) meter.Add(MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded - e.BytesRecorded % 4)));
                    };
                    captures.Add((slot, capture, device));
                    capture.StartRecording();
                }
                catch { failures[slot] = new LevelReport(-140, -140, -140, 0, LevelVerdict.NoSignal); }
            }
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < length)
            {
                await Task.Delay(80, ct);
                foreach (var (slot, meter) in meters)
                {
                    float peak;
                    lock (meter) peak = meter.CurrentPeak;
                    progress?.Report((slot, peak, watch.Elapsed / length));
                }
            }
        }
        finally
        {
            foreach (var (_, capture, device) in captures)
            {
                try { capture.StopRecording(); } catch { }
                capture.Dispose();
                device.Dispose();
            }
        }
        var result = new Dictionary<int, LevelReport>(failures);
        foreach (var (slot, meter) in meters)
            lock (meter) result[slot] = meter.Report();
        return result;
    }

    /// <summary>Nimmt ein Mikrofon für den Mikrofon-Assistenten auf (48 kHz mono) und reicht die Samples weiter. Es wird nichts gespeichert.</summary>
    public static async Task MeasureAsync(string deviceId, TimeSpan length, Action<float[]> sink,
        IProgress<(float Peak, double Progress)>? progress, CancellationToken ct)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDevice(deviceId);
        using var capture = new WasapiCapture(device, false, 40) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1) };
        float peak = 0;
        bool warm = false;
        var gate = new object();
        capture.DataAvailable += (_, e) =>
        {
            if (!Volatile.Read(ref warm)) return;
            var samples = MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded - e.BytesRecorded % 4)).ToArray();
            lock (gate)
            {
                foreach (var v in samples) peak = Math.Max(peak, Math.Abs(v));
                sink(samples);
            }
        };
        capture.StartRecording();
        try
        {
            var watch = Stopwatch.StartNew();
            // Die ersten 300 ms verwerfen: viele Treiber liefern beim Start einen Knacks.
            await Task.Delay(300, ct);
            Volatile.Write(ref warm, true);
            watch.Restart();
            while (watch.Elapsed < length)
            {
                await Task.Delay(70, ct);
                float current;
                lock (gate) { current = peak; peak *= 0.6f; }
                progress?.Report((current, Math.Min(1, watch.Elapsed / length)));
            }
        }
        finally
        {
            try { capture.StopRecording(); } catch { }
        }
    }

    public static void KeepAwake(bool enable)
    {
        const uint continuous = 0x80000000;
        const uint system = 0x00000001;
        const uint display = 0x00000002;
        if (SetThreadExecutionState(continuous | (enable ? system | display : 0)) == 0 && enable)
            throw new InvalidOperationException("Der Windows-Energiesparschutz konnte nicht aktiviert werden.");
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private sealed class MicCapture : IDisposable
    {
        private const int Rate = 48000;
        private readonly WaveFormat _fileFormat;
        private readonly bool _float;
        private readonly MMDevice _device;
        private readonly WasapiCapture _capture;
        private readonly WaveFileWriter _writer;
        private readonly Stopwatch _clock;
        private readonly string _path;
        private readonly string _deviceId;
        private readonly ILivePodcastSpeech? _live;
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private double _offset = -1;
        private long _bytes;
        private long _lastSpeech;
        private readonly long _limitBytes;
        private byte[] _fileBuffer = Array.Empty<byte>();
        private byte[] _liveBuffer = Array.Empty<byte>();
        private volatile bool _limitReached;
        private volatile float _peak;
        private volatile bool _muted;
        private volatile bool _failed;
        private int _clipped;
        public float Peak => _peak;
        public int ClippedSamples => Volatile.Read(ref _clipped);
        public int BytesPerSecond => _fileFormat.AverageBytesPerSecond;
        public bool Speaking => !_muted && Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastSpeech)).TotalMilliseconds < 350;
        public bool LimitReached => _limitReached;
        public bool Muted { set => _muted = value; }
        public bool Failed => _failed;
        public int Slot { get; }
        public string Name { get; }
        public string FilePath => _path;
        public string DeviceId => _deviceId;
        public string DeviceName { get; }
        public double Offset => _offset;

        public MicCapture(int slot, MicrophoneSlot settings, MMDevice device, string path, Stopwatch clock, ILivePodcastSpeech? live,
            double? durationLimit, int bitDepth)
        {
            _device = device;
            _float = bitDepth >= 24;
            _fileFormat = new WaveFormat(Rate, _float ? 24 : 16, 1);
            _limitBytes = durationLimit.HasValue
                ? Math.Max(1L, (long)Math.Round(durationLimit.Value * Rate)) * _fileFormat.BlockAlign
                : long.MaxValue;
            _live = settings.ExcludeFromTranscription ? null : live;
            _clock = clock;
            _path = path;
            _deviceId = device.ID;
            DeviceName = device.FriendlyName;
            Slot = slot;
            Name = settings.Name;
            _muted = settings.Muted;
            // Studio: Windows liefert 32-Bit-Float (verlustfrei aus dem Mixformat) und wir speichern 24 Bit.
            _capture = new WasapiCapture(device, false, 32)
            {
                WaveFormat = _float ? WaveFormat.CreateIeeeFloatWaveFormat(Rate, 1) : new WaveFormat(Rate, 16, 1),
            };
            try { _writer = new WaveFileWriter(path, _fileFormat); }
            catch { _capture.Dispose(); _device.Dispose(); throw; }
            _capture.DataAvailable += StorePacket;
            _capture.RecordingStopped += (_, e) =>
            {
                _failed = e.Exception != null;
                _peak = 0;
                _stopped.TrySetResult();
            };
        }

        public void Start() => _capture.StartRecording();

        private void StorePacket(object? sender, WaveInEventArgs packet)
        {
            if (_float) StoreFloat(packet);
            else StorePcm16(packet);
            // Die WAV-Längenfelder regelmäßig auf Platte schreiben, damit auch ein abgebrochener Take lesbar bleibt.
            if (_bytes / (_fileFormat.AverageBytesPerSecond * 2L) != _lastFlush)
            {
                _lastFlush = _bytes / (_fileFormat.AverageBytesPerSecond * 2L);
                _writer.Flush();
            }
        }

        private long _lastFlush;

        private void StorePcm16(WaveInEventArgs packet)
        {
            int count = (int)Math.Min(packet.BytesRecorded, _limitBytes - _bytes);
            count -= count % _fileFormat.BlockAlign;
            if (count == 0) return;
            if (_offset < 0)
                _offset = Math.Max(0, _clock.Elapsed.TotalSeconds - (double)packet.BytesRecorded / _fileFormat.AverageBytesPerSecond);
            int peak = 0, clipped = 0;
            double energy = 0;
            if (_muted) Array.Clear(packet.Buffer, 0, count);
            else for (int i = 0; i < count; i += 2)
            {
                int sample = BinaryPrimitives.ReadInt16LittleEndian(packet.Buffer.AsSpan(i, 2));
                int magnitude = Math.Abs(sample);
                peak = Math.Max(peak, magnitude);
                if (magnitude >= 32420) clipped++;
                energy += (double)sample * sample;
            }
            if (energy / (count / 2) > 370 * 370)
                Interlocked.Exchange(ref _lastSpeech, Stopwatch.GetTimestamp());
            if (clipped > 0) Interlocked.Add(ref _clipped, clipped);
            _peak = peak / 32768f;
            _writer.Write(packet.Buffer, 0, count);
            _live?.Add(Slot, Name, packet.Buffer, count, _offset + (double)_bytes / _fileFormat.AverageBytesPerSecond);
            _bytes += count;
            _limitReached = _bytes >= _limitBytes;
        }

        private void StoreFloat(WaveInEventArgs packet)
        {
            int available = packet.BytesRecorded / 4;
            int samples = (int)Math.Min(available, (_limitBytes - _bytes) / _fileFormat.BlockAlign);
            if (samples <= 0) return;
            if (_offset < 0)
                _offset = Math.Max(0, _clock.Elapsed.TotalSeconds - (double)available / Rate);
            var source = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(packet.Buffer.AsSpan(0, samples * 4));
            if (_muted) source.Clear();
            float peak = 0;
            int clipped = 0;
            double energy = 0;
            foreach (var value in source)
            {
                float magnitude = Math.Abs(value);
                if (magnitude > peak) peak = magnitude;
                if (magnitude >= 0.989f) clipped++;
                energy += (double)value * value;
            }
            // Gleiche Sprechschwelle wie bei 16 Bit (370 von 32768)
            if (energy / samples > 0.0113 * 0.0113)
                Interlocked.Exchange(ref _lastSpeech, Stopwatch.GetTimestamp());
            if (clipped > 0) Interlocked.Add(ref _clipped, clipped);
            _peak = Math.Min(1f, peak);
            if (_fileBuffer.Length < samples * 3) _fileBuffer = new byte[samples * 3 + 3072];
            int written = PcmConvert.FloatTo24(source, _fileBuffer);
            _writer.Write(_fileBuffer, 0, written);
            if (_live != null)
            {
                if (_liveBuffer.Length < samples * 2) _liveBuffer = new byte[samples * 2 + 2048];
                int live = PcmConvert.FloatTo16(source, _liveBuffer);
                _live.Add(Slot, Name, _liveBuffer, live, _offset + (double)_bytes / _fileFormat.AverageBytesPerSecond);
            }
            _bytes += written;
            _limitReached = _bytes >= _limitBytes;
        }

        public async Task<CapturedMedia?> StopAsync()
        {
            _capture.StopRecording();
            try { await _stopped.Task.WaitAsync(TimeSpan.FromSeconds(4)); }
            catch (TimeoutException) { _failed = true; }
            finally { Dispose(); }
            if (_bytes == 0)
            {
                File.Delete(_path);
                return null;
            }
            var info = new MediaInfo
            {
                Kind = MediaKind.Audio, HasAudio = true, AudioChannels = 1, SampleRate = Rate,
                Duration = (double)_bytes / _fileFormat.AverageBytesPerSecond,
            };
            return new CapturedMedia("mic:" + _deviceId, Name, _path, Math.Max(0, _offset), info, true);
        }

        public void Dispose()
        {
            _capture.Dispose();
            _writer.Dispose();
            _device.Dispose();
        }
    }

    private sealed class CameraCapture
    {
        private readonly Process _proc;
        private readonly Task<string> _stderr;
        private readonly Task _progress;
        private readonly string _path;
        private readonly Stopwatch _clock;
        private readonly double _launch;
        private readonly int _slot;
        private readonly StudioDevice _camera;
        private double _offset = -1;
        public bool Failed => _proc.HasExited;
        public string FilePath => _path;
        public int Slot => _slot;
        public string Name => _camera.Name;
        public double Offset => _offset < 0 ? -1 : Math.Max(_offset, _launch);

        public CameraCapture(int slot, StudioDevice camera, string path, Stopwatch clock, bool highQuality)
        {
            _path = path;
            _clock = clock;
            _launch = clock.Elapsed.TotalSeconds;
            _slot = slot;
            _camera = camera;
            int fps = highQuality ? 30 : 24;
            int width = highQuality ? 1920 : 1280;
            int height = highQuality ? 1080 : 720;
            _proc = new Process
            {
                StartInfo = Ffmpeg.CreateStartInfo(Ffmpeg.FfmpegPath, new[]
                {
                    "-y", "-hide_banner", "-loglevel", "error", "-stats_period", "0.12", "-progress", "pipe:1", "-f", "dshow",
                    "-rtbufsize", "48M", "-thread_queue_size", "64", "-i", "video=" + camera.Id,
                    "-an", "-vf", $"fps={fps},scale={width}:{height}:force_original_aspect_ratio=decrease:force_divisible_by=2,setsar=1",
                    "-c:v", "libx264", "-threads", "2", "-preset", "ultrafast", "-tune", "zerolatency", "-crf", "20",
                    "-pix_fmt", "yuv420p", "-g", (fps * 2).ToString(CultureInfo.InvariantCulture), "-flush_packets", "1", path,
                }),
            };
            if (!_proc.Start()) { _proc.Dispose(); throw new InvalidOperationException("Die Kamera konnte nicht geöffnet werden."); }
            _stderr = _proc.StandardError.ReadToEndAsync();
            _progress = ReadProgressAsync();
        }

        private async Task ReadProgressAsync()
        {
            while (await _proc.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (_offset < 0 && line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                    long.TryParse(line.AsSpan("out_time_us=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var time) && time >= 0)
                    _offset = Math.Max(_launch, _clock.Elapsed.TotalSeconds - time / 1e6);
            }
        }

        public async Task<CapturedMedia?> StopAsync()
        {
            try
            {
                if (!_proc.HasExited)
                {
                    try { await _proc.StandardInput.WriteLineAsync("q"); await _proc.StandardInput.FlushAsync(); }
                    catch (IOException) { }
                    try { await _proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(7)); }
                    catch (TimeoutException) { Ffmpeg.TryKill(_proc); await _proc.WaitForExitAsync(); }
                }
                await _progress;
                var error = await _stderr;
                if (!File.Exists(_path) || new FileInfo(_path).Length == 0)
                    throw new InvalidOperationException($"{_camera.Name}: {Ffmpeg.Tail(error, 600)}");
                var info = await MediaProbe.ProbeAsync(_path);
                if (info.Duration <= 0 || !info.HasVideo)
                    throw new InvalidDataException($"{_camera.Name}: Es konnten keine Videobilder gespeichert werden.");
                return new CapturedMedia($"cam:{_slot}", _camera.Name, _path, Math.Max(_offset, _launch), info, false);
            }
            finally { _proc.Dispose(); }
        }
    }
}

internal sealed class SoundPlayback : IDisposable
{
    private readonly List<(WaveOutEvent Output, WaveFileReader Reader)> _active = new();

    public void Play(string path)
    {
        var output = new WaveOutEvent { DesiredLatency = 65, NumberOfBuffers = 2 };
        WaveFileReader? reader = null;
        try
        {
            reader = new WaveFileReader(path);
            output.Init(reader);
            var pair = (output, reader);
            output.PlaybackStopped += (_, _) => Release(pair);
            _active.Add(pair);
            output.Play();
        }
        catch
        {
            if (reader != null) _active.Remove((output, reader));
            output.Dispose();
            reader?.Dispose();
            throw;
        }
    }

    private void Release((WaveOutEvent Output, WaveFileReader Reader) pair)
    {
        if (!_active.Remove(pair)) return;
        pair.Output.Dispose();
        pair.Reader.Dispose();
    }

    /// <summary>Hält alle gerade laufenden Sounds sofort an.</summary>
    public void StopAll()
    {
        foreach (var item in _active.ToArray()) Release(item);
    }

    public void Dispose() => StopAll();
}

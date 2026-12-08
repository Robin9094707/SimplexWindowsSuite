namespace SimplexSuite.Core.Podcast;

public enum LevelVerdict { NoSignal, TooQuiet, Good, Hot, Clipping }

/// <summary>Ergebnis des Soundchecks für ein Mikrofon.</summary>
public sealed record LevelReport(double PeakDb, double SpeechDb, double NoiseDb, int ClippedSamples, LevelVerdict Verdict)
{
    /// <summary>Abstand von Sprache zu Grundrauschen in dB.</summary>
    public double SignalToNoise => SpeechDb - NoiseDb;

    public string Advice => Verdict switch
    {
        LevelVerdict.NoSignal => "Kein Signal – Mikrofon, Kabel oder Windows-Stummschaltung prüfen.",
        LevelVerdict.TooQuiet => $"Zu leise – Gain am Mikrofon/Interface um etwa {Math.Clamp(-18 - SpeechDb, 3, 30):0} dB erhöhen oder näher sprechen.",
        LevelVerdict.Clipping => "Übersteuert – Gain deutlich verringern oder etwas Abstand halten.",
        LevelVerdict.Hot => $"Sehr laut – Gain um etwa {Math.Clamp(SpeechDb + 16, 2, 15):0} dB verringern, damit Lacher nicht übersteuern.",
        _ => SignalToNoise < 30
            ? "Pegel gut · Raum/Grundrauschen ist hörbar – „Stimme klarer machen“ aktivieren."
            : "Perfekter Pegel.",
    };

    public string Summary => Verdict == LevelVerdict.NoSignal
        ? "kein Signal"
        : $"Spitze {PeakDb:0.0} dBFS · Sprache {SpeechDb:0.0} dBFS · Rauschen {NoiseDb:0} dBFS";
}

/// <summary>Analysiert Mikrofonpegel für den Soundcheck vor der Aufnahme.</summary>
public sealed class LevelMeter
{
    private const int Window = 4800; // 100 ms bei 48 kHz
    private readonly List<double> _windows = new();
    private double _sum;
    private int _count;
    private float _peak;
    private int _clipped;

    public void Add(ReadOnlySpan<float> samples)
    {
        foreach (var raw in samples)
        {
            float value = Math.Abs(raw);
            if (value > _peak) _peak = value;
            if (value >= 0.989f) _clipped++;
            _sum += (double)raw * raw;
            if (++_count == Window)
            {
                _windows.Add(Math.Sqrt(_sum / _count));
                _sum = 0;
                _count = 0;
            }
        }
    }

    public void AddPcm16(ReadOnlySpan<byte> pcm)
    {
        Span<float> buffer = stackalloc float[512];
        int used = 0;
        for (int i = 0; i + 1 < pcm.Length; i += 2)
        {
            buffer[used++] = (short)(pcm[i] | pcm[i + 1] << 8) / 32768f;
            if (used == buffer.Length) { Add(buffer); used = 0; }
        }
        Add(buffer[..used]);
    }

    public float CurrentPeak => _peak;

    public static double Db(double linear) => linear <= 1e-7 ? -140 : 20 * Math.Log10(linear);

    public LevelReport Report()
    {
        var levels = _windows.OrderBy(v => v).ToArray();
        if (levels.Length == 0 || _peak < 1e-4) return new LevelReport(-140, -140, -140, 0, LevelVerdict.NoSignal);
        double noise = levels[(int)(levels.Length * 0.1)];
        // Sprachpegel: Durchschnitt der lautesten 30 % der 100-ms-Fenster
        var loud = levels.Skip((int)(levels.Length * 0.7)).ToArray();
        double speech = loud.Length == 0 ? levels[^1] : Math.Sqrt(loud.Average(v => v * v));
        double peakDb = Db(_peak), speechDb = Db(speech), noiseDb = Db(noise);
        var verdict = _clipped >= 3 || peakDb > -0.3 ? LevelVerdict.Clipping
            : speechDb < -55 && peakDb < -40 ? LevelVerdict.NoSignal
            : speechDb < -32 || peakDb < -20 ? LevelVerdict.TooQuiet
            : speechDb > -10 || peakDb > -2 ? LevelVerdict.Hot
            : LevelVerdict.Good;
        return new LevelReport(peakDb, speechDb, noiseDb, _clipped, verdict);
    }
}

/// <summary>Wandelt Float-Samples (WASAPI) in PCM für die Aufnahmedatei und die Live-Erkennung.</summary>
public static class PcmConvert
{
    /// <returns>Anzahl geschriebener Bytes (3 je Sample).</returns>
    public static int FloatTo24(ReadOnlySpan<float> source, Span<byte> target)
    {
        for (int i = 0; i < source.Length; i++)
        {
            int value = (int)Math.Round(Math.Clamp(source[i], -1f, 1f) * 8388607f);
            target[i * 3] = (byte)value;
            target[i * 3 + 1] = (byte)(value >> 8);
            target[i * 3 + 2] = (byte)(value >> 16);
        }
        return source.Length * 3;
    }

    /// <returns>Anzahl geschriebener Bytes (2 je Sample).</returns>
    public static int FloatTo16(ReadOnlySpan<float> source, Span<byte> target)
    {
        for (int i = 0; i < source.Length; i++)
        {
            short value = (short)Math.Round(Math.Clamp(source[i], -1f, 1f) * 32767f);
            target[i * 2] = (byte)value;
            target[i * 2 + 1] = (byte)(value >> 8);
        }
        return source.Length * 2;
    }
}

using System.Numerics;

namespace SimplexSuite.Core.Podcast;

public enum MicCheckSeverity { Good, Hint, Warning, Problem }

/// <summary>Ein einzelner Befund des Mikrofon-Assistenten mit konkretem Tipp.</summary>
public sealed record MicFinding(MicCheckSeverity Severity, string Title, string Advice);

/// <summary>Messwerte und Bewertung eines Mikrofons.</summary>
public sealed record MicCheckReport(
    double NoiseDb, double SpeechDb, double PeakDb, int ClippedSamples, double HumDb, double DcOffset,
    double LowShare, double HighShare, double BandwidthHz, bool DigitalSilence, int Score, IReadOnlyList<MicFinding> Findings)
{
    public double SignalToNoise => SpeechDb - NoiseDb;

    public string Grade => Score switch
    {
        >= 90 => "Sehr gut",
        >= 75 => "Gut",
        >= 55 => "Okay",
        >= 35 => "Verbesserungswürdig",
        _ => "Problem",
    };

    public string Summary =>
        $"Sprache {SpeechDb:0.0} dBFS · Spitze {PeakDb:0.0} dBFS · Rauschen {NoiseDb:0} dBFS · Abstand {SignalToNoise:0} dB" +
        (BandwidthHz > 0 ? $" · Bandbreite bis {BandwidthHz / 1000:0.#} kHz" : "");
}

/// <summary>
/// Gründlicher Mikrofontest in zwei Schritten: erst einige Sekunden Stille (Grundrauschen, Brummen, Rauschunterdrückung),
/// dann normales Sprechen (Pegel, Abstand zum Rauschen, Übersteuerung, Klangbalance, Bandbreite).
/// Erwartet 48 kHz Mono-Float-Samples.
/// </summary>
public sealed class MicrophoneAnalyzer
{
    public const int SampleRate = 48000;
    private const int Fft = 4096;
    private const int Window = 4800; // 100 ms
    private readonly List<float> _silence = new();
    private readonly List<float> _speech = new();

    public bool RecordingSpeech { get; set; }
    public int SilenceSamples => _silence.Count;
    public int SpeechSamples => _speech.Count;

    public void Add(ReadOnlySpan<float> samples)
    {
        var target = RecordingSpeech ? _speech : _silence;
        foreach (var s in samples) target.Add(s);
    }

    public void Reset()
    {
        _silence.Clear();
        _speech.Clear();
        RecordingSpeech = false;
    }

    public static double Db(double linear) => linear <= 1e-7 ? -140 : 20 * Math.Log10(linear);

    public MicCheckReport Analyze() => Analyze(_silence.ToArray(), _speech.ToArray());

    public static MicCheckReport Analyze(float[] silence, float[] speech)
    {
        // ---------- Stille
        var silentWindows = WindowLevels(silence).OrderBy(v => v).ToArray();
        double noise = silentWindows.Length == 0 ? 0 : silentWindows[(int)(silentWindows.Length * 0.5)];
        double noiseDb = Db(noise);
        bool digitalSilence = silence.Length > 0 && noiseDb < -96;
        var silentSpectrum = AverageSpectrum(silence);
        double humPower = 0, totalSilentPower = silentSpectrum.Sum();
        foreach (double f in new[] { 50.0, 100, 150, 200, 60, 120, 180 })
            humPower += BandPower(silentSpectrum, f - 3, f + 3);
        // Brummen als absoluter Pegel (dBFS) und Anteil am Rauschen
        double humShare = totalSilentPower <= 0 ? 0 : humPower / totalSilentPower;
        double silentRms = silence.Length == 0 ? 0 : Math.Sqrt(silence.Average(s => (double)s * s));
        double humDb = humShare <= 0 ? -140 : Db(silentRms) + 10 * Math.Log10(humShare);

        // ---------- Sprechen
        var speechWindows = WindowLevels(speech).OrderBy(v => v).ToArray();
        double speechLevel = 0;
        if (speechWindows.Length > 0)
        {
            var loud = speechWindows.Skip((int)(speechWindows.Length * 0.6)).ToArray();
            speechLevel = Math.Sqrt(loud.Average(v => v * v));
        }
        float peak = 0;
        int clipped = 0;
        double sum = 0;
        foreach (var s in speech)
        {
            float a = Math.Abs(s);
            if (a > peak) peak = a;
            if (a >= 0.989f) clipped++;
            sum += s;
        }
        double dc = speech.Length == 0 ? 0 : sum / speech.Length;
        double speechDb = Db(speechLevel), peakDb = Db(peak);
        var speechSpectrum = AverageSpectrum(speech, onlyLoud: true);
        double total = speechSpectrum.Sum();
        double lowShare = total <= 0 ? 0 : BandPower(speechSpectrum, 0, 90) / total;
        double highShare = total <= 0 ? 0 : BandPower(speechSpectrum, 5000, 24000) / total;
        double bandwidth = Bandwidth(speechSpectrum);

        // ---------- Bewertung
        var findings = new List<MicFinding>();
        int score = 100;
        void Find(MicCheckSeverity severity, int penalty, string title, string advice)
        {
            findings.Add(new MicFinding(severity, title, advice));
            score -= penalty;
        }

        bool signal = speech.Length > 0 && peakDb > -45;
        if (!signal)
        {
            Find(MicCheckSeverity.Problem, 100, "Kein Sprachsignal",
                "Es kam kaum Ton an. Prüfe Kabel, Stummschalter am Mikrofon, die Windows-Datenschutzeinstellung „Mikrofonzugriff“ und den Gain am Interface.");
            return new MicCheckReport(noiseDb, speechDb, peakDb, clipped, humDb, dc, lowShare, highShare, bandwidth, digitalSilence, 0, findings);
        }

        // Pegel
        if (clipped >= 3 || peakDb > -0.3)
            Find(MicCheckSeverity.Problem, 35, "Übersteuert",
                $"{clipped} Samples haben die Grenze erreicht – das klingt verzerrt und lässt sich nicht reparieren. Gain um etwa {Math.Clamp(speechDb + 20, 4, 18):0} dB senken oder etwas mehr Abstand halten.");
        else if (peakDb > -3)
            Find(MicCheckSeverity.Warning, 12, "Sehr knapp an der Grenze",
                "Lacher oder laute Stellen könnten übersteuern. Gain um 3–6 dB senken.");
        if (speechDb < -36)
            Find(MicCheckSeverity.Problem, 30, "Viel zu leise",
                $"Gain um etwa {Math.Clamp(-20 - speechDb, 6, 36):0} dB erhöhen oder näher ans Mikrofon (eine Handbreit, ca. 10–15 cm).");
        else if (speechDb < -28)
            Find(MicCheckSeverity.Warning, 14, "Etwas leise",
                $"Gain um etwa {Math.Clamp(-20 - speechDb, 3, 20):0} dB erhöhen. Ziel: Sprache um −20 bis −14 dBFS.");
        else if (speechDb > -9)
            Find(MicCheckSeverity.Warning, 12, "Sehr laut",
                "Sprache ist sehr heiß ausgesteuert. Gain etwas senken, damit Reserve für laute Stellen bleibt.");

        // Rauschen und Abstand
        double snr = speechDb - noiseDb;
        if (digitalSilence)
            Find(MicCheckSeverity.Hint, 4, "Rauschunterdrückung aktiv",
                "In der Stille kommt digital gar nichts an. Das deutet auf ein Noise-Gate oder die Windows-„Audioverbesserungen“ hin. Die können Wortanfänge abschneiden – für Podcasts lieber ausschalten (Systemsteuerung → Sound → Aufnahme → Eigenschaften → Erweitert).");
        else if (snr < 25)
            Find(MicCheckSeverity.Problem, 25, "Starkes Grundrauschen",
                $"Sprache ist nur {snr:0} dB lauter als das Rauschen (gut sind 45 dB und mehr). Lüfter, Klimaanlage und Fenster schließen, näher ans Mikrofon gehen, und Gain lieber am Interface als in Windows erhöhen.");
        else if (snr < 40)
            Find(MicCheckSeverity.Warning, 12, "Hörbares Rauschen",
                $"Abstand Sprache zu Rauschen: {snr:0} dB. Mit etwas weniger Abstand zum Mikrofon oder einem ruhigeren Raum wird es sauberer. „Stimme klarer machen“ hilft zusätzlich.");
        else if (noiseDb > -55)
            Find(MicCheckSeverity.Hint, 4, "Raum ist nicht ganz still",
                "Das Grundrauschen ist zu hören, aber der Abstand zur Stimme ist gut.");

        if (!digitalSilence && humShare > 0.25 && humDb > -75)
            Find(MicCheckSeverity.Warning, 14, "Netzbrummen (50 Hz)",
                "In der Stille ist ein tiefes Brummen messbar. Typische Ursachen: Erdschleife über USB/Laptop-Netzteil, ungeschirmte Kabel neben Stromkabeln. Netzteil testweise abziehen, anderes Kabel oder USB-Port probieren, ggf. Ground-Loop-Isolator.");

        // Klang
        if (Math.Abs(dc) > 0.02)
            Find(MicCheckSeverity.Hint, 4, "Gleichspannungsversatz",
                "Das Signal ist verschoben (DC-Offset). Meist ein Treiber- oder Interface-Problem – anderen USB-Port oder aktuellen Treiber probieren.");
        if (lowShare > 0.35)
            Find(MicCheckSeverity.Warning, 8, "Dröhnen / Trittschall",
                "Sehr viel Energie unter 90 Hz: Tisch-Vibrationen, Poppgeräusche oder Nahbesprechung. Mikrofonspinne oder Schaumstoff benutzen, Tisch nicht anstoßen, Low-Cut am Mikrofon einschalten.");
        if (bandwidth > 0 && bandwidth < 7500)
            Find(MicCheckSeverity.Problem, 22, "Klingt wie am Telefon",
                $"Oberhalb von {bandwidth / 1000:0.#} kHz kommt nichts an. Typisch für Bluetooth-Headsets im Freisprechmodus oder 16-kHz-Geräte. Ein kabelgebundenes USB- oder XLR-Mikrofon klingt deutlich voller.");
        else if (highShare < 0.004 && bandwidth > 0)
            Find(MicCheckSeverity.Hint, 5, "Etwas dumpf",
                "Wenig Höhen in der Stimme. Direkt auf das Mikrofon sprechen (nicht seitlich) und Schaumstoff-Windschutz prüfen.");

        score = Math.Clamp(score, 0, 100);
        if (findings.Count == 0)
            findings.Add(new MicFinding(MicCheckSeverity.Good, "Alles sauber",
                "Pegel, Rauschabstand und Klang sind sehr gut. So kann aufgenommen werden."));
        else if (findings.All(f => f.Severity == MicCheckSeverity.Hint))
            findings.Insert(0, new MicFinding(MicCheckSeverity.Good, "Gut aufnahmebereit", "Nur Kleinigkeiten – die Aufnahme wird gut klingen."));
        return new MicCheckReport(noiseDb, speechDb, peakDb, clipped, humDb, dc, lowShare, highShare, bandwidth, digitalSilence, score, findings);
    }

    private static List<double> WindowLevels(float[] samples)
    {
        var levels = new List<double>();
        for (int start = 0; start + Window <= samples.Length; start += Window)
        {
            double sum = 0;
            for (int i = start; i < start + Window; i++) sum += (double)samples[i] * samples[i];
            levels.Add(Math.Sqrt(sum / Window));
        }
        return levels;
    }

    /// <summary>Gemitteltes Leistungsspektrum (Hann-Fenster). Bei Sprache nur die lauteren Abschnitte.</summary>
    private static double[] AverageSpectrum(float[] samples, bool onlyLoud = false)
    {
        var result = new double[Fft / 2];
        if (samples.Length < Fft) return result;
        var hann = new double[Fft];
        for (int i = 0; i < Fft; i++) hann[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Fft - 1));
        double threshold = 0;
        if (onlyLoud)
        {
            var levels = new List<double>();
            for (int start = 0; start + Fft <= samples.Length; start += Fft / 2)
            {
                double s = 0;
                for (int i = 0; i < Fft; i++) s += (double)samples[start + i] * samples[start + i];
                levels.Add(s);
            }
            levels.Sort();
            threshold = levels[(int)(levels.Count * 0.5)];
        }
        var buffer = new Complex[Fft];
        int frames = 0;
        for (int start = 0; start + Fft <= samples.Length; start += Fft / 2)
        {
            if (onlyLoud)
            {
                double s = 0;
                for (int i = 0; i < Fft; i++) s += (double)samples[start + i] * samples[start + i];
                if (s < threshold) continue;
            }
            for (int i = 0; i < Fft; i++) buffer[i] = new Complex(samples[start + i] * hann[i], 0);
            Transform(buffer);
            for (int k = 0; k < Fft / 2; k++) result[k] += buffer[k].Magnitude * buffer[k].Magnitude;
            frames++;
        }
        if (frames > 0)
            for (int k = 0; k < result.Length; k++) result[k] /= frames * (double)Fft;
        return result;
    }

    private static double BandPower(double[] spectrum, double from, double to)
    {
        double binHz = (double)SampleRate / Fft, sum = 0;
        int a = Math.Max(1, (int)Math.Floor(from / binHz)), b = Math.Min(spectrum.Length - 1, (int)Math.Ceiling(to / binHz));
        for (int k = a; k <= b; k++) sum += spectrum[k];
        return sum;
    }

    /// <summary>Höchste Frequenz, bis zu der die Stimme noch nennenswert Energie hat (−55 dB unter dem Maximum).</summary>
    private static double Bandwidth(double[] spectrum)
    {
        double max = spectrum.Length == 0 ? 0 : spectrum.Max();
        if (max <= 0) return 0;
        double binHz = (double)SampleRate / Fft;
        double limit = max * Math.Pow(10, -55 / 10.0);
        // Glätten über ±4 Bins, damit einzelne Spitzen nicht zählen
        for (int k = spectrum.Length - 5; k > 4; k--)
        {
            double avg = 0;
            for (int j = -4; j <= 4; j++) avg += spectrum[k + j];
            if (avg / 9 > limit) return k * binHz;
        }
        return 0;
    }

    private static void Transform(Complex[] data)
    {
        int n = data.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
        }
        for (int length = 2; length <= n; length <<= 1)
        {
            double angle = -2 * Math.PI / length;
            var step = new Complex(Math.Cos(angle), Math.Sin(angle));
            for (int i = 0; i < n; i += length)
            {
                var w = Complex.One;
                for (int k = 0; k < length / 2; k++)
                {
                    var u = data[i + k];
                    var v = data[i + k + length / 2] * w;
                    data[i + k] = u + v;
                    data[i + k + length / 2] = u - v;
                    w *= step;
                }
            }
        }
    }
}

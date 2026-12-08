using SimplexSuite.Core.Audio;

namespace SimplexSuite.Core.Transcription;

/// <summary>Ein gerade erkannter Abschnitt (absolute Zeiten in der Datei) für die Live-Anzeige.</summary>
public sealed record TranscriptionPiece(double Start, double End, IReadOnlyList<TranscriptWord> Words)
{
    public string Text => string.Join(" ", Words.Select(w => w.Text.Trim()).Where(t => t.Length > 0)).Replace(" ,", ",").Replace(" .", ".");
}

/// <summary>Zwischenstand einer langen Transkription: alles bis <see cref="Offset"/> ist fertig.</summary>
public sealed class TranscriptionCheckpoint
{
    public double Offset { get; set; }
    public List<TranscriptWord> Words { get; set; } = new();
}

/// <summary>
/// Berechnet Fortschritt, Geschwindigkeit und Restzeit einer Transkription über mehrere Spuren.
/// Gezählt wird in Sekunden Audio, damit lange und kurze Spuren richtig gewichtet sind.
/// </summary>
public sealed class TranscriptionTracker
{
    private readonly Func<DateTimeOffset> _clock;
    private DateTimeOffset _started;
    private double _startDone;
    private double? _smoothedRate;
    private DateTimeOffset _lastSample;
    private double _lastDone;

    public TranscriptionTracker(double totalSeconds, Func<DateTimeOffset>? clock = null)
    {
        Total = Math.Max(0.001, totalSeconds);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Begin(0);
    }

    public double Total { get; }
    public double Done { get; private set; }
    public double Fraction => Math.Clamp(Done / Total, 0, 1);
    public TimeSpan Elapsed => _clock() - _started;

    /// <summary>Startet die Zeitmessung neu, z. B. beim Fortsetzen mit bereits erledigtem Anteil.</summary>
    public void Begin(double alreadyDone)
    {
        _started = _lastSample = _clock();
        Done = _startDone = _lastDone = Math.Clamp(alreadyDone, 0, Total);
        _smoothedRate = null;
    }

    public void Report(double doneSeconds)
    {
        var now = _clock();
        Done = Math.Clamp(Math.Max(Done, doneSeconds), 0, Total);
        double seconds = (now - _lastSample).TotalSeconds;
        if (seconds >= 1.5 && Done > _lastDone)
        {
            double rate = (Done - _lastDone) / seconds;
            // Gleitender Mittelwert: reagiert auf Tempowechsel, springt aber nicht bei jedem Abschnitt.
            _smoothedRate = _smoothedRate is { } previous ? previous * 0.7 + rate * 0.3 : rate;
            _lastSample = now;
            _lastDone = Done;
        }
    }

    /// <summary>Audio-Sekunden pro echter Sekunde (2,0 = doppelt so schnell wie Echtzeit).</summary>
    public double? Speed
    {
        get
        {
            double elapsed = Elapsed.TotalSeconds;
            if (elapsed < 3 || Done - _startDone <= 0) return null;
            double average = (Done - _startDone) / elapsed;
            return _smoothedRate is { } smooth ? average * 0.5 + smooth * 0.5 : average;
        }
    }

    /// <summary>Geschätzte Restzeit; null, solange noch zu wenig gemessen wurde.</summary>
    public TimeSpan? Remaining
    {
        get
        {
            if (Done >= Total) return TimeSpan.Zero;
            if (Speed is not { } speed || speed <= 0 || (Done - _startDone) / Total < 0.01 && Elapsed.TotalSeconds < 10) return null;
            return TimeSpan.FromSeconds((Total - Done) / speed);
        }
    }

    public static string FormatRemaining(TimeSpan? remaining)
    {
        if (remaining is not { } r) return "Restzeit wird berechnet …";
        if (r <= TimeSpan.FromSeconds(1)) return "gleich fertig";
        if (r < TimeSpan.FromMinutes(1)) return $"noch ca. {Math.Max(5, Math.Ceiling(r.TotalSeconds / 5) * 5):0} Sek.";
        if (r < TimeSpan.FromHours(1)) return $"noch ca. {Math.Ceiling(r.TotalMinutes):0} Min.";
        return $"noch ca. {(int)r.TotalHours} Std. {r.Minutes} Min.";
    }

    public static string FormatSpeed(double? speed) => speed is { } s && s > 0
        ? s >= 1 ? $"{s:0.0}× schneller als Echtzeit".Replace('.', ',') : $"{1 / s:0.0}× langsamer als Echtzeit".Replace('.', ',')
        : "";
}

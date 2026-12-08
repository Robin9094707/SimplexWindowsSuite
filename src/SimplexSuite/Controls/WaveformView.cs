using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace SimplexSuite.Controls;

/// <summary>
/// Audiokurve einer ganzen Folge: Der gespielte Teil leuchtet in der Akzentfarbe, Klicken oder Ziehen springt an die Stelle.
/// Kapitel erscheinen als feine Striche.
/// </summary>
public sealed class WaveformView : UserControl
{
    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly Polygon _base = new();
    private readonly Polygon _played = new();
    private readonly Rectangle _head = new() { Width = 2 };
    private readonly RectangleGeometry _clip = new();
    private readonly List<Line> _chapterLines = new();
    private float[] _peaks = Array.Empty<float>();
    private double _position;
    private bool _dragging;

    public event Action<double>? SeekRequested;

    public WaveformView()
    {
        _base.Fill = Ui.ThemeBrush("ControlStrongFillColorDisabledBrush");
        _played.Fill = Ui.StudioAccentBrush ?? Ui.ThemeBrush("AccentFillColorDefaultBrush");
        _head.Fill = Ui.ThemeBrush("TextFillColorPrimaryBrush");
        _played.Clip = _clip;
        _canvas.Children.Add(_base);
        _canvas.Children.Add(_played);
        _canvas.Children.Add(_head);
        Content = _canvas;
        MinHeight = 64;
        SizeChanged += (_, _) => Rebuild();
        _canvas.PointerPressed += (_, e) =>
        {
            _dragging = true;
            _canvas.CapturePointer(e.Pointer);
            Seek(e);
        };
        _canvas.PointerMoved += (_, e) => { if (_dragging) Seek(e); };
        _canvas.PointerReleased += (_, e) => { _dragging = false; _canvas.ReleasePointerCapture(e.Pointer); };
        _canvas.PointerCaptureLost += (_, _) => _dragging = false;
        IsTabStop = true;
        KeyDown += (_, e) =>
        {
            double step = e.Key switch { Windows.System.VirtualKey.Left => -0.01, Windows.System.VirtualKey.Right => 0.01, _ => 0 };
            if (step == 0) return;
            SeekRequested?.Invoke(Math.Clamp(_position + step, 0, 1));
            e.Handled = true;
        };
    }

    /// <summary>Pegel 0…1 (beliebig viele, werden auf die Breite verteilt).</summary>
    public float[] Peaks
    {
        get => _peaks;
        set { _peaks = value ?? Array.Empty<float>(); Rebuild(); }
    }

    /// <summary>Kapitelpositionen als Anteil 0…1.</summary>
    public IReadOnlyList<double> Chapters { get; set; } = Array.Empty<double>();

    /// <summary>Abspielposition 0…1.</summary>
    public double Position
    {
        get => _position;
        set { _position = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1); UpdatePosition(); }
    }

    private void Seek(PointerRoutedEventArgs e)
    {
        double width = ActualWidth;
        if (width <= 0) return;
        double x = e.GetCurrentPoint(_canvas).Position.X;
        SeekRequested?.Invoke(Math.Clamp(x / width, 0, 1));
    }

    private void Rebuild()
    {
        double width = ActualWidth, height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        int columns = Math.Max(2, (int)(width / 2));
        var top = new PointCollection();
        var bottom = new List<Windows.Foundation.Point>();
        double middle = height / 2;
        float max = 0.0001f;
        foreach (var p in _peaks) if (p > max) max = p;
        for (int c = 0; c < columns; c++)
        {
            double value = 0;
            if (_peaks.Length > 0)
            {
                int from = (int)((long)c * _peaks.Length / columns), to = Math.Max(from + 1, (int)((long)(c + 1) * _peaks.Length / columns));
                for (int i = from; i < to && i < _peaks.Length; i++) value = Math.Max(value, _peaks[i]);
                value /= max;
                value = Math.Sqrt(value); // leise Stellen sichtbar machen
            }
            double x = width * c / (columns - 1);
            double amplitude = Math.Max(0.6, value * (middle - 2));
            top.Add(new Windows.Foundation.Point(x, middle - amplitude));
            bottom.Add(new Windows.Foundation.Point(x, middle + amplitude));
        }
        for (int i = bottom.Count - 1; i >= 0; i--) top.Add(bottom[i]);
        var copy = new PointCollection();
        foreach (var point in top) copy.Add(point);
        _base.Points = top;
        _played.Points = copy;
        _head.Height = height;

        foreach (var line in _chapterLines) _canvas.Children.Remove(line);
        _chapterLines.Clear();
        foreach (var chapter in Chapters)
        {
            var line = new Line
            {
                X1 = chapter * width, X2 = chapter * width, Y1 = 0, Y2 = height, StrokeThickness = 1,
                Stroke = Ui.ThemeBrush("TextFillColorTertiaryBrush"), StrokeDashArray = new DoubleCollection { 2, 2 },
            };
            _chapterLines.Add(line);
            _canvas.Children.Insert(0, line);
        }
        UpdatePosition();
    }

    private void UpdatePosition()
    {
        double width = ActualWidth, height = ActualHeight;
        if (width <= 0) return;
        _clip.Rect = new Windows.Foundation.Rect(0, 0, width * _position, Math.Max(0, height));
        Canvas.SetLeft(_head, Math.Max(0, width * _position - 1));
    }
}

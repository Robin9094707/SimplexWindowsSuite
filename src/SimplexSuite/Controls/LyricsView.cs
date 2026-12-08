using System.Numerics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace SimplexSuite.Controls;

/// <summary>
/// Zeigt Gesprochenes wie einen mitlaufenden Liedtext: Die neueste Zeile groß und hell, ältere Zeilen
/// werden kleiner und blassen aus. Neue Zeilen gleiten sanft von unten herein.
/// </summary>
internal sealed class LyricsView : UserControl
{
    private static readonly string[] Palette = { "#4FC3F7", "#FFB74D", "#81C784", "#CE93D8", "#F06292", "#4DD0E1", "#FFD54F", "#A1887F" };
    private readonly StackPanel _lines = new() { Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _placeholder = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
    private readonly Dictionary<string, Brush> _colors = new(StringComparer.CurrentCultureIgnoreCase);
    private readonly int _keep;

    public LyricsView(double fontSize = 26, int keep = 30)
    {
        FontSizeLarge = fontSize;
        _keep = keep;
        _placeholder.FontSize = Math.Max(14, fontSize * 0.6);
        _placeholder.Text = "Sobald gesprochen wird, erscheint der Text hier – Zeile für Zeile.";
        _scroll = new ScrollViewer { Content = _lines, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled };
        Content = new Grid { Children = { _scroll, _placeholder } };
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
    }

    public double FontSizeLarge { get; set; }
    public bool Centered { get; set; }
    public string Placeholder { get => _placeholder.Text; set => _placeholder.Text = value; }

    public Brush ColorFor(string speaker)
    {
        if (!_colors.TryGetValue(speaker, out var brush))
        {
            brush = new SolidColorBrush(Ui.ParseColor(Palette[_colors.Count % Palette.Length]));
            _colors[speaker] = brush;
        }
        return brush;
    }

    public void Clear()
    {
        _lines.Children.Clear();
        _placeholder.Visibility = Visibility.Visible;
    }

    /// <summary>Fügt eine Zeile hinzu; gleicher Sprecher direkt hintereinander bekommt keinen erneuten Namen.</summary>
    public void Add(string speaker, string text, string? time = null)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        _placeholder.Visibility = Visibility.Collapsed;
        var name = new TextBlock
        {
            Text = time == null ? speaker : $"{speaker}  ·  {time}", FontSize = Math.Max(11, FontSizeLarge * 0.45),
            FontWeight = FontWeights.SemiBold, Foreground = ColorFor(speaker), Visibility = speaker.Length == 0 ? Visibility.Collapsed : Visibility.Visible,
        };
        var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = FontSizeLarge, FontWeight = FontWeights.SemiBold };
        var line = new StackPanel { Spacing = 2, Children = { name, body }, Tag = speaker };
        if (Centered)
        {
            body.TextAlignment = TextAlignment.Center;
            name.HorizontalAlignment = HorizontalAlignment.Center;
        }
        // Einblenden von unten
        line.Opacity = 0;
        line.Translation = new Vector3(0, 24, 0);
        line.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(380) };
        line.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(380) };
        _lines.Children.Add(line);
        while (_lines.Children.Count > _keep) _lines.Children.RemoveAt(0);
        DispatcherQueue.TryEnqueue(() =>
        {
            line.Opacity = 1;
            line.Translation = Vector3.Zero;
            Restyle();
            _scroll.UpdateLayout();
            _scroll.ChangeView(null, _scroll.ScrollableHeight, null, false);
        });
    }

    /// <summary>Ältere Zeilen werden kleiner und blasser – die aktuelle bleibt im Mittelpunkt.</summary>
    private void Restyle()
    {
        int count = _lines.Children.Count;
        for (int i = 0; i < count; i++)
        {
            if (_lines.Children[i] is not StackPanel line) continue;
            int age = count - 1 - i;
            line.Opacity = age == 0 ? 1 : Math.Max(0.18, 0.72 - age * 0.12);
            if (line.Children[1] is TextBlock body)
                body.FontSize = age == 0 ? FontSizeLarge : Math.Max(13, FontSizeLarge * (age == 1 ? 0.78 : 0.66));
            // Gleicher Sprecher wie die Zeile davor: Name ausblenden, wirkt ruhiger.
            if (line.Children[0] is TextBlock name && i > 0 && _lines.Children[i - 1] is StackPanel previous &&
                Equals(previous.Tag, line.Tag) && name.Text.IndexOf('·') < 0)
                name.Visibility = Visibility.Collapsed;
        }
    }
}

using System.Numerics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace SimplexSuite.Controls;

/// <summary>Zustand eines Mikrofons für die Bühnenansicht.</summary>
internal readonly record struct MicVisual(string Name, double Level, bool Speaking, bool Muted, bool Missing, bool Assigned);

/// <summary>
/// Vollbild-Bühne für die Aufnahme: große Sprecher-Kacheln, die beim Reden aufleuchten und mit dem Pegel pulsieren,
/// eine große Uhr, ein pulsierender Aufnahmepunkt und der Live-Text wie ein mitlaufender Liedtext.
/// </summary>
internal sealed class StudioStage : UserControl
{
    private static readonly string[] Palette = { "#4FC3F7", "#FFB74D", "#81C784", "#CE93D8", "#F06292", "#4DD0E1" };
    private readonly Grid _tiles = new() { ColumnSpacing = 28, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly List<Tile> _tileViews = new();
    private readonly TextBlock _clock = new() { FontSize = 64, FontWeight = FontWeights.Light, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") };
    private readonly TextBlock _title = new() { FontSize = 20, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.9 };
    private readonly TextBlock _status = new() { FontSize = 14, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Ellipse _recDot = new() { Width = 16, Height = 16, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 235, 64, 52)) };
    private readonly TextBlock _recText = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _record = new() { MinHeight = 48, MinWidth = 190, FontSize = 16 };
    private readonly Button _marker = new() { MinHeight = 48, FontSize = 16 };
    private readonly LyricsView _lyrics = new(34, 14) { Centered = true };
    private readonly DispatcherTimer _pulse = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool _recording;

    public event Action? ExitRequested;
    public event Action? RecordRequested;
    public event Action? MarkerRequested;

    private sealed record Tile(Grid Root, Ellipse Halo, Ellipse Ring, Border Avatar, TextBlock Initials, TextBlock Name, TextBlock State, Rectangle Meter, Brush Color);

    public StudioStage()
    {
        RequestedTheme = ElementTheme.Dark;
        IsTabStop = true;
        var background = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        background.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 0x0E, 0x10, 0x1A), Offset = 0 });
        background.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 0x1A, 0x14, 0x2E), Offset = 0.55 });
        background.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 0x0B, 0x1E, 0x2A), Offset = 1 });

        _recDot.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(500) };
        _pulse.Tick += (_, _) => _recDot.Opacity = _recording ? (_recDot.Opacity > 0.6 ? 0.25 : 1) : 0.35;
        _pulse.Start();

        _record.Click += (_, _) => RecordRequested?.Invoke();
        _marker.Click += (_, _) => MarkerRequested?.Invoke();
        _marker.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = "" }, new TextBlock { Text = "Kapitelmarke" } } };
        var exit = new Button { MinHeight = 48, FontSize = 16, Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { new FontIcon { Glyph = "" }, new TextBlock { Text = "Bühne verlassen (Esc)" } } } };
        exit.Click += (_, _) => ExitRequested?.Invoke();

        var rec = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _recDot, _recText } };
        var top = new Grid { ColumnSpacing = 20 };
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleBlock = new StackPanel { Spacing = 4, Children = { rec, _title, _status } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Top, Children = { _marker, _record, exit } };
        Grid.SetColumn(buttons, 1);
        top.Children.Add(titleBlock);
        top.Children.Add(buttons);

        var lyricsCard = new Border
        {
            CornerRadius = new CornerRadius(18), Padding = new Thickness(36, 20, 36, 20), Child = _lyrics,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 0, 0, 0)), MaxWidth = 1200,
        };
        _lyrics.Placeholder = "Hier läuft der gesprochene Text mit – wie ein Liedtext. (Live-Transkript in den Folgeneinstellungen einschalten.)";

        var layout = new Grid { Padding = new Thickness(48, 36, 48, 36), RowSpacing = 26 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _clock.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(_clock, 1);
        Grid.SetRow(_tiles, 2);
        Grid.SetRow(lyricsCard, 3);
        _tiles.VerticalAlignment = VerticalAlignment.Center;
        layout.Children.Add(top);
        layout.Children.Add(_clock);
        layout.Children.Add(_tiles);
        layout.Children.Add(lyricsCard);
        Content = new Grid { Background = background, Children = { layout } };

        KeyDown += (_, e) =>
        {
            if (e.Key is Windows.System.VirtualKey.Escape or Windows.System.VirtualKey.F11) { ExitRequested?.Invoke(); e.Handled = true; }
        };
        Loaded += (_, _) => Focus(FocusState.Programmatic);
        SetRecording(false);
    }

    public void ClearLyrics() => _lyrics.Clear();
    public void AddLine(string speaker, string text) => _lyrics.Add(speaker, text);

    public void SetRecording(bool recording)
    {
        _recording = recording;
        _recText.Text = recording ? "AUFNAHME LÄUFT" : "BEREIT";
        _record.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { new FontIcon { Glyph = recording ? "" : "" }, new TextBlock { Text = recording ? "Aufnahme beenden" : "Aufnahme starten" } } };
        _record.Background = recording ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 200, 40, 40)) : Ui.ThemeBrush("AccentFillColorDefaultBrush");
        _marker.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Update(IReadOnlyList<MicVisual> mics, string clock, string title, string status, bool canRecord)
    {
        _clock.Text = clock;
        _title.Text = title;
        _status.Text = status;
        _record.IsEnabled = canRecord;
        var visible = mics.Where(m => m.Assigned).ToArray();
        if (visible.Length != _tileViews.Count || visible.Select(v => v.Name).Where((n, i) => _tileViews[i].Name.Text != n).Any()) Build(visible);
        for (int i = 0; i < visible.Length; i++)
        {
            var tile = _tileViews[i];
            var mic = visible[i];
            double level = Math.Clamp(mic.Level, 0, 1);
            bool active = mic.Speaking && !mic.Muted && !mic.Missing;
            float scale = (float)(1 + (active ? 0.08 + level * 0.32 : level * 0.08));
            tile.Halo.Scale = new Vector3(scale, scale, 1);
            tile.Halo.Opacity = active ? 0.55 + level * 0.45 : 0.08;
            tile.Ring.Opacity = active ? 1 : 0.25;
            tile.Avatar.Scale = active ? new Vector3(1.04f, 1.04f, 1) : Vector3.One;
            tile.Root.Opacity = mic.Muted || mic.Missing ? 0.45 : 1;
            tile.State.Text = mic.Missing ? "Getrennt" : mic.Muted ? "Stumm" : active ? "spricht" : "";
            tile.Meter.Width = 140 * level;
        }
    }

    private void Build(IReadOnlyList<MicVisual> mics)
    {
        _tiles.Children.Clear();
        _tiles.ColumnDefinitions.Clear();
        _tileViews.Clear();
        for (int i = 0; i < mics.Count; i++)
        {
            var color = new SolidColorBrush(Ui.ParseColor(Palette[i % Palette.Length]));
            double size = mics.Count <= 2 ? 190 : mics.Count == 3 ? 160 : 140;
            var halo = new Ellipse { Width = size, Height = size, Fill = color, Opacity = 0.08, CenterPoint = new Vector3((float)size / 2, (float)size / 2, 0) };
            halo.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(140) };
            halo.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(200) };
            var ring = new Ellipse { Width = size, Height = size, Stroke = color, StrokeThickness = 4, Opacity = 0.25 };
            ring.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
            var initials = new TextBlock { Text = Initials(mics[i].Name), FontSize = size * 0.3, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            double inner = size - 26;
            var avatar = new Border
            {
                Width = inner, Height = inner, CornerRadius = new CornerRadius(inner / 2), Child = initials,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x24, 0x26, 0x36)),
                CenterPoint = new Vector3((float)inner / 2, (float)inner / 2, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            avatar.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(180) };
            var circle = new Grid { Width = size * 1.45, Height = size * 1.45, Children = { halo, ring, avatar } };
            foreach (var child in new FrameworkElement[] { halo, ring }) { child.HorizontalAlignment = HorizontalAlignment.Center; child.VerticalAlignment = VerticalAlignment.Center; }
            var name = new TextBlock { Text = mics[i].Name, FontSize = 22, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 };
            var state = new TextBlock { FontSize = 14, Foreground = color, HorizontalAlignment = HorizontalAlignment.Center, Height = 20 };
            var meter = new Rectangle { Height = 4, Width = 0, Fill = color, RadiusX = 2, RadiusY = 2, HorizontalAlignment = HorizontalAlignment.Left };
            var meterTrack = new Grid { Width = 140, Height = 4, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x30, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center, Children = { meter } };
            var root = new Grid { RowSpacing = 6 };
            for (int r = 0; r < 4; r++) root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(name, 1);
            Grid.SetRow(state, 2);
            Grid.SetRow(meterTrack, 3);
            root.Children.Add(circle);
            root.Children.Add(name);
            root.Children.Add(state);
            root.Children.Add(meterTrack);
            root.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(250) };
            _tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(root, i);
            _tiles.Children.Add(root);
            _tileViews.Add(new Tile(root, halo, ring, avatar, initials, name, state, meter, color));
        }
        if (mics.Count == 0)
            _tiles.Children.Add(new TextBlock { Text = "Im Studio Mikrofone zuweisen, dann erscheinen hier die Sprecher.", FontSize = 18, Opacity = 0.7 });
    }

    private static string Initials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return "?";
        if (parts.Length == 1) return parts[0][..Math.Min(2, parts[0].Length)].ToUpperInvariant();
        return (parts[0][0].ToString() + parts[^1][0]).ToUpperInvariant();
    }

    public void Stop() => _pulse.Stop();
}

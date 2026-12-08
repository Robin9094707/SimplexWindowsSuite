using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace SimplexSuite.Controls;

/// <summary>Einstellungen für Intro oder Outro: Datei, Ausschnitt, Lautstärke, Blenden und Absenken unter der Stimme.</summary>
internal sealed class JingleEditor : UserControl, IDisposable
{
    private readonly bool _outro;
    private readonly string _directory;
    private JingleSettings? _jingle;
    private readonly ToggleSwitch _enabled = new() { OnContent = "Aktiv", OffContent = "Aus" };
    private readonly TextBlock _file = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly Slider _volume = Make("Lautstärke", -24, 6, 0.5, " dB");
    private readonly Slider _fadeIn = Make("Einblenden", 0, 5, 0.1, " s");
    private readonly Slider _fadeOut = Make("Ausblenden", 0, 10, 0.1, " s");
    private readonly Slider _trim = Make("Beginn im Jingle", 0, 1, 0.1, " s");
    private readonly Slider _length = Make("Länge (0 = bis zum Ende)", 0, 1, 0.1, " s");
    private readonly Slider _overlap;
    private readonly Slider _duck = Make("Unter der Stimme leiser um", -36, 0, 1, " dB");
    private readonly Slider _ramp = Make("Übergang laut → leise", 0.2, 5, 0.1, " s");
    private readonly Button _play = new() { Content = "▶ Anhören" };
    private readonly StackPanel _details;
    private readonly TextBlock _timeline = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private MediaPlayer? _player;
    private bool _loading;

    public JingleEditor(JingleSettings? jingle, bool outro, string directory)
    {
        _outro = outro;
        _directory = directory;
        _jingle = jingle?.Clone();
        _overlap = Make(outro ? "Beginnt schon unter der Stimme (vor dem Ende)" : "Läuft unter der Stimme weiter", 0, 30, 0.5, " s");
        _hint.Foreground = _timeline.Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush");

        var choose = new Button { Content = "Datei wählen …", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        choose.Click += async (_, _) => await ChooseAsync();
        var remove = new Button { Content = "Entfernen" };
        remove.Click += (_, _) => { StopPlayer(); _jingle = null; Load(); };
        _play.Click += (_, _) => TogglePreview();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { choose, _play, remove } };

        var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        presets.Children.Add(new TextBlock { Text = "Schnellwahl:", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        AddPreset("Hart", 0, 0.05, 0.6, 0, -15);
        AddPreset("Sanft", 0.3, 0.5, 2, 0, -15);
        AddPreset(outro ? "Musik schon unterm Abschied" : "Musik unter der Begrüßung", 0.3, 0.5, 3, 8, -16);
        AddPreset("Lange Unterlegung", 0.3, 1, 4, 20, -20);

        _details = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                presets,
                Pair(_volume, _ramp),
                Pair(_fadeIn, _fadeOut),
                Pair(_overlap, _duck),
                Pair(_trim, _length),
                _timeline,
            },
        };
        Content = new StackPanel { Spacing = 10, Children = { new StackPanel { Spacing = 4, Children = { _enabled, _file, _hint } }, buttons, _details } };

        foreach (var slider in new[] { _volume, _fadeIn, _fadeOut, _trim, _length, _overlap, _duck, _ramp })
            slider.ValueChanged += (_, _) => { if (!_loading) { Store(); Describe(); } };
        _enabled.Toggled += (_, _) => { if (!_loading) { Store(); Describe(); } };
        Load();

        void AddPreset(string name, double fadeIn, double ramp, double fadeOut, double overlap, double duck)
        {
            var button = new HyperlinkButton { Content = name, Padding = new Thickness(6, 2, 6, 2) };
            button.Click += (_, _) =>
            {
                _loading = true;
                _fadeIn.Value = fadeIn; _fadeOut.Value = fadeOut; _overlap.Value = overlap; _duck.Value = duck; _ramp.Value = Math.Max(0.2, ramp * 2);
                _loading = false;
                Store();
                Describe();
            };
            presets.Children.Add(button);
        }
    }

    public JingleSettings? Result => _jingle?.Clone();

    private void Load()
    {
        _loading = true;
        bool has = _jingle != null;
        _details.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        _play.IsEnabled = has;
        _enabled.IsEnabled = has;
        _enabled.IsOn = _jingle?.Enabled ?? false;
        _file.Text = has ? $"{_jingle!.Name} · {TimeFormat.Format(_jingle.Duration, false)}" : (_outro ? "Kein Outro" : "Kein Intro");
        if (_jingle != null)
        {
            _trim.Maximum = Math.Max(0.1, _jingle.Duration - 0.5);
            _length.Maximum = Math.Max(0.1, _jingle.Duration);
            _volume.Value = _jingle.VolumeDb;
            _fadeIn.Value = _jingle.FadeIn;
            _fadeOut.Value = _jingle.FadeOut;
            _trim.Value = _jingle.Trim;
            _length.Value = _jingle.Length;
            _overlap.Maximum = Math.Max(1, Math.Min(60, _jingle.Duration));
            _overlap.Value = _jingle.Overlap;
            _duck.Value = _jingle.DuckDb;
            _ramp.Value = _jingle.DuckRamp;
        }
        _loading = false;
        Describe();
    }

    private void Store()
    {
        if (_jingle == null) return;
        _jingle.Enabled = _enabled.IsOn;
        _jingle.VolumeDb = _volume.Value;
        _jingle.FadeIn = _fadeIn.Value;
        _jingle.FadeOut = _fadeOut.Value;
        _jingle.Trim = Math.Min(_trim.Value, Math.Max(0, _jingle.Duration - 0.5));
        _jingle.Length = _length.Value;
        _jingle.Overlap = Math.Min(_overlap.Value, _jingle.EffectiveLength);
        _jingle.DuckDb = _duck.Value;
        _jingle.DuckRamp = _ramp.Value;
        if (_player != null) _player.Volume = Math.Clamp(PodcastJingles.Linear(_jingle.VolumeDb), 0, 1);
    }

    private void Describe()
    {
        if (_jingle == null)
        {
            _hint.Text = _outro
                ? "Ein Outro wird automatisch ans Ende jeder Folge gesetzt."
                : "Ein Intro steht automatisch am Anfang jeder neuen Folge – die Aufnahme beginnt direkt danach oder schon darunter.";
            _timeline.Text = "";
            return;
        }
        _hint.Text = _jingle.Enabled ? "Wird bei neuen Aufnahmen automatisch gesetzt und lässt sich im Schnitt wie jeder Clip bearbeiten." : "Ausgeschaltet – wird nicht gesetzt.";
        double length = _jingle.EffectiveLength;
        double overlap = Math.Min(_jingle.Overlap, length);
        string duck = overlap > 0.05 ? $", davon {PodcastAi.FormatNumber(overlap)} s um {PodcastAi.FormatNumber(-_jingle.DuckDb)} dB leiser unter der Stimme" : "";
        _timeline.Text = _outro
            ? $"Outro: {PodcastAi.FormatNumber(length)} s{duck}, blendet über {PodcastAi.FormatNumber(_jingle.FadeOut)} s aus."
            : $"Intro: {PodcastAi.FormatNumber(length)} s{duck}. Die Aufnahme beginnt bei {PodcastAi.FormatNumber(length - overlap)} s.";
    }

    private async Task ChooseAsync()
    {
        var path = await Ui.PickOpenFileAsync(".mp3", ".wav", ".m4a", ".aac", ".ogg", ".flac", ".opus", ".wma", ".mp4");
        if (path == null) return;
        StopPlayer();
        _file.Text = "Wird vorbereitet …";
        try
        {
            var info = await MediaProbe.ProbeAsync(path, CancellationToken.None);
            if (!info.HasAudio || info.Duration <= 0.2 || info.Duration > 900)
                throw new InvalidDataException("Wähle eine Audiodatei mit bis zu 15 Minuten Dauer.");
            Directory.CreateDirectory(_directory);
            var copy = Path.Combine(_directory, $"{(_outro ? "Outro" : "Intro")}-{Guid.NewGuid():N}.wav");
            await PodcastMedia.RunAsync(new[] { "-i", path, "-map", "0:a:0", "-vn", "-ar", "48000", "-ac", "2", "-c:a", "pcm_s16le", copy }, CancellationToken.None);
            var probe = await MediaProbe.ProbeAsync(copy, CancellationToken.None);
            var next = _jingle?.Clone() ?? new JingleSettings
            {
                FadeIn = _outro ? 0.5 : 0.05, FadeOut = _outro ? 3 : 1.5, Overlap = _outro ? 0 : Math.Min(4, probe.Duration / 3),
            };
            next.File = copy;
            next.Name = Path.GetFileNameWithoutExtension(path);
            next.Duration = probe.Duration;
            next.Trim = 0;
            next.Length = 0;
            next.Enabled = true;
            next.Overlap = Math.Min(next.Overlap, probe.Duration);
            _jingle = next;
        }
        catch (Exception ex) { Ui.Error(_outro ? "Outro wählen" : "Intro wählen", ex); }
        Load();
    }

    private void TogglePreview()
    {
        if (_jingle == null) return;
        if (_player != null) { StopPlayer(); return; }
        _player = new MediaPlayer
        {
            Source = MediaSource.CreateFromUri(new Uri(_jingle.File)),
            Volume = Math.Clamp(PodcastJingles.Linear(_jingle.VolumeDb), 0, 1),
        };
        _player.PlaybackSession.Position = TimeSpan.FromSeconds(_jingle.Trim);
        _player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(StopPlayer);
        _player.Play();
        _play.Content = "■ Stopp";
    }

    private void StopPlayer()
    {
        if (_player != null)
        {
            try { _player.Pause(); _player.Dispose(); } catch { }
            _player = null;
        }
        _play.Content = "▶ Anhören";
    }

    public void Dispose() => StopPlayer();

    private static Slider Make(string header, double min, double max, double step, string unit)
    {
        var slider = new Slider { Header = header, Minimum = min, Maximum = max, StepFrequency = step, SmallChange = step, HorizontalAlignment = HorizontalAlignment.Stretch };
        slider.ThumbToolTipValueConverter = new UnitConverter(unit);
        return slider;
    }

    private static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private sealed class UnitConverter : Microsoft.UI.Xaml.Data.IValueConverter
    {
        private readonly string _unit;
        public UnitConverter(string unit) => _unit = unit;
        public object Convert(object value, Type targetType, object parameter, string language) =>
            value is double d ? PodcastAi.FormatNumber(d) + _unit : value;
        public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
    }
}

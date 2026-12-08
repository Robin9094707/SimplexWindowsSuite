using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SimplexSuite.Core.Transcription;
using Windows.ApplicationModel.DataTransfer;

namespace SimplexSuite.Controls;

/// <summary>Ein wählbarer Ausschnitt des Transkripts (ganze Folge, einzelner Sprecher …).</summary>
internal sealed record TranscriptScope(string Name, IReadOnlyList<TranscriptEntry> Entries);

/// <summary>
/// Transkript exportieren oder kopieren: Rohtext, Protokoll, Zeitstempel je Satz oder Untertitel –
/// als Word, Text, Markdown, SRT, WebVTT, LRC oder Podcasting-2.0-JSON, mit Live-Vorschau.
/// </summary>
internal sealed class TranscriptExportPanel : UserControl
{
    private sealed record Preset(string Name, string Hint, TranscriptLayout Layout, bool Speakers, bool Times, bool Header, TranscriptFormat Format);

    private static readonly Preset[] Presets =
    {
        new("Protokoll", "Wer hat was gesagt – je Wortbeitrag ein Absatz mit Name und Uhrzeit.", TranscriptLayout.Protocol, true, true, true, TranscriptFormat.Word),
        new("Rohtext", "Nur der gesprochene Text in Absätzen – ohne Namen und Zeiten.", TranscriptLayout.Plain, false, false, false, TranscriptFormat.Text),
        new("Zeitstempel je Satz", "Jede Zeile mit Zeitmarke und Sprecher – gut zum Wiederfinden.", TranscriptLayout.Lines, true, true, true, TranscriptFormat.Text),
        new("Untertitel", "Kurze Einblendungen für Videoplayer, YouTube und Podcast-Apps.", TranscriptLayout.Lines, false, true, false, TranscriptFormat.Srt),
    };

    private readonly IReadOnlyList<TranscriptScope> _scopes;
    private readonly string _title;
    private readonly IReadOnlyList<string> _headerLines;
    private readonly RadioButtons _preset = new() { Header = "Art", MaxColumns = 2 };
    private readonly TextBlock _presetHint = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _scope = new() { Header = "Umfang", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _format = new() { Header = "Dateiformat", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _speakers = new() { Content = "Sprechernamen" };
    private readonly CheckBox _times = new() { Content = "Uhrzeiten" };
    private readonly CheckBox _header = new() { Content = "Titel und Infos oben" };
    private readonly CheckBox _captionNames = new() { Content = "Namen in Untertiteln" };
    private readonly Slider _captionWords = new() { Header = "Wörter je Untertitel", Minimum = 3, Maximum = 16, Value = 9, StepFrequency = 1 };
    private readonly TextBox _preview = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 230,
        FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12,
    };
    private readonly TextBlock _copyState = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _textOptions;
    private bool _loading = true;

    public TranscriptExportPanel(IReadOnlyList<TranscriptScope> scopes, string title, IReadOnlyList<string>? headerLines = null)
    {
        _scopes = scopes;
        _title = title;
        _headerLines = headerLines ?? Array.Empty<string>();
        foreach (var preset in Presets) _preset.Items.Add(preset.Name);
        foreach (var scope in scopes) _scope.Items.Add($"{scope.Name} ({scope.Entries.Count} Sätze)");
        _scope.SelectedIndex = 0;
        _scope.Visibility = scopes.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var format in TranscriptExport.Formats) _format.Items.Add($"{format.Name} ({format.Extension})");
        _presetHint.Foreground = _copyState.Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush");
        _preview.Background = Ui.ThemeBrush("LayerFillColorDefaultBrush");

        var copy = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { new FontIcon { Glyph = "", FontSize = 14 }, new TextBlock { Text = "In die Zwischenablage kopieren" } } } };
        copy.Click += (_, _) => Copy();

        _textOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _speakers, _times, _header } };
        var captionOptions = new StackPanel { Spacing = 4, Children = { _captionWords, _captionNames } };

        _preset.SelectionChanged += (_, _) => ApplyPreset();
        foreach (var box in new[] { _speakers, _times, _header, _captionNames }) box.Click += (_, _) => Refresh();
        _captionWords.ValueChanged += (_, _) => Refresh();
        _scope.SelectionChanged += (_, _) => Refresh();
        _format.SelectionChanged += (_, _) =>
        {
            bool caption = TranscriptExport.IsCaption(Format);
            _textOptions.Visibility = caption ? Visibility.Collapsed : Visibility.Visible;
            captionOptions.Visibility = caption ? Visibility.Visible : Visibility.Collapsed;
            Refresh();
        };

        Content = new StackPanel
        {
            Spacing = 10, Width = 560,
            Children =
            {
                _preset, _presetHint, _scope, _format, _textOptions, captionOptions,
                new TextBlock { Text = "Vorschau", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                _preview,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { copy, _copyState } },
            },
        };
        _preset.SelectedIndex = 0;
        _loading = false;
        ApplyPreset();
    }

    public TranscriptFormat Format => TranscriptExport.Formats[Math.Max(0, _format.SelectedIndex)].Format;
    private IReadOnlyList<TranscriptEntry> Entries => _scopes[Math.Max(0, _scope.SelectedIndex)].Entries;
    public string ScopeName => _scopes[Math.Max(0, _scope.SelectedIndex)].Name;

    public TranscriptExportOptions Options => new()
    {
        Layout = Presets[Math.Max(0, _preset.SelectedIndex)].Layout,
        Speakers = _speakers.IsChecked == true,
        Timestamps = _times.IsChecked == true,
        Header = _header.IsChecked == true,
        Title = _title,
        HeaderLines = (_scopes.Count > 1 && _scope.SelectedIndex > 0 ? _headerLines.Append(ScopeName) : _headerLines).ToList(),
        CaptionWords = (int)_captionWords.Value,
        CaptionSpeakers = _captionNames.IsChecked == true,
    };

    private void ApplyPreset()
    {
        if (_loading || _preset.SelectedIndex < 0) return;
        var preset = Presets[_preset.SelectedIndex];
        _loading = true;
        _speakers.IsChecked = preset.Speakers;
        _times.IsChecked = preset.Times;
        _header.IsChecked = preset.Header;
        _presetHint.Text = preset.Hint;
        _format.SelectedIndex = TranscriptExport.Formats.Select(f => f.Format).ToList().IndexOf(preset.Format);
        _loading = false;
        Refresh();
    }

    /// <summary>Text, wie er gespeichert bzw. kopiert wird (Word: wie Text).</summary>
    public string RenderText()
    {
        var options = Options;
        return Format switch
        {
            TranscriptFormat.Markdown => TranscriptExport.ToMarkdown(Entries, options),
            TranscriptFormat.Srt => TranscriptExport.ToSrt(Entries, options),
            TranscriptFormat.WebVtt => TranscriptExport.ToVtt(Entries, options),
            TranscriptFormat.Lrc => TranscriptExport.ToLrc(Entries, options),
            TranscriptFormat.PodcastJson => TranscriptExport.ToPodcastJson(Entries, options),
            _ => TranscriptExport.ToText(Entries, options),
        };
    }

    private void Refresh()
    {
        if (_loading) return;
        try
        {
            var text = RenderText();
            _preview.Text = text.Length > 6000 ? text[..6000] + "\n…" : text;
            _copyState.Text = $"{text.Split(' ', '\n').Length:N0} Wörter";
        }
        catch (Exception ex) { _preview.Text = ex.Message; }
    }

    private void Copy()
    {
        var package = new DataPackage();
        package.SetText(RenderText().Replace("\r\n", "\n").Replace("\n", "\r\n"));
        Clipboard.SetContent(package);
        _copyState.Text = "✓ Kopiert – mit Strg+V einfügen.";
    }

    /// <summary>Zeigt den Dialog und speichert auf Wunsch die Datei. Rückgabe: gespeicherter Pfad oder null.</summary>
    public static async Task<string?> ShowAsync(IReadOnlyList<TranscriptScope> scopes, string title, string fileName, IReadOnlyList<string>? headerLines = null)
    {
        if (scopes.Count == 0 || scopes.All(s => s.Entries.Count == 0))
        {
            await Ui.InfoAsync("Kein Transkript", "Es gibt noch keinen erkannten Text zum Exportieren.");
            return null;
        }
        var panel = new TranscriptExportPanel(scopes, title, headerLines);
        var dialog = new ContentDialog
        {
            Title = "Transkript exportieren",
            Content = new ScrollViewer { Content = panel, MaxHeight = 640, Padding = new Thickness(0, 0, 12, 0) },
            PrimaryButtonText = "Datei speichern …", CloseButtonText = "Schließen", DefaultButton = ContentDialogButton.Primary,
        };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return null;
        var format = panel.Format;
        var info = TranscriptExport.Formats.First(f => f.Format == format);
        var path = await Ui.PickSaveFileAsync(fileName, (info.Name, info.Extension));
        if (path == null) return null;
        try
        {
            var entries = panel.Entries;
            var options = panel.Options;
            await Task.Run(() => TranscriptExport.Write(path, format, entries, options));
            App.MainWindow?.ShowMessage("Transkript gespeichert", Path.GetFileName(path));
            return path;
        }
        catch (Exception ex)
        {
            Ui.Error("Transkript speichern", ex);
            return null;
        }
    }
}

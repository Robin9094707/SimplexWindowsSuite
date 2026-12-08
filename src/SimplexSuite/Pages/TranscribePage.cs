using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SimplexSuite.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Transcription;
using Windows.ApplicationModel.DataTransfer;

namespace SimplexSuite.Pages;

/// <summary>
/// „Einfach nur transkribieren“: vorhandene Podcasts, Videos oder Sprachaufnahmen lokal in Text verwandeln –
/// mit Sprechererkennung, mitlaufendem Text, Export in viele Formate und optionaler Weiterbearbeitung im Schnitt.
/// </summary>
public sealed class TranscribePage : Page, IDisposable
{
    /// <summary>Läuft gerade eine Transkription? (Fenster schließen → im Hintergrund weiter.)</summary>
    internal static bool Running { get; private set; }

    private readonly TranscriptLibrary _library = new();
    private readonly ComboBox _language = new() { Header = "Sprache", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _model = new() { Header = "Sprachmodell", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _speakers = new() { Header = "Sprecher erkennen", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _modelHint = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _file = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, FontSize = 16 };
    private readonly Button _start = new() { Content = "Transkription starten", IsEnabled = false, MinHeight = 40 };
    private readonly StackPanel _setup;
    private readonly StackPanel _running;
    private readonly StackPanel _result;
    private readonly ProgressBar _bar = new() { Maximum = 1, Height = 6 };
    private readonly TextBlock _stage = new() { Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly LyricsView _lyrics = new(24) { Height = 380 };
    private readonly ListView _history = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly TextBlock _historyEmpty = new() { Text = "Noch keine Transkriptionen.", TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
    private readonly TextBox _title = new() { FontSize = 20, Header = "Titel" };
    private readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _speakerNames = new() { Spacing = 8 };
    private readonly StackPanel _text = new() { Spacing = 14 };
    private string? _path;
    private TranscriptDocument? _doc;
    private CancellationTokenSource? _run;
    private bool _form;

    public TranscribePage()
    {
        var secondary = Ui.ThemeBrush("TextFillColorSecondaryBrush");
        _modelHint.Foreground = _status.Foreground = _info.Foreground = secondary;
        _start.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        _start.Click += async (_, _) => await StartAsync();

        foreach (var (code, name) in WhisperModels.Languages.Where(l => l.Code != "auto"))
            _language.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        _language.SelectedItem = _language.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == AppSettings.Current.WhisperLanguage) ?? _language.Items[0];
        _language.SelectionChanged += (_, _) => FillModels();
        _speakers.Items.Add(new ComboBoxItem { Content = "Automatisch erkennen", Tag = -1 });
        _speakers.Items.Add(new ComboBoxItem { Content = "Aus – nur eine Person", Tag = 0 });
        for (int n = 2; n <= 8; n++) _speakers.Items.Add(new ComboBoxItem { Content = $"{n} Personen (genauer)", Tag = n });
        _speakers.SelectedIndex = AppSettings.Current.DetectSpeakers ? 0 : 1;
        _speakers.SelectionChanged += (_, _) => UpdateHint();
        _model.SelectionChanged += (_, _) => UpdateHint();
        FillModels();

        // ---------- Start: Ablagefläche + Optionen
        var pick = new Button { Content = "Datei auswählen …" };
        pick.Click += async (_, _) =>
        {
            var file = await Ui.PickOpenFileAsync(FileTranscription.Extensions);
            if (file != null) Choose(file);
        };
        var drop = new Border
        {
            AllowDrop = true, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), Padding = new Thickness(24, 36, 24, 36),
            BorderBrush = Ui.ThemeBrush("AccentFillColorDefaultBrush"), Background = Ui.ThemeBrush("LayerFillColorDefaultBrush"),
            Child = new StackPanel
            {
                Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "", FontSize = 40, Foreground = Ui.ThemeBrush("AccentFillColorDefaultBrush") },
                    new TextBlock { Text = "Podcast, Video oder Sprachaufnahme hierher ziehen", FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = "MP3, WAV, M4A, FLAC, MP4, MOV, MKV und viele mehr – alles bleibt auf deinem PC.", Foreground = secondary, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap },
                    new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Children = { pick } },
                    _file,
                },
            },
        };
        drop.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Transkribieren";
            drop.Opacity = 0.75;
        };
        drop.DragLeave += (_, _) => drop.Opacity = 1;
        drop.Drop += async (_, e) =>
        {
            drop.Opacity = 1;
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var items = await e.DataView.GetStorageItemsAsync();
            var file = items.OfType<Windows.Storage.StorageFile>().Select(f => f.Path)
                .FirstOrDefault(p => FileTranscription.Extensions.Contains(Path.GetExtension(p).ToLowerInvariant()));
            if (file != null) Choose(file);
            else App.MainWindow?.ShowError("Dateiformat", "Bitte eine Audio- oder Videodatei ablegen.");
        };

        var options = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
        options.ColumnDefinitions.Add(new ColumnDefinition());
        options.ColumnDefinitions.Add(new ColumnDefinition());
        options.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_model, 1);
        Grid.SetColumn(_speakers, 2);
        options.Children.Add(_language);
        options.Children.Add(_model);
        options.Children.Add(_speakers);

        _setup = new StackPanel { Spacing = 14, Children = { drop, options, _modelHint, _start } };

        // ---------- Läuft
        var cancel = new Button { Content = "Abbrechen" };
        cancel.Click += (_, _) => _run?.Cancel();
        var lyricsCard = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(24, 18, 24, 18), Child = _lyrics,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xF0, 0x12, 0x14, 0x1C)), RequestedTheme = ElementTheme.Dark };
        _running = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed, Children = { _stage, _bar, _status, lyricsCard, cancel } };

        // ---------- Ergebnis
        var export = new Button { Style = (Style)Application.Current.Resources["AccentButtonStyle"], Content = IconText("", "Exportieren …") };
        ToolTipService.SetToolTip(export, "Word, Text, Untertitel, Liedtext – als Rohtext, Protokoll oder mit Zeitstempeln");
        export.Click += async (_, _) => await ExportAsync();
        var copy = new Button { Content = IconText("", "Text kopieren") };
        ToolTipService.SetToolTip(copy, "Protokoll mit Namen und Uhrzeiten in die Zwischenablage");
        copy.Click += (_, _) => Copy();
        var edit = new Button { Content = IconText("", "Im Schnitt bearbeiten") };
        ToolTipService.SetToolTip(edit, "Legt eine Folge mit dieser Datei an – inklusive Transkript. Dort kannst du schneiden, Intro/Outro setzen und neu exportieren.");
        edit.Click += async (_, _) => await OpenInEditorAsync();
        var again = new Button { Content = IconText("", "Neue Datei") };
        again.Click += (_, _) => ShowSetup();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { export, copy, edit, again } };
        _title.LostFocus += (_, _) =>
        {
            if (_doc == null || _title.Text.Trim().Length == 0 || _title.Text.Trim() == _doc.Title) return;
            _doc.Title = _title.Text.Trim();
            Save();
            LoadHistory();
        };
        var speakersCard = new Expander
        {
            Header = "Sprecher benennen", IsExpanded = true, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = _speakerNames,
        };
        _result = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed, Children = { _title, _info, actions, speakersCard, _text } };

        // ---------- Verlauf
        _history.SelectionChanged += (_, _) =>
        {
            if (_form || _history.SelectedItem is not ListViewItem { Tag: Guid id }) return;
            if (Running) return;
            try { ShowResult(_library.Load(id)); }
            catch (Exception ex) { Ui.Error("Transkription öffnen", ex); }
        };
        var historyPanel = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Frühere Transkriptionen", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                _historyEmpty, _history,
            },
        };

        var title = new TextBlock { Text = "Transkribieren", Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] };
        var subtitle = new TextBlock { Text = "Fertige Podcasts, Videos oder Sprachaufnahmen lokal in Text verwandeln – mit Sprechererkennung. Ideal für Folgen, die du schon vor diesem Programm aufgenommen hast.", TextWrapping = TextWrapping.Wrap, Foreground = secondary };
        var main = new StackPanel { Spacing = 16, Children = { new StackPanel { Spacing = 4, Children = { title, subtitle } }, _setup, _running, _result } };
        var layout = new Grid { ColumnSpacing = 24, Padding = new Thickness(28, 20, 28, 28), MaxWidth = 1400, HorizontalAlignment = HorizontalAlignment.Left };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        var side = new Border { Style = (Style)Application.Current.Resources["CardBorderStyle"], Padding = new Thickness(14), VerticalAlignment = VerticalAlignment.Top, Child = historyPanel };
        Grid.SetColumn(side, 1);
        layout.Children.Add(main);
        layout.Children.Add(side);
        var scroll = new ScrollViewer { Content = layout };
        scroll.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 980;
            layout.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(300);
            side.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            layout.Width = Math.Max(0, e.NewSize.Width - 4);
        };
        Content = scroll;
        Loaded += (_, _) => { LoadHistory(); FillModels(); };
    }

    private static StackPanel IconText(string glyph, string text) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = text } },
    };

    private string Language => (_language.SelectedItem as ComboBoxItem)?.Tag as string ?? "de";
    private WhisperModelInfo? Model => WhisperModels.Find((_model.SelectedItem as ComboBoxItem)?.Tag as string);
    private int? SpeakerChoice => (_speakers.SelectedItem as ComboBoxItem)?.Tag is int n ? n < 0 ? null : n : null;

    private void FillModels()
    {
        var previous = (_model.SelectedItem as ComboBoxItem)?.Tag as string;
        var hw = new HardwareInfo(Environment.ProcessorCount, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824d,
            AppSettings.Current.MeasuredGflops > 0 ? AppSettings.Current.MeasuredGflops : 40);
        var recommended = HardwareAdvisor.Recommend(hw, Language).Final;
        _model.Items.Clear();
        foreach (var model in WhisperModels.All.Where(m => WhisperModels.SupportsLanguage(m, Language)))
        {
            string label = model.DisplayName + (model == recommended ? " · empfohlen" : "") + (model.IsInstalled ? "" : $" · {model.SizeMb} MB laden");
            _model.Items.Add(new ComboBoxItem { Content = label, Tag = model.FileName });
        }
        string wanted = previous ?? (WhisperModels.Find(AppSettings.Current.WhisperModel) is { IsInstalled: true } current && WhisperModels.SupportsLanguage(current, Language)
            ? current.FileName : recommended.FileName);
        _model.SelectedItem = _model.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == wanted) ?? _model.Items.FirstOrDefault();
        UpdateHint();
    }

    private void UpdateHint()
    {
        if (Model is not { } model) return;
        var parts = new List<string>();
        if (!model.IsInstalled) parts.Add($"{model.DisplayName} wird vor dem Start einmalig geladen ({model.SizeMb} MB).");
        if (SpeakerChoice != 0 && !SpeakerDiarization.IsInstalled)
            parts.Add($"Für die Sprechererkennung werden einmalig {SpeakerDiarization.DownloadBytes / 1e6:0} MB geladen.");
        if (SpeakerChoice != 0) parts.Add("Tipp: Wenn du weißt, wie viele Personen sprechen, wähle die Anzahl – das ist genauer.");
        parts.Add("Die Transkription läuft komplett offline; du kannst währenddessen weiterarbeiten.");
        _modelHint.Text = string.Join(" ", parts);
    }

    private void Choose(string path)
    {
        if (Running) return;
        ShowSetup();
        _path = path;
        _file.Text = "📄 " + Path.GetFileName(path);
        _start.IsEnabled = true;
    }

    private void ShowSetup()
    {
        if (Running) return;
        _setup.Visibility = Visibility.Visible;
        _running.Visibility = _result.Visibility = Visibility.Collapsed;
        _doc = null;
        _form = true;
        _history.SelectedItem = null;
        _form = false;
        FillModels();
    }

    private async Task StartAsync()
    {
        if (_path == null || Running || Model is not { } model) return;
        AppSettings.Current.WhisperLanguage = Language;
        AppSettings.Current.DetectSpeakers = SpeakerChoice != 0;
        AppSettings.Current.Save();
        Running = true;
        _run = new CancellationTokenSource();
        var ct = _run.Token;
        _setup.Visibility = _result.Visibility = Visibility.Collapsed;
        _running.Visibility = Visibility.Visible;
        _lyrics.Clear();
        _bar.Value = 0;
        _bar.IsIndeterminate = true;
        try
        {
            // Fehlende Modelle zuerst laden
            if (!model.IsInstalled)
            {
                _stage.Text = $"{model.DisplayName} wird geladen …";
                await WhisperModels.DownloadAsync(model, DownloadProgress(), ct);
            }
            if (SpeakerChoice != 0 && !SpeakerDiarization.IsInstalled)
            {
                _stage.Text = "Sprechererkennung wird geladen …";
                await SpeakerDiarization.DownloadAsync(DownloadProgress(), ct);
            }
            _stage.Text = "Transkription läuft";
            _status.Text = "Datei wird gelesen …";
            _bar.IsIndeterminate = false;
            TranscriptionTracker? tracker = null;
            var progress = new Progress<FileTranscriptionStatus>(s =>
            {
                if (tracker == null) { tracker = new TranscriptionTracker(Math.Max(1, s.TotalSeconds)); tracker.Begin(0); }
                tracker.Report(s.DoneSeconds);
                _bar.Value = s.Fraction;
                _stage.Text = s.Stage;
                _status.Text = s.Stage == "Sprache wird erkannt"
                    ? $"{s.Fraction:P0} · {TranscriptionTracker.FormatRemaining(tracker.Remaining)} · {TranscriptionTracker.FormatSpeed(tracker.Speed)}"
                    : $"{s.Fraction:P0} · gleich fertig";
            });
            var options = new TranscriptionOptions
            {
                ModelPath = model.LocalPath, Language = Language, Threads = AppSettings.Current.WhisperThreads,
                Verbatim = AppSettings.Current.WhisperVerbatim, UseVad = AppSettings.Current.WhisperVad,
            };
            var queue = DispatcherQueue;
            var doc = await FileTranscription.RunAsync(_path, options, model.DisplayName, SpeakerChoice, progress,
                piece => queue.TryEnqueue(() => _lyrics.Add("", piece.Text, TranscriptExport.Time(piece.Start, piece.Start >= 3600))), ct);
            _library.Save(doc);
            LoadHistory();
            Running = false;
            ShowResult(doc);
            App.MainWindow?.ShowMessage("Transkription fertig", $"{doc.Title}: {doc.WordCount:N0} Wörter" +
                (doc.SpeakersDetected ? $", {doc.SpeakerCount} Sprecher erkannt." : "."));
        }
        catch (OperationCanceledException)
        {
            Running = false;
            ShowSetup();
            App.MainWindow?.ShowMessage("Abgebrochen", "Die Transkription wurde abgebrochen.", InfoBarSeverity.Informational);
        }
        catch (Exception ex)
        {
            Running = false;
            ShowSetup();
            Ui.Error("Transkription", ex);
        }
        finally
        {
            Running = false;
            _run?.Dispose();
            _run = null;
        }
    }

    private IProgress<ModelDownload> DownloadProgress() => new Progress<ModelDownload>(d =>
    {
        _bar.IsIndeterminate = d.TotalBytes is not > 0;
        if (d.TotalBytes is > 0) _bar.Value = d.ReceivedBytes / (double)d.TotalBytes.Value;
        _status.Text = $"{d.ReceivedBytes / 1e6:0.0} MB" + (d.TotalBytes is > 0 ? $" von {d.TotalBytes.Value / 1e6:0.0} MB" : "") + $" · {d.BytesPerSecond / 1e6:0.0} MB/s";
    });

    // ------------------------------------------------------------------ Ergebnis

    private void ShowResult(TranscriptDocument doc)
    {
        _doc = doc;
        _setup.Visibility = _running.Visibility = Visibility.Collapsed;
        _result.Visibility = Visibility.Visible;
        _title.Text = doc.Title;
        var culture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        _info.Text = $"{Path.GetFileName(doc.SourcePath)} · {TranscriptExport.Time(doc.Duration, doc.Duration >= 3600)} · {doc.WordCount:N0} Wörter · " +
                     $"{doc.Model} · {doc.Created.ToLocalTime().ToString("g", culture)}" +
                     (doc.SpeakersDetected ? $" · {doc.SpeakerCount} Sprecher" : "");
        BuildSpeakers();
        BuildText();
        _form = true;
        _history.SelectedItem = _history.Items.OfType<ListViewItem>().FirstOrDefault(i => Equals(i.Tag, doc.Id));
        _form = false;
    }

    private void BuildSpeakers()
    {
        _speakerNames.Children.Clear();
        if (_doc is not { SpeakersDetected: true } doc)
        {
            _speakerNames.Children.Add(new TextBlock { Text = "Ohne Sprechererkennung transkribiert.", Opacity = 0.7 });
            return;
        }
        foreach (int speaker in doc.Speakers())
        {
            var words = doc.Transcript.Words.Where(w => w.Speaker == speaker).ToArray();
            double seconds = words.Sum(w => w.End - w.Start);
            var sample = TranscriptExport.Join(words.Take(14));
            var box = new TextBox { Text = doc.SpeakerName(speaker), PlaceholderText = SpeakerDiarization.DefaultName(speaker), MinWidth = 200 };
            box.LostFocus += (_, _) =>
            {
                var name = box.Text.Trim();
                if (name.Length == 0) doc.SpeakerNames.Remove(speaker);
                else doc.SpeakerNames[speaker] = name;
                Save();
                BuildText();
            };
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var dot = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = _lyrics.ColorFor(SpeakerDiarization.DefaultName(speaker)), VerticalAlignment = VerticalAlignment.Center };
            var info = new TextBlock { Text = $"{TranscriptExport.Time(seconds, false)} Redezeit · „{sample} …“", TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75, FontSize = 12 };
            Grid.SetColumn(box, 1);
            Grid.SetColumn(info, 2);
            row.Children.Add(dot);
            row.Children.Add(box);
            row.Children.Add(info);
            _speakerNames.Children.Add(row);
        }
    }

    private void BuildText()
    {
        _text.Children.Clear();
        if (_doc == null) return;
        var options = new TranscriptExportOptions { Layout = TranscriptLayout.Protocol };
        var paragraphs = TranscriptExport.Paragraphs(_doc.Entries(), options);
        bool hours = _doc.Duration >= 3600;
        var colors = new Dictionary<string, Brush>();
        foreach (int s in _doc.Speakers()) colors[_doc.SpeakerName(s)] = _lyrics.ColorFor(SpeakerDiarization.DefaultName(s));
        foreach (var p in paragraphs.Take(1500))
        {
            var head = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold };
            head.Text = p.Speaker.Length > 0 ? $"{p.Speaker}  ·  {TranscriptExport.Time(p.Start, hours)}" : TranscriptExport.Time(p.Start, hours);
            head.Foreground = colors.TryGetValue(p.Speaker, out var brush) ? brush : Ui.ThemeBrush("TextFillColorSecondaryBrush");
            _text.Children.Add(new StackPanel { Spacing = 2, Children = { head, new TextBlock { Text = p.Text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 15 } } });
        }
        if (paragraphs.Count > 1500)
            _text.Children.Add(new TextBlock { Text = $"… {paragraphs.Count - 1500} weitere Absätze – vollständig im Export.", Opacity = 0.7 });
    }

    private void Save()
    {
        if (_doc == null) return;
        try { _library.Save(_doc); }
        catch (Exception ex) { Ui.Error("Transkription speichern", ex); }
    }

    private async Task ExportAsync()
    {
        if (_doc is not { } doc) return;
        var entries = doc.Entries();
        var scopes = new List<TranscriptScope> { new("Komplett", entries) };
        foreach (var name in entries.Select(e => e.Speaker).Where(s => s.Length > 0).Distinct())
            scopes.Add(new($"Nur {name}", entries.Where(e => e.Speaker == name).ToArray()));
        var header = new List<string> { $"Länge {TranscriptExport.Time(doc.Duration, doc.Duration >= 3600)}", $"Quelle: {Path.GetFileName(doc.SourcePath)}" };
        if (doc.SpeakersDetected) header.Add("Mit " + string.Join(", ", doc.Speakers().Select(s => doc.SpeakerName(s))));
        await TranscriptExportPanel.ShowAsync(scopes, doc.Title, doc.Title + "-Transkript", header);
    }

    private void Copy()
    {
        if (_doc is not { } doc) return;
        var text = TranscriptExport.ToText(doc.Entries(), new TranscriptExportOptions { Title = doc.Title, Speakers = doc.SpeakersDetected });
        var package = new DataPackage();
        package.SetText(text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        Clipboard.SetContent(package);
        App.MainWindow?.ShowMessage("Kopiert", "Das Protokoll liegt in der Zwischenablage.", InfoBarSeverity.Informational);
    }

    private async Task OpenInEditorAsync()
    {
        if (_doc is not { } doc) return;
        if (!File.Exists(doc.SourcePath))
        {
            await Ui.InfoAsync("Datei nicht gefunden", $"„{doc.SourcePath}“ ist nicht mehr vorhanden. Zum Bearbeiten wird die Originaldatei gebraucht.");
            return;
        }
        var studio = App.MainWindow!.Studio;
        if (studio.Recording || studio.Busy)
        {
            await Ui.InfoAsync("Studio beschäftigt", "Warte, bis die Aufnahme bzw. der laufende Vorgang im Studio fertig ist.");
            return;
        }
        var id = await studio.CreateEpisodeFromTranscriptAsync(doc);
        if (id == null) return;
        doc.EpisodeId = id;
        Save();
        App.MainWindow!.Navigate("editor");
    }

    // ------------------------------------------------------------------ Verlauf

    private void LoadHistory()
    {
        _form = true;
        _history.Items.Clear();
        IReadOnlyList<TranscriptDocumentInfo> list;
        try { list = _library.List(); }
        catch (Exception ex) { list = Array.Empty<TranscriptDocumentInfo>(); _historyEmpty.Text = ex.Message; }
        var culture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        foreach (var info in list)
        {
            var delete = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(delete, "Transkription löschen (die Originaldatei bleibt)");
            var id = info.Id;
            delete.Click += async (_, _) =>
            {
                if (!await Ui.ConfirmAsync("Transkription löschen?", $"„{info.Title}“ wird gelöscht. Die Audio- oder Videodatei selbst bleibt unverändert.", "Löschen")) return;
                try
                {
                    _library.Delete(id);
                    if (_doc?.Id == id) ShowSetup();
                    LoadHistory();
                }
                catch (Exception ex) { Ui.Error("Transkription löschen", ex); }
            };
            var text = new StackPanel
            {
                Spacing = 1,
                Children =
                {
                    new TextBlock { Text = info.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis,
                        Text = $"{info.Created.ToLocalTime().ToString("d", culture)} · {TranscriptExport.Time(info.Duration, info.Duration >= 3600)}" + (info.Speakers > 0 ? $" · {info.Speakers} Sprecher" : "") },
                },
            };
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(delete, 1);
            row.Children.Add(text);
            row.Children.Add(delete);
            _history.Items.Add(new ListViewItem { Content = row, Tag = info.Id, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        _historyEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_doc != null) _history.SelectedItem = _history.Items.OfType<ListViewItem>().FirstOrDefault(i => Equals(i.Tag, _doc.Id));
        _form = false;
    }

    public void Dispose() => _run?.Cancel();
}

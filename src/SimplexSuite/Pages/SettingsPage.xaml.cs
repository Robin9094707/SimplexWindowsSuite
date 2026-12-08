using System.Diagnostics;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Transcription;
using SimplexSuite.Services;

namespace SimplexSuite.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _loading = true;
    private readonly Dictionary<string, CancellationTokenSource> _downloads = new();
    private readonly Dictionary<string, (ProgressBar Bar, TextBlock Text)> _downloadRows = new();

    public SettingsPage()
    {
        InitializeComponent();
        var s = AppSettings.Current;
        Select(ThemeBox, s.Theme);
        Select(StudioAccentBox, s.StudioAccent);
        Select(BackdropBox, s.Backdrop);
        foreach (var (code, name) in WhisperModels.Languages) LanguageBox.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        Select(LanguageBox, s.WhisperLanguage);
        ThreadsBox.Value = Math.Clamp(s.WhisperThreads, 1, 6);
        VerbatimSwitch.IsOn = s.WhisperVerbatim;
        VadSwitch.IsOn = s.WhisperVad;
        HighlightsBox.Value = Math.Clamp(s.SummaryHighlights, 3, 16);
        FillSummaryModels(Array.Empty<string>());
        BuildRetakeModels();
        RefreshSpeakerModels();
        FfmpegBox.Text = s.FfmpegPath ?? "";
        AboutExpander.Description = "Version " + (typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
        DataFolderCard.Description = AppPaths.DataRoot;
        BuildModels();
        RefreshCloudKey();
        ShowDataOptions();
        PodcastBackupService.StatusChanged += BackupStatusChanged;
        Unloaded += (_, _) => PodcastBackupService.StatusChanged -= BackupStatusChanged;
        Loaded += (_, _) => { PodcastBackupService.StatusChanged -= BackupStatusChanged; PodcastBackupService.StatusChanged += BackupStatusChanged; ShowDataOptions(); };
        _loading = false;
    }

    private static void Select(ComboBox box, string tag)
    {
        foreach (var item in box.Items.OfType<ComboBoxItem>())
            if ((item.Tag as string) == tag) { box.SelectedItem = item; return; }
        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    private static string? TagOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

    private void BuildModels()
    {
        ModelsExpander.Items.Clear();
        foreach (var m in WhisperModels.All)
        {
            var card = new SettingsCard { Header = m.ListName, Description = $"{m.Description} · {m.SizeMb} MB · {m.RamHint}" };
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (_downloads.ContainsKey(m.FileName))
            {
                var bar = new ProgressBar { Width = 134, Tag = m.FileName, VerticalAlignment = VerticalAlignment.Center, IsIndeterminate = true };
                var cancel = new Button { Content = "Abbrechen" };
                cancel.Click += (_, _) => { if (_downloads.TryGetValue(m.FileName, out var c)) c.Cancel(); };
                panel.Children.Add(bar);
                panel.Children.Add(cancel);
            }
            else if (m.IsInstalled)
            {
                panel.Children.Add(new TextBlock { Text = "Installiert", VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.ThemeBrush("SystemFillColorSuccessBrush") });
                var del = new Button { Content = "Entfernen" };
                del.Click += async (_, _) =>
                {
                    if (!await Ui.ConfirmAsync("Sprachmodell entfernen?", $"„{m.DisplayName}“ wird gelöscht. Gespeicherte Transkripte bleiben erhalten.", "Entfernen")) return;
                    try { WhisperModels.Delete(m); BuildModels(); }
                    catch (Exception ex) { Ui.Error("Sprachmodell entfernen", ex); }
                };
                panel.Children.Add(del);
            }
            else
            {
                var dl = new Button { Content = "Herunterladen", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
                dl.Click += async (_, _) => await DownloadAsync(m);
                panel.Children.Add(dl);
            }
            card.Content = panel;
            ModelsExpander.Items.Add(card);
        }
        bool old = _loading;
        _loading = true;
        var settings = AppSettings.Current;
        FillModelBox(DefaultModelBox, WhisperModels.All, settings.WhisperModel);
        FillModelBox(LiveModelBox, WhisperModels.All.Where(WhisperModels.SuitableForLive), settings.WhisperLiveModel);
        FillModelBox(EditModelBox, WhisperModels.All, settings.WhisperEditorModel, inherit: true);
        FillModelBox(CaptionModelBox, WhisperModels.All, settings.WhisperCaptionModel, inherit: true);
        _loading = old;
    }

    private static void FillModelBox(ComboBox box, IEnumerable<WhisperModelInfo> models, string? selected, bool inherit = false)
    {
        box.Items.Clear();
        if (inherit) box.Items.Add(new ComboBoxItem { Content = "Modell für die Endfassung", Tag = "" });
        foreach (var model in models)
            box.Items.Add(new ComboBoxItem { Content = model.ListName + (model.IsInstalled ? "" : " (nicht installiert)"), Tag = model.FileName });
        Select(box, selected ?? "");
    }

    private void TaskModel_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || sender is not ComboBox box || TagOf(box) is not string file) return;
        var settings = AppSettings.Current;
        if (box == LiveModelBox) settings.WhisperLiveModel = file;
        if (box == EditModelBox) settings.WhisperEditorModel = file.Length == 0 ? null : file;
        if (box == CaptionModelBox) settings.WhisperCaptionModel = file.Length == 0 ? null : file;
        settings.Save();
    }

    private void FillSummaryModels(IEnumerable<string> available)
    {
        var selection = AppSettings.Current.LocalSummaryModel ?? "";
        bool previous = _loading;
        _loading = true;
        SummaryModelBox.Items.Clear();
        SummaryModelBox.Items.Add(new ComboBoxItem { Tag = "", Content = "Originalzitate · direkt im Studio" });
        var models = available.Concat(new[] { selection }).Where(m => m.Length > 0).Distinct(StringComparer.Ordinal);
        foreach (var model in models)
            SummaryModelBox.Items.Add(new ComboBoxItem { Tag = model, Content = model });
        Select(SummaryModelBox, selection);
        _loading = previous;
    }

    private void SummaryModel_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || TagOf(SummaryModelBox) is not string model) return;
        AppSettings.Current.LocalSummaryModel = model.Length == 0 ? null : model;
        AppSettings.Current.Save();
    }

    private async void SummaryModels_Click(object sender, RoutedEventArgs e)
    {
        SummaryModelsButton.IsEnabled = false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try
        {
            var models = await LocalPodcastSummary.ModelsAsync(timeout.Token);
            FillSummaryModels(models);
            if (models.Length == 0) await Ui.InfoAsync("Keine lokalen Modelle", "Ollama meldet keine installierten GGUF-Modelle.");
        }
        catch (Exception ex) { Ui.Error("Lokale Ollama-Modelle laden", ex); }
        finally { SummaryModelsButton.IsEnabled = true; }
    }

    private void Highlights_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || !double.IsFinite(args.NewValue)) return;
        AppSettings.Current.SummaryHighlights = (int)Math.Clamp(args.NewValue, 3, 16);
        AppSettings.Current.Save();
    }

    private void BuildRetakeModels()
    {
        bool loading = _loading;
        _loading = true;
        RetakeModelBox.Items.Clear();
        foreach (var model in RetakeModels.All)
            RetakeModelBox.Items.Add(new ComboBoxItem { Tag = model.Id, Content = model.Name + (model.IsInstalled ? "" : " (fehlt)") });
        Select(RetakeModelBox, RetakeModels.Selected.Id);
        RetakeDownloadButton.IsEnabled = !RetakeModels.Selected.IsInstalled;
        _loading = loading;
    }

    private void RetakeModel_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || TagOf(RetakeModelBox) is not string model) return;
        AppSettings.Current.RetakeDenoiseModel = model;
        AppSettings.Current.Save();
        RetakeDownloadButton.IsEnabled = !RetakeModels.Selected.IsInstalled;
    }

    private async void RetakeModelDownload_Click(object sender, RoutedEventArgs e)
    {
        var model = RetakeModels.Selected;
        RetakeDownloadButton.IsEnabled = RetakeModelBox.IsEnabled = false;
        try { await RetakeModels.InstallAsync(model, CancellationToken.None); Ui.Success("Rauschmodell installiert", model.Name); }
        catch (Exception ex) { Ui.Error("Rauschmodell herunterladen", ex); }
        finally { RetakeModelBox.IsEnabled = true; BuildRetakeModels(); }
    }

    private void RefreshSpeakerModels()
    {
        SpeakerModelButton.IsEnabled = true;
        SpeakerModelButton.Content = PodcastSpeakers.ModelsInstalled ? "Entfernen" : "Modelle herunterladen";
    }

    private async void SpeakerModels_Click(object sender, RoutedEventArgs e)
    {
        if (PodcastSpeakers.ModelsInstalled)
        {
            if (!await Ui.ConfirmAsync("Sprechererkennung entfernen?", "Die beiden Modelle (≈ 31 MB) werden gelöscht. Bereits erkannte Sprecher in Transkripten bleiben erhalten.", "Entfernen")) return;
            try { SpeakerDiarization.Delete(); }
            catch (Exception ex) { Ui.Error("Sprechererkennung entfernen", ex); }
            RefreshSpeakerModels();
            return;
        }
        SpeakerModelButton.IsEnabled = false;
        SpeakerModelButton.Content = "Wird heruntergeladen …";
        try { await PodcastSpeakers.InstallModelsAsync(CancellationToken.None); }
        catch (Exception ex) { Ui.Error("Sprechermodelle herunterladen", ex); }
        finally { RefreshSpeakerModels(); }
    }

    private async void HardwareCheck_Click(object sender, RoutedEventArgs e)
    {
        var panel = new HardwareCheckPanel { Width = 520 };
        panel.Applied += BuildModels;
        await Ui.ShowDialogAsync(new ContentDialog { Title = "PC prüfen & Modelle empfehlen", Content = panel, CloseButtonText = "Schließen" });
        if (panel.Downloading) App.MainWindow?.ShowMessage("Download läuft weiter", "Die Modelle werden im Hintergrund fertig geladen.", InfoBarSeverity.Informational);
        BuildModels();
        RefreshSpeakerModels();
    }

    private void Onboarding_Click(object sender, RoutedEventArgs e) => App.MainWindow?.ShowOnboarding();

    private async void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        var studio = App.MainWindow?.Studio;
        if (studio == null || studio.Recording || studio.Busy) { await Ui.InfoAsync("Gerade nicht möglich", "Warte, bis Aufnahme oder Verarbeitung im Studio fertig sind."); return; }
        if (!await Ui.ConfirmWithWordAsync("Einstellungen zurücksetzen?",
                "App-Einstellungen, Mikrofonprofile, Tastenkürzel, Soundboard-Belegung und gespeicherte KI-Schlüssel werden gelöscht. " +
                "Folgen, Projekte, Aufnahmen, Transkripte und heruntergeladene Modelle bleiben erhalten. Danach startet das Studio neu.",
                "zurücksetzen", "Zurücksetzen")) return;
        try
        {
            studio.ResetStudioPreferences();
            foreach (var provider in PodcastAi.Providers)
                if (AiKeys.Exists(provider)) AiKeys.Delete(provider);
            if (OpenAiKey.Exists) OpenAiKey.Delete();
            AppSettings.Reset();
            App.MainWindow?.RestartApp();
        }
        catch (Exception ex) { Ui.Error("Zurücksetzen", ex); }
    }

    private async Task DownloadAsync(WhisperModelInfo m)
    {
        var cts = new CancellationTokenSource();
        _downloads[m.FileName] = cts;
        var meter = new ProgressBar { IsIndeterminate = true };
        var label = new TextBlock { Text = $"{m.DisplayName} · Download wird vorbereitet …", TextWrapping = TextWrapping.Wrap };
        var row = new StackPanel { Spacing = 5, Children = { label, meter } };
        ModelDownloadStatus.Children.Add(row);
        ModelDownloadStatus.Visibility = Visibility.Visible;
        _downloadRows[m.FileName] = (meter, label);
        BuildModels();
        var progress = new Progress<ModelDownload>(v =>
        {
            if (_downloadRows.TryGetValue(m.FileName, out var current))
            {
                current.Bar.IsIndeterminate = !v.TotalBytes.HasValue;
                string detail = "";
                if (v.TotalBytes is > 0)
                {
                    current.Bar.Value = Math.Clamp(v.ReceivedBytes * 100d / v.TotalBytes.Value, 0, 100);
                    detail = $" / {v.TotalBytes.Value / 1e6:0.0} MB · {current.Bar.Value:0}%";
                    if (v.BytesPerSecond > 1)
                        detail += $" · ca. {TimeSpan.FromSeconds(Math.Clamp((v.TotalBytes.Value - v.ReceivedBytes) / v.BytesPerSecond, 0, 360000)):g}";
                }
                current.Text.Text = $"{m.DisplayName} · {v.ReceivedBytes / 1e6:0.0} MB{detail} · {v.BytesPerSecond / 1e6:0.00} MB/s";
            }
            foreach (var card in ModelsExpander.Items.OfType<SettingsCard>())
                if (card.Content is StackPanel sp)
                    foreach (var bar in sp.Children.OfType<ProgressBar>())
                        if ((bar.Tag as string) == m.FileName)
                        {
                            bar.IsIndeterminate = !v.TotalBytes.HasValue;
                            if (v.TotalBytes is > 0) bar.Value = Math.Clamp(v.ReceivedBytes * 100d / v.TotalBytes.Value, 0, 100);
                            string total = v.TotalBytes.HasValue ? $" von {v.TotalBytes.Value / 1e6:0.0} MB" : "";
                            card.Description = $"{v.ReceivedBytes / 1e6:0.0} MB{total} · {v.BytesPerSecond / 1e6:0.00} MB/s";
                        }
        });
        try
        {
            await WhisperModels.DownloadAsync(m, progress, cts.Token);
            if (!WhisperModels.Installed.Any(x => x.FileName == AppSettings.Current.WhisperModel))
            {
                AppSettings.Current.WhisperModel = m.FileName;
                AppSettings.Current.Save();
            }
            Ui.Success("Modell installiert", m.DisplayName + " ist bereit.");
        }
        catch (Exception ex) { Ui.Error("Download fehlgeschlagen", ex); }
        finally
        {
            _downloads.Remove(m.FileName);
            _downloadRows.Remove(m.FileName);
            ModelDownloadStatus.Children.Remove(row);
            if (_downloads.Count == 0) ModelDownloadStatus.Visibility = Visibility.Collapsed;
            cts.Dispose();
            BuildModels();
        }
    }

    private void StudioAccent_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.StudioAccent = TagOf(StudioAccentBox) ?? "System";
        AppSettings.Current.Save();
        App.MainWindow?.ApplyStudioAccent();
    }

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.Theme = TagOf(ThemeBox) ?? "System";
        AppSettings.Current.Save();
        App.MainWindow?.ApplyTheme(AppSettings.Current.Theme);
    }

    private void BackdropBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.Backdrop = TagOf(BackdropBox) ?? "Mica";
        AppSettings.Current.Save();
        App.MainWindow?.ApplyBackdrop(AppSettings.Current.Backdrop);
    }

    private void DefaultModelBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || TagOf(DefaultModelBox) is not string f) return;
        AppSettings.Current.WhisperModel = f;
        AppSettings.Current.Save();
    }

    private void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.WhisperLanguage = TagOf(LanguageBox) ?? "de";
        AppSettings.Current.Save();
    }

    private void ThreadsBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || double.IsNaN(args.NewValue)) return;
        AppSettings.Current.WhisperThreads = (int)args.NewValue;
        AppSettings.Current.Save();
    }

    private async void VadSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.WhisperVad = VadSwitch.IsOn;
        AppSettings.Current.Save();
        if (VadSwitch.IsOn && !WhisperModels.Vad.IsInstalled && !await WhisperModels.EnsureVadAsync(CancellationToken.None))
            App.MainWindow?.ShowError("Sprechpausen-Filter", "Der Filter konnte nicht geladen werden. Bis dahin werden Pausen über den Pegel erkannt.");
    }

    private void VerbatimSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.WhisperVerbatim = VerbatimSwitch.IsOn;
        AppSettings.Current.Save();
    }

    private void FfmpegBox_LostFocus(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.FfmpegPath = string.IsNullOrWhiteSpace(FfmpegBox.Text) ? null : FfmpegBox.Text.Trim();
        AppSettings.Current.Save();
        Ffmpeg.ResetCache();
    }

    private async void BrowseFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        var file = await Ui.PickOpenFileAsync(".exe");
        if (file == null) return;
        FfmpegBox.Text = Path.GetDirectoryName(file) ?? "";
        FfmpegBox_LostFocus(sender, e);
    }

    private void RefreshAi()
    {
        var provider = PodcastAiService.Current;
        AiState.Text = provider == null ? "Aus"
            : PodcastAiService.IsReady ? $"{provider.Name} · {PodcastAiService.Model(provider)}"
            : $"{provider.Name} · noch nicht vollständig eingerichtet";
    }

    private async void AiSetup_Click(object sender, RoutedEventArgs e)
    {
        var panel = new Controls.AiSetupPanel();
        var dialog = new ContentDialog
        {
            Title = "KI-Assistent einrichten",
            Content = new ScrollViewer { Content = panel, MaxHeight = 560, Padding = new Thickness(0, 0, 12, 0) },
            PrimaryButtonText = "Speichern", CloseButtonText = "Abbrechen", DefaultButton = ContentDialogButton.Primary,
        };
        if (await Ui.ShowDialogAsync(dialog) == ContentDialogResult.Primary)
        {
            try { panel.Save(); }
            catch (Exception ex) { Ui.Error("KI-Einstellungen", ex); }
        }
        RefreshAi();
        RefreshCloudKey();
    }

    private void RefreshCloudKey()
    {
        RefreshAi();
        CloudKeyState.Text = OpenAiKey.Exists ? "Schlüssel im Windows-Benutzerkonto gespeichert" : "Kein Schlüssel gespeichert";
        CloudKeyDelete.IsEnabled = OpenAiKey.Exists;
    }

    private async void CloudKeyEdit_Click(object sender, RoutedEventArgs e)
    {
        var key = await Ui.InputAsync("OpenAI API-Schlüssel", "Neuen Schlüssel einfügen", password: true);
        if (string.IsNullOrWhiteSpace(key)) return;
        try { OpenAiKey.Save(key.Trim()); RefreshCloudKey(); }
        catch (Exception ex) { Ui.Error("API-Schlüssel speichern", ex); }
    }

    private async void CloudKeyDelete_Click(object sender, RoutedEventArgs e)
    {
        if (!await Ui.ConfirmAsync("API-Schlüssel löschen?", "OpenAI steht danach erst mit einem neuen Schlüssel wieder zur Verfügung.", "Löschen")) return;
        try { OpenAiKey.Delete(); RefreshCloudKey(); }
        catch (Exception ex) { Ui.Error("API-Schlüssel löschen", ex); }
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        try
        {
            using var lookup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var release = await PodcastUpdates.LatestAsync(lookup.Token);
            if (release == null)
            {
                await Ui.InfoAsync("Updates", "Es ist noch kein portables Podcast-Release verfügbar.");
                return;
            }
            var current = typeof(App).Assembly.GetName().Version ?? new Version(2, 0, 0);
            if (release.Version <= new Version(current.Major, current.Minor, Math.Max(0, current.Build)))
            {
                await Ui.InfoAsync("Updates", "Dein Podcast-Studio ist aktuell.");
                return;
            }
            if (!await Ui.ConfirmAsync($"Version {release.Version} verfügbar",
                $"Das Studio lädt {release.Size / (1024d * 1024):0} MB von GitHub, prüft das Paket und startet anschließend neu.",
                "Update installieren")) return;
            using var transfer = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            var progress = new Progress<double>(value => UpdateButton.Content = $"Download · {value:P0}");
            UpdateButton.Content = "Download wird vorbereitet …";
            var launcher = await PodcastUpdates.DownloadAsync(release, progress, transfer.Token);
            UpdateButton.Content = "Portable-Paket wird geprüft …";
            await PodcastUpdates.VerifyPackageAsync(launcher, transfer.Token);
            if (App.MainWindow == null || !App.MainWindow.RestartAfterUpdate(launcher))
                await Ui.InfoAsync("Update bereit", "Beende die laufende Aufnahme oder den laufenden Schnittvorgang und starte das Update erneut.");
        }
        catch (Exception ex) { Ui.Error("Podcast-Studio aktualisieren", ex); }
        finally { UpdateButton.Content = "Nach Updates suchen"; UpdateButton.IsEnabled = true; }
    }

    private void DataFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.DataRoot) { UseShellExecute = true }); } catch { }
    }
}

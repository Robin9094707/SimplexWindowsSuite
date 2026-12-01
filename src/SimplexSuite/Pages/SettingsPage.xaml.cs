using System.Net;
using System.Text.Json;
using System.Diagnostics;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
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
        FfmpegBox.Text = s.FfmpegPath ?? "";
        AboutExpander.Description = "Version " + (typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
        DataFolderCard.Description = AppPaths.DataRoot;
        BuildModels();
        RefreshCloudKey();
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
            var card = new SettingsCard { Header = m.DisplayName, Description = $"{m.Description} · {m.SizeMb} MB · {m.RamHint}" };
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
        DefaultModelBox.Items.Clear();
        foreach (var m in WhisperModels.All)
            DefaultModelBox.Items.Add(new ComboBoxItem { Content = m.DisplayName + (m.IsInstalled ? "" : " (nicht installiert)"), Tag = m.FileName });
        Select(DefaultModelBox, AppSettings.Current.WhisperModel);
        _loading = old;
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

    private void RefreshCloudKey()
    {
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
        const string repository = "Robin9094707/SimplexWindowsSuite";
        const string assetPrefix = "LassMalQuatschen-Portable-";
        UpdateButton.IsEnabled = false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LassMalQuatschen");
            using var response = await http.GetAsync($"https://api.github.com/repos/{repository}/releases/latest");
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                await Ui.InfoAsync("Updates", "Es ist noch kein öffentliches Podcast-Release verfügbar.");
                return;
            }
            response.EnsureSuccessStatusCode();
            using var release = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            var root = release.RootElement;
            var asset = root.GetProperty("assets").EnumerateArray().FirstOrDefault(a =>
            {
                var name = a.GetProperty("name").GetString() ?? "";
                return name.StartsWith(assetPrefix, StringComparison.Ordinal) && name.EndsWith("-x64.exe", StringComparison.Ordinal);
            });
            if (asset.ValueKind == JsonValueKind.Undefined ||
                !Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v'), out var latest))
            {
                await Ui.InfoAsync("Updates", "Für das Podcast-Studio ist noch kein portables Release verfügbar.");
                return;
            }
            var current = typeof(App).Assembly.GetName().Version ?? new Version(2, 0, 0);
            if (latest <= new Version(current.Major, current.Minor, Math.Max(0, current.Build)))
            {
                await Ui.InfoAsync("Updates", "Dein Podcast-Studio ist aktuell.");
                return;
            }
            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            if (!url.StartsWith($"https://github.com/{repository}/releases/download/", StringComparison.Ordinal))
                throw new InvalidDataException("Der Download-Link stammt aus einem anderen Repository.");
            if (await Ui.ConfirmAsync($"Version {latest} verfügbar",
                "Lade die neue Portable-EXE herunter. Schließe danach die aktuelle Version und öffne die neue Datei.", "Portable laden"))
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) { Ui.Error("Nach Updates suchen", ex); }
        finally { UpdateButton.IsEnabled = true; }
    }

    private void DataFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.DataRoot) { UseShellExecute = true }); } catch { }
    }
}

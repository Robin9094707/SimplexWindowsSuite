using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Services;

namespace SimplexSuite.Pages;

/// <summary>Datenordner verschieben, Sicherungen erstellen und wiederherstellen.</summary>
public sealed partial class SettingsPage
{
    private bool _backupBusy;

    private static PodcastProjects? Store => App.MainWindow?.Studio.Store;

    private void ShowDataOptions()
    {
        var location = DataLocation.Current;
        bool old = _loading;
        _loading = true;
        PodcastDataCard.Description = $"{location.PodcastRoot}\nHier liegen alle Folgen, Aufnahmen, Sounds und Studio-Profile. Jede Änderung wird sofort gespeichert.";
        BackupFolderCard.Description = $"{location.BackupRoot}\nAm besten eine externe Festplatte, ein USB-Stick oder ein Cloud-Ordner (OneDrive).";
        AutoBackupSwitch.IsOn = location.AutoBackup;
        BackupMinutesBox.Value = location.BackupAfterMinutes;
        KeepBackupsBox.Value = location.KeepBackups;
        BackupMediaBox.IsChecked = location.BackupMedia;
        BackupNowCard.Description = PodcastBackupService.StatusText;
        _loading = old;
    }

    private void BackupStatusChanged(string text)
    {
        BackupNowCard.Description = text;
    }

    private void BackupOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var location = DataLocation.Current;
        location.AutoBackup = AutoBackupSwitch.IsOn;
        location.BackupMedia = BackupMediaBox.IsChecked == true;
        SaveLocation(location);
    }

    private void BackupNumbers_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || double.IsNaN(args.NewValue)) return;
        var location = DataLocation.Current;
        location.BackupAfterMinutes = (int)Math.Clamp(BackupMinutesBox.Value is double m && !double.IsNaN(m) ? m : 10, 0, 240);
        location.KeepBackups = (int)Math.Clamp(KeepBackupsBox.Value is double k && !double.IsNaN(k) ? k : 20, 1, 200);
        SaveLocation(location);
    }

    private static void SaveLocation(DataLocation location)
    {
        try { location.Save(); }
        catch (Exception ex) { Ui.Error("Datenspeicherung", ex); }
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
        }
        catch (Exception ex) { Ui.Error("Ordner öffnen", ex); }
    }

    private void OpenPodcastData_Click(object sender, RoutedEventArgs e) => OpenFolder(DataLocation.Current.PodcastRoot);
    private void OpenBackups_Click(object sender, RoutedEventArgs e) => OpenFolder(DataLocation.Current.BackupRoot);

    private async void ChangeBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = await Ui.PickFolderAsync();
        if (folder == null) return;
        var location = DataLocation.Current;
        location.BackupFolder = Path.Combine(folder, "Lass mal quatschen Sicherungen");
        SaveLocation(location);
        ShowDataOptions();
        if (await Ui.ConfirmAsync("Sicherungsordner geändert", $"Neue Sicherungen landen in\n{location.BackupRoot}\n\nJetzt eine erste vollständige Sicherung dorthin erstellen?", "Jetzt sichern"))
            BackupNow_Click(this, new RoutedEventArgs());
    }

    private async void MovePodcastData_Click(object sender, RoutedEventArgs e)
    {
        if (_backupBusy || Store == null) return;
        if (App.MainWindow?.Studio is { Recording: true } or { Busy: true })
        {
            await Ui.InfoAsync("Datenordner verschieben", "Beende zuerst die laufende Aufnahme.");
            return;
        }
        var folder = await Ui.PickFolderAsync();
        if (folder == null) return;
        var target = Path.Combine(folder, "Lass mal quatschen Daten");
        if (!await Ui.ConfirmAsync("Datenordner verschieben?",
            $"Alle Folgen und Aufnahmen werden nach\n{target}\nkopiert. Danach startet das Studio neu und arbeitet nur noch dort. " +
            "Der bisherige Ordner bleibt als Sicherheitskopie erhalten und kann später von Hand gelöscht werden.", "Kopieren & neu starten")) return;
        _backupBusy = true;
        BackupProgress.Visibility = Visibility.Visible;
        BackupProgress.IsIndeterminate = false;
        try
        {
            var progress = new Progress<double>(v => { BackupProgress.Value = v; PodcastDataCard.Description = $"Kopiere … {v:P0}"; });
            await DataLocation.Current.MoveDataAsync(target, progress, CancellationToken.None);
            if (App.MainWindow == null || !App.MainWindow.RestartApp())
                await Ui.InfoAsync("Neustart nötig", "Der Datenordner ist eingerichtet. Bitte das Studio jetzt schließen und neu öffnen.");
        }
        catch (Exception ex) { Ui.Error("Datenordner verschieben", ex); }
        finally
        {
            _backupBusy = false;
            BackupProgress.Visibility = Visibility.Collapsed;
            ShowDataOptions();
        }
    }

    private async void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        if (_backupBusy || Store is not { } store) return;
        if (PodcastBackupService.IsRunning)
        {
            await Ui.InfoAsync("Sicherung läuft", "Eine automatische Sicherung läuft gerade. Bitte kurz warten.");
            return;
        }
        _backupBusy = true;
        BackupNowButton.IsEnabled = false;
        BackupProgress.Visibility = Visibility.Visible;
        BackupProgress.IsIndeterminate = false;
        try
        {
            var progress = new Progress<double>(v => BackupProgress.Value = v);
            var result = await Task.Run(() => PodcastBackupService.RunNowAsync(store, "Manuell", progress, CancellationToken.None));
            Ui.Success("Sicherung erstellt", $"{result.Projects.Count} Folgen · {result.Media.Count} Aufnahmedateien ({result.Bytes / 1e9:0.00} GB) in {DataLocation.Current.BackupRoot}");
        }
        catch (Exception ex) { Ui.Error("Sicherung", ex); }
        finally
        {
            _backupBusy = false;
            BackupNowButton.IsEnabled = true;
            BackupProgress.Visibility = Visibility.Collapsed;
            ShowDataOptions();
        }
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_backupBusy || Store is not { } store) return;
        var root = DataLocation.Current.BackupRoot;
        var backups = PodcastBackups.List(root);
        if (backups.Count == 0)
        {
            await Ui.InfoAsync("Wiederherstellen", $"In {root} gibt es noch keine Sicherungen.");
            return;
        }
        var backupBox = new ComboBox { Header = "Sicherung", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = backups.Select(b => b.Title).ToArray(), SelectedIndex = 0 };
        var projectBox = new ComboBox { Header = "Folge", HorizontalAlignment = HorizontalAlignment.Stretch };
        void FillProjects()
        {
            var backup = backups[Math.Max(0, backupBox.SelectedIndex)];
            projectBox.ItemsSource = new[] { $"Alle Folgen ({backup.Projects.Count})" }.Concat(backup.Projects.Select(p => p.Name)).ToArray();
            projectBox.SelectedIndex = 0;
        }
        backupBox.SelectionChanged += (_, _) => FillProjects();
        FillProjects();
        var dialog = new ContentDialog
        {
            Title = "Aus Sicherung wiederherstellen",
            Content = new StackPanel
            {
                Spacing = 12, Width = 440,
                Children =
                {
                    backupBox, projectBox,
                    new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
                        Text = "Der aktuelle Stand einer Folge wird vorher als „Podcast.vor-Wiederherstellung.json“ im Projektordner aufbewahrt. Fehlende Aufnahmen werden aus dem Archiv zurückkopiert." },
                },
            },
            PrimaryButtonText = "Wiederherstellen", CloseButtonText = "Abbrechen", DefaultButton = ContentDialogButton.Close,
        };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (App.MainWindow?.Studio is { Recording: true } or { Busy: true })
        {
            await Ui.InfoAsync("Wiederherstellen", "Beende zuerst die laufende Aufnahme.");
            return;
        }
        var chosen = backups[Math.Max(0, backupBox.SelectedIndex)];
        Guid[]? only = projectBox.SelectedIndex > 0 ? new[] { chosen.Projects[projectBox.SelectedIndex - 1].Id } : null;
        _backupBusy = true;
        BackupProgress.Visibility = Visibility.Visible;
        try
        {
            App.MainWindow?.ReleaseEditor();
            var progress = new Progress<double>(v => BackupProgress.Value = v);
            int count = await Task.Run(() => PodcastBackups.RestoreAsync(store, chosen, root, only, progress, CancellationToken.None));
            App.MainWindow?.Studio.ReloadAfterRestore();
            Ui.Success("Wiederhergestellt", $"{count} Folgen aus der Sicherung vom {chosen.Created.ToLocalTime():dd.MM.yyyy HH:mm}.");
        }
        catch (Exception ex) { Ui.Error("Wiederherstellen", ex); }
        finally
        {
            _backupBusy = false;
            BackupProgress.Visibility = Visibility.Collapsed;
        }
    }
}

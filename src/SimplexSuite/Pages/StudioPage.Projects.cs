using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Pages;

public sealed partial class StudioPage
{
    private sealed record ProjectFilter(Guid? Folder, string Name, bool All = false)
    {
        public override string ToString() => Name;
    }

    private void BuildProjectRows()
    {
        var previous = FolderBox.SelectedItem as ProjectFilter;
        var folders = _settings.Folders.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var filters = new[] { new ProjectFilter(null, "Alle Projekte", All: true), new ProjectFilter(null, "Ohne Ordner") }
            .Concat(folders.Select(f => new ProjectFilter(f.Id, f.Name))).ToArray();
        FolderBox.ItemsSource = filters;
        var filter = filters.FirstOrDefault(f => f.Folder == previous?.Folder && f.All == previous?.All) ?? filters[0];
        FolderBox.SelectedItem = filter;
        RenameFolderButton.IsEnabled = filter.Folder.HasValue;
        ProjectBox.Items.Clear();
        foreach (var podcast in Store.List().Where(pr => filter.All || filter.Folder == ValidFolder(pr.FolderId)))
        {
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(new TextBlock { Text = podcast.Name, TextTrimming = TextTrimming.CharacterEllipsis,
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            var location = folders.FirstOrDefault(f => f.Id == podcast.FolderId)?.Name ?? "Ohne Ordner";
            stack.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(podcast.Host)
                    ? $"{location} · {podcast.Modified.ToLocalTime():dd.MM.yyyy}"
                    : $"{location} · {podcast.Host} · {podcast.Modified.ToLocalTime():dd.MM.yyyy}",
                TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush") });
            var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 4, 0, 4), Tag = podcast };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(stack);
            var menu = ProjectMenu(podcast);
            var more = new Button { Content = "⋯", Flyout = ProjectMenu(podcast), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(more, $"Aktionen für {podcast.Name}");
            Grid.SetColumn(more, 1);
            row.Children.Add(more);
            row.ContextFlyout = menu;
            var item = new ListViewItem { Tag = podcast, Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            ProjectBox.Items.Add(item);
            if (podcast.Id == Project?.Id) ProjectBox.SelectedItem = item;
        }
        ProjectListEmpty.Visibility = ProjectBox.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Guid? ValidFolder(Guid? id) => _settings.Folders.Any(f => f.Id == id) ? id : null;

    private MenuFlyout ProjectMenu(PodcastProjectInfo project)
    {
        var menu = new MenuFlyout();
        Add("Im Schnitt bearbeiten", () =>
        {
            if (OpenProject(project.Id)) App.MainWindow?.Navigate("editor");
            return Task.CompletedTask;
        });
        Add("Umbenennen …", () => RenameProjectAsync(project.Id));
        Add("In Ordner verschieben …", () => MoveProjectAsync(project.Id));
        Add("Dateiordner öffnen", () =>
        {
            if (OpenProject(project.Id)) OpenProjectDirectory();
            return Task.CompletedTask;
        });
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Projekt löschen …", () => DeleteProjectAsync(project.Id));
        return menu;

        void Add(string label, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += async (_, _) =>
            {
                if (Recording || Busy) return;
                try { await action(); }
                catch (Exception ex) { Ui.Error(label.TrimEnd(' ', '…'), ex); }
            };
            menu.Items.Add(item);
        }
    }

    internal bool OpenProject(Guid id)
    {
        if (Recording || Busy) return false;
        if (Project?.Id != id) Project = Store.Load(id);
        _settings.LastProject = id;
        var item = ProjectBox.Items.OfType<ListViewItem>().FirstOrDefault(row => row.Tag is PodcastProjectInfo info && info.Id == id);
        if (!ReferenceEquals(ProjectBox.SelectedItem, item))
        {
            _form = true;
            try { ProjectBox.SelectedItem = item; }
            finally { _form = false; }
        }
        SavePreferences();
        UpdateControls();
        ShowSavedLiveSpeech();
        return true;
    }

    private void FolderFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_form && _started && !Recording && !Busy) RefreshProjectList();
    }

    private async void CreateFolder_Click(object sender, RoutedEventArgs e) => await EditFolderAsync(null);
    private async void RenameFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FolderBox.SelectedItem is ProjectFilter { Folder: Guid id })
            await EditFolderAsync(_settings.Folders.FirstOrDefault(f => f.Id == id));
    }

    private async Task EditFolderAsync(PodcastFolder? folder)
    {
        if (Recording || Busy) return;
        var name = (await Ui.InputAsync(folder == null ? "Neuer Projektordner" : "Ordner umbenennen", "Ordnername", folder?.Name ?? ""))?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name == folder?.Name) return;
        if (_settings.Folders.Any(f => f.Id != folder?.Id && string.Equals(f.Name, name, StringComparison.CurrentCultureIgnoreCase)))
        {
            await Ui.InfoAsync("Ordnername belegt", "Wähle einen anderen Namen.");
            return;
        }
        var updated = new PodcastFolder(folder?.Id ?? Guid.NewGuid(), name);
        var original = _settings.Folders.ToList();
        if (folder != null) _settings.Folders.Remove(folder);
        _settings.Folders.Add(updated);
        try { Store.SavePreferences(_settings); }
        catch (Exception ex) { _settings.Folders = original; Ui.Error("Projektordner speichern", ex); return; }
        RefreshProjectList();
        FolderBox.SelectedItem = FolderBox.Items.OfType<ProjectFilter>().First(f => f.Folder == updated.Id);
    }

    internal async Task MoveProjectAsync(Guid id)
    {
        var project = Project?.Id == id ? Project : Store.Load(id);
        var folders = new[] { new ProjectFilter(null, "Ohne Ordner") }
            .Concat(_settings.Folders.OrderBy(f => f.Name).Select(f => new ProjectFilter(f.Id, f.Name))).ToArray();
        var selection = new ComboBox { Header = "Zielordner", ItemsSource = folders,
            SelectedItem = folders.First(f => f.Folder == ValidFolder(project.FolderId)), HorizontalAlignment = HorizontalAlignment.Stretch };
        var dialog = new ContentDialog { Title = $"„{project.Name}“ verschieben", Content = selection,
            PrimaryButtonText = "Verschieben", CloseButtonText = "Abbrechen" };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary || selection.SelectedItem is not ProjectFilter target) return;
        var original = project.FolderId;
        project.FolderId = target.Folder;
        try { Store.Save(project); }
        catch { project.FolderId = original; throw; }
        RefreshProjectList();
    }

    private async void Statistics_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || Recording) return;
        PodcastStatistics? stats = null;
        int unavailable = 0;
        await RunWorkAsync("Aufnahmestatistik wird gelesen …", async ct =>
        {
            (stats, unavailable) = await Task.Run(() =>
            {
                var projects = new List<PodcastProject>();
                int failed = 0;
                foreach (var entry in Store.List())
                {
                    ct.ThrowIfCancellationRequested();
                    try { projects.Add(Store.Load(entry.Id)); }
                    catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { failed++; }
                }
                return (PodcastStatistics.From(projects), failed);
            }, ct);
        });
        if (stats == null) return;
        var panel = new StackPanel { Spacing = 9, MinWidth = 325 };
        panel.Children.Add(new TextBlock { Text = $"{TimeFormat.Format(stats.Seconds, false)} Aufnahmezeit",
            Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] });
        panel.Children.Add(new TextBlock { Text = $"{stats.Projects} Projekte · {stats.Takes} Aufnahmen" });
        AddTotals("Sprecher", stats.Speakers);
        AddTotals("Mikrofone", stats.Microphones);
        panel.Children.Add(new TextBlock { Text = "Pro Sprecher und Mikrofon zählt die aufgezeichnete Spurzeit. Parallele Spuren erhöhen die Gesamtaufnahmezeit nicht.",
            TextWrapping = TextWrapping.Wrap, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush") });
        if (unavailable > 0) panel.Children.Add(new TextBlock { Text = $"{unavailable} Projekte konnten nicht gelesen werden." });
        await Ui.ShowDialogAsync(new ContentDialog { Title = "Studio-Statistik",
            Content = new ScrollViewer { Content = panel, MaxHeight = 450 }, CloseButtonText = "Schließen" });

        void AddTotals(string label, IReadOnlyList<RecordingTotal> totals)
        {
            panel.Children.Add(new TextBlock { Text = label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            if (totals.Count == 0) panel.Children.Add(new TextBlock { Text = "Keine Aufnahmespuren vorhanden" });
            foreach (var total in totals)
                panel.Children.Add(new TextBlock { Text = $"{total.Name} · {TimeFormat.Format(total.Seconds, false)} · {total.Takes} Aufn.", TextWrapping = TextWrapping.Wrap });
        }
    }
}

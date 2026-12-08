using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Pages;

public sealed partial class StudioPage
{
    private sealed record ProjectFilter(Guid? Show, string Name, bool All = false)
    {
        public override string ToString() => Name;
    }

    /// <summary>Sortiert Folgen so, wie es das Projekt vorgibt (Nummer, eigene Reihenfolge, Datum, Name).</summary>
    internal static IEnumerable<PodcastProjectInfo> OrderEpisodes(IEnumerable<PodcastProjectInfo> episodes, string? order) => order switch
    {
        "manual" => episodes.OrderBy(e => e.SortIndex).ThenBy(e => e.EpisodeNumber ?? int.MaxValue).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase),
        "modified" => episodes.OrderByDescending(e => e.Modified),
        "name" => episodes.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase),
        _ => episodes.OrderByDescending(e => e.EpisodeNumber ?? -1).ThenByDescending(e => e.Modified),
    };

    private void BuildProjectRows()
    {
        var previous = FolderBox.SelectedItem as ProjectFilter;
        var shows = _settings.Shows.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var filters = new[] { new ProjectFilter(null, "Alle Folgen", All: true) }
            .Concat(shows.Select(f => new ProjectFilter(f.Id, f.Name)))
            .Append(new ProjectFilter(null, "Ohne Projekt")).ToArray();
        FolderBox.ItemsSource = filters;
        var current = Project != null ? filters.FirstOrDefault(f => f.Show != null && f.Show == ValidShow(Project.ShowId)) : null;
        var filter = filters.FirstOrDefault(f => previous != null && f.Show == previous.Show && f.All == previous.All && f.Name == previous.Name)
            ?? current ?? (shows.Length > 0 ? filters[1] : filters[0]);
        FolderBox.SelectedItem = filter;
        RenameFolderButton.IsEnabled = filter.Show.HasValue;
        ProjectBox.Items.Clear();
        var episodes = Store.List().Where(pr => filter.All || filter.Show == ValidShow(pr.ShowId));
        episodes = filter.Show is Guid showId ? OrderEpisodes(episodes, _settings.ShowFor(showId)?.EpisodeOrder) : episodes;
        foreach (var podcast in episodes)
        {
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(new TextBlock { Text = podcast.EpisodeNumber is { } n ? $"{n}. {podcast.Name}" : podcast.Name, TextTrimming = TextTrimming.CharacterEllipsis,
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            var location = _settings.ShowFor(podcast.ShowId)?.Name ?? "Ohne Projekt";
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

    private Guid? ValidShow(Guid? id) => _settings.Shows.Any(f => f.Id == id) ? id : null;

    /// <summary>Projekt, das im Studio gerade ausgewählt ist (für neue Folgen).</summary>
    internal Guid? SelectedShow => (FolderBox.SelectedItem as ProjectFilter)?.Show ?? ValidShow(Project?.ShowId);

    private MenuFlyout ProjectMenu(PodcastProjectInfo project)
    {
        var menu = new MenuFlyout();
        Add("Im Schnitt bearbeiten", () =>
        {
            if (OpenProject(project.Id)) App.MainWindow?.Navigate("editor");
            return Task.CompletedTask;
        });
        Add("Umbenennen …", () => RenameProjectAsync(project.Id));
        Add("In anderes Projekt verschieben …", () => MoveProjectAsync(project.Id));
        Add("Dateiordner öffnen", () =>
        {
            if (OpenProject(project.Id)) OpenProjectDirectory();
            return Task.CompletedTask;
        });
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Folge löschen …", () => DeleteProjectAsync(project.Id));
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

    private async void CreateShow_Click(object sender, RoutedEventArgs e)
    {
        try { await EditShowAsync(null); }
        catch (Exception ex) { Ui.Error("Projekt anlegen", ex); }
    }

    private async void RenameFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FolderBox.SelectedItem is not ProjectFilter { Show: Guid id }) return;
        try { await EditShowAsync(_settings.ShowFor(id)); }
        catch (Exception ex) { Ui.Error("Projekt bearbeiten", ex); }
    }

    /// <summary>Legt ein Projekt (eine Sendung) an oder bearbeitet es: Name, Cover, Metadaten-Vorlage, Intro und Outro.</summary>
    internal async Task<PodcastShow?> EditShowAsync(PodcastShow? existing)
    {
        if (Recording || Busy) return null;
        var show = existing ?? new PodcastShow();
        string directory = Store.ShowDirectory(show.Id);
        using var editor = new ShowEditor(show, directory);
        var dialog = new ContentDialog
        {
            Title = existing == null ? "Neues Projekt" : $"Projekt „{existing.Name}“",
            Content = editor,
            PrimaryButtonText = existing == null ? "Anlegen" : "Speichern", CloseButtonText = "Abbrechen", DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            string name = editor.NameText;
            if (name.Length == 0 || _settings.Shows.Any(f => f.Id != show.Id && string.Equals(f.Name, name, StringComparison.CurrentCultureIgnoreCase)))
            {
                args.Cancel = true;
                App.MainWindow?.ShowError("Name fehlt oder ist vergeben", "Gib dem Projekt einen eigenen Namen.");
            }
        };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary)
        {
            if (existing == null) TryDeleteDirectory(directory);
            return null;
        }
        editor.Apply();
        if (existing == null) _settings.Shows.Add(show);
        try { Store.SavePreferences(_settings); }
        catch { if (existing == null) _settings.Shows.Remove(show); throw; }
        RefreshProjectList();
        FolderBox.SelectedItem = FolderBox.Items.OfType<ProjectFilter>().FirstOrDefault(f => f.Show == show.Id);
        return show;
    }

    /// <summary>Löscht ein Projekt nach Eingabe seines Namens. Folgen bleiben erhalten oder wandern mit in den Papierkorb.</summary>
    internal async Task<bool> DeleteShowAsync(Guid id)
    {
        if (Recording || Busy || _settings.ShowFor(id) is not { } show) return false;
        var episodes = Store.List().Where(e => e.ShowId == id).ToArray();
        var withEpisodes = new RadioButtons { Header = "Was passiert mit den Folgen?", SelectedIndex = 0 };
        withEpisodes.Items.Add($"Behalten – {episodes.Length} Folgen landen unter „Ohne Projekt“");
        withEpisodes.Items.Add($"Mitlöschen – alle {episodes.Length} Folgen samt Aufnahmen in „Gelöschte Projekte“ verschieben");
        if (!await Ui.ConfirmWithWordAsync("Projekt löschen?",
                $"„{show.Name}“ wird mit Cover, Vorlage und Jingles entfernt.", show.Name, extra: episodes.Length > 0 ? withEpisodes : null))
            return false;
        bool deleteEpisodes = withEpisodes.SelectedIndex == 1;
        foreach (var info in episodes)
        {
            if (deleteEpisodes) await DeleteEpisodeFilesAsync(info.Id);
            else
            {
                var project = Project?.Id == info.Id ? Project : Store.Load(info.Id);
                project.ShowId = null;
                Store.Save(project);
            }
        }
        _settings.Shows.Remove(show);
        Store.SavePreferences(_settings);
        TryDeleteDirectory(Path.Combine(Store.Root, "Sendungen", show.Id.ToString("N")), toTrash: true);
        RefreshProjectList();
        return true;
    }

    private void TryDeleteDirectory(string directory, bool toTrash = false)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            if (!toTrash) { if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory); else Directory.Delete(directory, true); return; }
            var trash = Directory.CreateDirectory(Path.Combine(Store.Root, "Gelöschte Projekte")).FullName;
            Directory.Move(directory, Path.Combine(trash, "Projekt-" + Path.GetFileName(directory) + "-" + Guid.NewGuid().ToString("N")[..6]));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal async Task MoveProjectAsync(Guid id)
    {
        var project = Project?.Id == id ? Project : Store.Load(id);
        var shows = _settings.Shows.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(f => new ProjectFilter(f.Id, f.Name))
            .Append(new ProjectFilter(null, "Ohne Projekt")).ToArray();
        var selection = new ComboBox { Header = "Zielprojekt", ItemsSource = shows,
            SelectedItem = shows.FirstOrDefault(f => f.Show == ValidShow(project.ShowId)) ?? shows[^1], HorizontalAlignment = HorizontalAlignment.Stretch };
        var dialog = new ContentDialog { Title = $"„{project.Name}“ verschieben", Content = selection,
            PrimaryButtonText = "Verschieben", CloseButtonText = "Abbrechen" };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary || selection.SelectedItem is not ProjectFilter target) return;
        var original = project.ShowId;
        project.ShowId = target.Show;
        project.SortIndex = NextSortIndex(target.Show);
        try { Store.Save(project); }
        catch { project.ShowId = original; throw; }
        RefreshProjectList();
    }

    private int NextSortIndex(Guid? show) =>
        Store.List().Where(e => e.ShowId == show).Select(e => e.SortIndex).DefaultIfEmpty(0).Max() + 1;

    /// <summary>Verschiebt eine Folge in der eigenen Reihenfolge des Projekts nach oben (-1) oder unten (+1).</summary>
    internal void MoveEpisodeInOrder(Guid id, int direction)
    {
        var info = Store.List().FirstOrDefault(e => e.Id == id);
        if (info?.ShowId is not Guid showId || _settings.ShowFor(showId) is not { } show) return;
        if (show.EpisodeOrder != "manual")
        {
            // Aktuelle Ansicht als Ausgangspunkt der eigenen Reihenfolge übernehmen.
            var current = OrderEpisodes(Store.List().Where(e => e.ShowId == showId), show.EpisodeOrder).ToArray();
            for (int i = 0; i < current.Length; i++) SetSortIndex(current[i].Id, i + 1);
            show.EpisodeOrder = "manual";
            Store.SavePreferences(_settings);
        }
        var ordered = OrderEpisodes(Store.List().Where(e => e.ShowId == showId), "manual").ToList();
        int index = ordered.FindIndex(e => e.Id == id);
        int target = index + direction;
        if (index < 0 || target < 0 || target >= ordered.Count) return;
        (ordered[index], ordered[target]) = (ordered[target], ordered[index]);
        for (int i = 0; i < ordered.Count; i++)
            if (ordered[i].SortIndex != i + 1) SetSortIndex(ordered[i].Id, i + 1);
        RefreshProjectList();

        void SetSortIndex(Guid episode, int value)
        {
            var project = Project?.Id == episode ? Project : Store.Load(episode);
            project.SortIndex = value;
            Store.Save(project);
        }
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
        panel.Children.Add(new TextBlock { Text = $"{stats.Projects} Folgen · {stats.Takes} Aufnahmen" });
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

    /// <summary>
    /// Legt aus einer eigenständigen Transkription eine Folge an: Die Originaldatei wird importiert und
    /// das vorhandene Transkript (inklusive erkannter Sprecher) übernommen – es muss nichts neu erkannt werden.
    /// </summary>
    internal async Task<Guid?> CreateEpisodeFromTranscriptAsync(Core.Transcription.TranscriptDocument doc)
    {
        if (Recording || Busy) return null;
        Guid? result = null;
        var show = ValidShow(SelectedShow);
        var project = new PodcastProject
        {
            Name = doc.Title, Host = _settings.ActiveHost.Name, ShowId = show, SortIndex = NextSortIndex(show),
            Episode = new EpisodeMetadata { Title = doc.Title },
            LiveTranscriptMode = "off", FinalTranscriptProvider = "off",
        };
        await RunWorkAsync("Datei wird als Folge übernommen …", async ct =>
        {
            Store.Save(project);
            try
            {
                var addition = await PodcastMedia.ImportAsync(Store, project.Id, doc.SourcePath, 0, true, ct);
                if (addition.Media.FirstOrDefault(m => m.HasVideo) is { } first)
                {
                    project.Timeline.Width = first.Width + first.Width % 2;
                    project.Timeline.Height = first.Height + first.Height % 2;
                    if (first.Fps > 0) project.Timeline.Fps = first.Fps;
                }
                // FFmpeg hat für die Transkription die Haupttonspur gelesen – sie bekommt das Transkript.
                if (addition.Media.FirstOrDefault(m => m.HasAudio) is { } voice)
                {
                    voice.PodcastTranscript = doc.Transcript.Clone();
                    if (doc.SpeakersDetected)
                        voice.SpeakerNames = doc.Speakers().ToDictionary(s => s, s => doc.SpeakerName(s));
                }
                project.Timeline.Media.AddRange(addition.Media);
                foreach (var track in addition.Tracks)
                    project.TrackFor(track.PodcastKey!, track.Name, track.Kind).Clips.AddRange(track.Clips);
                Store.Save(project);
            }
            catch
            {
                try { await DeleteEpisodeFilesAsync(project.Id); } catch { }
                throw;
            }
            Project = project;
            _settings.LastProject = project.Id;
            SavePreferences();
            RefreshProjectList();
            ShowSavedLiveSpeech();
            result = project.Id;
        });
        return result;
    }
}

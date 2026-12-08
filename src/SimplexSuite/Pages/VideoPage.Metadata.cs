using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Controls;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;

namespace SimplexSuite.Pages;

/// <summary>MP3-/MP4-Metadaten und Cover der Folge.</summary>
public sealed partial class VideoPage
{
    private EpisodeMetadataEditor? CreateMetadataEditor()
    {
        if (_podcast == null || _store == null) return null;
        var episode = _podcast.Episode?.Clone() ?? new EpisodeMetadata { Artist = _podcast.Host };
        if (episode.Episode == null)
        {
            // Nächste freie Folgennummer im selben Projekt vorschlagen.
            var numbers = _store.List().Where(p => p.Id != _podcast.Id && p.ShowId == _podcast.ShowId).Select(p => p.EpisodeNumber ?? 0).ToArray();
            if (numbers.Any(n => n > 0)) episode.Episode = numbers.Max() + 1;
        }
        var show = ShowOfEpisode;
        return new EpisodeMetadataEditor(episode, ShowTemplate, _store.ProjectDirectory(_podcast.Id),
            show != null ? _store.ShowDirectory(show.Id) : Path.Combine(_store.Root, "Sendung"), _podcast.Name);
    }

    /// <summary>Projekt (Sendung), zu dem die geöffnete Folge gehört.</summary>
    private PodcastShow? ShowOfEpisode => App.MainWindow?.Studio.Preferences.ShowFor(_podcast?.ShowId);

    /// <summary>Metadaten-Vorlage: die des Projekts, sonst die allgemeine Studio-Vorlage.</summary>
    private EpisodeMetadata? ShowTemplate
    {
        get
        {
            if (ShowOfEpisode is { } show)
            {
                var template = show.Template.Clone();
                if (string.IsNullOrWhiteSpace(template.Show)) template.Show = show.Name;
                template.CoverPath ??= show.CoverPath;
                return template;
            }
            return App.MainWindow?.Studio.Preferences.Show;
        }
    }

    /// <summary>Speichert die Eingaben im Projekt (und auf Wunsch als Sendungsvorlage) und überträgt sie in den Export.</summary>
    private void ApplyMetadata(EpisodeMetadataEditor editor, ExportSettings? settings)
    {
        if (_podcast == null || _store == null) return;
        var studio = App.MainWindow?.Studio;
        _podcast.Episode = editor.Result;
        if (editor.RememberForShow && studio != null)
        {
            if (ShowOfEpisode is { } show)
            {
                show.Template = editor.ShowTemplate(show.Template);
                show.CoverPath = show.Template.CoverPath ?? show.CoverPath;
            }
            else studio.Preferences.Show = editor.ShowTemplate(studio.Preferences.Show);
            studio.SaveStudioPreferences();
        }
        FlushManagedProject();
        if (settings == null) return;
        var merged = _podcast.Episode.WithDefaults(ShowTemplate);
        if (string.IsNullOrWhiteSpace(merged.Artist)) merged.Artist = _podcast.Host;
        settings.Title = null;
        settings.Artist = null;
        settings.Metadata = merged.ToTags(settings.Container, _podcast.Name);
        settings.CoverPath = EpisodeMetadataEditor.ResolveCover(merged.CoverPath, _store.ProjectDirectory(_podcast.Id));
    }

    // Aufrufe aus der Projektübersicht
    internal void StartExport() => Export_Click(this, new RoutedEventArgs());
    internal void StartMetadata() => EditMetadata_Click(this, new RoutedEventArgs());
    internal void StartTranscript() => PodcastTranscript_Click(this, new RoutedEventArgs());

    private async void EditMetadata_Click(object sender, RoutedEventArgs e)
    {
        if (CreateMetadataEditor() is not { } editor) return;
        var dialog = new ContentDialog
        {
            Title = "Metadaten & Cover",
            Content = new ScrollViewer { Content = editor, MaxHeight = 560, Width = 500, Padding = new Thickness(0, 0, 12, 0) },
            PrimaryButtonText = "Speichern", CloseButtonText = "Abbrechen", DefaultButton = ContentDialogButton.Primary,
        };
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        ApplyMetadata(editor, null);
        Ui.Success("Metadaten gespeichert", "Sie werden beim nächsten Export in MP3, M4A und MP4 geschrieben.");
    }
}

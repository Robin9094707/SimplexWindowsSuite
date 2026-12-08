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
        var studio = App.MainWindow?.Studio;
        var episode = _podcast.Episode?.Clone() ?? new EpisodeMetadata { Artist = _podcast.Host };
        if (episode.Episode == null)
        {
            // Nächste freie Folgennummer vorschlagen.
            var numbers = _store.List().Where(p => p.Id != _podcast.Id).Select(p => p.EpisodeNumber ?? 0).ToArray();
            if (numbers.Any(n => n > 0)) episode.Episode = numbers.Max() + 1;
        }
        return new EpisodeMetadataEditor(episode, studio?.Preferences.Show, _store.ProjectDirectory(_podcast.Id),
            Path.Combine(_store.Root, "Sendung"), _podcast.Name);
    }

    /// <summary>Speichert die Eingaben im Projekt (und auf Wunsch als Sendungsvorlage) und überträgt sie in den Export.</summary>
    private void ApplyMetadata(EpisodeMetadataEditor editor, ExportSettings? settings)
    {
        if (_podcast == null || _store == null) return;
        var studio = App.MainWindow?.Studio;
        _podcast.Episode = editor.Result;
        if (editor.RememberForShow && studio != null)
        {
            studio.Preferences.Show = editor.ShowTemplate(studio.Preferences.Show);
            studio.SaveStudioPreferences();
        }
        FlushManagedProject();
        if (settings == null) return;
        var merged = _podcast.Episode.WithDefaults(studio?.Preferences.Show);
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

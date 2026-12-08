using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;
using Xunit;

namespace SimplexSuite.Core.Tests;

public class BackupTests
{
    private static (PodcastProjects Store, PodcastProject Project) Episode(string root, string name = "Folge 1")
    {
        var store = new PodcastProjects(root);
        var project = new PodcastProject { Name = name };
        var media = store.NewMedia(project.Id, ".wav");
        File.WriteAllBytes(media, new byte[4096]);
        project.AddMedia(project.TrackFor("mic:a", "A", TrackKind.Audio), media, "A",
            new MediaInfo { HasAudio = true, Kind = MediaKind.Audio, Duration = 1 }, 0);
        store.Save(project);
        return (store, project);
    }

    [Fact]
    public async Task BackupIsIncrementalAndRestores()
    {
        var root = AppPaths.NewTempDir();
        var backups = AppPaths.NewTempDir();
        var (store, project) = Episode(root);
        var first = await PodcastBackups.CreateAsync(store, backups, "Test", null, true, 10, null, default);
        Assert.Single(first.Projects);
        Assert.Single(first.Media);
        var archived = Path.Combine(PodcastBackups.ArchiveFolder(backups), first.Media[0]);
        var stamp = File.GetLastWriteTimeUtc(archived);

        project.Name = "Geändert";
        store.Save(project);
        await Task.Delay(1100);
        var second = await PodcastBackups.CreateAsync(store, backups, "Zweite", null, true, 10, null, default);
        Assert.Equal(2, PodcastBackups.List(backups).Count);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(archived)); // Medien nicht erneut kopiert

        // Medium verloren und Projekt kaputt geändert → Wiederherstellen aus der ersten Sicherung
        File.Delete(project.Timeline.Media[0].Path);
        var oldest = PodcastBackups.List(backups).Last();
        Assert.True(oldest.Projects.Count == 1, $"{oldest.Reason} {oldest.Folder} {oldest.Projects.Count}");
        Assert.True(File.Exists(Path.Combine(oldest.Folder, "Projekte", project.Id.ToString("N"), "Podcast.json")), oldest.Folder);
        var restored = await PodcastBackups.RestoreAsync(store, oldest, backups, null, null, default);
        Assert.Equal(1, restored);
        var loaded = store.Load(project.Id);
        Assert.Equal("Folge 1", loaded.Name);
        Assert.True(File.Exists(loaded.Timeline.Media[0].Path));
        Assert.True(File.Exists(Path.Combine(store.ProjectDirectory(project.Id), "Podcast.vor-Wiederherstellung.json")));
    }

    [Fact]
    public async Task PruneKeepsNewestAndCleansArchive()
    {
        var root = AppPaths.NewTempDir();
        var backups = AppPaths.NewTempDir();
        var (store, project) = Episode(root);
        await PodcastBackups.CreateAsync(store, backups, "eins", null, true, 5, null, default);
        await Task.Delay(1100);
        store.Delete(project.Id);
        var (_, other) = Episode(root, "Folge 2");
        await PodcastBackups.CreateAsync(store, backups, "zwei", null, true, 1, null, default);
        var list = PodcastBackups.List(backups);
        Assert.Single(list);
        Assert.Equal(other.Id, list[0].Projects.Single().Id);
        var files = Directory.GetFiles(PodcastBackups.ArchiveFolder(backups), "*", SearchOption.AllDirectories);
        Assert.Single(files);
    }

    [Fact]
    public async Task MovedDataFolderFindsMedia()
    {
        var settings = AppPaths.NewTempFile(".json");
        DataLocation.UseFile(settings);
        try
        {
            var root = AppPaths.NewTempDir();
            var (_, project) = Episode(root);
            var location = new DataLocation { DataFolder = root };
            var target = Path.Combine(AppPaths.NewTempDir(), "Neuer Ort");
            await location.MoveDataAsync(target, null, default);
            Assert.Equal(target, DataLocation.Load().DataFolder);
            Directory.Delete(root, true); // alter Ort weg
            var moved = new PodcastProjects(target).Load(project.Id);
            Assert.StartsWith(target, moved.Timeline.Media[0].Path);
            Assert.True(File.Exists(moved.Timeline.Media[0].Path));
        }
        finally { DataLocation.UseFile(null); }
    }
}

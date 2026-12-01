using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Video;

namespace SimplexSuite.Pages;

public sealed partial class VideoPage
{
    private MenuFlyout CreateTrackMenu(Track track)
    {
        var menu = new MenuFlyout();
        int at = _project.Tracks.IndexOf(track);
        Add("Spur umbenennen …", true, async () =>
        {
            var name = (await Ui.InputAsync("Medienspur umbenennen", "Spurname", track.Name))?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name == track.Name || !_project.Tracks.Contains(track)) return;
            PushUndo();
            track.Name = name;
            Timeline.Rebuild();
            MarkDirty();
        });
        Add("Eine Spur nach oben", at > 0, () =>
        {
            if (at > 0 && at < _project.Tracks.Count) MoveTrack(track.Id, _project.Tracks[at - 1].Id, false);
            return Task.CompletedTask;
        });
        Add("Eine Spur nach unten", at >= 0 && at < _project.Tracks.Count - 1, () =>
        {
            if (at >= 0 && at < _project.Tracks.Count - 1) MoveTrack(track.Id, _project.Tracks[at + 1].Id, true);
            return Task.CompletedTask;
        });
        Add("Spurlautstärke …", track.Kind != TrackKind.Text, async () =>
        {
            var volume = new NumberBox { Header = "Lautstärke in Prozent", Minimum = 0, Maximum = 400,
                Value = track.Volume * 100, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
            var dialog = new ContentDialog { Title = track.Name, Content = volume,
                PrimaryButtonText = "Übernehmen", CloseButtonText = "Abbrechen" };
            if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary || !double.IsFinite(volume.Value)) return;
            PushUndo();
            track.Volume = Math.Clamp(volume.Value, 0, 400) / 100;
            MarkDirty();
        });
        return menu;

        void Add(string name, bool enabled, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = name, IsEnabled = enabled && !Busy };
            item.Click += async (_, _) => { if (!Busy) await action(); };
            menu.Items.Add(item);
        }
    }

    private void MoveTrack(Guid id, Guid targetId, bool after)
    {
        if (Busy || id == targetId) return;
        var tracks = _project.Tracks;
        int from = tracks.FindIndex(t => t.Id == id);
        int target = tracks.FindIndex(t => t.Id == targetId);
        if (from < 0 || target < 0) return;
        int destination = target + (after ? 1 : 0) - (from < target ? 1 : 0);
        if (destination == from) return;
        PushUndo();
        var track = tracks[from];
        tracks.RemoveAt(from);
        tracks.Insert(destination, track);
        Timeline.Rebuild();
        MarkDirty();
        RequestFrame();
    }
}

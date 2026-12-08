using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.System;

namespace SimplexSuite.Pages;

public sealed partial class VideoPage : Page, IClosableEditor, IDisposable
{
    private static readonly string[] ImportExtensions =
    {
        ".mp4", ".mov", ".mkv", ".webm", ".avi", ".m4v", ".wmv", ".mts", ".m2ts", ".mpg", ".mpeg",
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma",
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff",
    };

    private VideoProject _project = VideoProject.CreateDefault();
    private PodcastProject? _podcast;
    private PodcastProjects? _store;
    private DateTimeOffset _loadedModified;
    private readonly SemaphoreSlim _peakLimit = new(1, 1);
    private CancellationTokenSource? _mediaLoad;
    private bool _disposed;
    private string? _previewFile;
    private MediaSource? _previewSource;
    public bool Busy => _busyCts != null || _recordingCorrection;
    private bool _dirty;
    private readonly Stack<string> _undo = new();
    private readonly Stack<string> _redo = new();
    private readonly Dictionary<Guid, (string? Thumb, float[]? Peaks)> _mediaCache = new();
    private CancellationTokenSource? _busyCts;
    private CancellationTokenSource? _frameCts;
    private readonly DispatcherTimer _frameDebounce = new() { Interval = TimeSpan.FromMilliseconds(110) };
    private readonly DispatcherTimer _playTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private MediaPlayer? _mediaPlayer;
    private double _playStart;
    private double _playLength;
    private bool _playing;
    private CancellationTokenSource? _playCts;

    public VideoPage()
    {
        InitializeComponent();
        TranscriptionCard.ProjectFilter = () => _podcast?.Id;
        Timeline.ClipMenu = CreateClipMenu;
        Timeline.TrackMenu = CreateTrackMenu;
        Timeline.TrackDropped = MoveTrack;
        Timeline.CanEdit = () => !Busy;
        Timeline.Project = _project;
        Timeline.SelectionChanged += (_, _) =>
        {
            BuildInspector();
            if (Timeline.SelectedClip != null) SetOverview(false);
        };
        Timeline.RangeChanged += (_, _) => RangeHint.Text = Timeline.Range is { } range
            ? $"{TimeFormat.Format(range.Start)} – {TimeFormat.Format(range.End)}"
            : "Umschalt + ziehen: Bereich";
        Timeline.PlayheadChanged += (_, t) => { StopPlayback(); UpdateTime(); FollowTranscript(t); RequestFrame(); };
        Timeline.EditStarting += (_, _) => PushUndo();
        Timeline.Edited += (_, _) => { MarkDirty(); BuildInspector(); RequestFrame(); };
        Timeline.MediaDropped += (_, d) => AddMediaToTimeline(d.MediaId, d.Time, d.Track);
        _frameDebounce.Tick += async (_, _) => { _frameDebounce.Stop(); await RenderFrameAsync(); };
        _playTimer.Tick += PlayTimer_Tick;
        KeyDown += Page_KeyDown;
        Loaded += (_, _) => { BuildInspector(); UpdateTime(); };
        SizeChanged += (_, e) =>
        {
            bool showMedia = e.NewSize.Width >= 1070;
            MediaCard.Visibility = showMedia ? Visibility.Visible : Visibility.Collapsed;
            MediaColumn.Width = new GridLength(showMedia ? (e.NewSize.Width < 1250 ? 188 : 235) : 0);
            InspectorColumn.Width = new GridLength(Math.Clamp(e.NewSize.Width * 0.39, 282, 470));
        };
        UpdateUndoUi();
    }

    internal void ApplyStudioAccent()
    {
        var brush = Ui.StudioAccentBrush;
        if (brush == null)
        {
            PlayButton.ClearValue(Control.BackgroundProperty);
            PlayButton.ClearValue(Control.ForegroundProperty);
        }
        else
        {
            PlayButton.Background = brush;
            PlayButton.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
        }
    }

    public bool HasUnsavedChanges => _dirty;
    internal string? BusyStatus => _busyCts != null ? $"{BusyText.Text} · {BusyBar.Value:0} %" : null;
    public void DiscardChanges() => _dirty = false;

    public void Dispose()
    {
        _disposed = true;
        Suspend();
        _mediaLoad?.Cancel();
        _busyCts?.Cancel();
        _mediaPlayer?.Dispose();
    }

    internal bool Suspend()
    {
        if (Busy) { App.MainWindow?.ShowMessage("Vorgang läuft", "Der Schnitt ist nach dem aktuellen Vorgang wieder verfügbar.", InfoBarSeverity.Informational); return false; }
        StopPlayback();
        _frameDebounce.Stop();
        _frameCts?.Cancel();
        return !_dirty || FlushManagedProject();
    }

    // ================================================================== Undo

    private void PushUndo()
    {
        _undo.Push(_project.ToJson());
        if (_undo.Count > 200) { var keep = _undo.Take(150).Reverse().ToList(); _undo.Clear(); foreach (var k in keep) _undo.Push(k); }
        _redo.Clear();
        UpdateUndoUi();
    }

    private void RestoreFrom(string json)
    {
        var sel = Timeline.SelectedClip?.Id;
        // Transkripte, die während der Bearbeitung im Hintergrund fertig wurden, gehen durch Rückgängig nicht verloren.
        var transcripts = _project.Media.Where(m => m.PodcastTranscript != null)
            .ToDictionary(m => m.Id, m => (m.PodcastTranscript, m.TranscriptUsesSegments));
        _project = VideoProject.FromJson(json);
        foreach (var media in _project.Media)
            if (media.PodcastTranscript == null && transcripts.TryGetValue(media.Id, out var kept))
                (media.PodcastTranscript, media.TranscriptUsesSegments) = kept;
        if (_podcast != null) _podcast.Timeline = _project;
        AttachCache();
        Timeline.Project = _project;
        if (sel.HasValue && _project.FindClip(sel.Value) != null) Timeline.Select(sel);
        RebuildMediaList();
        BuildInspector();
        MarkDirty();
        RequestFrame();
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => Redo();

    private void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(_project.ToJson());
        RestoreFrom(_undo.Pop());
        UpdateUndoUi();
    }

    private void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(_project.ToJson());
        RestoreFrom(_redo.Pop());
        UpdateUndoUi();
    }

    private void UpdateUndoUi()
    {
        UndoButton.IsEnabled = _undo.Count > 0;
        RedoButton.IsEnabled = _redo.Count > 0;
    }

    private void MarkDirty()
    {
        _dirty = true;
        StopPlayback();
        FlushManagedProject();
        UpdateTime();
        RefreshTranscriptPane();
        StatusText.Text = $"{_project.Width}×{_project.Height} · {_project.Fps:0.##} fps · {_project.Tracks.Sum(t => t.Clips.Count)} Clips · Länge {TimeFormat.Format(_project.Duration)}";
    }

    private void AttachCache()
    {
        foreach (var m in _project.Media)
            if (_mediaCache.TryGetValue(m.Id, out var c)) { m.ThumbnailPath = c.Thumb; m.Peaks = c.Peaks; }
    }

    // ================================================================== Busy

    private async Task RunBusyAsync(string text, Func<IProgress<double>, CancellationToken, Task> work)
    {
        if (_busyCts != null) { Ui.Success("Bitte warten", "Es läuft bereits ein Vorgang."); return; }
        StopPlayback();
        EditingControls.IsHitTestVisible = Timeline.IsHitTestVisible = false;
        EditorCommands.IsEnabled = false;
        _busyCts = new CancellationTokenSource();
        BusyText.Text = text;
        BusyBar.IsIndeterminate = true;
        BusyPanel.Visibility = Visibility.Visible;
        var progress = new Progress<double>(v => { BusyBar.IsIndeterminate = false; BusyBar.Value = v * 100; });
        try { await work(progress, _busyCts.Token); }
        catch (Exception ex) { Ui.Error(text, ex); }
        finally
        {
            _busyCts.Dispose();
            _busyCts = null;
            BusyPanel.Visibility = Visibility.Collapsed;
            EditingControls.IsHitTestVisible = Timeline.IsHitTestVisible = true;
            EditorCommands.IsEnabled = true;
        }
    }

    private void CancelBusy_Click(object sender, RoutedEventArgs e) => _busyCts?.Cancel();

    // ================================================================== Medien

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var files = await Ui.PickOpenFilesAsync(true, ImportExtensions);
        if (files.Count > 0) await ImportFilesAsync(files);
    }

    private async void InsertImage_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        var file = await Ui.PickOpenFileAsync(".png", ".jpg", ".jpeg", ".webp", ".bmp");
        if (file != null) await ImportFilesAsync(new[] { file }, Timeline.Playhead);
    }

    private async Task ImportFilesAsync(IEnumerable<string> paths, double? insertAt = null)
    {
        if (_podcast == null || _store == null || Busy) return;
        var list = paths.ToList();
        bool timelineWasEmpty = _project.Duration <= 0;
        var added = new List<MediaItem>();
        PushUndo();
        await RunBusyAsync("Importiere Medien", async (progress, ct) =>
        {
            foreach (var path in list)
            {
                ct.ThrowIfCancellationRequested();
                var info = await MediaProbe.ProbeAsync(path, ct);
                if (info.Duration <= 0) throw new InvalidDataException("Die Datei hat keine lesbare Dauer.");
                var copy = _store.NewMedia(_podcast.Id, Path.GetExtension(path));
                try
                {
                    await using var source = File.OpenRead(path);
                    await using var target = File.Create(copy);
                    await source.CopyToAsync(target, ct);
                }
                catch { File.Delete(copy); throw; }
                var item = new MediaItem
                {
                    Path = copy, Name = Path.GetFileName(path), Kind = info.Kind, Duration = info.Duration,
                    Width = info.Width, Height = info.Height, Fps = info.Fps, HasAudio = info.HasAudio, HasVideo = info.HasVideo,
                };
                _project.Media.Add(item);
                added.Add(item);
                progress.Report(added.Count / (double)list.Count);
            }
        });
        if (added.Count == 0) return;
        if (timelineWasEmpty || insertAt.HasValue)
        {
            var first = added.FirstOrDefault(m => m.Kind == MediaKind.Video);
            if (first != null && first.Width > 0)
            {
                _project.Width = first.Width + first.Width % 2;
                _project.Height = first.Height + first.Height % 2;
                if (first.Fps is > 1 and < 121) _project.Fps = Math.Round(first.Fps, 3);
            }
            double t = insertAt ?? 0;
            foreach (var m in added) { AddMediaToTimeline(m.Id, t, null, pushUndo: false); t += m.Duration; }
            if (timelineWasEmpty) Timeline.ResetZoom();
        }
        MarkDirty();
        RebuildMediaList();
        _ = LoadPreviewsAsync(_project, added);
    }

    private async Task LoadPreviewsAsync(VideoProject project, IReadOnlyList<MediaItem> media)
    {
        _mediaLoad ??= new CancellationTokenSource();
        var ct = _mediaLoad.Token;
        try
        {
            await _peakLimit.WaitAsync(ct);
            try
            {
                foreach (var item in media)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!File.Exists(item.Path) || _mediaCache.ContainsKey(item.Id)) continue;
                    try
                    {
                        if (item.Kind != MediaKind.Audio)
                            item.ThumbnailPath = await MediaProbe.ThumbnailAsync(item.Path, Math.Min(1, item.Duration / 3), 320, ct);
                        if (item.HasAudio) item.Peaks = await PodcastMedia.PeaksAsync(item.Path, ct);
                        if (_disposed || !ReferenceEquals(_project, project) || ct.IsCancellationRequested) return;
                        _mediaCache[item.Id] = (item.ThumbnailPath, item.Peaks);
                        RebuildMediaList();
                        Timeline.Rebuild();
                    }
                    catch (FfmpegException) { }
                }
            }
            finally { _peakLimit.Release(); }
        }
        catch (OperationCanceledException) { }
    }

    private void RebuildMediaList()
    {
        MediaList.Items.Clear();
        foreach (var m in _project.Media)
        {
            var grid = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 6, 0, 6), Tag = m };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            FrameworkElement thumb;
            if (m.ThumbnailPath != null)
                thumb = new Border { CornerRadius = new CornerRadius(4), Height = 42, Background = new SolidColorBrush(Microsoft.UI.Colors.Black), Child = new Image { Source = Ui.LoadImage(m.ThumbnailPath, 144), Stretch = Stretch.UniformToFill } };
            else
                thumb = new Border
                {
                    CornerRadius = new CornerRadius(4), Height = 42, Background = Ui.ThemeBrush("SubtleFillColorSecondaryBrush"),
                    Child = new FontIcon { Glyph = "", FontSize = 18 },
                };
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = m.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            string kind = m.Kind switch { MediaKind.Video => $"Video · {m.Width}×{m.Height}", MediaKind.Audio => "Audio", _ => $"Bild · {m.Width}×{m.Height}" };
            info.Children.Add(new TextBlock
            {
                Text = m.Kind == MediaKind.Image ? kind : $"{kind} · {TimeFormat.Format(m.Duration, false)}",
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
            });
            Grid.SetColumn(info, 1);
            grid.Children.Add(thumb);
            grid.Children.Add(info);
            var menu = new MenuFlyout();
            var addItem = new MenuFlyoutItem { Text = "Am Abspielkopf einfügen", Icon = Ui.Icon("") };
            addItem.Click += (_, _) => AddMediaToTimeline(m.Id, Timeline.Playhead, null);
            var removeItem = new MenuFlyoutItem { Text = "Aus Projekt entfernen", Icon = Ui.Icon("") };
            removeItem.Click += (_, _) => RemoveMedia(m);
            menu.Items.Add(addItem);
            menu.Items.Add(removeItem);
            grid.ContextFlyout = menu;
            MediaList.Items.Add(grid);
        }
        MediaEmpty.Visibility = _project.Media.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RemoveMedia(MediaItem m)
    {
        PushUndo();
        foreach (var t in _project.Tracks) t.Clips.RemoveAll(c => c.MediaId == m.Id);
        _project.Media.Remove(m);
        RebuildMediaList();
        Timeline.Rebuild();
        MarkDirty();
        RequestFrame();
    }

    private void MediaList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is Grid { Tag: MediaItem m })
        {
            e.Data.SetText("media:" + m.Id);
            e.Data.RequestedOperation = DataPackageOperation.Copy;
        }
    }

    private void MediaList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (MediaList.SelectedItem is Grid { Tag: MediaItem m }) AddMediaToTimeline(m.Id, Timeline.Playhead, null);
    }

    private void AddMediaToTimeline(Guid mediaId, double time, Track? target, bool pushUndo = true)
    {
        var media = _project.FindMedia(mediaId);
        if (media == null || target?.Locked == true || Busy) return;
        if (pushUndo) PushUndo();
        double dur = media.Duration;
        bool wantVideo = media.Kind != MediaKind.Audio;
        var kind = wantVideo ? TrackKind.Video : TrackKind.Audio;
        if (target?.Kind != kind) target = null;
        if (target == null && media.Kind == MediaKind.Image)
        {
            target = _project.Tracks.FirstOrDefault(t => t.PodcastKey == "overlays" && !t.Locked &&
                !t.Clips.Any(c => c.Start < time + dur && c.End > time));
            if (target == null)
            {
                target = new Track { Kind = TrackKind.Video, Name = "Bilder & Einblendungen", PodcastKey = "overlays" };
                int topVideo = _project.Tracks.FindIndex(t => t.Kind == TrackKind.Video);
                _project.Tracks.Insert(Math.Max(0, topVideo), target);
            }
        }
        if (target == null)
        {
            target = _project.Tracks.Where(t => t.Kind == kind && !t.Locked).Reverse()
                         .FirstOrDefault(t => !t.Clips.Any(c => c.Start < time + dur && c.End > time))
                     ?? AddTrack(kind);
        }
        var clip = new Clip { MediaId = media.Id, Name = media.Name, Start = time, Duration = dur,
            AudioFadeIn = media.Kind == MediaKind.Audio ? Math.Min(0.012, dur / 4) : 0,
            AudioFadeOut = media.Kind == MediaKind.Audio ? Math.Min(0.012, dur / 4) : 0 };
        // Eingebettete Tonspur bei Videos: Audio bleibt am Clip (Lautstärke im Inspektor)
        target.Clips.Add(clip);
        target.Clips.Sort((a, b) => a.Start.CompareTo(b.Start));
        Timeline.Rebuild();
        Timeline.Select(clip.Id);
        MarkDirty();
        RequestFrame();
    }

    private Track AddTrack(TrackKind kind)
    {
        int n = _project.Tracks.Count(t => t.Kind == kind) + 1;
        var name = kind switch { TrackKind.Video => "Video ", TrackKind.Audio => "Audio ", _ => "Text " } + n;
        var track = new Track { Name = name, Kind = kind };
        if (kind == TrackKind.Audio) _project.Tracks.Add(track);
        else
        {
            // Neue Bild-/Textspuren oberhalb der bestehenden Videospuren einfügen
            int idx = _project.Tracks.FindIndex(t => t.Kind == kind);
            _project.Tracks.Insert(Math.Max(0, idx), track);
        }
        return track;
    }

    private void AddTrack_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string tag || !Enum.TryParse<TrackKind>(tag, out var kind)) return;
        PushUndo();
        AddTrack(kind);
        Timeline.Rebuild();
        MarkDirty();
    }

    private async void RemoveEmptyTracks_Click(object sender, RoutedEventArgs e)
    {
        int count = _project.Tracks.Count(t => t.Clips.Count == 0 && !t.Locked);
        if (count == 0 || !await Ui.ConfirmAsync("Leere Spuren löschen?", $"{count} leere Spuren werden aus dem Projekt entfernt.", "Löschen")) return;
        PushUndo();
        _project.Tracks.RemoveAll(t => t.Clips.Count == 0 && !t.Locked);
        Timeline.Rebuild();
        MarkDirty();
    }

    private void AddText_Click(object sender, RoutedEventArgs e)
    {
        PushUndo();
        double t = Timeline.Playhead;
        var track = _project.Tracks.FirstOrDefault(tr => tr.Kind == TrackKind.Text && !tr.Clips.Any(c => c.Start < t + 4 && c.End > t)) ?? AddTrack(TrackKind.Text);
        var clip = new Clip { Start = t, Duration = 4, Text = "Dein Titel", FontSize = Math.Round(_project.Height / 12.0), FadeIn = 0.3, FadeOut = 0.3, ShadowOffset = 3 };
        track.Clips.Add(clip);
        track.Clips.Sort((a, b) => a.Start.CompareTo(b.Start));
        Timeline.Rebuild();
        Timeline.Select(clip.Id);
        MarkDirty();
        RequestFrame();
    }

    // ================================================================== Clip-Befehle

    private void Split_Click(object sender, RoutedEventArgs e) => SplitAtPlayhead();

    private void SplitAtPlayhead()
    {
        double t = Timeline.Playhead;
        var targets = new List<(Track, Clip)>();
        var sel = Timeline.SelectedClip;
        if (sel != null && t > sel.Start && t < sel.End) targets.Add((Timeline.SelectedTrack!, sel));
        else
            foreach (var tr in _project.Tracks.Where(tr => !tr.Locked))
                foreach (var c in tr.Clips.Where(c => t > c.Start + 0.01 && t < c.End - 0.01)) targets.Add((tr, c));
        if (targets.Count == 0) return;
        PushUndo();
        Clip? last = null;
        foreach (var (tr, c) in targets) last = _project.Split(tr, c, t) ?? last;
        Timeline.Rebuild();
        if (last != null) Timeline.Select(last.Id);
        MarkDirty();
    }

    private async void DeleteClip_Click(object sender, RoutedEventArgs e) => await DeleteSelectedAsync(false);

    private async Task DeleteSelectedAsync(bool ripple)
    {
        if (Timeline.Range is { } range && range.End - range.Start > 0.015)
        {
            await ConfirmCutAsync(range.Start, range.End, "Markierten Zeitraum entfernen?");
            return;
        }
        var clip = Timeline.SelectedClip;
        var track = Timeline.SelectedTrack;
        if (clip == null || track == null || track.Locked) return;
        if (!await Ui.ConfirmAsync("Clip löschen?", ripple ? $"„{clip.Name}“ löschen und die Lücke auf dieser Spur schließen?" :
            $"„{clip.Name}“ aus der Timeline entfernen?", "Löschen")) return;
        PushUndo();
        track.Clips.Remove(clip);
        if (ripple)
            foreach (var c in track.Clips.Where(c => c.Start >= clip.End - 1e-6)) c.Start -= clip.Duration;
        Timeline.Select(null);
        Timeline.Rebuild();
        MarkDirty();
        RequestFrame();
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        var clip = Timeline.SelectedClip;
        var track = Timeline.SelectedTrack;
        if (clip == null || track == null) return;
        PushUndo();
        var copy = clip.CloneWithNewId();
        copy.Start = clip.End;
        foreach (var c in track.Clips.Where(c => c.Start >= clip.End - 1e-6)) c.Start += clip.Duration;
        track.Clips.Add(copy);
        track.Clips.Sort((a, b) => a.Start.CompareTo(b.Start));
        Timeline.Rebuild();
        Timeline.Select(copy.Id);
        MarkDirty();
    }

    private void TlZoomIn_Click(object sender, RoutedEventArgs e) => Timeline.PixelsPerSecond *= 1.5;
    private void TlZoomOut_Click(object sender, RoutedEventArgs e) => Timeline.PixelsPerSecond /= 1.5;
    private void TlFit_Click(object sender, RoutedEventArgs e) => Timeline.ZoomToFit();

    // ================================================================== Vorschau

    private double PreviewScale
    {
        get
        {
            var tag = (PreviewQualityBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "540";
            double h = double.Parse(tag);
            return Math.Min(1, h / Math.Max(1, _project.Height));
        }
    }

    private void UpdateTime()
    {
        TimeText.Text = $"{TimeFormat.Format(Timeline.Playhead)} / {TimeFormat.Format(_project.Duration)}";
    }

    private void RequestFrame()
    {
        _frameDebounce.Stop();
        _frameDebounce.Start();
    }

    private async Task RenderFrameAsync()
    {
        if (_playing || _disposed || !IsLoaded) return;
        _frameCts?.Cancel();
        var cts = _frameCts = new CancellationTokenSource();
        if (_project.Duration <= 0 || (!_project.PodcastKaraoke && !_project.Tracks.Any(t => t.Kind != TrackKind.Audio && !t.Hidden && t.Clips.Count > 0)))
        {
            PreviewImage.Source = null;
            PreviewHint.Visibility = Visibility.Visible;
            PreviewHint.Text = _project.Duration <= 0 ? "Die Timeline ist leer." : "Audio-Vorschau · Leertaste drücken";
            PreviewRing.IsActive = false;
            return;
        }
        PreviewHint.Visibility = Visibility.Collapsed;
        PreviewRing.IsActive = true;
        try
        {
            var snapshot = _project.DeepClone();
            double t = Math.Min(Timeline.Playhead, Math.Max(0, _project.Duration - 0.01));
            double scale = PreviewScale;
            var file = await Task.Run(() => RenderGraphBuilder.RenderFrameAsync(snapshot, t, scale, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || file == null) return;
            PreviewPlayer.Visibility = Visibility.Collapsed;
            PreviewImage.Source = await Ui.LoadImageFreshAsync(file);
            try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch { }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            PreviewHint.Visibility = Visibility.Visible;
            var line = ex.Message.Split('\n').LastOrDefault(l => l.Trim().Length > 0) ?? ex.GetType().Name;
            PreviewHint.Text = "Vorschau nicht möglich: " + line;
            Log(ex);
        }
        finally
        {
            if (ReferenceEquals(cts, _frameCts)) PreviewRing.IsActive = false;
        }
    }

    private static void Log(Exception ex)
    {
        try { File.AppendAllText(Path.Combine(AppPaths.DataRoot, "error.log"), $"[{DateTime.Now:u}] {ex}\n\n"); } catch { }
    }

    private void PrevFrame_Click(object sender, RoutedEventArgs e) => StepFrame(-1);
    private void NextFrame_Click(object sender, RoutedEventArgs e) => StepFrame(1);

    private void StepFrame(int dir)
    {
        StopPlayback();
        Timeline.Playhead = Math.Max(0, Timeline.Playhead + dir / _project.Fps);
        Timeline.EnsurePlayheadVisible();
        UpdateTime();
        RequestFrame();
    }

    private async void Play_Click(object sender, RoutedEventArgs e) => await TogglePlayAsync();

    private (double End, Guid? Track, Guid? Clip)? _listen;

    private async Task TogglePlayAsync()
    {
        if (_playing) { StopPlayback(); RequestFrame(); return; }
        double from = Timeline.Playhead >= _project.Duration - 0.05 ? 0 : Timeline.Playhead;
        await PlayPreviewAsync(from);
    }

    private async Task PlayPreviewAsync(double from)
    {
        double length = Math.Min(30, (_listen?.End ?? _project.Duration) - from);
        if (length <= 0.015) return;
        _playing = true;
        PlayIcon.Glyph = "";
        PreviewRing.IsActive = true;
        PreviewHint.Visibility = Visibility.Collapsed;
        _playCts?.Dispose();
        _playCts = new CancellationTokenSource();
        var token = _playCts.Token;
        try
        {
            var snapshot = _project.DeepClone();
            if (_listen?.Track != null || _listenSpeaker != null)
            {
                foreach (var track in snapshot.Tracks)
                {
                    track.Muted = _listen?.Track is Guid id && track.Id != id;
                    if (!track.Muted)
                        foreach (var clip in track.Clips)
                        {
                            if (_listen?.Clip is Guid clipId) clip.MuteAudio = clip.Id != clipId;
                            if (_listenSpeaker != null)
                                clip.MuteAudio |= (clip.SpeakerOverride ?? snapshot.FindMedia(clip.MediaId)?.Speaker ?? track.Name) != _listenSpeaker;
                        }
                }
            }
            var scale = Math.Min(PreviewScale, 540.0 / Math.Max(1, _project.Height));
            var file = await Task.Run(() => RenderGraphBuilder.RenderPreviewAsync(snapshot, from, length, scale, null, token), token);
            if (!_playing || token.IsCancellationRequested) { DeletePreview(file); return; }
            _previewFile = file;
            _mediaPlayer ??= new MediaPlayer();
            _previewSource = MediaSource.CreateFromUri(new Uri(file));
            _mediaPlayer.Source = _previewSource;
            bool audioOnly = Path.GetExtension(file) == ".wav";
            PreviewPlayer.SetMediaPlayer(_mediaPlayer);
            PreviewPlayer.Visibility = audioOnly ? Visibility.Collapsed : Visibility.Visible;
            if (audioOnly)
            {
                PreviewHint.Visibility = Visibility.Visible;
                PreviewHint.Text = "Audio-Vorschau läuft";
            }
            _playStart = from;
            _playLength = length;
            _mediaPlayer.Play();
            _playTimer.Start();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) { StopPlayback(); Ui.Error("Wiedergabe", ex); } }
        finally { if (!token.IsCancellationRequested) PreviewRing.IsActive = false; }
    }

    private void PlayTimer_Tick(object? sender, object e)
    {
        if (_mediaPlayer == null || !_playing) return;
        var session = _mediaPlayer.PlaybackSession;
        double pos = session.Position.TotalSeconds;
        Timeline.Playhead = _playStart + pos;
        Timeline.EnsurePlayheadVisible();
        UpdateTime();
        FollowTranscript(Timeline.Playhead);
        if (pos >= _playLength - 0.05 || session.PlaybackState == MediaPlaybackState.Paused && pos > 0.2)
        {
            // Nächsten Abschnitt rendern, falls noch Material folgt
            double next = _playStart + _playLength;
            var listen = _listen;
            var speaker = _listenSpeaker;
            StopPlayback();
            if (next < (listen?.End ?? _project.Duration) - 0.02)
            {
                _listen = listen;
                _listenSpeaker = speaker;
                Timeline.Playhead = next;
                _ = PlayPreviewAsync(next);
            }
            else RequestFrame();
        }
    }

    private void StopPlayback()
    {
        _listen = null;
        _listenSpeaker = null;
        _playCts?.Cancel();
        _playTimer.Stop();
        if (_mediaPlayer != null)
        {
            try { _mediaPlayer.Pause(); _mediaPlayer.Source = null; } catch { }
        }
        _previewSource?.Dispose();
        _previewSource = null;
        DeletePreview(_previewFile);
        _previewFile = null;
        PreviewRing.IsActive = false;
        _playing = false;
        PlayIcon.Glyph = "";
        PreviewPlayer.Visibility = Visibility.Collapsed;
    }

    private static void DeletePreview(string? file)
    {
        if (file != null) { try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (IOException) { } }
    }

    // ================================================================== Projekt

    internal void OpenManaged(PodcastProject project, PodcastProjects store)
    {
        if (ReferenceEquals(_project, project.Timeline) && _loadedModified == project.Modified) return;
        StopPlayback();
        _frameCts?.Cancel();
        _mediaLoad?.Cancel();
        _mediaLoad?.Dispose();
        _mediaLoad = new CancellationTokenSource();
        _podcast = project;
        _store = store;
        _project = project.Timeline;
        _loadedModified = project.Modified;
        _undo.Clear();
        _redo.Clear();
        _mediaCache.Clear();
        _dirty = false;
        Timeline.Project = _project;
        // Dort weitermachen, wo zuletzt geschnitten wurde.
        Timeline.Playhead = Math.Clamp(project.EditorPlayhead, 0, Math.Max(0, _project.Duration));
        ProjectNameText.Text = project.Name;
        SetOverview(true);
        RefreshTranscriptPane();
        if (project.EditorZoom > 0) Timeline.PixelsPerSecond = project.EditorZoom;
        else Timeline.ResetZoom();
        if (project.EditorPlayhead > 0) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Timeline.EnsurePlayheadVisible());
        RebuildMediaList();
        BuildInspector();
        UpdateTime();
        UpdateUndoUi();
        RequestFrame();
        _ = LoadPreviewsAsync(_project, _project.Media.ToArray());
    }

    private void SaveProject_Click(object sender, RoutedEventArgs e)
    {
        if (FlushManagedProject()) Ui.Success("Gespeichert", _podcast?.Name ?? "Podcast");
    }

    internal bool FlushManagedProject()
    {
        if (_podcast == null || _store == null) return true;
        try
        {
            _podcast.Timeline = _project;
            _podcast.EditorPlayhead = Timeline.Playhead;
            _podcast.EditorZoom = Timeline.PixelsPerSecond;
            _store.Save(_podcast);
            _loadedModified = _podcast.Modified;
            _dirty = false;
            ProjectNameText.Text = _podcast.Name;
            return true;
        }
        catch (Exception ex)
        {
            _dirty = true;
            ProjectNameText.Text = _podcast.Name + " •";
            App.MainWindow?.ShowError("Projekt speichern", ex.Message);
            return false;
        }
    }

    // ================================================================== Eingabe

    private void Page_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Busy) return;
        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot);
        if (focused is TextBox or NumberBox or AutoSuggestBox or ComboBox or PasswordBox) return;
        bool ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool handled = true;
        switch (e.Key)
        {
            case VirtualKey.Space: _ = TogglePlayAsync(); break;
            case VirtualKey.S when !ctrl: SplitAtPlayhead(); break;
            case VirtualKey.S when ctrl: SaveProject_Click(this, new RoutedEventArgs()); break;
            case VirtualKey.Delete: _ = DeleteSelectedAsync(shift); break;
            case VirtualKey.Z when ctrl: Undo(); break;
            case VirtualKey.Y when ctrl: Redo(); break;
            case VirtualKey.D when ctrl: Duplicate_Click(this, new RoutedEventArgs()); break;
            case VirtualKey.I when ctrl: Import_Click(this, new RoutedEventArgs()); break;
            case VirtualKey.E when ctrl: Export_Click(this, new RoutedEventArgs()); break;
            case VirtualKey.T when !ctrl: AddText_Click(this, new RoutedEventArgs()); break;
            case VirtualKey.M when !ctrl: AddChapterAtPlayhead(); break;
            case VirtualKey.Left: StepFrame(shift ? -(int)Math.Round(_project.Fps) : -1); break;
            case VirtualKey.Right: StepFrame(shift ? (int)Math.Round(_project.Fps) : 1); break;
            case VirtualKey.Home: StopPlayback(); Timeline.Playhead = 0; Timeline.EnsurePlayheadVisible(); UpdateTime(); RequestFrame(); break;
            case VirtualKey.End: StopPlayback(); Timeline.Playhead = _project.Duration; Timeline.EnsurePlayheadVisible(); UpdateTime(); RequestFrame(); break;
            default: handled = false; break;
        }
        e.Handled = handled;
    }

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Importieren";
        }
    }

    private async void Page_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        var files = items.OfType<Windows.Storage.StorageFile>().Select(f => f.Path).ToList();
        if (files.Count > 0) await ImportFilesAsync(files);
    }
}

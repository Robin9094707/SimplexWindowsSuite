using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;
using SimplexSuite.Services;

namespace SimplexSuite.Pages;

public sealed partial class StudioPage : Page, IDisposable
{
    private static readonly string[] MediaExtensions =
        { ".mkv", ".mp4", ".mov", ".webm", ".avi", ".ts", ".wav", ".mp3", ".flac", ".m4a", ".aac", ".opus", ".ogg" };

    internal PodcastProjects Store { get; } = new();
    internal PodcastProject? Project { get; private set; }
    private PodcastPreferences _settings = new();
    private IReadOnlyList<StudioDevice> _microphones = Array.Empty<StudioDevice>();
    private IReadOnlyList<StudioDevice> _cameras = Array.Empty<StudioDevice>();
    private readonly List<MicRow> _rows = new();
    private readonly SoundPlayback _soundPlayer = new();
    private readonly List<(SoundPad Sound, string File, double At)> _soundEvents = new();
    private readonly Dictionary<string, string> _takeSounds = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(85) };
    private GlobalHotkeys? _keys;
    private PodcastCapture? _capture;
    private CancellationTokenSource? _work;
    private bool _form;
    private bool _started;
    private bool _stopping;
    private bool _cameraScan;
    private double _takeBase;
    private DateTime _nextDeviceCheck;
    internal bool Recording => _capture != null;
    internal bool Busy => _work != null || _stopping;

    private sealed record MicRow(ComboBox Device, TextBox Name, ProgressBar Meter, ToggleButtonAdapter Mute,
        TextBlock State, Border Card, TextBlock Identity);

    public StudioPage()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Tick();
        Loaded += async (_, _) =>
        {
            if (_started) { RefreshProjectList(); return; }
            _started = true;
            _form = true;
            try { _settings = Store.LoadPreferences(); }
            catch (Exception ex) { Ui.Error("Studio-Einstellungen", ex); }
            if (_settings.Hosts.Count == 0) _settings.Hosts.Add(new HostProfile());
            _settings.HostId = _settings.ActiveHost.Id;
            ClarityBox.IsChecked = _settings.VoiceClarity;
            BleedBox.IsChecked = _settings.ReduceBleed;
            MonitorBox.IsChecked = _settings.PlaySoundsLive;
            QualityBox.SelectedIndex = _settings.HighQuality ? 1 : 0;
            ShowPodcastKind();
            ShowRecordingOptions();
            _form = false;
            ShowProfiles();
            if (_settings.LastProject is Guid id)
            {
                try { Project = Store.Load(id); }
                catch (Exception ex) { App.MainWindow?.ShowError("Letztes Projekt", ex.Message); }
            }
            RefreshProjectList();
            await RecoverAfterCrashAsync();
            PodcastBackupService.RunDailyIfDue(Store);
            _keys = new GlobalHotkeys(App.MainWindow!.Hwnd, OnHotkey);
            ApplyHotkeys();
            BuildSounds();
            _timer.Start();
            RefreshMicrophones();
            await RefreshCamerasAsync();
        };
    }

    private void StudioViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = Math.Max(0, Math.Min(1440, e.NewSize.Width - 16));
        StudioContent.Width = width;
        RecordingToolbar.Width = LivePanel.Width = TranscriptionCard.Width = Math.Max(0, width - 40);
        bool stacked = width < 890;
        CameraColumn.Width = stacked || Recording || _stopping ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
        Grid.SetColumn(CameraCard, stacked ? 0 : 1);
        Grid.SetRow(CameraCard, stacked ? 1 : 0);
    }

    internal async Task<string> CheckViewportAsync()
    {
        for (int i = 0; i < 30 && StudioViewport.ActualWidth <= 0; i++) await Task.Delay(100);
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(100);
            double available = StudioViewport.ActualWidth;
            var content = StudioContent.TransformToVisual(StudioViewport).TransformPoint(new Windows.Foundation.Point());
            double expected = Math.Max(0, Math.Min(1440, available - 16));
            if (available > 0 && Math.Abs(StudioContent.ActualWidth - expected) < 2
                && content.X >= -1 && content.X + StudioContent.ActualWidth <= available + 1)
                return $"viewport={available:0}, content={StudioContent.ActualWidth:0}, left={content.X:0}";
        }
        throw new InvalidOperationException($"Aufnahmeinhalt passt nicht ins Fenster ({StudioContent.ActualWidth:0}/{StudioViewport.ActualWidth:0}).");
    }

    internal void ApplyStudioAccent()
    {
        var brush = Ui.StudioAccentBrush;
        if (brush == null)
        {
            RecordButton.ClearValue(Control.BackgroundProperty);
            RecordButton.ClearValue(Control.ForegroundProperty);
        }
        else
        {
            RecordButton.Background = brush;
            RecordButton.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
        }
    }

    private void Tick()
    {
        if (_capture is { } take && !_stopping)
        {
            TickLiveSpeech(take.Elapsed);
            TickDisk(take);
            if (DateTime.UtcNow >= _nextJournal) WriteJournal(take);
            ClockText.Text = TimeFormat.Format(_takeBase + take.Elapsed, false);
            var active = new List<string>();
            for (int i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                var slot = _settings.ActiveHost.Mics[i];
                row.Meter.Value = take.Peak(i) * 100;
                bool speaking = !row.Mute.Value && !take.Missing(i) && take.IsSpeaking(i);
                int clips = take.Clips(i);
                string state = take.Missing(i) ? "Getrennt" : row.Mute.Value ? "Stumm"
                    : slot.DeviceId == null ? "Ohne Gerät" : row.Meter.Value >= 98 ? "Übersteuert"
                    : speaking ? "Spricht" : clips > 0 ? "Übersteuert war" : "Bereit";
                ToolTipService.SetToolTip(row.State, clips > 0 ? $"{clips} Samples übersteuert – Gain etwas verringern." : null);
                row.Card.Background = speaking ? _speakingBrush ??= new Microsoft.UI.Xaml.Media.SolidColorBrush(
                        Windows.UI.Color.FromArgb(0x30, Ui.AccentColor.R, Ui.AccentColor.G, Ui.AccentColor.B))
                    : Ui.ThemeBrush("SubtleFillColorSecondaryBrush");
                if (row.State.Text != state)
                {
                    row.State.Text = state;
                    row.Card.BorderBrush = Ui.ThemeBrush(state is "Übersteuert" or "Übersteuert war" ? "SystemFillColorCautionBrush"
                        : speaking ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush");
                    row.State.Foreground = state is "Spricht" or "Übersteuert" or "Übersteuert war" ? row.Card.BorderBrush
                        : Ui.ThemeBrush("TextFillColorSecondaryBrush");
                }
                if (speaking) active.Add(row.Identity.Text);
            }
            SpeakingNow.Text = active.Count == 0 ? "Sprechpause" : string.Join(" · ", active);
            TickStage(take);
            StatusText.Text = RecordingStatus(take);
            if (take.CameraFailed) DevicesText.Text = "Eine Kamera hat die Aufnahme unterbrochen.";
        }
        else if (_stage != null) TickStage(null);
        if (_capture == null && !Busy && DateTime.UtcNow >= _nextDeviceCheck)
        {
            _nextDeviceCheck = DateTime.UtcNow.AddSeconds(3);
            RefreshMicrophones();
        }
    }

    private void RefreshMicrophones()
    {
        try
        {
            var devices = PodcastCapture.Microphones();
            if (_rows.Count == 0 || !devices.SequenceEqual(_microphones))
            {
                _microphones = devices;
                BuildMicRows();
            }
            DevicesText.Text = $"{devices.Count} Mikrofone · {_cameras.Count} Kameras erkannt";
        }
        catch (Exception ex) { DevicesText.Text = "Mikrofone konnten nicht gelesen werden: " + ex.Message; }
    }

    private async Task RefreshCamerasAsync()
    {
        if (_cameraScan || Recording) return;
        _cameraScan = true;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            _cameras = await PodcastCapture.CamerasAsync(timeout.Token);
            DevicesText.Text = $"{_microphones.Count} Mikrofone · {_cameras.Count} Kameras erkannt";
        }
        catch (Exception ex) { DevicesText.Text = "Kameras konnten nicht gelesen werden: " + ex.Message; }
        finally
        {
            _cameraScan = false;
            _form = true;
            FillDevices(CameraOneBox, _cameras, _settings.Camera1, "Keine Kamera");
            FillDevices(CameraTwoBox, _cameras, _settings.Camera2, "Keine Kamera");
            _form = false;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshMicrophones();
        await RefreshCamerasAsync();
    }

    private static void FillDevices(ComboBox box, IReadOnlyList<StudioDevice> list, string? selected, string empty)
    {
        box.Items.Clear();
        box.Items.Add(new StudioDevice("", empty));
        foreach (var device in list) box.Items.Add(device);
        var match = box.Items.OfType<StudioDevice>().FirstOrDefault(d => d.Id == selected);
        if (match == null && !string.IsNullOrEmpty(selected))
        {
            match = new StudioDevice(selected, "Gespeichertes Gerät", false);
            box.Items.Add(match);
        }
        box.SelectedItem = match ?? box.Items[0];
    }

    private void BuildMicRows()
    {
        _form = true;
        _rows.Clear();
        MicRows.Children.Clear();
        var profile = _settings.ActiveHost;
        for (int i = 0; i < profile.Mics.Count; i++)
        {
            int index = i;
            var slot = profile.Mics[i];
            var device = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 };
            AutomationProperties.SetName(device, $"Mikrofon {i + 1} auswählen");
            FillDevices(device, _microphones, slot.DeviceId, "Kein Mikrofon");
            var name = new TextBox { Text = slot.Name, PlaceholderText = "Sprechername", MaxLength = 70, MinWidth = 0 };
            AutomationProperties.SetName(name, $"Sprechername für Mikrofon {i + 1}");
            var meter = new ProgressBar { Maximum = 100, IsIndeterminate = false, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(meter, $"Pegel Mikrofon {i + 1}");
            var mute = new ToggleButtonAdapter(slot.Muted);
            var state = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, MinWidth = 94, TextAlignment = TextAlignment.Right };
            var identity = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Visibility = Visibility.Collapsed };
            device.SelectionChanged += (_, _) =>
            {
                if (_form || Recording) return;
                var choice = (device.SelectedItem as StudioDevice)?.Id;
                if (string.IsNullOrEmpty(choice)) choice = null;
                if (choice != null && profile.Mics.Where((_, j) => j != index).Any(s => s.DeviceId == choice))
                {
                    _form = true;
                    FillDevices(device, _microphones, slot.DeviceId, "Kein Mikrofon");
                    _form = false;
                    App.MainWindow?.ShowError("Mikrofon belegt", "Wähle für jede Spur ein eigenes Mikrofon aus.");
                    return;
                }
                slot.DeviceId = choice;
                SavePreferences();
            };
            name.LostFocus += (_, _) =>
            {
                var edited = name.Text.Trim();
                if (edited.Length == 0) edited = $"Mikrofon {index + 1}";
                if (slot.Name == edited) return;
                slot.Name = name.Text = edited;
                SavePreferences();
            };
            mute.Changed += (_, _) =>
            {
                slot.Muted = mute.Value;
                _capture?.Mute(index, mute.Value);
                SavePreferences();
            };

            var grid = new Grid { ColumnSpacing = 8, RowSpacing = 5 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(name, 1);
            Grid.SetColumnSpan(identity, 2);
            Grid.SetColumn(mute.Button, 2);
            Grid.SetRow(meter, 1);
            Grid.SetColumnSpan(meter, 2);
            Grid.SetRow(state, 1);
            Grid.SetColumn(state, 2);
            grid.Children.Add(identity);
            grid.Children.Add(device);
            grid.Children.Add(name);
            grid.Children.Add(mute.Button);
            grid.Children.Add(meter);
            grid.Children.Add(state);
            var card = new Border { Child = grid, Padding = new Thickness(9, 5, 9, 5), CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1), BorderBrush = Ui.ThemeBrush("CardStrokeColorDefaultBrush"),
                Background = Ui.ThemeBrush("SubtleFillColorSecondaryBrush"),
                BackgroundTransition = new Microsoft.UI.Xaml.BrushTransition { Duration = TimeSpan.FromMilliseconds(180) } };
            MicRows.Children.Add(card);
            _rows.Add(new MicRow(device, name, meter, mute, state, card, identity));
        }
        _form = false;
    }

    private sealed class ToggleButtonAdapter
    {
        public Microsoft.UI.Xaml.Controls.Primitives.ToggleButton Button { get; } = new() { Content = "Stumm" };
        public bool Value => Button.IsChecked == true;
        public event RoutedEventHandler Changed
        {
            add => Button.Click += value;
            remove => Button.Click -= value;
        }
        public ToggleButtonAdapter(bool initial) => Button.IsChecked = initial;
    }

    private void ShowProfiles()
    {
        _form = true;
        ProfileBox.ItemsSource = _settings.Hosts.ToArray();
        ProfileBox.SelectedItem = _settings.ActiveHost;
        _form = false;
        BuildMicRows();
    }

    private void Profile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_form || !_started || Recording || ProfileBox.SelectedItem is not HostProfile profile) return;
        _settings.HostId = profile.Id;
        SavePreferences();
        BuildMicRows();
    }

    private void ShowPodcastKind()
    {
        bool video = _settings.IsVideoPodcast;
        bool old = _form;
        _form = true;
        PodcastKindBox.SelectedIndex = video ? 1 : 0;
        _form = old;
        VideoOptions.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        PodcastKindHint.Text = video
            ? "Mikrofone und Kameras werden zusammen aufgenommen. Im Editor bekommt jede Kamera ihre eigene Videospur."
            : "Es werden nur die Mikrofone aufgenommen – jede Stimme auf eigener Spur. Kameras kannst du jederzeit dazuschalten.";
    }

    private void PodcastKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_form || !_started || Recording || PodcastKindBox.SelectedIndex < 0) return;
        _settings.VideoPodcast = PodcastKindBox.SelectedIndex == 1;
        SavePreferences();
        ShowPodcastKind();
    }

    private void Cameras_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_form || !_started || Recording) return;
        string? Read(ComboBox box) => (box.SelectedItem as StudioDevice)?.Id is { Length: > 0 } id ? id : null;
        var c1 = Read(CameraOneBox);
        var c2 = Read(CameraTwoBox);
        if (c1 != null && c1 == c2)
        {
            _form = true;
            FillDevices(CameraOneBox, _cameras, _settings.Camera1, "Keine Kamera");
            FillDevices(CameraTwoBox, _cameras, _settings.Camera2, "Keine Kamera");
            _form = false;
            App.MainWindow?.ShowError("Kamera belegt", "Wähle zwei verschiedene Kameras aus.");
            return;
        }
        _settings.Camera1 = c1;
        _settings.Camera2 = c2;
        SavePreferences();
    }

    private void Options_Changed(object sender, RoutedEventArgs e)
    {
        if (_form || !_started) return;
        _settings.HighQuality = QualityBox.SelectedIndex == 1;
        _settings.VoiceClarity = ClarityBox.IsChecked == true;
        _settings.ReduceBleed = BleedBox.IsChecked == true;
        _settings.PlaySoundsLive = MonitorBox.IsChecked == true;
        ReadRecordingOptions();
        SavePreferences();
    }

    internal PodcastPreferences Preferences => _settings;
    internal void SaveStudioPreferences() => SavePreferences();

    private void SavePreferences()
    {
        try { Store.SavePreferences(_settings); }
        catch (Exception ex) { App.MainWindow?.ShowError("Studio-Einstellungen speichern", ex.Message); }
    }

    /// <summary>Nach einer Wiederherstellung das aktive Projekt frisch von der Platte laden.</summary>
    internal void ReloadAfterRestore()
    {
        if (Project is { } current)
        {
            try { Project = Store.Load(current.Id); }
            catch { Project = null; }
        }
        RefreshProjectList();
        UpdateControls();
    }

    private void RefreshProjectList()
    {
        _heroKey = null;
        _form = true;
        try
        {
            BuildProjectRows();
        }
        catch (Exception ex) { Ui.Error("Projektliste laden", ex); }
        finally { _form = false; }
        UpdateControls();
        if (!Recording && !_stopping) ShowSavedLiveSpeech();
    }

    private void Project_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_form || Recording || Busy || ProjectBox.SelectedItem is not ListViewItem { Tag: PodcastProjectInfo selection }) return;
        try { OpenProject(selection.Id); }
        catch (Exception ex) { Ui.Error("Podcast öffnen", ex); RefreshProjectList(); }
    }

    /// <summary>Neue Folge anlegen – im gewählten Projekt, mit der nächsten freien Folgennummer.</summary>
    internal async Task<bool> CreateAsync(Guid? inShow = null)
    {
        var shows = _settings.Shows.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(f => new ProjectFilter(f.Id, f.Name))
            .Append(new ProjectFilter(null, "Ohne Projekt")).ToArray();
        var preselect = inShow ?? SelectedShow;
        var showBox = new ComboBox { Header = "Projekt", ItemsSource = shows, HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedItem = shows.FirstOrDefault(f => f.Show == ValidShow(preselect)) ?? (shows.Length > 1 ? shows[0] : shows[^1]) };
        var number = new NumberBox { Header = "Folge Nr.", Minimum = 0, Maximum = 9999, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var name = new TextBox { Header = "Titel der Folge", PlaceholderText = "z. B. Urlaub, Pannen und Pläne" };
        void Suggest()
        {
            var target = (showBox.SelectedItem as ProjectFilter)?.Show;
            var numbers = Store.List().Where(e => e.ShowId == target).Select(e => e.EpisodeNumber ?? 0).ToArray();
            number.Value = numbers.Length == 0 ? 1 : numbers.Max() + 1;
        }
        showBox.SelectionChanged += (_, _) => Suggest();
        Suggest();
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        Grid.SetColumn(number, 1);
        row.Children.Add(showBox);
        row.Children.Add(number);
        var dialog = new ContentDialog
        {
            Title = "Neue Folge",
            Content = new StackPanel { Spacing = 12, Width = 420, Children = { row, name,
                new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
                    Text = shows.Length == 1 ? "Tipp: Lege mit „Neues Projekt“ deine Sendung an – Cover, Metadaten und Jingles gelten dann für jede Folge."
                        : "Cover, Metadaten und Intro/Outro kommen automatisch aus dem Projekt." } } },
            PrimaryButtonText = "Anlegen", CloseButtonText = "Abbrechen", DefaultButton = ContentDialogButton.Primary,
        };
        name.Loaded += (_, _) => name.Focus(FocusState.Programmatic);
        if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return false;
        var show = (showBox.SelectedItem as ProjectFilter)?.Show;
        int? episodeNumber = double.IsNaN(number.Value) || number.Value <= 0 ? null : (int)number.Value;
        string title = name.Text.Trim();
        if (title.Length == 0) title = episodeNumber is { } n ? $"Folge {n}" : $"Folge vom {DateTime.Now:dd.MM.yyyy}";
        var created = new PodcastProject
        {
            Name = title, Host = _settings.ActiveHost.Name, ShowId = show, SortIndex = NextSortIndex(show),
            Episode = new EpisodeMetadata { Title = title, Episode = episodeNumber },
            LiveTranscriptMode = DefaultLiveMode(), FinalTranscriptProvider = "off",
        };
        Store.Save(created);
        Project = created;
        _settings.LastProject = created.Id;
        SavePreferences();
        RefreshProjectList();
        FolderBox.SelectedItem = FolderBox.Items.OfType<ProjectFilter>().FirstOrDefault(f => !f.All && f.Show == show && (show != null || f.Name == "Ohne Projekt"));
        ShowSavedLiveSpeech();
        return true;
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        try { await CreateAsync(); }
        catch (Exception ex) { Ui.Error("Podcast anlegen", ex); }
    }

    internal async Task RenameProjectAsync(Guid id)
    {
        var project = Project?.Id == id ? Project : Store.Load(id);
        string? name = (await Ui.InputAsync("Folge umbenennen", "Titel der Folge", project.Name))?.Trim();
        if (string.IsNullOrEmpty(name) || name == project.Name) return;
        string previous = project.Name;
        try
        {
            project.Name = name;
            Store.Save(project);
            RefreshProjectList();
        }
        catch (Exception ex) { project.Name = previous; Ui.Error("Podcast umbenennen", ex); }
    }

    internal async Task DeleteProjectAsync(Guid id)
    {
        var project = Project?.Id == id ? Project : Store.Load(id);
        if (!await Ui.ConfirmWithWordAsync("Folge löschen?",
                $"„{project.Name}“ wird zusammen mit Aufnahmen und Schnitt in „Gelöschte Projekte“ im Datenordner verschoben. Von dort kannst du sie notfalls zurückholen.",
                "löschen", "Folge löschen")) return;
        try
        {
            await DeleteEpisodeFilesAsync(project.Id);
            RefreshProjectList();
        }
        catch (Exception ex) { Ui.Error("Folge löschen", ex); }
    }

    private Task DeleteEpisodeFilesAsync(Guid id)
    {
        Store.Delete(id);
        if (Project?.Id == id)
        {
            App.MainWindow?.ReleaseEditor();
            Project = null;
            _settings.LastProject = null;
            SavePreferences();
        }
        return Task.CompletedTask;
    }

    private void Folder_Click(object sender, RoutedEventArgs e) => OpenProjectDirectory();

    internal void OpenProjectDirectory()
    {
        var folder = Project == null ? Store.Root : Store.ProjectDirectory(Project.Id);
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    private void UpdateControls()
    {
        bool recording = Recording;
        bool busy = Busy;
        ProjectCard.Visibility = ProfileControls.Visibility = CameraCard.Visibility = ClarityBox.Visibility = BleedBox.Visibility =
            RecordingOptions.Visibility = recording || _stopping ? Visibility.Collapsed : Visibility.Visible;
        EditorButton.Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
        MarkerButton.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        if (!recording) MarkerLabel.Text = "Kapitelmarke";
        SoundcheckButton.IsEnabled = MicAssistantButton.IsEnabled = BitDepthBox.IsEnabled = CountdownBox.IsEnabled = !recording && !busy && !_checkingLevels;
        if (recording || _stopping) CameraColumn.Width = new GridLength(0);
        else CameraColumn.Width = StudioContent.Width < 890 ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
        ActiveEpisodeTitle.Text = Project?.Name ?? "Aufnahmestudio";
        ProjectControls.IsHitTestVisible = !recording && !busy;
        ProjectBox.IsEnabled = !recording && !busy;
        CameraPanel.IsHitTestVisible = !recording && !busy;
        foreach (var item in CameraPanel.Children.OfType<Control>().Concat(VideoOptions.Children.OfType<Control>())) item.IsEnabled = !recording && !busy;
        foreach (var box in ProjectControls.Children.OfType<CommandBar>())
            box.IsEnabled = !recording && !busy;
        ProfileBox.IsEnabled = ProfileButton.IsEnabled = !recording && !busy;
        ClarityBox.IsEnabled = BleedBox.IsEnabled = !recording && !busy;
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            row.Device.IsEnabled = row.Name.IsEnabled = !recording && !busy;
            row.Device.Visibility = row.Name.Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
            row.Identity.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
            var slot = _settings.ActiveHost.Mics[i];
            var device = (row.Device.SelectedItem as StudioDevice)?.Name ?? "Kein Mikrofon";
            row.Identity.Text = $"{i + 1} · {slot.Name}  |  {device}";
            row.Mute.Button.IsEnabled = !busy;
            if (!recording)
            {
                row.Meter.Value = 0;
                row.State.Text = "";
                row.Card.BorderBrush = Ui.ThemeBrush("CardStrokeColorDefaultBrush");
                row.Card.Background = Ui.ThemeBrush("SubtleFillColorSecondaryBrush");
            }
        }
        _stage?.SetRecording(recording);
        EditorButton.IsEnabled = Project != null && !recording && !busy;
        SpeechSettings.IsEnabled = Project != null && !recording && !busy;
        UpdateHero();
        ProjectDetails.Text = Project is { } project
            ? $"{project.Host}  ·  {TimeFormat.Format(project.Timeline.Duration, false)}  ·  {project.Timeline.Tracks.Sum(t => t.Clips.Count)} Clips  ·  Bearbeitet {project.Modified.ToLocalTime():dd.MM.yyyy HH:mm}"
            : "Wähle eine Folge oder lege eine neue an.";
        RecordButton.IsEnabled = !busy && !_checkingLevels;
        RecordLabel.Text = recording ? "Aufnahme stoppen" : Project?.Timeline.Duration > 0 ? "Aufnahme fortsetzen" : "Aufnahme starten";
        if (!recording && !busy)
        {
            SpeakingNow.Text = "Mikrofonpegel während der Aufnahme";
            ClockText.Text = TimeFormat.Format(Project?.Timeline.Duration ?? 0, false);
            StatusText.Text = Project == null ? "Lege ein Projekt an oder starte direkt mit einer Aufnahme."
                : Project.Timeline.Duration > 0 ? "Neue Aufnahmen werden am Ende der Folge angehängt." : "Die erste Aufnahme beginnt bei 00:00.";
        }
        App.MainWindow?.SetStudioNavigationEnabled(!recording && !busy);
    }

    private void Editor_Click(object sender, RoutedEventArgs e) => App.MainWindow?.Navigate("editor");

    private async void Record_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        if (_countdown != null) { _countdown.Cancel(); return; }
        if (Recording) { await FinishRecordingAsync(); return; }
        try
        {
            if (Project == null && !await CreateAsync()) return;
            foreach (var (slot, i) in _settings.ActiveHost.Mics.Select((s, i) => (s, i)))
            {
                var name = _rows[i].Name.Text.Trim();
                if (name.Length > 0) slot.Name = name;
            }
            SavePreferences();
            var selected = (_settings.IsVideoPodcast ? new[] { _settings.Camera1, _settings.Camera2 } : new string?[] { null, null })
                .Select(id => _cameras.FirstOrDefault(c => c.Id == id)).ToArray();
            if (_settings.ActiveHost.Mics.All(m => m.DeviceId == null) && selected.All(c => c == null))
                throw new InvalidOperationException(_settings.IsVideoPodcast
                    ? "Wähle mindestens ein Mikrofon oder eine angeschlossene Kamera."
                    : "Wähle mindestens ein Mikrofon aus.");
            if (_settings.IsVideoPodcast && selected.All(c => c == null)
                && !await Ui.ConfirmAsync("Keine Kamera gewählt", "Für den Videopodcast ist keine angeschlossene Kamera ausgewählt. Nur den Ton aufnehmen?", "Nur Ton aufnehmen"))
                return;
            if (!await CountdownAsync()) return;
            if (Recording || Busy || Project == null) return;
            _takeBase = PodcastJingles.ContentEnd(Project.Timeline);
            _takeMarkers.Clear();
            _diskText = "";
            _diskWarned = false;
            _nextDiskCheck = DateTime.MinValue;
            _soundEvents.Clear();
            _takeSounds.Clear();
            var take = new PodcastCapture();
            BeginLiveSpeech(Project);
            try
            {
                PodcastCapture.KeepAwake(true);
                var microphones = _settings.ActiveHost.Mics.Select((mic, i) => new MicrophoneSlot
                {
                    Name = mic.Name, DeviceId = mic.DeviceId, Muted = mic.Muted,
                    ExcludeFromTranscription = Project.ExcludedTranscriptSlots.Contains(i),
                }).ToArray();
                take.Start(Store, Project.Id, microphones, selected, _settings.HighQuality, _liveSpeech, bitDepth: BitDepth);
            }
            catch
            {
                PodcastCapture.KeepAwake(false);
                await StopLiveSpeechAsync(complete: false);
                throw;
            }
            _capture = take;
            WriteJournal(take);
            UpdateControls();
            StudioViewport.ChangeView(null, 0, null, true);
            StatusText.Text = RecordingStatus(take);
        }
        catch (Exception ex) { Ui.Error("Aufnahme starten", ex); }
    }

    internal async Task<bool> FinishRecordingAsync()
    {
        if (_capture == null || Project == null || _stopping) return false;
        _stopping = true;
        var take = _capture;
        UpdateControls();
        StatusText.Text = "Aufnahme wird gespeichert …";
        WorkBar.Visibility = Visibility.Visible;
        var project = Project;
        var previous = project.Timeline.DeepClone();
        try
        {
            var captures = await take.StopAsync();
            _capture = null;
            PodcastCapture.KeepAwake(false);
            if (captures.Count == 0 && _soundEvents.Count == 0)
                throw new InvalidOperationException("Es wurden keine Aufnahmedaten gespeichert." + Environment.NewLine + string.Join(Environment.NewLine, take.Errors));
            if ((previous.Duration <= 0 || !previous.Media.Any(m => m.HasVideo)) && captures.FirstOrDefault(c => c.Info.HasVideo) is { } picture)
            {
                project.Timeline.Width = _settings.HighQuality ? 1920 : 1280;
                project.Timeline.Height = _settings.HighQuality ? 1080 : 720;
                project.Timeline.Fps = picture.Info.Fps > 0 ? picture.Info.Fps : 24;
            }
            var mics = new List<IsolationInput>();
            foreach (var item in captures)
            {
                var kind = item.Info.HasVideo ? TrackKind.Video : TrackKind.Audio;
                var track = project.TrackFor(item.Key, item.Name, kind);
                var clip = project.AddMedia(track, item.Path, item.Name, item.Info, _takeBase + item.Offset,
                    item.Voice ? item.Name : null, take.Id, item.Voice && _settings.VoiceClarity);
                if (item.Voice) mics.Add(new IsolationInput(project.Timeline.FindMedia(clip.MediaId)!, item.Offset));
            }
            foreach (var (effect, file, at) in _soundEvents)
                project.AddMedia(project.TrackFor("sounds", "Soundeffekte", TrackKind.Audio), file, effect.Name,
                    new MediaInfo { HasAudio = true, Kind = MediaKind.Audio, Duration = effect.Duration }, _takeBase + at);
            StoreTakeMarkers(project);
            // Intro/Outro des Projekts automatisch (neu) setzen – das Outro wandert ans Ende der neuen Aufnahme.
            if (_settings.ShowFor(project.ShowId)?.Jingles is { AutoApply: true } jingles && jingles.HasAny)
            {
                try { PodcastJingles.Apply(project, jingles); }
                catch (Exception ex) { App.MainWindow?.ShowError("Jingles", ex.Message); }
            }
            var devices = _microphones.ToDictionary(m => m.Id, m => m.Name);
            var recording = new PodcastRecording(take.Id, captures.Select(c => c.Offset + c.Info.Duration).DefaultIfEmpty(0).Max(),
                captures.Where(c => c.Voice).Select(c => new RecordingMicrophone(c.Name, c.Key[4..],
                    devices.GetValueOrDefault(c.Key[4..], c.Name), c.Info.Duration)).ToArray());
            if (recording.Seconds > 0) project.Recordings.Add(recording);
            try { Store.Save(project); }
            catch { project.Recordings.Remove(recording); project.Timeline = previous; throw; }
            RecordingJournal.Delete(Store.ProjectDirectory(project.Id));
            if (_settings.ReduceBleed && mics.Count > 1)
            {
                StatusText.Text = "Übersprechen wird reduziert …";
                try
                {
                    await Task.Run(() => MicrophoneIsolation.ProcessAsync(Store, project.Id, mics));
                    Store.Save(project);
                }
                catch (Exception ex) { App.MainWindow?.ShowError("Mikrofone entkoppeln", ex.Message); }
            }
            await StopLiveSpeechAsync(complete: true);
            if (_liveLines.Count > 0)
                project.LastLiveTranscript = string.IsNullOrWhiteSpace(project.LastLiveTranscript) ? LiveTranscriptText()
                    : project.LastLiveTranscript + Environment.NewLine + LiveTranscriptText();
            Store.Save(project);
            if (project.EffectiveFinalProvider != "off" && mics.Count > 0)
            {
                var excluded = _settings.ActiveHost.Mics.Where((_, i) => project.ExcludedTranscriptSlots.Contains(i))
                    .Select(m => "mic:" + m.DeviceId).ToHashSet();
                var enabled = mics.Where(m => !captures.Any(c => c.Path == m.Media.Path && excluded.Contains(c.Key))).ToArray();
                if (enabled.Length > 0) await TranscribeFinalTakeAsync(project, enabled);
            }
            RefreshProjectList();
            PodcastBackupService.AfterRecording(Store, project.Id, recording.Seconds);
            if (take.Errors.Count > 0) App.MainWindow?.ShowError("Aufnahme mit Gerätehinweisen gespeichert", string.Join(" · ", take.Errors));
            else Ui.Success("Aufnahme gespeichert", $"{captures.Count} Aufnahmespuren im Projekt „{project.Name}“.");
            return true;
        }
        catch (Exception ex) { Ui.Error("Aufnahme speichern", ex); return false; }
        finally
        {
            await StopLiveSpeechAsync(complete: false);
            _stopping = false;
            _capture = null;
            PodcastCapture.KeepAwake(false);
            WorkBar.Visibility = Visibility.Collapsed;
            UpdateControls();
            ShowSavedLiveSpeech();
            RefreshMicrophones();
        }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var file = await Ui.PickOpenFileAsync(MediaExtensions);
        if (file != null) await ImportAsync(file);
    }

    internal async Task ImportAsync(string file, bool? video = null)
    {
        if (Recording || Busy) return;
        try
        {
            if (Project == null && !await CreateAsync()) return;
            if (video == null)
            {
                var includeVideo = new CheckBox { Content = "Video als eigene Spur übernehmen", IsChecked = true };
                var dialog = new ContentDialog
                {
                    Title = "Aufnahme importieren",
                    Content = new StackPanel
                    {
                        Spacing = 12, Children =
                        {
                            new TextBlock { Text = "Alle vorhandenen Audiospuren werden einzeln übernommen.", TextWrapping = TextWrapping.Wrap },
                            includeVideo,
                        },
                    },
                    PrimaryButtonText = "Importieren", CloseButtonText = "Abbrechen",
                };
                if (await Ui.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
                video = includeVideo.IsChecked == true;
            }
            var project = Project!;
            await RunWorkAsync("OBS-Aufnahme wird importiert …", async ct =>
            {
                var addition = await PodcastMedia.ImportAsync(Store, project.Id, file, project.Timeline.Duration, video.Value, ct);
                var earlier = project.Timeline.DeepClone();
                try
                {
                    if (!project.Timeline.Media.Any(m => m.HasVideo) && addition.Media.FirstOrDefault(m => m.HasVideo) is { } first)
                    {
                        project.Timeline.Width = first.Width + first.Width % 2;
                        project.Timeline.Height = first.Height + first.Height % 2;
                        if (first.Fps > 0) project.Timeline.Fps = first.Fps;
                    }
                    project.Timeline.Media.AddRange(addition.Media);
                    foreach (var track in addition.Tracks)
                        project.TrackFor(track.PodcastKey!, track.Name, track.Kind).Clips.AddRange(track.Clips);
                    Store.Save(project);
                }
                catch { project.Timeline = earlier; throw; }
                RefreshProjectList();
                Ui.Success("Aufnahme importiert", $"{addition.Tracks.Count} separate Spuren sind im Schnitt verfügbar.");
            });
        }
        catch (Exception ex) { Ui.Error("Aufnahme importieren", ex); }
    }

    private async Task RunWorkAsync(string title, Func<CancellationToken, Task> work)
    {
        if (Busy || Recording) return;
        using var cts = _work = new CancellationTokenSource();
        UpdateControls();
        StatusText.Text = title;
        WorkBar.Visibility = CancelWork.Visibility = Visibility.Visible;
        try { await work(cts.Token); }
        catch (Exception ex) { Ui.Error(title.TrimEnd('…'), ex); }
        finally
        {
            _work = null;
            WorkBar.Visibility = CancelWork.Visibility = Visibility.Collapsed;
            UpdateControls();
        }
    }

    private void CancelWork_Click(object sender, RoutedEventArgs e)
    {
        _work?.Cancel();
        _finalSpeech?.Cancel();
    }

    private void BuildSounds()
    {
        SoundGrid.Children.Clear();
        SoundGrid.ColumnDefinitions.Clear();
        SoundGrid.RowDefinitions.Clear();
        for (int i = 0; i < 2; i++) SoundGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 4; i++) SoundGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 1; i <= 8; i++)
        {
            int slot = i;
            var pad = _settings.Sounds.FirstOrDefault(s => s.Slot == slot);
            var button = new Button { Content = pad?.Name ?? $"Sound {i}", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = pad != null };
            AutomationProperties.SetName(button, pad == null ? $"Sound {i} unbelegt" : $"{pad.Name} abspielen");
            button.Click += (_, _) => TriggerSound(slot);
            var edit = new Button { Content = "Zuweisen" };
            edit.Click += (_, _) => _ = AssignSoundAsync(slot);
            var row = new Grid { ColumnSpacing = 5 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(button);
            Grid.SetColumn(edit, 1);
            row.Children.Add(edit);
            Grid.SetRow(row, (i - 1) / 2);
            Grid.SetColumn(row, (i - 1) % 2);
            SoundGrid.Children.Add(row);
        }
    }

    private async Task AssignSoundAsync(int slot)
    {
        if (Recording || Busy) return;
        try
        {
            var old = _settings.Sounds.FirstOrDefault(p => p.Slot == slot);
            if (old != null)
            {
                var dialog = new ContentDialog
                {
                    Title = old.Name, PrimaryButtonText = "Ersetzen", SecondaryButtonText = "Entfernen", CloseButtonText = "Abbrechen",
                };
                var choice = await Ui.ShowDialogAsync(dialog);
                if (choice == ContentDialogResult.Secondary)
                {
                    if (!await Ui.ConfirmAsync("Sound-Zuweisung entfernen?", $"„{old.Name}“ wird vom Soundboard entfernt.", "Entfernen")) return;
                    _settings.Sounds.Remove(old);
                    SavePreferences();
                    BuildSounds();
                    return;
                }
                if (choice != ContentDialogResult.Primary) return;
            }

            await ImportSoundAsync(slot);
        }
        catch (Exception ex) { Ui.Error("Sound zuweisen", ex); }
    }

    /// <summary>Datei wählen und als Sound auf einen Platz legen – ohne Rückfrage-Dialog (auch aus dem Kürzel-Editor nutzbar).</summary>
    internal async Task ImportSoundAsync(int slot)
    {
        if (Recording || Busy) return;
        try
        {
            var path = await Ui.PickOpenFileAsync(MediaExtensions);
            if (path == null) return;
            await RunWorkAsync("Sound wird vorbereitet …", async ct =>
            {
                var info = await MediaProbe.ProbeAsync(path, ct);
                if (!info.HasAudio || info.Duration <= 0 || info.Duration > 600)
                    throw new InvalidDataException("Wähle eine Audiodatei mit bis zu zehn Minuten Dauer.");
                var copy = Path.Combine(Store.EffectsDirectory, Guid.NewGuid().ToString("N") + ".wav");
                try
                {
                    await PodcastMedia.RunAsync(new[] { "-i", path, "-map", "0:a:0", "-vn", "-ar", "48000", "-ac", "2",
                        "-c:a", "pcm_s16le", copy }, ct);
                    var probe = await MediaProbe.ProbeAsync(copy, ct);
                    _settings.Sounds.RemoveAll(s => s.Slot == slot);
                    _settings.Sounds.Add(new SoundPad { Name = Path.GetFileNameWithoutExtension(path), Slot = slot, File = copy, Duration = probe.Duration });
                    SavePreferences();
                    BuildSounds();
                }
                catch { File.Delete(copy); throw; }
            });
        }
        catch (Exception ex) { Ui.Error("Sound zuweisen", ex); }
    }

    private void TriggerSound(int slot)
    {
        if (!_started || Busy) return;
        var sound = _settings.Sounds.FirstOrDefault(s => s.Slot == slot);
        if (sound == null) return;
        try
        {
            if (_capture is { } take && Project != null)
            {
                double at = take.Elapsed;
                if (!_takeSounds.TryGetValue(sound.File, out string? copy))
                {
                    copy = Store.NewMedia(Project.Id, ".wav");
                    File.Copy(sound.File, copy);
                    _takeSounds[sound.File] = copy;
                }
                _soundEvents.Add((sound, copy, at));
                if (!_settings.PlaySoundsLive) return;
            }
            _soundPlayer.Play(sound.File);
        }
        catch (Exception ex) { App.MainWindow?.ShowError("Sound abspielen", ex.Message); }
    }

    public void Dispose()
    {
        _work?.Cancel();
        _timer.Stop();
        _keys?.Dispose();
        _soundPlayer.Dispose();
    }
}

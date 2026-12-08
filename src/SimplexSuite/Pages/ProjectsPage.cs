using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SimplexSuite.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Video;
using SimplexSuite.Services;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace SimplexSuite.Pages;

/// <summary>
/// Projekte (Sendungen) mit ihren Folgen: Cover-Karten, Suche, Sortierung, eigene Reihenfolge und ein Player mit Audiokurve.
/// </summary>
public sealed class ProjectsPage : Page, IDisposable
{
    private readonly AutoSuggestBox _search = new() { PlaceholderText = "Folgen, Sprecher oder Titel suchen …", QueryIcon = new SymbolIcon(Symbol.Find), MinWidth = 260 };
    private readonly BreadcrumbBar _breadcrumb = new();
    private readonly ComboBox _sort = new() { MinWidth = 190 };
    private readonly Button _showActions = new() { Visibility = Visibility.Collapsed };
    /// <summary>null = Übersicht aller Projekte, sonst das geöffnete Projekt (Guid.Empty = Folgen ohne Projekt).</summary>
    private Guid? _openShow;
    private static readonly (string Id, string Label)[] SortOptions =
    {
        ("number", "Folgennummer"), ("manual", "Eigene Reihenfolge"), ("modified", "Zuletzt bearbeitet"), ("name", "Name"), ("length", "Länge"),
    };
    private readonly TextBlock _stats = new() { FontSize = 13 };
    private readonly GridView _grid = new() { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = false, Padding = new Thickness(0, 4, 0, 24) };
    private readonly TextBlock _empty = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 24, 4, 0), Visibility = Visibility.Collapsed };
    private readonly ProgressRing _loading = new() { IsActive = true, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40, 0, 0) };
    private readonly ScrollViewer _detail = new() { Padding = new Thickness(18, 16, 18, 16) };
    private readonly Dictionary<Guid, TextBlock> _progressBadges = new();
    private readonly DispatcherTimer _playTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly WaveformView _wave = new() { Height = 84 };
    private readonly TextBlock _playTime = new() { FontFamily = new FontFamily("Consolas"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _play = new() { MinWidth = 44, MinHeight = 40 };
    private readonly TextBlock _playerHint = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<string, float[]> _peakCache = new();
    private IReadOnlyList<PodcastProjectInfo> _all = Array.Empty<PodcastProjectInfo>();
    private PodcastProjectInfo? _selected;
    private MediaPlayer? _player;
    private string? _playerFile;
    private CancellationTokenSource? _detailLoad;
    private bool _form;

    private static StudioPage Studio => App.MainWindow!.Studio;
    private static PodcastProjects Store => Studio.Store;

    public ProjectsPage()
    {
        var secondary = Ui.ThemeBrush("TextFillColorSecondaryBrush");
        _stats.Foreground = _playerHint.Foreground = _empty.Foreground = secondary;

        var title = new TextBlock { Text = "Projekte & Folgen", Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] };
        var create = new Button { Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            Content = IconText("", "Neue Folge") };
        create.Click += async (_, _) => await CreateAsync();
        var createShow = new Button { Content = IconText("", "Neues Projekt") };
        ToolTipService.SetToolTip(createShow, "Ein Projekt ist deine Sendung, z. B. „Lass mal quatschen Podcast“. Darin liegen die Folgen.");
        createShow.Click += async (_, _) =>
        {
            try
            {
                if (await Studio.EditShowAsync(null) is { } show) { _openShow = show.Id; await ReloadAsync(); }
            }
            catch (Exception ex) { Ui.Error("Projekt anlegen", ex); }
        };
        var refresh = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
        ToolTipService.SetToolTip(refresh, "Neu laden");
        refresh.Click += async (_, _) => await ReloadAsync();
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var headerText = new StackPanel { Spacing = 2, Children = { title, _stats } };
        var headerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { refresh, createShow, create } };
        Grid.SetColumn(headerButtons, 1);
        header.Children.Add(headerText);
        header.Children.Add(headerButtons);

        _search.TextChanged += (_, args) => { if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) Fill(); };
        _search.QuerySubmitted += (_, _) => Fill();
        foreach (var (_, label) in SortOptions) _sort.Items.Add(label);
        _sort.SelectedIndex = 0;
        _sort.SelectionChanged += (_, _) => { if (!_form) SortChanged(); };
        _breadcrumb.ItemClicked += (_, args) =>
        {
            if (args.Index == 0 && _openShow != null) { _openShow = null; _selected = null; ShowNothingSelected(); Fill(); }
        };
        _showActions.Content = IconText("", "Projekt");
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _search, _sort, _showActions } };

        _grid.ItemsPanel = (ItemsPanelTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            "<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ItemsWrapGrid Orientation='Horizontal' MaximumRowsOrColumns='-1' /></ItemsPanelTemplate>");
        _grid.SelectionChanged += (_, _) =>
        {
            switch ((_grid.SelectedItem as GridViewItem)?.Tag)
            {
                case PodcastProjectInfo info: ShowDetail(info); break;
                case ShowCard card: ShowShowDetail(card); break;
            }
        };
        _grid.DoubleTapped += (_, _) =>
        {
            switch ((_grid.SelectedItem as GridViewItem)?.Tag)
            {
                case PodcastProjectInfo info: Open(info.Id, "editor"); break;
                case ShowCard card: OpenShow(card.Id); break;
            }
        };

        var listArea = new Grid();
        listArea.Children.Add(_grid);
        listArea.Children.Add(_empty);
        listArea.Children.Add(_loading);

        var left = new Grid { RowSpacing = 12, Padding = new Thickness(24, 16, 12, 0) };
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(_breadcrumb, 1);
        Grid.SetRow(filters, 2);
        Grid.SetRow(listArea, 3);
        left.Children.Add(header);
        left.Children.Add(_breadcrumb);
        left.Children.Add(filters);
        left.Children.Add(listArea);

        var detailCard = new Border
        {
            Margin = new Thickness(0, 16, 16, 16), CornerRadius = new CornerRadius(8),
            Background = Ui.ThemeBrush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Ui.ThemeBrush("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1),
            Child = _detail,
        };
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400) });
        Grid.SetColumn(detailCard, 1);
        root.Children.Add(left);
        root.Children.Add(detailCard);
        Content = root;
        ShowNothingSelected();

        _play.Content = new FontIcon { Glyph = "", FontSize = 16 };
        _play.Click += (_, _) => TogglePlay();
        _wave.SeekRequested += fraction =>
        {
            if (_player?.PlaybackSession is { } session && session.NaturalDuration > TimeSpan.Zero)
                session.Position = TimeSpan.FromSeconds(session.NaturalDuration.TotalSeconds * fraction);
            _wave.Position = fraction;
        };
        _playTimer.Tick += (_, _) => UpdatePlayer();

        Loaded += async (_, _) =>
        {
            TranscriptionJobs.Changed += UpdateProgressBadges;
            TranscriptionJobs.TranscriptApplied += OnTranscriptApplied;
            await ReloadAsync();
        };
        Unloaded += (_, _) =>
        {
            TranscriptionJobs.Changed -= UpdateProgressBadges;
            TranscriptionJobs.TranscriptApplied -= OnTranscriptApplied;
            StopPlayer();
        };
    }

    public void Dispose()
    {
        StopPlayer();
        _detailLoad?.Cancel();
    }

    private async void OnTranscriptApplied(Guid project) => await ReloadAsync();

    // ------------------------------------------------------------------ Liste

    /// <summary>Projektkarte in der Übersicht (Guid.Empty = Folgen ohne Projekt).</summary>
    private sealed record ShowCard(Guid Id, string Name, string? Cover, int Episodes, double Duration, DateTimeOffset? Modified, PodcastShow? Show);

    internal async Task ReloadAsync()
    {
        _loading.Visibility = Visibility.Visible;
        try { _all = await Task.Run(() => Store.List()); }
        catch (Exception ex) { Ui.Error("Projekte laden", ex); _all = Array.Empty<PodcastProjectInfo>(); }
        finally { _loading.Visibility = Visibility.Collapsed; }
        if (_openShow is Guid open && open != Guid.Empty && Studio.Preferences.ShowFor(open) == null) _openShow = null;

        double total = _all.Sum(p => p.Duration);
        int transcribed = _all.Count(p => p.Transcribed);
        int shows = Studio.Preferences.Shows.Count;
        _stats.Text = _all.Count == 0 && shows == 0 ? "Noch keine Projekte"
            : $"{shows} {(shows == 1 ? "Projekt" : "Projekte")} · {_all.Count} {(_all.Count == 1 ? "Folge" : "Folgen")} · {Hours(total)} Material · {transcribed} transkribiert · {_all.Count(p => p.LastExport != null)} exportiert";
        Fill();
    }

    /// <summary>Öffnet ein Projekt und zeigt dessen Folgen.</summary>
    internal void OpenShow(Guid id)
    {
        _openShow = id;
        _selected = null;
        _search.Text = "";
        ShowNothingSelected();
        Fill();
    }

    private PodcastShow? OpenShowModel => _openShow is Guid id && id != Guid.Empty ? Studio.Preferences.ShowFor(id) : null;

    private void SortChanged()
    {
        // Die gewählte Sortierung merkt sich das Projekt.
        if (OpenShowModel is { } show && _sort.SelectedIndex is >= 0 and < 4 && show.EpisodeOrder != SortOptions[_sort.SelectedIndex].Id)
        {
            show.EpisodeOrder = SortOptions[_sort.SelectedIndex].Id;
            Studio.SaveStudioPreferences();
        }
        Fill();
    }

    private void Fill()
    {
        var query = _search.Text.Trim();
        var known = Studio.Preferences.Shows.Select(f => f.Id).ToHashSet();
        _grid.Items.Clear();
        _progressBadges.Clear();

        // Brotkrumen und Projektaktionen
        _form = true;
        _breadcrumb.ItemsSource = _openShow == null ? new[] { "Alle Projekte" }
            : new[] { "Alle Projekte", OpenShowModel?.Name ?? "Ohne Projekt" };
        if (OpenShowModel is { } current)
            _sort.SelectedIndex = Math.Max(0, Array.FindIndex(SortOptions, o => o.Id == current.EpisodeOrder));
        _form = false;
        _sort.Visibility = _openShow != null || query.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _showActions.Visibility = OpenShowModel != null ? Visibility.Visible : Visibility.Collapsed;
        if (OpenShowModel is { } model) _showActions.Flyout = ShowMenu(model);

        if (_openShow == null && query.Length == 0)
        {
            foreach (var card in ShowCards(known))
            {
                var item = new GridViewItem { Tag = card, Content = ShowCardView(card), Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(0) };
                if (card.Show != null) item.ContextFlyout = ShowMenu(card.Show);
                _grid.Items.Add(item);
            }
            _empty.Text = "Noch keine Projekte. Lege oben rechts ein Projekt an, z. B. „Lass mal quatschen Podcast“, und nimm darin deine Folgen auf.";
            _empty.Visibility = _grid.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        IEnumerable<PodcastProjectInfo> items = _all;
        if (_openShow is Guid showId && query.Length == 0)
            items = showId == Guid.Empty ? items.Where(p => p.ShowId == null || !known.Contains(p.ShowId.Value)) : items.Where(p => p.ShowId == showId);
        if (query.Length > 0)
            items = items.Where(p => Matches(p.Name) || Matches(p.Host) || Matches(p.EpisodeTitle) || p.Speakers.Any(Matches)
                || Matches(Studio.Preferences.ShowFor(p.ShowId)?.Name));
        string order = SortOptions[Math.Max(0, _sort.SelectedIndex)].Id;
        items = order == "length" ? items.OrderByDescending(p => p.Duration) : StudioPage.OrderEpisodes(items, order);
        foreach (var info in items)
        {
            var item = new GridViewItem { Tag = info, Content = Card(info), Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(0) };
            item.ContextFlyout = Menu(info);
            _grid.Items.Add(item);
            if (info.Id == (_selected?.Id ?? Studio.Project?.Id)) _grid.SelectedItem = item;
        }
        _empty.Text = query.Length > 0 ? "Keine Folge passt zur Suche."
            : "In diesem Projekt gibt es noch keine Folgen. Lege oben rechts eine neue Folge an.";
        _empty.Visibility = _grid.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgressBadges();

        bool Matches(string? text) => !string.IsNullOrEmpty(text) && text.Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    private IEnumerable<ShowCard> ShowCards(HashSet<Guid> known)
    {
        foreach (var show in Studio.Preferences.Shows.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var episodes = _all.Where(e => e.ShowId == show.Id).ToArray();
            yield return new ShowCard(show.Id, show.Name, ExistingCover(show.CoverPath ?? show.Template.CoverPath), episodes.Length, episodes.Sum(e => e.Duration),
                episodes.Length == 0 ? null : episodes.Max(e => e.Modified), show);
        }
        var loose = _all.Where(e => e.ShowId == null || !known.Contains(e.ShowId.Value)).ToArray();
        if (loose.Length > 0)
            yield return new ShowCard(Guid.Empty, "Ohne Projekt", null, loose.Length, loose.Sum(e => e.Duration), loose.Max(e => e.Modified), null);
    }

    private static string? ExistingCover(string? path) => path != null && File.Exists(path) ? path : null;

    /// <summary>Cover der Folge – ohne eigenes Cover das des Projekts.</summary>
    private static string? CoverFor(PodcastProjectInfo info) =>
        info.CoverPath ?? (Studio.Preferences.ShowFor(info.ShowId) is { } show ? ExistingCover(show.CoverPath ?? show.Template.CoverPath) : null);

    private FrameworkElement ShowCardView(ShowCard card)
    {
        const double width = 232;
        var cover = CoverView(card.Name, card.Cover, width, width, card.Id == Guid.Empty ? "" : "");
        var title = new TextBlock { Text = card.Name, FontWeight = FontWeights.SemiBold, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis };
        var meta = new TextBlock
        {
            Text = $"{card.Episodes} {(card.Episodes == 1 ? "Folge" : "Folgen")}" + (card.Duration > 0 ? $" · {Hours(card.Duration)}" : "")
                + (card.Modified is { } modified ? $" · {modified.ToLocalTime():dd.MM.yyyy}" : ""),
            FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (card.Show?.Jingles.HasAny == true) badges.Children.Add(Badge("Intro/Outro", "AccentFillColorDefaultBrush"));
        var text = new StackPanel { Spacing = 4, Padding = new Thickness(12, 10, 12, 12), Children = { title, meta, badges } };
        return new StackPanel { Width = width, Children = { cover, text } };
    }

    private FrameworkElement Card(PodcastProjectInfo info)
    {
        const double width = 232;
        var cover = CoverView(info.Name, CoverFor(info), width, 132, "");
        var title = new TextBlock
        {
            Text = info.EpisodeNumber is { } n ? $"{n}. {info.Name}" : info.Name, FontWeight = FontWeights.SemiBold, FontSize = 15,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, TextWrapping = TextWrapping.Wrap,
        };
        var meta = new TextBlock
        {
            Text = $"{info.Modified.ToLocalTime():dd.MM.yyyy} · {(info.Duration > 0 ? TimeFormat.Format(info.Duration, false) : "leer")}"
                + (info.Takes > 0 ? $" · {info.Takes} {(info.Takes == 1 ? "Aufnahme" : "Aufnahmen")}" : ""),
            FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis,
        };
        string? showName = _openShow == null ? Studio.Preferences.ShowFor(info.ShowId)?.Name : null;
        var people = new TextBlock
        {
            Text = (showName != null ? showName + " · " : "") + (info.Speakers.Count > 0 ? "🎙 " + string.Join(", ", info.Speakers) : string.IsNullOrWhiteSpace(info.Host) ? "" : "🎙 " + info.Host),
            FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (info.RecordingInterrupted) badges.Children.Add(Badge("Wird gerettet", "SystemFillColorCautionBrush"));
        if (info.Transcribed) badges.Children.Add(Badge("Transkript", "SystemFillColorSuccessBrush"));
        if (info.HasSummary) badges.Children.Add(Badge("Notizen", "AccentFillColorDefaultBrush"));
        if (info.HasVideo) badges.Children.Add(Badge("Video", "SystemFillColorAttentionBrush"));
        if (info.LastExport != null) badges.Children.Add(Badge("Exportiert", "SystemFillColorNeutralBrush"));
        var progress = new TextBlock { FontSize = 12, Foreground = Ui.ThemeBrush("AccentTextFillColorPrimaryBrush"), Visibility = Visibility.Collapsed };
        _progressBadges[info.Id] = progress;
        var text = new StackPanel { Spacing = 4, Padding = new Thickness(12, 10, 12, 12), Children = { title, meta, people, badges, progress } };
        return new StackPanel { Width = width, Children = { cover, text } };
    }

    private static FrameworkElement CoverView(string name, string? coverPath, double width, double height, string glyph)
    {
        if (coverPath != null)
        {
            return new Border
            {
                Width = width, Height = height, CornerRadius = new CornerRadius(8, 8, 0, 0),
                Background = new ImageBrush
                {
                    Stretch = Stretch.UniformToFill,
                    ImageSource = new BitmapImage(new Uri(coverPath)) { DecodePixelWidth = (int)(width * 2), CreateOptions = BitmapCreateOptions.IgnoreImageCache },
                },
            };
        }
        // Ohne Cover: Farbverlauf aus dem Namen mit Initialen.
        int hash = name.Aggregate(17, (h, c) => h * 31 + c);
        var palette = new[] { (0x5B, 0x5F, 0xC7), (0x0F, 0x76, 0x6E), (0xB4, 0x53, 0x09), (0x9D, 0x17, 0x4D), (0x1D, 0x4E, 0xD8), (0x6D, 0x28, 0xD9), (0x04, 0x78, 0x57) };
        var (r, g, b) = palette[Math.Abs(hash % palette.Length)];
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        brush.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, (byte)r, (byte)g, (byte)b), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, (byte)(r / 2), (byte)(g / 2), (byte)(b / 2)), Offset = 1 });
        var initials = string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));
        return new Border
        {
            Width = width, Height = height, CornerRadius = new CornerRadius(8, 8, 0, 0), Background = brush,
            Child = new Grid
            {
                Children =
                {
                    new TextBlock { Text = initials, FontSize = 40, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Colors.White),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.92 },
                    new FontIcon { Glyph = glyph, FontSize = 16, Foreground = new SolidColorBrush(Colors.White), Opacity = 0.7,
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10) },
                },
            },
        };
    }

    private static Border Badge(string text, string brush) => new()
    {
        CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 3), Background = Ui.ThemeBrush(brush),
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Ui.ThemeBrush("TextOnAccentFillColorPrimaryBrush") },
    };

    private void UpdateProgressBadges()
    {
        foreach (var (id, block) in _progressBadges)
        {
            var job = TranscriptionJobs.All.FirstOrDefault(j => j.ProjectId == id && j.IsActive);
            block.Visibility = job == null ? Visibility.Collapsed : Visibility.Visible;
            if (job != null)
                block.Text = job.State == TranscriptionJobState.Waiting ? "✍ Transkription wartet …"
                    : $"✍ Transkribiere … {job.Tracker?.Fraction ?? 0:P0} · {RemainingText(job)}";
        }
    }

    private static string RemainingText(TranscriptionJob job) =>
        Core.Transcription.TranscriptionTracker.FormatRemaining(job.Tracker?.Remaining);

    // ------------------------------------------------------------------ Details

    private void ShowNothingSelected()
    {
        _detail.Content = new StackPanel
        {
            Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 80, 0, 0),
            Children =
            {
                new FontIcon { Glyph = "", FontSize = 40, Foreground = Ui.ThemeBrush("TextFillColorTertiaryBrush") },
                new TextBlock { Text = "Wähle ein Projekt oder eine Folge", HorizontalAlignment = HorizontalAlignment.Center, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] },
                new TextBlock { Text = "Hier siehst du Cover, Sprecher und Status, kannst die Folge anhören und direkt schneiden oder exportieren.",
                    TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush") },
            },
        };
    }

    private void ShowDetail(PodcastProjectInfo info)
    {
        if (_selected?.Id != info.Id) StopPlayer();
        _selected = info;
        _detailLoad?.Cancel();
        _detailLoad = new CancellationTokenSource();
        var cover = CoverView(info.Name, CoverFor(info), 362, 362, "\uE720");
        if (cover is Border b) b.CornerRadius = new CornerRadius(8);

        var title = new TextBlock { Text = info.Name, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
        var sub = new TextBlock
        {
            Text = string.Join(" · ", new[]
            {
                info.EpisodeNumber is { } n ? $"Folge {n}" : null,
                info.Duration > 0 ? TimeFormat.Format(info.Duration, false) : "noch keine Aufnahme",
                $"bearbeitet {info.Modified.ToLocalTime():dd.MM.yyyy HH:mm}",
            }.Where(s => s != null)),
            FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"), TextWrapping = TextWrapping.Wrap,
        };
        var facts = new StackPanel { Spacing = 4 };
        void Fact(string glyph, string text)
        {
            facts.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new FontIcon { Glyph = glyph, FontSize = 13, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush") },
                    new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 } },
            });
        }
        if (info.Speakers.Count > 0) Fact("", string.Join(", ", info.Speakers));
        Fact("", info.Takes == 0 ? "Keine Aufnahmen" : $"{info.Takes} {(info.Takes == 1 ? "Aufnahme" : "Aufnahmen")} · {info.Clips} Clips");
        Fact("", info.Transcribed ? "Transkript vorhanden" : "Noch nicht transkribiert");
        if (info.LastExport != null) Fact("", "Export: " + Path.GetFileName(info.LastExport));

        // Player
        _wave.Peaks = Array.Empty<float>();
        _wave.Position = 0;
        _playTime.Text = "";
        var playerRow = new Grid { ColumnSpacing = 10 };
        playerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        playerRow.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_playTime, 1);
        Detach(_play); Detach(_playTime); Detach(_wave); Detach(_playerHint);
        playerRow.Children.Add(_play);
        playerRow.Children.Add(_playTime);
        var player = new StackPanel { Spacing = 8, Children = { _wave, playerRow, _playerHint } };
        var playerCard = new Border
        {
            Padding = new Thickness(12), CornerRadius = new CornerRadius(8), Background = Ui.ThemeBrush("LayerFillColorDefaultBrush"),
            Child = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = "Anhören", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] }, player } },
        };

        // Aktionen
        var record = ActionButton("", "Aufnehmen", () => Open(info.Id, "studio"), accent: false);
        var edit = ActionButton("", "Schneiden", () => Open(info.Id, "editor"), accent: true);
        var export = ActionButton("", "Exportieren …", () => Open(info.Id, "editor", e => e.StartExport()));
        var metadata = ActionButton("", "Metadaten & Cover …", () => Open(info.Id, "editor", e => e.StartMetadata()));
        var transcript = ActionButton("", info.Transcribed ? "Transkript ansehen …" : "Transkribieren …", () => Open(info.Id, "editor", e => e.StartTranscript()));
        var more = new Button { Content = IconText("", "Mehr"), Flyout = Menu(info), HorizontalAlignment = HorizontalAlignment.Stretch };
        var actions = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        void Place(FrameworkElement element, int row, int column, int span = 1)
        {
            while (actions.RowDefinitions.Count <= row) actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(element, row); Grid.SetColumn(element, column); Grid.SetColumnSpan(element, span);
            actions.Children.Add(element);
        }
        Place(edit, 0, 0); Place(record, 0, 1);
        Place(export, 1, 0); Place(metadata, 1, 1);
        Place(transcript, 2, 0); Place(more, 2, 1);
        bool locked = Studio.Recording || Studio.Busy;
        foreach (var button in actions.Children.OfType<Button>()) button.IsEnabled = !locked;

        var status = new TranscriptionStatusCard(compact: true) { ProjectFilter = () => info.Id };
        _detail.Content = new StackPanel { Spacing = 14, Children = { cover, new StackPanel { Spacing = 4, Children = { title, sub } }, facts, status, playerCard, actions } };
        _ = PreparePlayerAsync(info, _detailLoad.Token);
    }

    private static void Detach(FrameworkElement element)
    {
        if (element.Parent is Panel panel) panel.Children.Remove(element);
    }

    private static Button ActionButton(string glyph, string text, Action action, bool accent = false)
    {
        var button = new Button { Content = IconText(glyph, text), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 38 };
        if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.Click += (_, _) => action();
        return button;
    }

    private static StackPanel IconText(string glyph, string text) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = text } },
    };

    // ------------------------------------------------------------------ Player

    /// <summary>Spielt den letzten Export ab, sonst eine schnelle Hörprobe der ganzen Folge.</summary>
    private async Task PreparePlayerAsync(PodcastProjectInfo info, CancellationToken ct)
    {
        string? file = info.LastExport;
        var preview = Path.Combine(Store.ProjectDirectory(info.Id), "Hörprobe.m4a");
        if (file == null && File.Exists(preview) && File.GetLastWriteTimeUtc(preview) >= info.Modified.UtcDateTime) file = preview;
        _play.IsEnabled = true;
        if (file == null)
        {
            if (info.Duration <= 0)
            {
                _playerHint.Text = "Noch nichts zum Anhören – nimm zuerst im Studio auf.";
                _play.IsEnabled = false;
                return;
            }
            _playerHint.Text = "Drücke ▶ – die ganze Folge wird einmal als Hörprobe gemischt (dauert kurz).";
            _playerFile = null;
            return;
        }
        _playerFile = file;
        _playerHint.Text = file == preview ? "Hörprobe der aktuellen Timeline" : "Letzter Export · " + Path.GetFileName(file);
        await LoadPeaksAsync(file, ct);
    }

    private async Task LoadPeaksAsync(string file, CancellationToken ct)
    {
        try
        {
            var key = file + "|" + File.GetLastWriteTimeUtc(file).Ticks;
            if (!_peakCache.TryGetValue(key, out var peaks))
            {
                var raw = await Task.Run(() => PodcastMedia.PeaksAsync(file, ct), ct);
                peaks = Downsample(raw, 1600);
                _peakCache[key] = peaks;
            }
            if (ct.IsCancellationRequested) return;
            _wave.Peaks = peaks;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _playerHint.Text = "Audiokurve nicht lesbar: " + ex.Message; }
    }

    private static float[] Downsample(float[] peaks, int count)
    {
        if (peaks.Length <= count) return peaks;
        var result = new float[count];
        for (int i = 0; i < count; i++)
        {
            int from = (int)((long)i * peaks.Length / count), to = (int)((long)(i + 1) * peaks.Length / count);
            float max = 0;
            for (int j = from; j < to; j++) max = Math.Max(max, peaks[j]);
            result[i] = max;
        }
        return result;
    }

    private async void TogglePlay()
    {
        if (_selected == null) return;
        if (_player?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            _player.Pause();
            return;
        }
        if (_player != null) { _player.Play(); return; }
        if (_playerFile == null && !await RenderPreviewAsync(_selected)) return;
        if (_playerFile == null) return;
        _player = new MediaPlayer { AutoPlay = true, Source = MediaSource.CreateFromUri(new Uri(_playerFile)) };
        _player.PlaybackSession.PlaybackStateChanged += (_, _) => DispatcherQueue.TryEnqueue(UpdatePlayer);
        _playTimer.Start();
    }

    private async Task<bool> RenderPreviewAsync(PodcastProjectInfo info)
    {
        var token = _detailLoad?.Token ?? CancellationToken.None;
        _play.IsEnabled = false;
        _playerHint.Text = "Hörprobe wird gemischt …";
        try
        {
            var project = Studio.Project?.Id == info.Id ? Studio.Project : Store.Load(info.Id);
            var snapshot = project.Timeline.DeepClone();
            var target = Path.Combine(Store.ProjectDirectory(info.Id), "Hörprobe.m4a");
            var progress = new Progress<double>(v => _playerHint.Text = $"Hörprobe wird gemischt … {v:P0}");
            await Task.Run(() => RenderGraphBuilder.ExportAsync(snapshot,
                new ExportSettings { Container = "m4a", AudioBitrateKbps = 128, PodcastLoudness = true }, target, progress, token), token);
            if (_selected?.Id != info.Id) return false;
            _playerFile = target;
            _playerHint.Text = "Hörprobe der aktuellen Timeline";
            _ = LoadPeaksAsync(target, token);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { _playerHint.Text = "Hörprobe fehlgeschlagen: " + ex.Message; return false; }
        finally { _play.IsEnabled = true; }
    }

    private void UpdatePlayer()
    {
        if (_player?.PlaybackSession is not { } session) return;
        double total = session.NaturalDuration.TotalSeconds;
        double now = session.Position.TotalSeconds;
        if (total > 0) _wave.Position = now / total;
        _playTime.Text = total > 0 ? $"{TimeFormat.Format(now, false)} / {TimeFormat.Format(total, false)}" : "";
        bool playing = session.PlaybackState == MediaPlaybackState.Playing;
        if (_play.Content is FontIcon icon) icon.Glyph = playing ? "" : "";
    }

    private void StopPlayer()
    {
        _playTimer.Stop();
        if (_player != null)
        {
            try { _player.Pause(); _player.Dispose(); } catch { }
            _player = null;
        }
        if (_play.Content is FontIcon icon) icon.Glyph = "";
    }

    // ------------------------------------------------------------------ Aktionen

    private MenuFlyout Menu(PodcastProjectInfo info)
    {
        var menu = new MenuFlyout();
        void Add(string label, string glyph, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph } };
            item.Click += async (_, _) =>
            {
                if (Studio.Recording || Studio.Busy) return;
                try { await action(); }
                catch (Exception ex) { Ui.Error(label.TrimEnd(' ', '…'), ex); }
                await ReloadAsync();
            };
            menu.Items.Add(item);
        }
        Add("Schneiden", "", () => { Open(info.Id, "editor"); return Task.CompletedTask; });
        Add("Im Studio aufnehmen", "", () => { Open(info.Id, "studio"); return Task.CompletedTask; });
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Umbenennen …", "", () => Studio.RenameProjectAsync(info.Id));
        Add("In anderes Projekt verschieben …", "\uE8DE", () => Studio.MoveProjectAsync(info.Id));
        if (info.ShowId != null && Studio.Preferences.ShowFor(info.ShowId) != null)
        {
            Add("Nach vorne", "\uE74A", () => { Studio.MoveEpisodeInOrder(info.Id, -1); return Task.CompletedTask; });
            Add("Nach hinten", "\uE74B", () => { Studio.MoveEpisodeInOrder(info.Id, +1); return Task.CompletedTask; });
        }
        Add("Dateiordner öffnen", "", () =>
        {
            var folder = Store.ProjectDirectory(info.Id);
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            return Task.CompletedTask;
        });
        if (info.LastExport != null)
            Add("Export im Explorer zeigen", "", () =>
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{info.LastExport}\"") { UseShellExecute = true });
                return Task.CompletedTask;
            });
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Löschen …", "", async () =>
        {
            StopPlayer();
            await Studio.DeleteProjectAsync(info.Id);
            if (_selected?.Id == info.Id) { _selected = null; ShowNothingSelected(); }
        });
        return menu;
    }

    private MenuFlyout ShowMenu(PodcastShow show)
    {
        var menu = new MenuFlyout();
        void Add(string label, string glyph, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph } };
            item.Click += async (_, _) =>
            {
                if (Studio.Recording || Studio.Busy) return;
                try { await action(); }
                catch (Exception ex) { Ui.Error(label.TrimEnd(' ', '…'), ex); }
                await ReloadAsync();
            };
            menu.Items.Add(item);
        }
        Add("Folgen anzeigen", "\uE8FD", () => { OpenShow(show.Id); return Task.CompletedTask; });
        Add("Neue Folge in diesem Projekt", "\uE710", () => CreateAsync(show.Id));
        Add("Bearbeiten (Cover, Metadaten, Intro & Outro) …", "\uE70F", () => Studio.EditShowAsync(show));
        Add("Projektordner öffnen", "\uE838", () =>
        {
            Process.Start(new ProcessStartInfo(Store.ShowDirectory(show.Id)) { UseShellExecute = true });
            return Task.CompletedTask;
        });
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Projekt löschen …", "\uE74D", async () =>
        {
            StopPlayer();
            if (await Studio.DeleteShowAsync(show.Id))
            {
                if (_openShow == show.Id) _openShow = null;
                _selected = null;
                ShowNothingSelected();
            }
        });
        return menu;
    }

    /// <summary>Detailansicht eines Projekts: großes Cover, Kennzahlen, Jingles und Aktionen.</summary>
    private void ShowShowDetail(ShowCard card)
    {
        StopPlayer();
        _selected = null;
        var cover = CoverView(card.Name, card.Cover, 362, 362, "\uE720");
        if (cover is Border b) b.CornerRadius = new CornerRadius(8);
        var title = new TextBlock { Text = card.Name, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
        var sub = new TextBlock
        {
            Text = $"{card.Episodes} {(card.Episodes == 1 ? "Folge" : "Folgen")} · {Hours(card.Duration)} Material",
            FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
        };
        var panel = new StackPanel { Spacing = 14, Children = { cover, new StackPanel { Spacing = 4, Children = { title, sub } } } };
        if (card.Show is { } show)
        {
            if (!string.IsNullOrWhiteSpace(show.Description))
                panel.Children.Add(new TextBlock { Text = show.Description, TextWrapping = TextWrapping.Wrap, MaxLines = 6, TextTrimming = TextTrimming.WordEllipsis });
            string jingles = string.Join(" · ", new[]
            {
                show.Jingles.Intro is { Enabled: true } i ? "Intro: " + i.Name : null,
                show.Jingles.Outro is { Enabled: true } o ? "Outro: " + o.Name : null,
            }.Where(t => t != null));
            panel.Children.Add(new TextBlock
            {
                Text = jingles.Length > 0 ? "🎵 " + jingles + (show.Jingles.AutoApply ? " · automatisch" : " · manuell") : "Noch keine Jingles – unter „Bearbeiten“ festlegen.",
                FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
            });
            var open = ActionButton("\uE8FD", "Folgen anzeigen", () => OpenShow(show.Id), accent: true);
            var create = ActionButton("\uE710", "Neue Folge", async () => await CreateAsync(show.Id));
            var edit = ActionButton("\uE70F", "Bearbeiten …", async () =>
            {
                try { await Studio.EditShowAsync(show); await ReloadAsync(); }
                catch (Exception ex) { Ui.Error("Projekt bearbeiten", ex); }
            });
            var more = new Button { Content = IconText("\uE712", "Mehr"), Flyout = ShowMenu(show), HorizontalAlignment = HorizontalAlignment.Stretch };
            var actions = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
            actions.ColumnDefinitions.Add(new ColumnDefinition());
            actions.ColumnDefinitions.Add(new ColumnDefinition());
            actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(create, 1); Grid.SetRow(edit, 1); Grid.SetRow(more, 1); Grid.SetColumn(more, 1);
            actions.Children.Add(open); actions.Children.Add(create); actions.Children.Add(edit); actions.Children.Add(more);
            bool locked = Studio.Recording || Studio.Busy;
            foreach (var button in actions.Children.OfType<Button>()) button.IsEnabled = !locked;
            panel.Children.Add(actions);
        }
        else
        {
            panel.Children.Add(new TextBlock { Text = "Folgen, die noch keinem Projekt zugeordnet sind. Über „Mehr → In anderes Projekt verschieben“ ordnest du sie zu.",
                TextWrapping = TextWrapping.Wrap, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush") });
            panel.Children.Add(ActionButton("\uE8FD", "Folgen anzeigen", () => OpenShow(Guid.Empty), accent: true));
        }
        _detail.Content = panel;
    }

    private void Open(Guid id, string page, Action<VideoPage>? then = null)
    {
        if (Studio.Recording || Studio.Busy)
        {
            App.MainWindow?.ShowMessage("Aufnahme läuft", "Während der Aufnahme kann keine andere Folge geöffnet werden.", InfoBarSeverity.Informational);
            return;
        }
        StopPlayer();
        try
        {
            if (!Studio.OpenProject(id)) return;
            App.MainWindow?.Navigate(page);
            if (then != null && App.MainWindow?.Editor is { } editor)
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => then(editor));
        }
        catch (Exception ex) { Ui.Error("Folge öffnen", ex); }
    }

    private async Task CreateAsync(Guid? show = null)
    {
        try
        {
            show ??= _openShow is Guid open && open != Guid.Empty ? open : null;
            if (await Studio.CreateAsync(show)) App.MainWindow?.Navigate("studio");
        }
        catch (Exception ex) { Ui.Error("Neue Folge", ex); }
    }

    private static string Hours(double seconds) =>
        seconds >= 3600 ? $"{(int)(seconds / 3600)} Std. {(int)(seconds % 3600 / 60)} Min." : $"{(int)(seconds / 60)} Min.";
}

using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Controls;

/// <summary>
/// Bearbeitet MP3-/MP4-Metadaten einer Folge samt Cover. Nicht quadratische Bilder werden direkt hier
/// zugeschnitten und als 1400–3000 px großes JPEG gespeichert (Vorgabe von Apple Podcasts und Spotify).
/// </summary>
public sealed class EpisodeMetadataEditor : UserControl
{
    private readonly string _projectDirectory;
    private readonly string _showDirectory;
    private readonly string _fallbackTitle;
    private readonly TextBox _title = Field("Titel der Folge");
    private readonly NumberBox _episode = Number("Folge Nr.");
    private readonly NumberBox _season = Number("Staffel");
    private readonly TextBox _show = Field("Podcast (Album)");
    private readonly TextBox _artist = Field("Sprecher / Interpret");
    private readonly ComboBox _genre = new() { Header = "Genre", IsEditable = true, HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = new[] { "Podcast", "Gesellschaft & Kultur", "Bildung", "Comedy", "Nachrichten", "Sport", "Musik", "Technologie", "Gesundheit", "Kinder & Familie" } };
    private readonly TextBox _year = Field("Jahr");
    private readonly TextBox _description = new() { Header = "Beschreibung / Shownotes", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 84, MaxHeight = 160 };
    private readonly TextBox _copyright = Field("Copyright");
    private readonly TextBox _publisher = Field("Herausgeber");
    private readonly TextBox _website = Field("Webseite");
    private readonly CheckBox _remember = new() { Content = "Podcastname, Sprecher, Genre und Cover für alle neuen Folgen merken", IsChecked = true };
    private readonly Image _coverImage = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _coverHint = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Button _removeCover = new() { Content = "Entfernen" };
    private readonly StackPanel _form;
    private readonly StackPanel _cropPanel;
    private readonly ImageCropper _cropper = new() { AspectRatio = 1, Height = 320, CropShape = CropShape.Rectangular };
    private readonly TextBlock _previewTitle = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _previewSub = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Image _previewCover = new() { Width = 48, Height = 48, Stretch = Stretch.UniformToFill };
    private string? _cover;

    private readonly bool _showMode;

    /// <param name="showMode">Bearbeitet die Vorlage einer ganzen Sendung: ohne Folgentitel und -nummer, Cover mit vollem Pfad.</param>
    public EpisodeMetadataEditor(EpisodeMetadata episode, EpisodeMetadata? show, string projectDirectory, string showDirectory, string fallbackTitle, bool showMode = false)
    {
        _showMode = showMode;
        _projectDirectory = projectDirectory;
        _showDirectory = showDirectory;
        _fallbackTitle = fallbackTitle;
        var merged = episode.WithDefaults(show);
        _title.Text = episode.Title;
        _title.PlaceholderText = fallbackTitle;
        if (merged.Episode is { } number) _episode.Value = number;
        if (merged.Season is { } season) _season.Value = season;
        _show.Text = merged.Show;
        _artist.Text = merged.Artist;
        _genre.Text = string.IsNullOrWhiteSpace(merged.Genre) ? "Podcast" : merged.Genre;
        _year.Text = string.IsNullOrWhiteSpace(merged.Year) ? DateTime.Now.Year.ToString() : merged.Year;
        _description.Text = merged.Description;
        _copyright.Text = merged.Copyright;
        _publisher.Text = merged.Publisher;
        _website.Text = merged.Website;
        _cover = Resolve(merged.CoverPath);

        var secondary = Ui.ThemeBrush("TextFillColorSecondaryBrush");
        _coverHint.Foreground = _previewSub.Foreground = secondary;

        // --- Cover
        var coverFrame = new Border
        {
            Width = 132, Height = 132, CornerRadius = new CornerRadius(8), Child = _coverImage,
            Background = Ui.ThemeBrush("LayerFillColorDefaultBrush"),
            BorderBrush = Ui.ThemeBrush("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1),
        };
        var choose = new Button { Content = "Bild wählen …", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        choose.Click += async (_, _) => await ChooseCoverAsync();
        var recrop = new Button { Content = "Neu zuschneiden" };
        recrop.Click += async (_, _) => { if (_cover != null) await StartCropAsync(_cover); };
        _removeCover.Click += (_, _) => { _cover = null; ShowCover(); };
        var coverButtons = new StackPanel { Spacing = 8, Children = { choose, recrop, _removeCover, _coverHint } };
        var coverRow = new Grid { ColumnSpacing = 14 };
        coverRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        coverRow.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(coverButtons, 1);
        coverRow.Children.Add(coverFrame);
        coverRow.Children.Add(coverButtons);

        // --- Vorschau wie im Musikplayer
        var previewCard = new Border
        {
            Padding = new Thickness(10), CornerRadius = new CornerRadius(8),
            Background = Ui.ThemeBrush("LayerFillColorDefaultBrush"),
            Child = new Grid
            {
                ColumnSpacing = 10,
                ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() },
                Children =
                {
                    new Border { CornerRadius = new CornerRadius(4), Child = _previewCover, Background = Ui.ThemeBrush("CardStrokeColorDefaultBrush") },
                    Column(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { _previewTitle, _previewSub } }, 1),
                },
            },
        };
        ToolTipService.SetToolTip(previewCard, "So ungefähr zeigen Musikplayer und Podcast-Apps die Folge an.");

        _form = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Section("Cover"), coverRow,
                Section("Folge"), _title, Row(_episode, _season, _year),
                Section("Podcast"), Row(_show, _artist), Row(_genre, _publisher), _description, Row(_copyright, _website),
                _remember,
                Section("Vorschau"), previewCard,
            },
        };

        // --- Zuschneiden
        var apply = new Button { Content = "Zuschnitt übernehmen", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var cancel = new Button { Content = "Abbrechen" };
        apply.Click += async (_, _) => await ApplyCropAsync();
        cancel.Click += (_, _) => ShowForm();
        _cropPanel = new StackPanel
        {
            Spacing = 10, Visibility = Visibility.Collapsed,
            Children =
            {
                Section("Cover zuschneiden"),
                new TextBlock { Text = "Verschiebe und vergrößere den Rahmen. Musikplayer und Podcast-Apps zeigen das Cover quadratisch an.",
                    TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = secondary },
                _cropper,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { apply, cancel } },
            },
        };
        Content = new StackPanel { Children = { _form, _cropPanel } };
        if (showMode)
        {
            // Sendungsvorlage: folgenbezogene Felder ausblenden.
            foreach (var element in _form.Children.OfType<FrameworkElement>().ToArray())
                if (ReferenceEquals(element, _title) || element is Grid grid && grid.Children.Contains(_episode) || ReferenceEquals(element, _remember)
                    || element is TextBlock { Text: "Folge" })
                    element.Visibility = Visibility.Collapsed;
            _description.Header = "Beschreibung der Sendung";
            _remember.IsChecked = false;
        }

        foreach (var box in new[] { _title, _show, _artist }) box.TextChanged += (_, _) => UpdatePreview();
        _episode.ValueChanged += (_, _) => UpdatePreview();
        ShowCover();
        UpdatePreview();
    }

    /// <summary>Podcastname, Cover usw. für alle neuen Folgen übernehmen.</summary>
    public bool RememberForShow => _remember.IsChecked == true;

    /// <summary>Ergebnis; das Cover liegt dann als JPEG im Projektordner.</summary>
    public EpisodeMetadata Result => new()
    {
        Title = _title.Text.Trim(),
        Episode = double.IsNaN(_episode.Value) ? null : (int)_episode.Value,
        Season = double.IsNaN(_season.Value) ? null : (int)_season.Value,
        Show = _show.Text.Trim(), Artist = _artist.Text.Trim(),
        Genre = string.IsNullOrWhiteSpace(_genre.Text) ? "Podcast" : _genre.Text.Trim(),
        Year = _year.Text.Trim(), Description = _description.Text.Trim(),
        Copyright = _copyright.Text.Trim(), Publisher = _publisher.Text.Trim(), Website = _website.Text.Trim(),
        Language = "de",
        CoverPath = _cover == null ? null : _showMode ? _cover : Relative(_cover),
    };

    /// <summary>Sendungsvorlage aus den aktuellen Eingaben (ohne folgenbezogene Felder).</summary>
    public EpisodeMetadata ShowTemplate(EpisodeMetadata? previous)
    {
        var template = previous?.Clone() ?? new EpisodeMetadata();
        template.Show = _show.Text.Trim();
        template.Artist = _artist.Text.Trim();
        template.Genre = string.IsNullOrWhiteSpace(_genre.Text) ? "Podcast" : _genre.Text.Trim();
        template.Copyright = _copyright.Text.Trim();
        template.Publisher = _publisher.Text.Trim();
        template.Website = _website.Text.Trim();
        if (_cover != null)
        {
            // Eigene Kopie für die Vorlage, damit das Löschen einer Folge das Sendungscover nicht mitnimmt.
            try
            {
                Directory.CreateDirectory(_showDirectory);
                var target = Path.Combine(_showDirectory, "Sendungscover.jpg");
                if (!string.Equals(Path.GetFullPath(_cover), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                    File.Copy(_cover, target, true);
                template.CoverPath = target;
            }
            catch (IOException) { template.CoverPath = _cover; }
        }
        return template;
    }

    /// <summary>Absoluter Pfad eines gespeicherten Covers.</summary>
    public static string? ResolveCover(string? path, string projectDirectory)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var full = Path.IsPathRooted(path) ? path : Path.Combine(projectDirectory, path);
        if (File.Exists(full)) return full;
        var local = Path.Combine(projectDirectory, Path.GetFileName(path));
        return File.Exists(local) ? local : null;
    }

    private string? Resolve(string? path) => ResolveCover(path, _projectDirectory);

    private string Relative(string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(_projectDirectory).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(path) : path;

    private async Task ChooseCoverAsync()
    {
        var file = await Ui.PickOpenFileAsync(".jpg", ".jpeg", ".png", ".webp", ".bmp");
        if (file == null) return;
        await StartCropAsync(file);
    }

    private async Task StartCropAsync(string file)
    {
        try
        {
            var storage = await Windows.Storage.StorageFile.GetFileFromPathAsync(file);
            await _cropper.LoadImageFromFile(storage);
            _form.Visibility = Visibility.Collapsed;
            _cropPanel.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { Ui.Error("Bild öffnen", ex); }
    }

    private async Task ApplyCropAsync()
    {
        var temp = AppPaths.NewTempFile(".png");
        try
        {
            using (var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream())
            {
                await _cropper.SaveAsync(stream, BitmapFileFormat.Png);
                stream.Seek(0);
                await using var output = File.Create(temp);
                await stream.AsStreamForRead().CopyToAsync(output);
            }
            Directory.CreateDirectory(_projectDirectory);
            var cover = Path.Combine(_projectDirectory, $"Cover-{Guid.NewGuid():N}.jpg");
            // Apple Podcasts & Spotify: quadratisch, 1400–3000 px, JPEG in RGB.
            var result = await Ffmpeg.RunAsync(new[]
            {
                "-hide_banner", "-v", "error", "-y", "-i", temp,
                "-vf", "scale=w='if(gte(iw,1400),min(iw,3000),1400)':h=ow:flags=lanczos,format=yuvj444p",
                "-frames:v", "1", "-q:v", "2", cover,
            }, CancellationToken.None);
            if (result.ExitCode != 0 || !File.Exists(cover)) throw new FfmpegException(Ffmpeg.Tail(result.StdErr, 600));
            var old = _cover;
            _cover = cover;
            if (old != null && Path.GetFileName(old).StartsWith("Cover-", StringComparison.Ordinal)
                && string.Equals(Path.GetDirectoryName(old), _projectDirectory, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(old); } catch (IOException) { }
            }
            ShowForm();
        }
        catch (Exception ex) { Ui.Error("Cover zuschneiden", ex); }
        finally { try { File.Delete(temp); } catch (IOException) { } }
    }

    private void ShowForm()
    {
        _cropPanel.Visibility = Visibility.Collapsed;
        _form.Visibility = Visibility.Visible;
        ShowCover();
    }

    private void ShowCover()
    {
        ImageSource? source = null;
        if (_cover != null && File.Exists(_cover))
            source = new BitmapImage(new Uri(_cover)) { CreateOptions = BitmapCreateOptions.IgnoreImageCache, DecodePixelWidth = 264 };
        _coverImage.Source = _previewCover.Source = source;
        _removeCover.IsEnabled = source != null;
        _coverHint.Text = source == null
            ? "Noch kein Cover. Ohne Bild zeigen Player nur ein graues Feld an."
            : "Wird als quadratisches JPEG in MP3, M4A und MP4 eingebettet.";
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var title = string.IsNullOrWhiteSpace(_title.Text) ? _fallbackTitle : _title.Text.Trim();
        if (!double.IsNaN(_episode.Value)) title = $"{(int)_episode.Value}. {title}";
        _previewTitle.Text = title;
        _previewSub.Text = string.Join(" – ", new[] { _artist.Text.Trim(), _show.Text.Trim() }.Where(s => s.Length > 0));
    }

    private static TextBox Field(string header) => new() { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };
    private static NumberBox Number(string header) => new()
    {
        Header = header, Minimum = 0, Maximum = 9999, Value = double.NaN, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    private static TextBlock Section(string text) => new()
    {
        Text = text, Margin = new Thickness(0, 6, 0, 0), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
    };

    private static Grid Row(params FrameworkElement[] items)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        for (int i = 0; i < items.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(items[i], i);
            grid.Children.Add(items[i]);
        }
        return grid;
    }

    private static FrameworkElement Column(FrameworkElement element, int column)
    {
        Grid.SetColumn(element, column);
        return element;
    }
}

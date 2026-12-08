using System.Numerics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SimplexSuite.Core.Common;

namespace SimplexSuite.Controls;

/// <summary>
/// Einrichtungsassistent beim ersten Start: Willkommen → PC prüfen & Modelle → Mikrofone → Podcast & erste Folge → Fertig.
/// Jeder Schritt lässt sich überspringen und später in den Einstellungen nachholen.
/// </summary>
internal sealed class OnboardingView : UserControl
{
    private readonly Border _card = new() { CornerRadius = new CornerRadius(16), Padding = new Thickness(36, 30, 36, 26), MaxWidth = 760, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ContentControl _page = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _back = new() { Content = "Zurück" };
    private readonly Button _next = new() { MinWidth = 140 };
    private readonly HyperlinkButton _skip = new() { Content = "Einrichtung überspringen" };
    private readonly List<Func<FrameworkElement>> _steps = new();
    private readonly HardwareCheckPanel _hardware = new();
    // Mikrofone
    private readonly TextBox _profileName = new() { Header = "Name des Studios / Profils", PlaceholderText = "z. B. Wohnzimmer-Studio" };
    private readonly List<(ComboBox Device, TextBox Name)> _micRows = new();
    // Podcast
    private readonly TextBox _showName = new() { Header = "Name deines Podcasts", PlaceholderText = "z. B. Lass mal quatschen Podcast" };
    private readonly TextBox _showDescription = new() { Header = "Worum geht's? (optional)", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 70 };
    private readonly Image _cover = new() { Width = 96, Height = 96, Stretch = Stretch.UniformToFill };
    private readonly CheckBox _firstEpisode = new() { Content = "Erste Folge gleich anlegen", IsChecked = true };
    private readonly TextBox _episodeTitle = new() { Header = "Titel der ersten Folge", PlaceholderText = "Folge 1" };
    private readonly Border _coverFrame = new() { Width = 96, Height = 96, CornerRadius = new CornerRadius(10) };
    private string? _coverPath;
    private int _index;
    private bool _applied;

    /// <summary>Assistent beendet; Parameter = Seite, die danach geöffnet werden soll (oder null).</summary>
    public event Action<string?>? Finished;

    public OnboardingView()
    {
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB0, 0, 0, 0));
        _card.Background = Ui.ThemeBrush("SolidBackgroundFillColorBaseBrush");
        _card.BorderBrush = Ui.ThemeBrush("CardStrokeColorDefaultBrush");
        _card.BorderThickness = new Thickness(1);
        _next.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        _back.Click += (_, _) => Go(_index - 1);
        _next.Click += (_, _) => Next();
        _skip.Click += (_, _) => Finish(null);
        _episodeTitle.Text = "Folge 1";
        _coverFrame.Background = Ui.ThemeBrush("LayerFillColorDefaultBrush");
        _coverFrame.Child = new Grid { Children = { new FontIcon { Glyph = "\uEB9F", FontSize = 30, Opacity = 0.5 }, _cover } };
        _firstEpisode.Click += (_, _) => _episodeTitle.IsEnabled = _firstEpisode.IsChecked == true;

        _steps.Add(Welcome);
        _steps.Add(Computer);
        _steps.Add(Microphones);
        _steps.Add(Podcast);
        _steps.Add(Done);

        var footer = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 20, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_dots, 0);
        Grid.SetColumn(_skip, 1);
        Grid.SetColumn(_back, 2);
        Grid.SetColumn(_next, 3);
        _skip.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Children.Add(_dots);
        footer.Children.Add(_skip);
        footer.Children.Add(_back);
        footer.Children.Add(_next);
        _card.Child = new StackPanel { Children = { new ScrollViewer { Content = _page, MaxHeight = 560, Padding = new Thickness(0, 0, 14, 0) }, footer } };
        _page.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(260) };
        _page.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(260) };
        Content = new Grid { Children = { _card } };
        Go(0);
    }

    private void Go(int index)
    {
        _index = Math.Clamp(index, 0, _steps.Count - 1);
        _page.Opacity = 0;
        _page.Translation = new Vector3(30, 0, 0);
        _page.Content = _steps[_index]();
        DispatcherQueue.TryEnqueue(() => { _page.Opacity = 1; _page.Translation = Vector3.Zero; });
        _back.Visibility = _index > 0 && _index < _steps.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
        _skip.Visibility = _index < _steps.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
        _next.Content = _index == 0 ? "Los geht's" : _index == _steps.Count - 1 ? "Ins Studio" : "Weiter";
        _dots.Children.Clear();
        for (int i = 0; i < _steps.Count; i++)
            _dots.Children.Add(new Border
            {
                Width = i == _index ? 22 : 8, Height = 8, CornerRadius = new CornerRadius(4),
                Background = Ui.ThemeBrush(i <= _index ? "AccentFillColorDefaultBrush" : "ControlStrongFillColorDisabledBrush"),
            });
    }

    private void Next()
    {
        try
        {
            if (_index == 2) ApplyMicrophones();
            if (_index == 3) ApplyPodcast();
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowError("Einrichtung", ex.Message);
            return;
        }
        if (_index == _steps.Count - 1) Finish("studio");
        else Go(_index + 1);
    }

    private void Finish(string? page) => Finished?.Invoke(page);

    // ------------------------------------------------------------------ Schritte

    private static TextBlock Heading(string text) => new() { Text = text, Style = (Style)Application.Current.Resources["TitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
    private static TextBlock Body(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush") };

    private FrameworkElement Welcome()
    {
        var features = new StackPanel { Spacing = 14, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (glyph, title, text) in new[]
        {
            ("", "Aufnehmen", "Jede Stimme auf eigener Spur, Soundboard mit Tastenkürzeln, Vollbild-Bühne mit mitlaufendem Text."),
            ("", "Schneiden & veröffentlichen", "Füllwörter und Pausen entfernen, Intro und Outro, Kapitel, Cover – Export für Spotify, YouTube & Co."),
            ("", "Transkribieren", "Auch fertige Podcasts und Videos: lokal, mit Sprechererkennung, als Word, Text oder Untertitel."),
        })
        {
            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var icon = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(12), Background = Ui.ThemeBrush("AccentFillColorDefaultBrush"),
                Child = new FontIcon { Glyph = glyph, FontSize = 22, Foreground = Ui.ThemeBrush("TextOnAccentFillColorPrimaryBrush") } };
            var text2 = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 16 }, Body(text) } };
            Grid.SetColumn(text2, 1);
            row.Children.Add(icon);
            row.Children.Add(text2);
            features.Children.Add(row);
        }
        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/AppIcon.png")), Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Left },
                Heading("Willkommen bei Lass mal quatschen"),
                Body("In zwei Minuten ist dein Studio eingerichtet: Wir prüfen kurz deinen PC, wählen passende Sprachmodelle, ordnen die Mikrofone zu und legen deinen Podcast an. Alles bleibt auf deinem Rechner."),
                features,
            },
        };
    }

    private FrameworkElement Computer()
    {
        Detach(_hardware);
        return Step();
    }

    private FrameworkElement Step() => new StackPanel
    {
        Spacing = 12,
        Children =
        {
            Heading("Dein PC"),
            Body("Die Transkription läuft lokal. Damit sie schnell und genau ist, messen wir kurz die Leistung und schlagen passende Modelle vor – Live-Text während der Aufnahme inklusive."),
            _hardware,
        },
    };

    private FrameworkElement Microphones()
    {
        var studio = App.MainWindow!.Studio;
        var devices = studio.AvailableMicrophones();
        var profile = studio.ActiveProfile;
        if (_micRows.Count == 0)
        {
            _profileName.Text = profile.Name == "Studio" ? "" : profile.Name;
            for (int i = 0; i < profile.Mics.Count; i++)
            {
                var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Kein Mikrofon" };
                box.Items.Add(new ComboBoxItem { Content = "Kein Mikrofon", Tag = "" });
                foreach (var device in devices) box.Items.Add(new ComboBoxItem { Content = device.Name, Tag = device.Id });
                string? current = profile.Mics[i].DeviceId ?? (i == 0 && devices.Count > 0 ? devices[0].Id : null);
                box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(x => (string)x.Tag == (current ?? "")) ?? box.Items[0];
                var name = new TextBox { Text = profile.Mics[i].Name.StartsWith("Mikrofon ") ? "" : profile.Mics[i].Name, PlaceholderText = $"Name, z. B. {(i == 0 ? "Robin" : i == 1 ? "Gast" : $"Person {i + 1}")}" };
                _micRows.Add((box, name));
            }
        }
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        for (int i = 0; i < _micRows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var number = new TextBlock { Text = $"{i + 1}", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Width = 18 };
            var (box, name) = _micRows[i];
            Detach(box);
            Detach(name);
            Grid.SetRow(number, i); Grid.SetRow(box, i); Grid.SetRow(name, i);
            Grid.SetColumn(box, 1); Grid.SetColumn(name, 2);
            grid.Children.Add(number); grid.Children.Add(box); grid.Children.Add(name);
        }
        Detach(_profileName);
        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Heading("Mikrofone & Stimmen"),
                Body(devices.Count == 0
                    ? "Gerade ist kein Mikrofon angeschlossen. Du kannst das später im Studio zuweisen."
                    : $"{devices.Count} Mikrofone gefunden. Jede Person bekommt ihre eigene Spur – so lässt sich jede Stimme einzeln bearbeiten und das Transkript weiß, wer spricht."),
                _profileName, grid,
                Body("Tipp: Mehrere Profile (z. B. „Zu zweit“, „Unterwegs“) legst du im Studio unter „Profile“ an – dort kannst du sie auch umbenennen und löschen."),
            },
        };
    }

    private void ApplyMicrophones()
    {
        if (_micRows.Count == 0) return;
        var chosen = _micRows.Select(r => ((r.Device.SelectedItem as ComboBoxItem)?.Tag as string, r.Name.Text.Trim())).ToList();
        var used = chosen.Where(c => !string.IsNullOrEmpty(c.Item1)).Select(c => c.Item1).ToList();
        if (used.Count != used.Distinct().Count()) throw new InvalidOperationException("Jedes Mikrofon kann nur einer Person zugeordnet werden.");
        App.MainWindow!.Studio.ApplyOnboardingProfile(_profileName.Text.Trim(), chosen.Select(c => ((string?)c.Item1, c.Item2)).ToList());
    }

    private FrameworkElement Podcast()
    {
        var pick = new Button { Content = "Cover wählen …" };
        pick.Click += async (_, _) =>
        {
            var file = await Ui.PickOpenFileAsync(".jpg", ".jpeg", ".png");
            if (file == null) return;
            _coverPath = file;
            _cover.Source = Ui.LoadImage(file, 192);
        };
        Detach(_coverFrame);
        var coverRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14,
            Children = { _coverFrame, new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { pick, Body("Quadratisch, ideal 3000 × 3000 Pixel. Geht auch später.") } } } };
        foreach (var element in new FrameworkElement[] { _showName, _showDescription, _firstEpisode, _episodeTitle }) Detach(element);
        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Heading("Dein Podcast"),
                Body("Ein Projekt ist deine Sendung. Cover, Beschreibung, Intro und Outro gelten dann automatisch für jede Folge."),
                _showName, _showDescription, coverRow, _firstEpisode, _episodeTitle,
            },
        };
    }

    /// <summary>Löst ein wiederverwendetes Element von seinem bisherigen Elternteil (Schritte werden neu aufgebaut).</summary>
    private static void Detach(FrameworkElement element)
    {
        if (element.Parent is Panel panel) panel.Children.Remove(element);
        else if (element.Parent is Border border) border.Child = null;
        else if (element.Parent is ContentControl control) control.Content = null;
    }

    private void ApplyPodcast()
    {
        if (_applied) return;
        var name = _showName.Text.Trim();
        var studio = App.MainWindow!.Studio;
        Guid? show = null;
        if (name.Length > 0) show = studio.CreateShowQuick(name, _showDescription.Text, _coverPath).Id;
        if (_firstEpisode.IsChecked == true)
        {
            var title = _episodeTitle.Text.Trim();
            studio.CreateEpisodeQuick(title.Length > 0 ? title : "Folge 1", show);
        }
        _applied = true;
    }

    private FrameworkElement Done()
    {
        var transcribe = new Button { Content = "Vorhandene Folge transkribieren" };
        transcribe.Click += (_, _) => Finish("transcribe");
        var settings = new Button { Content = "Einstellungen" };
        settings.Click += (_, _) => Finish("settings");
        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new FontIcon { Glyph = "", FontSize = 48, Foreground = Ui.ThemeBrush("SystemFillColorSuccessBrush"), HorizontalAlignment = HorizontalAlignment.Left },
                Heading("Alles bereit!"),
                Body(_hardware.Downloading
                    ? "Die Sprachmodelle werden im Hintergrund fertig geladen. Du kannst schon loslegen."
                    : "Starte deine erste Aufnahme im Studio. Mit „Bühne“ (F11) siehst du groß, wer spricht – und den Text, der live mitläuft."),
                Body("Diese Einrichtung findest du jederzeit wieder unter Einstellungen → Einrichtung erneut starten."),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { transcribe, settings } },
            },
        };
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SimplexSuite.Core.Podcast;

namespace SimplexSuite.Controls;

/// <summary>Ein Projekt (Sendung) bearbeiten: Name, Cover & Metadaten-Vorlage, Intro/Outro und Sortierung der Folgen.</summary>
internal sealed class ShowEditor : UserControl, IDisposable
{
    private readonly PodcastShow _show;
    private readonly TextBox _name = new() { Header = "Name des Projekts", PlaceholderText = "z. B. Lass mal quatschen Podcast", MaxLength = 90 };
    private readonly ComboBox _order = new() { Header = "Folgen sortieren nach", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ToggleSwitch _auto = new() { Header = "Intro & Outro automatisch in neue Aufnahmen setzen", OnContent = "Ja", OffContent = "Nein" };
    private readonly EpisodeMetadataEditor _metadata;
    private readonly JingleEditor _intro;
    private readonly JingleEditor _outro;

    private static readonly (string Id, string Label)[] Orders =
    {
        ("number", "Folgennummer"), ("manual", "Eigene Reihenfolge (verschieben)"), ("modified", "Zuletzt bearbeitet"), ("name", "Name"),
    };

    public ShowEditor(PodcastShow show, string showDirectory)
    {
        _show = show;
        _name.Text = show.Name;
        foreach (var (_, label) in Orders) _order.Items.Add(label);
        _order.SelectedIndex = Math.Max(0, Array.FindIndex(Orders, o => o.Id == show.EpisodeOrder));
        _auto.IsOn = show.Jingles.AutoApply;
        var template = show.Template.Clone();
        if (string.IsNullOrWhiteSpace(template.Show)) template.Show = show.Name;
        template.CoverPath ??= show.CoverPath;
        _metadata = new EpisodeMetadataEditor(template, null, showDirectory, showDirectory, show.Name, showMode: true);
        _intro = new JingleEditor(show.Jingles.Intro, false, showDirectory);
        _outro = new JingleEditor(show.Jingles.Outro, true, showDirectory);

        var general = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                _name, _order,
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
                    Text = "Unter einem Projekt sammelst du alle Folgen deiner Sendung. Cover, Podcastname, Genre und Jingles gelten automatisch für jede neue Folge.",
                },
            },
        };
        var jingles = new StackPanel
        {
            Spacing = 14,
            Children =
            {
                _auto,
                Header("Intro"), _intro,
                Header("Outro"), _outro,
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.ThemeBrush("TextFillColorSecondaryBrush"),
                    Text = "Bestehende Folgen änderst du im Schnitt über „Intro & Outro“. Dort lassen sich die Jingle-Clips wie alle anderen verschieben, kürzen und blenden.",
                },
            },
        };
        var pivot = new Pivot();
        pivot.Items.Add(new PivotItem { Header = "Allgemein", Content = Scroll(general) });
        pivot.Items.Add(new PivotItem { Header = "Cover & Metadaten", Content = Scroll(_metadata) });
        pivot.Items.Add(new PivotItem { Header = "Intro & Outro", Content = Scroll(jingles) });
        Content = new Grid { Width = 560, Children = { pivot } };
    }

    public string NameText => _name.Text.Trim();

    /// <summary>Übernimmt alle Eingaben in das Projekt.</summary>
    public void Apply()
    {
        _show.Name = NameText;
        _show.EpisodeOrder = Orders[Math.Max(0, _order.SelectedIndex)].Id;
        var template = _metadata.Result;
        template.Title = "";
        template.Episode = null;
        template.Season = null;
        if (string.IsNullOrWhiteSpace(template.Show)) template.Show = _show.Name;
        _show.Template = template;
        _show.Description = template.Description;
        _show.CoverPath = template.CoverPath;
        _show.Jingles = new ShowJingles { Intro = _intro.Result, Outro = _outro.Result, AutoApply = _auto.IsOn };
    }

    public void Dispose()
    {
        _intro.Dispose();
        _outro.Dispose();
    }

    private static ScrollViewer Scroll(UIElement content) => new() { Content = content, MaxHeight = 520, Padding = new Thickness(0, 8, 14, 8) };

    private static TextBlock Header(string text) => new() { Text = text, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
}

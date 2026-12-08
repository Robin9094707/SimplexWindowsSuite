using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Transcription;
using SimplexSuite.Services;

namespace SimplexSuite.Controls;

/// <summary>
/// Live-Anzeige einer laufenden Transkription: Prozent, Restzeit, Tempo, aktuelle Spur und die zuletzt erkannten Sätze.
/// Blendet sich selbst ein und aus und kann überall eingesetzt werden (Editor, Studio, Mini-Fenster).
/// </summary>
public sealed class TranscriptionStatusCard : UserControl
{
    private readonly bool _compact;
    private readonly TextBlock _title = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _percent = new() { FontSize = 26, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _track = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _timing = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _bar = new() { Maximum = 1, MinHeight = 6, IsIndeterminate = true };
    private readonly RichTextBlock _live = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 19 };
    private readonly Border _liveBox;
    private readonly Button _cancel = new() { Content = "Abbrechen", VerticalAlignment = VerticalAlignment.Top };
    private readonly Button _close = new() { Content = new FontIcon { Glyph = "", FontSize = 11 }, Padding = new Thickness(8, 6, 8, 6), VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _queue = new() { FontSize = 12 };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private TranscriptionJob? _job;
    private Guid? _dismissed;

    /// <summary>Nur Aufgaben dieses Projekts anzeigen (null = alle).</summary>
    public Func<Guid?>? ProjectFilter { get; set; }

    public TranscriptionStatusCard() : this(false) { }

    public TranscriptionStatusCard(bool compact)
    {
        _compact = compact;
        var secondary = Ui.ThemeBrush("TextFillColorSecondaryBrush");
        _track.Foreground = _timing.Foreground = _queue.Foreground = secondary;
        _bar.Foreground = Ui.StudioAccentBrush ?? Ui.ThemeBrush("AccentFillColorDefaultBrush");
        _liveBox = new Border
        {
            Background = Ui.ThemeBrush("LayerFillColorDefaultBrush"),
            BorderBrush = Ui.ThemeBrush("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8),
            Child = _live, MinHeight = compact ? 40 : 64,
        };

        var icon = new FontIcon { Glyph = "", FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel { Spacing = 1, Children = { _title, _track } };
        Grid.SetColumn(titles, 1);
        Grid.SetColumn(_cancel, 2);
        Grid.SetColumn(_close, 3);
        header.Children.Add(icon);
        header.Children.Add(titles);
        if (!compact) header.Children.Add(_cancel);
        header.Children.Add(_close);

        var numbers = new Grid { ColumnSpacing = 12 };
        numbers.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        numbers.ColumnDefinitions.Add(new ColumnDefinition());
        var barStack = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center, Children = { _bar, _timing } };
        Grid.SetColumn(barStack, 1);
        numbers.Children.Add(_percent);
        numbers.Children.Add(barStack);

        var root = new StackPanel { Spacing = compact ? 6 : 10, Children = { header, numbers, _liveBox, _queue } };
        Content = compact ? root : new Border
        {
            Style = (Style)Application.Current.Resources["CardBorderStyle"], Padding = new Thickness(16, 12, 16, 12), Child = root,
        };
        if (compact) _percent.FontSize = 20;
        Visibility = Visibility.Collapsed;

        _cancel.Click += async (_, _) =>
        {
            if (_job is not { IsActive: true } job) return;
            if (await Ui.ConfirmAsync("Transkription abbrechen?", "Bereits fertige Spuren bleiben im Projekt erhalten.", "Abbrechen", "Weiterlaufen lassen"))
                TranscriptionJobs.Cancel(job);
        };
        _close.Click += (_, _) =>
        {
            _dismissed = _job?.Id;
            Visibility = Visibility.Collapsed;
        };
        ToolTipService.SetToolTip(_close, "Ausblenden – die Transkription läuft weiter");
        _clock.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            TranscriptionJobs.Changed += Refresh;
            _clock.Start();
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            TranscriptionJobs.Changed -= Refresh;
            _clock.Stop();
        };
    }

    public void Refresh()
    {
        var filter = ProjectFilter?.Invoke();
        var jobs = TranscriptionJobs.All.Where(j => filter == null || j.ProjectId == filter).ToArray();
        var job = jobs.FirstOrDefault(j => j.State == TranscriptionJobState.Running) ?? jobs.FirstOrDefault(j => j.IsActive)
            ?? jobs.Where(j => j.Finished > DateTimeOffset.UtcNow.AddSeconds(-25)).OrderByDescending(j => j.Finished).FirstOrDefault();
        _job = job;
        if (job == null || job.Id == _dismissed && !job.IsActive)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        if (job.Id != _dismissed) _dismissed = null;
        if (_dismissed == job.Id) { Visibility = Visibility.Collapsed; return; }
        Visibility = Visibility.Visible;

        var tracker = job.Tracker;
        double fraction = tracker?.Fraction ?? 0;
        _cancel.Visibility = job.IsActive && !_compact ? Visibility.Visible : Visibility.Collapsed;
        _close.Visibility = Visibility.Visible;
        switch (job.State)
        {
            case TranscriptionJobState.Done:
                _title.Text = $"Transkript fertig · {job.ProjectName}";
                _percent.Text = "✓";
                _bar.IsIndeterminate = false;
                _bar.Value = 1;
                _timing.Text = $"{job.Items.Count} {(job.Items.Count == 1 ? "Spur" : "Spuren")} · {TimeFormat.Format(job.TotalSeconds, false)} Audio in {Duration(tracker?.Elapsed ?? TimeSpan.Zero)}";
                _track.Text = job.EngineLabel;
                break;
            case TranscriptionJobState.Failed or TranscriptionJobState.Canceled:
                _title.Text = (job.State == TranscriptionJobState.Failed ? "Transkription fehlgeschlagen · " : "Transkription abgebrochen · ") + job.ProjectName;
                _percent.Text = $"{fraction:P0}";
                _bar.IsIndeterminate = false;
                _bar.Value = fraction;
                _timing.Text = job.Error ?? "Fertige Spuren wurden gespeichert.";
                _track.Text = job.EngineLabel;
                break;
            default:
                _title.Text = job.State == TranscriptionJobState.Waiting ? $"Transkription wartet · {job.ProjectName}" : $"Transkribiere · {job.ProjectName}";
                var item = job.Current;
                _track.Text = item == null ? job.EngineLabel
                    : $"Spur {job.CurrentIndex + 1} von {job.Items.Count} · {item.Name} · {job.EngineLabel}";
                _percent.Text = $"{fraction:P0}".Replace(" ", " ");
                _bar.IsIndeterminate = tracker == null || fraction <= 0.001 && job.State == TranscriptionJobState.Running && job.Recent.Count == 0;
                _bar.Value = fraction;
                var parts = new List<string> { TranscriptionTracker.FormatRemaining(tracker?.Remaining) };
                if (!_compact && TranscriptionTracker.FormatSpeed(tracker?.Speed) is { Length: > 0 } speed) parts.Add(speed);
                if (tracker != null) parts.Add($"{TimeFormat.Format(tracker.Done, false)} von {TimeFormat.Format(tracker.Total, false)}");
                _timing.Text = string.Join(" · ", parts);
                break;
        }
        ShowLiveText(job);
        int waiting = TranscriptionJobs.All.Count(j => j.State == TranscriptionJobState.Waiting && j.Id != job.Id);
        _queue.Text = waiting > 0 ? $"Danach: {waiting} weitere {(waiting == 1 ? "Transkription" : "Transkriptionen")} in der Warteschlange" : "";
        _queue.Visibility = waiting > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationName = $"{_title.Text}, {_percent.Text}, {_timing.Text}";
    }

    private string AutomationName
    {
        set => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, value);
    }

    private void ShowLiveText(TranscriptionJob job)
    {
        (double Time, string Text)[] recent;
        lock (job.Recent) recent = job.Recent.TakeLast(_compact ? 1 : 3).ToArray();
        _live.Blocks.Clear();
        var paragraph = new Paragraph();
        if (recent.Length == 0)
        {
            paragraph.Inlines.Add(new Run
            {
                Text = job.Cloud ? "OpenAI liefert den Text am Ende jeder Spur." : job.State == TranscriptionJobState.Running ? "Sprachmodell wird geladen und Sprechpausen werden gesucht …" : "Gleich geht's los …",
                Foreground = Ui.ThemeBrush("TextFillColorTertiaryBrush"),
            });
        }
        for (int i = 0; i < recent.Length; i++)
        {
            bool latest = i == recent.Length - 1;
            if (i > 0) paragraph.Inlines.Add(new LineBreak());
            paragraph.Inlines.Add(new Run
            {
                Text = $"{TimeFormat.Format(recent[i].Time, false)}  ",
                FontFamily = new FontFamily("Consolas"), FontSize = 12,
                Foreground = Ui.ThemeBrush(latest ? "AccentTextFillColorPrimaryBrush" : "TextFillColorTertiaryBrush"),
            });
            paragraph.Inlines.Add(new Run
            {
                Text = Shorten(recent[i].Text, _compact ? 110 : 260),
                FontWeight = latest ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = Ui.ThemeBrush(latest ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"),
            });
        }
        _live.Blocks.Add(paragraph);
        _liveBox.Visibility = job.IsActive || recent.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : "… " + text[^max..].TrimStart();

    private static string Duration(TimeSpan time) => time.TotalMinutes >= 1 ? $"{(int)time.TotalMinutes} Min. {time.Seconds} Sek." : $"{Math.Max(1, time.Seconds)} Sek.";
}

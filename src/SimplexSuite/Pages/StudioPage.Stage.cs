using Microsoft.UI.Xaml;
using SimplexSuite.Controls;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Transcription;
using SimplexSuite.Services;

namespace SimplexSuite.Pages;

/// <summary>Vollbild-Bühne während der Aufnahme.</summary>
public sealed partial class StudioPage
{
    private StudioStage? _stage;

    private void Stage_Click(object sender, RoutedEventArgs e)
    {
        if (_stage != null) { CloseStage(); return; }
        _stage = new StudioStage();
        _stage.ExitRequested += CloseStage;
        _stage.RecordRequested += () => { if (!Busy && !_checkingLevels) Record_Click(this, new RoutedEventArgs()); };
        _stage.MarkerRequested += AddTakeMarker;
        _stage.SetRecording(Recording);
        foreach (var line in _liveLines.TakeLast(6)) _stage.AddLine(line.Speaker, line.Text);
        TickStage(_capture);
        App.MainWindow?.ShowOverlay(_stage, fullScreen: true);
    }

    private void CloseStage()
    {
        if (_stage == null) return;
        _stage.Stop();
        App.MainWindow?.HideOverlay(_stage);
        _stage = null;
    }

    private void TickStage(PodcastCapture? take)
    {
        if (_stage == null) return;
        var mics = new List<MicVisual>();
        for (int i = 0; i < _settings.ActiveHost.Mics.Count; i++)
        {
            var slot = _settings.ActiveHost.Mics[i];
            float peak = take?.Peak(i) ?? 0;
            // Pegel in Dezibel, damit leise Stimmen sichtbar sind und laute nicht ständig anschlagen.
            double level = peak <= 0 ? 0 : Math.Clamp((20 * Math.Log10(peak) + 48) / 45, 0, 1);
            mics.Add(new MicVisual(slot.Name, level, take?.IsSpeaking(i) == true, slot.Muted, take?.Missing(i) == true, slot.DeviceId != null));
        }
        string clock = take != null ? TimeFormat.Format(_takeBase + take.Elapsed, false) : DateTime.Now.ToString("HH:mm");
        string status = take != null ? RecordingStatus(take) : Project == null ? "Lege zuerst eine Folge an." : "Bereit – Aufnahme mit dem Knopf oben rechts starten.";
        _stage.Update(mics, clock, Project?.Name ?? "Aufnahmestudio", status, Project != null && !Busy);
    }

    private Microsoft.UI.Xaml.Media.Brush? _speakingBrush;
    private string? _heroCover;
    private (Guid?, Guid?)? _heroKey;
    private int _heroEpisodes;

    /// <summary>Kopfbereich der Startseite: Cover, Projekt, Folge und Eckdaten.</summary>
    private void UpdateHero()
    {
        var show = _settings.ShowFor(Project?.ShowId);
        HeroShow.Text = show?.Name ?? (Project != null ? "Folge ohne Projekt" : "Lass mal quatschen Podcast");
        HeroTitle.Text = Project?.Name ?? "Willkommen im Studio";
        if (_heroKey != (Project?.Id, show?.Id))
        {
            _heroKey = (Project?.Id, show?.Id);
            try { _heroEpisodes = show == null ? 0 : Store.List().Count(e => e.ShowId == show.Id); } catch { _heroEpisodes = 0; }
        }
        int episodes = _heroEpisodes;
        HeroMeta.Text = Project is { } project
            ? $"{TimeFormat.Format(project.Timeline.Duration, false)} aufgenommen · {project.Recordings.Count} Aufnahmen" + (show != null ? $" · {episodes} Folgen im Projekt" : "")
            : "Lege eine Folge an oder wähle unten eine vorhandene – dann einfach auf „Aufnahme starten“.";
        var cover = new[] { Project?.Episode?.CoverPath, show?.CoverPath, show?.Template.CoverPath }.FirstOrDefault(p => p != null && File.Exists(p));
        if (cover != _heroCover)
        {
            _heroCover = cover;
            HeroCover.Source = cover != null ? Ui.LoadImage(cover, 208) : null;
        }
    }

    /// <summary>Neue Folgen schreiben standardmäßig live mit, sobald ein lokales Live-Modell installiert ist.</summary>
    private static string DefaultLiveMode() =>
        WhisperModels.ResolveInstalled(AppSettings.Current.WhisperLiveModel, WhisperModels.All.Where(WhisperModels.SuitableForLive)) != null ? "local" : "off";
}

using Microsoft.UI.Xaml;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Media;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Services;

namespace SimplexSuite.Pages;

/// <summary>Absturzsicherung: laufende Aufnahmen protokollieren und nach einem unerwarteten Ende wiederherstellen.</summary>
public sealed partial class StudioPage
{
    private DateTime _nextJournal;

    private void WriteJournal(PodcastCapture take)
    {
        _nextJournal = DateTime.UtcNow.AddSeconds(5);
        if (Project == null) return;
        try
        {
            take.Journal(Project.Id, _takeBase, _settings.VoiceClarity, _takeMarkers)
                .Save(Store.ProjectDirectory(Project.Id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Beim Start: abgebrochene Aufnahmen übernehmen und unterbrochene Transkriptionen fortsetzen.</summary>
    private async Task RecoverAfterCrashAsync()
    {
        var recovered = new List<RecoveredRecording>();
        foreach (var id in RecordingRecovery.Pending(Store))
        {
            try
            {
                var result = await Task.Run(() => RecordingRecovery.RecoverAsync(Store, id,
                    async (path, ct) => await ProbeRepairedVideoAsync(path, ct)));
                if (result != null) recovered.Add(result);
            }
            catch (Exception ex) { App.MainWindow?.ShowError("Aufnahme wiederherstellen", ex.Message); }
        }
        if (recovered.Count > 0)
        {
            if (Project is { } open && recovered.Any(r => r.ProjectId == open.Id))
            {
                try { Project = Store.Load(open.Id); } catch { }
            }
            RefreshProjectList();
            UpdateControls();
            var first = recovered[0];
            await Ui.InfoAsync("Aufnahme gerettet",
                $"Das Studio wurde während einer Aufnahme unerwartet beendet. Die Aufnahme ist trotzdem gesichert:\n\n" +
                string.Join("\n", recovered.Select(r => $"• „{r.ProjectName}“ · {TimeFormat.Format(r.Seconds, false)} · {r.Files} {(r.Files == 1 ? "Spur" : "Spuren")}")) +
                "\n\nDu findest sie wie gewohnt in der Timeline und kannst einfach weitermachen.");
        }

        var interrupted = TranscriptionJobs.LoadInterrupted();
        if (interrupted.Count == 0) return;
        var local = interrupted.Where(j => !j.Cloud).ToArray();
        var cloud = interrupted.Where(j => j.Cloud).ToArray();
        if (local.Length > 0)
        {
            TranscriptionJobs.Resume(local, Store);
            App.MainWindow?.ShowMessage("Transkription wird fortgesetzt",
                $"{string.Join(", ", local.Select(j => $"„{j.ProjectName}“"))} – an der Stelle, an der sie unterbrochen wurde.", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational);
        }
        if (cloud.Length > 0)
        {
            if (await Ui.ConfirmAsync("OpenAI-Transkription fortsetzen?",
                    $"Für {string.Join(", ", cloud.Select(j => $"„{j.ProjectName}“"))} wurde eine OpenAI-Transkription unterbrochen. " +
                    "Fertige Spuren sind gespeichert. Die restlichen Spuren jetzt erneut senden?", "Fortsetzen", "Verwerfen"))
                TranscriptionJobs.Resume(cloud, Store);
            else TranscriptionJobs.Discard(cloud);
        }
    }

    /// <summary>Kamera-Dateien eines abgebrochenen Takes: bei Bedarf neu verpacken, damit Länge und Index stimmen.</summary>
    private static async Task<MediaInfo> ProbeRepairedVideoAsync(string path, CancellationToken ct)
    {
        MediaInfo? info = null;
        try { info = await MediaProbe.ProbeAsync(path, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
        if (info is { Duration: > 0 }) return info;
        var repaired = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".repariert" + Path.GetExtension(path));
        var result = await Ffmpeg.RunAsync(new[] { "-hide_banner", "-v", "error", "-y", "-fflags", "+genpts+igndts", "-i", path, "-c", "copy", repaired }, ct);
        if (result.ExitCode != 0 || !File.Exists(repaired)) throw new FfmpegException(Ffmpeg.Tail(result.StdErr, 600));
        File.Move(repaired, path, overwrite: true);
        return await MediaProbe.ProbeAsync(path, ct);
    }
}

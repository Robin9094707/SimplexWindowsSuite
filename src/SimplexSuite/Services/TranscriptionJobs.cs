using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Dispatching;
using SimplexSuite.Core.Audio;
using SimplexSuite.Core.Common;
using SimplexSuite.Core.Podcast;
using SimplexSuite.Core.Transcription;

namespace SimplexSuite.Services;

internal sealed class TranscriptionJobItem
{
    public Guid MediaId { get; set; }
    public string Name { get; set; } = "";
    public string Input { get; set; } = "";
    public double Duration { get; set; }
    public bool Done { get; set; }
    public TranscriptionCheckpoint? Checkpoint { get; set; }
}

internal enum TranscriptionJobState { Waiting, Running, Done, Failed, Canceled }

/// <summary>Eine Transkription, die im Hintergrund läuft, während im Editor weitergearbeitet wird.</summary>
internal sealed class TranscriptionJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public string ProjectName { get; set; } = "";
    public bool Cloud { get; set; }
    public string CloudModel { get; set; } = "";
    public string ModelPath { get; set; } = "";
    public string ModelName { get; set; } = "";
    public string Language { get; set; } = "de";
    public int Threads { get; set; } = 4;
    public bool Verbatim { get; set; } = true;
    public bool UseVad { get; set; } = true;
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public List<TranscriptionJobItem> Items { get; set; } = new();

    [JsonIgnore] public TranscriptionJobState State { get; set; }
    [JsonIgnore] public string? Error { get; set; }
    [JsonIgnore] public int CurrentIndex { get; set; }
    [JsonIgnore] public TranscriptionTracker? Tracker { get; set; }
    [JsonIgnore] public List<(double Time, string Text)> Recent { get; } = new();
    [JsonIgnore] public CancellationTokenSource Cancellation { get; } = new();
    [JsonIgnore] public DateTimeOffset? Finished { get; set; }
    [JsonIgnore] public double TotalSeconds => Items.Sum(i => Math.Max(0.1, i.Duration));
    [JsonIgnore] public TranscriptionJobItem? Current => CurrentIndex >= 0 && CurrentIndex < Items.Count ? Items[CurrentIndex] : null;
    [JsonIgnore] public bool IsActive => State is TranscriptionJobState.Waiting or TranscriptionJobState.Running;
    [JsonIgnore] public string EngineLabel => Cloud ? "OpenAI " + CloudModel : string.IsNullOrEmpty(ModelName) ? "Lokal" : ModelName;
}

/// <summary>
/// Warteschlange für Transkriptionen. Läuft unabhängig von Editor und Fenster (auch im Infobereich),
/// speichert nach jedem Block einen Zwischenstand und setzt nach einem Absturz dort wieder an.
/// </summary>
internal static class TranscriptionJobs
{
    private static readonly List<TranscriptionJob> Jobs = new();
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private static DispatcherQueue? _ui;
    private static Task? _runner;
    private static int _changePending;
    private static string FilePath => Path.Combine(AppPaths.DataRoot, "Transkriptionen.json");

    /// <summary>Bei jeder Änderung (auf dem UI-Thread, gebündelt).</summary>
    public static event Action? Changed;
    /// <summary>Eine Spur ist fertig und ins Projekt übernommen.</summary>
    public static event Action<Guid>? TranscriptApplied;

    public static void Init(DispatcherQueue ui) => _ui ??= ui;

    public static IReadOnlyList<TranscriptionJob> All
    {
        get { lock (Gate) return Jobs.ToArray(); }
    }

    public static bool IsRunning => All.Any(j => j.IsActive);
    public static TranscriptionJob? Running => All.FirstOrDefault(j => j.State == TranscriptionJobState.Running) ?? All.FirstOrDefault(j => j.IsActive);

    /// <summary>Zuletzt beendete Aufgabe, damit die Anzeige „fertig“ noch kurz zeigen kann.</summary>
    public static TranscriptionJob? LastFinished => All.Where(j => j.Finished != null).OrderByDescending(j => j.Finished).FirstOrDefault();

    public static bool IsTranscribing(Guid project, Guid media) =>
        All.Any(j => j.IsActive && j.ProjectId == project && j.Items.Any(i => i.MediaId == media && !i.Done));

    public static void Enqueue(TranscriptionJob job)
    {
        lock (Gate)
        {
            // Dieselbe Spur nicht doppelt transkribieren.
            foreach (var other in Jobs.Where(j => j.IsActive && j.ProjectId == job.ProjectId))
                job.Items.RemoveAll(i => other.Items.Any(o => o.MediaId == i.MediaId && !o.Done));
            if (job.Items.Count == 0) return;
            Jobs.RemoveAll(j => !j.IsActive && j.Finished < DateTimeOffset.UtcNow.AddMinutes(-10));
            job.State = TranscriptionJobState.Waiting;
            Jobs.Add(job);
        }
        Persist();
        RaiseChanged();
        EnsureRunner();
    }

    public static void Cancel(TranscriptionJob job)
    {
        job.Cancellation.Cancel();
        if (job.State == TranscriptionJobState.Waiting)
        {
            job.State = TranscriptionJobState.Canceled;
            job.Finished = DateTimeOffset.UtcNow;
            Persist();
            RaiseChanged();
        }
    }

    public static void CancelAll()
    {
        foreach (var job in All.Where(j => j.IsActive)) Cancel(job);
    }

    /// <summary>Nach einem Absturz oder Beenden: unterbrochene Aufgaben einlesen.</summary>
    public static IReadOnlyList<TranscriptionJob> LoadInterrupted()
    {
        try
        {
            if (!File.Exists(FilePath)) return Array.Empty<TranscriptionJob>();
            var jobs = JsonSerializer.Deserialize<List<TranscriptionJob>>(File.ReadAllText(FilePath), Json) ?? new();
            return jobs.Where(j => j.Items.Any(i => !i.Done)).ToArray();
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return Array.Empty<TranscriptionJob>(); }
    }

    public static void Resume(IEnumerable<TranscriptionJob> jobs, PodcastProjects store)
    {
        foreach (var job in jobs)
        {
            foreach (var item in job.Items) item.Input = store.RebasePath(job.ProjectId, item.Input) ?? item.Input;
            job.Items.RemoveAll(i => !i.Done && !File.Exists(i.Input));
            if (!job.Cloud && !File.Exists(job.ModelPath) && !Directory.Exists(job.ModelPath)) continue;
            if (job.Items.Any(i => !i.Done)) Enqueue(job);
        }
        Persist();
    }

    public static void Discard(IEnumerable<TranscriptionJob> jobs)
    {
        var ids = jobs.Select(j => j.Id).ToHashSet();
        lock (Gate) Jobs.RemoveAll(j => ids.Contains(j.Id) && !j.IsActive);
        Persist();
    }

    private static void EnsureRunner()
    {
        lock (Gate)
        {
            if (_runner is { IsCompleted: false }) return;
            _runner = Task.Run(RunQueueAsync);
        }
    }

    private static async Task RunQueueAsync()
    {
        while (true)
        {
            TranscriptionJob? next;
            lock (Gate) next = Jobs.FirstOrDefault(j => j.State == TranscriptionJobState.Waiting);
            if (next == null) return;
            await RunAsync(next).ConfigureAwait(false);
        }
    }

    private static async Task RunAsync(TranscriptionJob job)
    {
        job.State = TranscriptionJobState.Running;
        var ct = job.Cancellation.Token;
        double finished = job.Items.Where(i => i.Done).Sum(i => Math.Max(0.1, i.Duration))
            + job.Items.Where(i => !i.Done).Sum(i => i.Checkpoint?.Offset ?? 0);
        job.Tracker = new TranscriptionTracker(job.TotalSeconds);
        job.Tracker.Begin(finished);
        RaiseChanged();
        try
        {
            var options = new TranscriptionOptions
            {
                ModelPath = job.ModelPath, Language = job.Language, Threads = Math.Clamp(job.Threads, 1, 8),
                Verbatim = job.Verbatim, UseVad = job.UseVad,
            };
            if (!job.Cloud && job.UseVad) await WhisperModels.EnsureVadAsync(ct).ConfigureAwait(false);
            string? key = job.Cloud ? OpenAiKey.Require() : null;
            for (int i = 0; i < job.Items.Count; i++)
            {
                var item = job.Items[i];
                if (item.Done) continue;
                ct.ThrowIfCancellationRequested();
                job.CurrentIndex = i;
                double before = job.Items.Take(i).Sum(x => Math.Max(0.1, x.Duration));
                var progress = new Progress(value =>
                {
                    job.Tracker.Report(before + value * Math.Max(0.1, item.Duration));
                    RaiseChanged();
                });
                RaiseChanged();
                Transcript transcript;
                if (job.Cloud)
                    transcript = await PodcastOpenAi.TranscribeRecordingAsync(key!, job.CloudModel, item.Input, item.Duration, job.Language, progress, ct).ConfigureAwait(false);
                else
                {
                    DateTime lastSave = DateTime.UtcNow;
                    transcript = await PodcastMedia.TranscribeAsync(item.Input, item.Duration, options, progress, ct, item.Checkpoint,
                        checkpoint =>
                        {
                            item.Checkpoint = checkpoint;
                            if ((DateTime.UtcNow - lastSave).TotalSeconds > 20) { lastSave = DateTime.UtcNow; Persist(); }
                        },
                        piece =>
                        {
                            var text = piece.Text;
                            if (text.Length == 0) return;
                            lock (job.Recent)
                            {
                                job.Recent.Add((piece.Start, text));
                                if (job.Recent.Count > 8) job.Recent.RemoveAt(0);
                            }
                            RaiseChanged();
                        }).ConfigureAwait(false);
                }
                await ApplyAsync(job, item, transcript).ConfigureAwait(false);
                item.Done = true;
                item.Checkpoint = null;
                Persist();
            }
            job.State = TranscriptionJobState.Done;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { job.State = TranscriptionJobState.Canceled; }
        catch (Exception ex)
        {
            job.State = TranscriptionJobState.Failed;
            job.Error = ex.Message;
            OnUi(() => App.MainWindow?.ShowError("Transkription", ex.Message));
        }
        finally
        {
            job.Finished = DateTimeOffset.UtcNow;
            Persist();
            RaiseChanged();
            if (job.State == TranscriptionJobState.Done)
                OnUi(() => App.MainWindow?.Editor?.AutoNameAfterTranscription(job.ProjectId));
            if (job.State == TranscriptionJobState.Done)
                OnUi(() => App.MainWindow?.Background.Notify("Transkription fertig",
                    $"„{job.ProjectName}“ · {job.Items.Count} {(job.Items.Count == 1 ? "Spur" : "Spuren")} · {TimeFormat.Format(job.TotalSeconds, false)}"));
        }
    }

    /// <summary>Überträgt das Ergebnis ins Projekt – egal ob es gerade im Editor offen ist oder nicht.</summary>
    private static Task ApplyAsync(TranscriptionJob job, TranscriptionJobItem item, Transcript transcript)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        OnUi(() =>
        {
            try
            {
                var studio = App.MainWindow?.Studio ?? throw new InvalidOperationException("Das Studio ist nicht geöffnet.");
                var live = studio.Project?.Id == job.ProjectId ? studio.Project : null;
                var project = live ?? studio.Store.Load(job.ProjectId);
                var media = project.Timeline.FindMedia(item.MediaId);
                if (media != null)
                {
                    media.PodcastTranscript = transcript;
                    media.TranscriptUsesSegments = job.Cloud && job.CloudModel != "whisper-1";
                    if (live != null && App.MainWindow?.Editor is { } editor && editor.Shows(project)) editor.TranscriptArrived();
                    else studio.Store.Save(project);
                    TranscriptApplied?.Invoke(job.ProjectId);
                }
                done.TrySetResult();
            }
            catch (Exception ex) { done.TrySetException(ex); }
        });
        return done.Task;
    }

    private static void Persist()
    {
        try
        {
            List<TranscriptionJob> pending;
            lock (Gate) pending = Jobs.Where(j => j.IsActive && j.Items.Any(i => !i.Done)).ToList();
            if (pending.Count == 0) { File.Delete(FilePath); return; }
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(pending, Json));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void RaiseChanged()
    {
        if (Interlocked.Exchange(ref _changePending, 1) == 1) return;
        OnUi(() =>
        {
            Volatile.Write(ref _changePending, 0);
            Changed?.Invoke();
        });
    }

    private static void OnUi(Action action)
    {
        if (_ui == null || !_ui.TryEnqueue(() => action())) action();
    }

    /// <summary>Progress ohne SynchronizationContext: läuft direkt im Arbeits-Thread.</summary>
    private sealed class Progress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

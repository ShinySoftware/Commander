namespace ShinyCommander.Services;

/// <summary>
/// The background processor: copy/move/delete/pack/unpack run here so the panels stay usable while they work.
/// Jobs run side by side; each can be stopped, and finished ones stay listed (with "Go to") until cleared.
/// </summary>
[Singleton]
public partial class JobQueue(CommanderMetrics metrics) : ObservableObject
{
    // jobs whose follow-up (refresh, toast) hasn't finished yet - IsBusy stays true until then
    int pending;

    /// <summary>Newest first.</summary>
    public ObservableCollection<JobViewModel> Jobs { get; } = [];

    public int RunningCount => this.Jobs.Count(x => x.IsRunning);
    public bool HasJobs => this.Jobs.Count > 0;
    public bool IsEmpty => this.Jobs.Count == 0;
    public bool HasFinished => this.Jobs.Any(x => x.IsFinished);
    public bool IsBusy => this.pending > 0;

    /// <summary>Jobs started and not yet completely finished (follow-up included).</summary>
    public int PendingCount => this.pending;

    /// <summary>The command line's jobs chip: "2 running" while working, then "3 done".</summary>
    public string Summary
    {
        get
        {
            var running = this.RunningCount;
            if (running > 0)
                return L.Jobs_RunningFormat(running);

            var problems = this.Jobs.Count(x => x.IsProblem);
            return problems > 0 ? L.Jobs_FailedFormat(problems) : L.Jobs_DoneFormat(this.Jobs.Count);
        }
    }

    public event EventHandler<JobViewModel>? Started;

    /// <summary>
    /// Starts <paramref name="work"/> in the background. <paramref name="finished"/> runs on the UI thread once it
    /// ends (however it ends) and before <see cref="IsBusy"/> clears.
    /// </summary>
    public JobViewModel Start(
        string title,
        FileOperationKind kind,
        JobDestination? destination,
        Func<IProgress<OperationProgress>, CancellationToken, Task<OperationResult>> work,
        Func<JobViewModel, Task>? finished = null
    )
    {
        var job = new JobViewModel(title, kind, destination);
        job.PropertyChanged += this.OnJobPropertyChanged;
        this.Jobs.Insert(0, job);
        this.pending++;
        this.Notify();
        this.Started?.Invoke(this, job);
        _ = this.Run(job, work, finished);
        return job;
    }

    async Task Run(JobViewModel job, Func<IProgress<OperationProgress>, CancellationToken, Task<OperationResult>> work, Func<JobViewModel, Task>? finished)
    {
        var lastUpdate = 0L;
        var bytes = 0L;
        Exception? failure = null;
        // the whole job as one span: the connects and the like it does are inside it
        using var span = CommanderTelemetry.Span("job")?
            .SetTag("kind", KindTag(job.Kind))
            .SetTag("destination", DestinationTag(job.Destination));
        // created on the UI thread, so reports arrive there
        var progress = new Progress<OperationProgress>(p =>
        {
            bytes = Math.Max(bytes, p.BytesDone);
            // throttle UI updates
            var now = Environment.TickCount64;
            if (now - lastUpdate < 50 && p.ItemsDone < p.ItemsTotal)
                return;
            lastUpdate = now;
            if (job.IsRunning)
                job.Report(p);
        });

        try
        {
            job.Finish(await work(progress, job.Token));
        }
        catch (OperationCanceledException)
        {
            job.Cancelled();
        }
        catch (Exception ex)
        {
            failure = ex;
            job.Fail(ex.Message);
        }
        this.Measure(job, span, bytes, failure);

        try
        {
            if (finished != null)
                await finished(job);
        }
        catch
        {
            // a follow-up failing (a refresh, a toast) doesn't change what the job did
        }
        finally
        {
            this.pending--;
            this.Notify();
        }
    }

    /// <summary>
    /// The finished job, counted and timed - and, as usage, the action it was (Copy, Move, Delete...). Kinds, outcomes
    /// and counts only: never what was copied or where to.
    /// </summary>
    void Measure(JobViewModel job, System.Diagnostics.Activity? span, long bytes, Exception? failure)
    {
        var kind = KindTag(job.Kind);
        var outcome = job.State switch
        {
            JobState.Completed => "ok",
            JobState.CompletedWithErrors => "errors",
            JobState.Cancelled => "cancelled",
            _ => "failed"
        };
        var items = job.Result?.Processed ?? 0;
        var errors = job.Result?.Errors.Count ?? 0;

        span?.SetTag("items", items).SetTag("errors", errors).SetTag("bytes", bytes);
        span.End(outcome, failure);

        var tags = new System.Diagnostics.TagList { { "kind", kind }, { "outcome", outcome } };
        metrics.Jobs.Add(1, tags);
        metrics.JobDuration.Record(job.Duration.TotalSeconds, tags);
        var byKind = new KeyValuePair<string, object?>("kind", kind);
        if (items > 0)
            metrics.JobItems.Add(items, byKind);
        if (bytes > 0)
            metrics.JobBytes.Add(bytes, byKind);
        if (errors > 0)
            metrics.JobErrors.Add(errors, byKind);

        CommanderTelemetry.Action(job.Kind.ToString(), CommanderTelemetry.Tag("outcome", outcome), CommanderTelemetry.Tag("items", items), CommanderTelemetry.Tag("destination", DestinationTag(job.Destination)));
    }

    static string KindTag(FileOperationKind kind) => kind.ToString().ToLowerInvariant();

    /// <summary>Where the job's result went, as a kind of place: on this computer, on a server, or nowhere (a delete).</summary>
    static string DestinationTag(JobDestination? destination) => destination switch
    {
        null => "none",
        { Directory: var directory } when ShinyCommander.Core.Remote.RemotePath.IsRemote(directory) => "remote",
        _ => "local"
    };

    void OnJobPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(JobViewModel.State))
            this.Notify();
    }

    public void Remove(JobViewModel job)
    {
        if (job.IsRunning)
            return;

        job.PropertyChanged -= this.OnJobPropertyChanged;
        this.Jobs.Remove(job);
        this.Notify();
    }

    public void ClearFinished()
    {
        foreach (var job in this.Jobs.Where(x => x.IsFinished).ToList())
            this.Remove(job);
    }

    public void StopAll()
    {
        foreach (var job in this.Jobs)
            job.Stop();
    }

    /// <summary>Stops everything and waits (up to <paramref name="timeout"/>) for the jobs to clean up after themselves.</summary>
    public async Task StopAllAndWait(TimeSpan timeout)
    {
        var running = this.Jobs.Where(x => x.IsRunning).Select(x => x.Completion).ToList();
        this.StopAll();
        await Task.WhenAny(Task.WhenAll(running), Task.Delay(timeout));
    }

    void Notify()
    {
        this.OnPropertyChanged(nameof(this.RunningCount));
        this.OnPropertyChanged(nameof(this.HasJobs));
        this.OnPropertyChanged(nameof(this.IsEmpty));
        this.OnPropertyChanged(nameof(this.HasFinished));
        this.OnPropertyChanged(nameof(this.IsBusy));
        this.OnPropertyChanged(nameof(this.Summary));
    }
}

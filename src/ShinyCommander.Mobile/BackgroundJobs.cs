using System.ComponentModel;

namespace ShinyCommander;

/// <summary>
/// Copies, moves, deletes, packs and unpacks keep going when the app is left: each job the queue starts is mirrored
/// onto the platform's way of finishing user-started work - iOS 26's continued processing task (with the system's
/// progress UI) and an Android data-sync foreground service (a progress notification). Created once at startup.
/// </summary>
public sealed partial class BackgroundJobs
{
    readonly JobQueue jobs;

    public BackgroundJobs(JobQueue jobs)
    {
        this.jobs = jobs;
        jobs.Started += this.OnJobStarted;
        this.Initialize();
    }

    void OnJobStarted(object? sender, JobViewModel job)
    {
        this.Track(job);
        _ = this.WatchAsync(job);
    }

    async Task WatchAsync(JobViewModel job)
    {
        job.PropertyChanged += this.OnJobPropertyChanged;
        try
        {
            await job.Completion;
        }
        catch
        {
            // a failed or stopped job still ends here
        }
        job.PropertyChanged -= this.OnJobPropertyChanged;
        this.Finished(job);
    }

    void OnJobPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is JobViewModel job && e.PropertyName is nameof(JobViewModel.Progress) or nameof(JobViewModel.Detail))
            this.Progressed(job);
    }

    // the platform halves (Platforms/iOS, Platforms/Android)
    partial void Initialize();
    partial void Track(JobViewModel job);
    partial void Progressed(JobViewModel job);
    partial void Finished(JobViewModel job);
}

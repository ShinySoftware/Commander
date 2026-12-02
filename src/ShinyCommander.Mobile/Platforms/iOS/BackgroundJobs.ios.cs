using BackgroundTasks;

// every iOS 26 API here sits behind IsSupported (iOS 26+, not Mac Catalyst - which this app isn't built for); the
// analyzer doesn't follow that guard through the Catalyst case
#pragma warning disable CA1416

namespace ShinyCommander;

// iOS 26+: a continued processing task per job - the system shows its progress (Dynamic Island, Lock Screen) and lets
// it run on with the app in the background; when the system takes the time back the job is stopped, cleanly
public sealed partial class BackgroundJobs
{
    const string Prefix = "org.shiny.commander.job.";

    // iOS 26 (iPhone and iPad - not Mac Catalyst, which this app isn't built for)
    [System.Runtime.Versioning.SupportedOSPlatformGuard("ios26.0")]
    static bool IsSupported => OperatingSystem.IsIOSVersionAtLeast(26) && !OperatingSystem.IsMacCatalyst();

    [System.Runtime.Versioning.SupportedOSPlatformGuard("ios27.0")]
    static bool IsSupported27 => OperatingSystem.IsIOSVersionAtLeast(27) && !OperatingSystem.IsMacCatalyst();

    readonly Dictionary<string, JobViewModel> waiting = [];
    readonly Dictionary<JobViewModel, BGContinuedProcessingTask> running = [];
    int next;

    partial void Initialize()
    {
    }

    partial void Track(JobViewModel job)
    {
        if (!IsSupported)
            return;

        // continued processing tasks are registered as they're needed, each under its own identifier (the wildcard is
        // only in Info.plist: BGTaskSchedulerPermittedIdentifiers). Submitting without a registered handler throws an
        // Objective-C exception that ends the app - so a refused registration means no background task, not a crash.
        var id = Prefix + Interlocked.Increment(ref this.next);
        if (!BGTaskScheduler.Shared.Register(id, null, this.OnLaunch))
        {
            Console.WriteLine($"[ShinyCommander] continued processing not registered for {id}");
            return;
        }
        lock (this.waiting)
            this.waiting[id] = job;

        var request = new BGContinuedProcessingTaskRequest(id, job.Title, job.Detail)
        {
            // run now or not at all - a copy queued for later would surprise
            Strategy = BGContinuedProcessingTaskRequestSubmissionStrategy.Fail
        };
        try
        {
            if (IsSupported27)
            {
                BGTaskScheduler.Shared.Submit(request, error => this.OnSubmitted(id, error));
            }
            else
            {
#pragma warning disable CA1422 // the only overload before iOS 27
                BGTaskScheduler.Shared.Submit(request, out var error);
#pragma warning restore CA1422
                this.OnSubmitted(id, error);
            }
        }
        catch (ObjCRuntime.ObjCException ex)
        {
            // the job runs anyway - it just stops with the app if the app is left
            Console.WriteLine($"[ShinyCommander] continued processing refused: {ex.Message}");
            lock (this.waiting)
                this.waiting.Remove(id);
        }
    }

    void OnSubmitted(string id, Foundation.NSError? error)
    {
        if (error == null)
            return;

        System.Diagnostics.Debug.WriteLine($"[ShinyCommander] continued processing refused: {error.LocalizedDescription}");
        lock (this.waiting)
            this.waiting.Remove(id);
    }

    void OnLaunch(BGTask task)
    {
        if (!IsSupported || task is not BGContinuedProcessingTask processing)
            return;

        JobViewModel? job;
        lock (this.waiting)
        {
            this.waiting.Remove(task.Identifier, out job);
        }
        if (job == null || job.IsFinished)
        {
            task.SetTaskCompleted(job?.IsSucceeded ?? true);
            return;
        }

        processing.Progress.TotalUnitCount = 1000;
        task.ExpirationHandler = job.Stop;
        lock (this.running)
            this.running[job] = processing;
        this.Progressed(job);
    }

    partial void Progressed(JobViewModel job)
    {
        BGContinuedProcessingTask? task;
        lock (this.running)
            this.running.TryGetValue(job, out task);
        if (task == null || !IsSupported)
            return;

        task.Progress.CompletedUnitCount = (long)(Math.Clamp(job.Progress, 0, 1) * 1000);
        task.UpdateTitle(job.Title, job.Detail);
    }

    partial void Finished(JobViewModel job)
    {
        BGContinuedProcessingTask? task;
        lock (this.running)
            this.running.Remove(job, out task);
        task?.SetTaskCompleted(job.IsSucceeded);
    }
}

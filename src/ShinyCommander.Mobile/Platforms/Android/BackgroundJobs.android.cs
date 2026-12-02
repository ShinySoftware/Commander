using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;

namespace ShinyCommander;

// Android: a data-sync foreground service while any job runs, its notification showing what's going on
public sealed partial class BackgroundJobs
{
    readonly HashSet<JobViewModel> active = [];

    internal static BackgroundJobs? Current { get; private set; }

    partial void Initialize() => Current = this;

    partial void Track(JobViewModel job)
    {
        bool first;
        lock (this.active)
        {
            first = this.active.Count == 0;
            this.active.Add(job);
        }
        if (first)
            JobsService.Start();
        else
            JobsService.Update();
    }

    partial void Progressed(JobViewModel job) => JobsService.Update();

    partial void Finished(JobViewModel job)
    {
        bool last;
        lock (this.active)
        {
            this.active.Remove(job);
            last = this.active.Count == 0;
        }
        if (last)
            JobsService.Stop();
        else
            JobsService.Update();
    }

    /// <summary>The notification's text: the queue's summary, and the first running job's progress.</summary>
    internal (string Title, string Text, int Percent) Describe()
    {
        lock (this.active)
        {
            var job = this.active.FirstOrDefault();
            return (this.jobs.Summary, job?.Title ?? String.Empty, (int)((job?.Progress ?? 0) * 100));
        }
    }
}

[Android.App.Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class JobsService : Android.App.Service
{
    const string Channel = "jobs";
    const int NotificationId = 4401;

    public override IBinder? OnBind(Intent? intent) => null;

    public static void Start()
    {
        var context = Platform.AppContext;
        context.StartForegroundService(new Intent(context, typeof(JobsService)));
    }

    public static void Stop()
    {
        var context = Platform.AppContext;
        context.StopService(new Intent(context, typeof(JobsService)));
    }

    // a quick refresh of the notification - at most a few times a second (progress reports come fast)
    static long lastUpdate;

    public static void Update()
    {
        var now = System.Environment.TickCount64;
        if (now - Interlocked.Read(ref lastUpdate) < 400)
            return;

        Interlocked.Exchange(ref lastUpdate, now);
        var context = Platform.AppContext;
        if (NotificationManagerCompat.From(context).AreNotificationsEnabled())
            NotificationManagerCompat.From(context).Notify(NotificationId, CreateNotification(context));
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        CreateChannel(this);
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
            this.StartForeground(NotificationId, CreateNotification(this), ForegroundService.TypeDataSync);
        else
            this.StartForeground(NotificationId, CreateNotification(this));
        return StartCommandResult.NotSticky;
    }

    static void CreateChannel(Context context)
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O || context.GetSystemService(NotificationService) is not NotificationManager manager)
            return;

        manager.CreateNotificationChannel(new NotificationChannel(Channel, "File operations", NotificationImportance.Low));
    }

    static Notification CreateNotification(Context context)
    {
        var (title, text, percent) = BackgroundJobs.Current?.Describe() ?? ("ShinyCommander", String.Empty, 0);
        var open = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? String.Empty);
        var pending = open == null ? null : PendingIntent.GetActivity(context, 0, open, PendingIntentFlags.Immutable);
        return new NotificationCompat.Builder(context, Channel)
            .SetSmallIcon(Resource.Mipmap.appicon)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetProgress(100, percent, percent == 0)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetContentIntent(pending)
            .Build();
    }
}

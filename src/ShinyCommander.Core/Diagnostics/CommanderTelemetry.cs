using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ShinyCommander.Core.Diagnostics;

/// <summary>
/// The app's activities: spans for the work it does (traces) and, tagged <see cref="UsageTag"/>, the screens it shows
/// and the actions people take (usage). Whatever listens to <see cref="SourceName"/> gets them - Glint does, while
/// the user lets it (Settings › About), and starting one costs next to nothing when nothing listens.
/// </summary>
/// <remarks>
/// What goes in a tag is never a path, a file or folder name, a server, a user name or anything typed: only kinds,
/// protocols, outcomes and counts - nothing that says what someone has on their disk.
/// </remarks>
public static class CommanderTelemetry
{
    /// <summary>The activity source's and meter's name.</summary>
    public const string SourceName = "ShinyCommander";

    /// <summary>Glint's tag for usage (GlintActivity.UsageTag): an activity carrying it is a screen view or an action, not a span.</summary>
    public const string UsageTag = "glint.usage";

    public static readonly ActivitySource Source = new(SourceName);

    /// <summary>A screen shown: a page, or a mode a panel switched to (Git, Code hosting...).</summary>
    public static void Screen(string name)
        => Source.StartActivity(name)?.SetTag(UsageTag, "screen").Dispose();

    /// <summary>Something done: Copy, Find Files, Multi-Rename... with a few tags that say how, never what on.</summary>
    public static void Action(string name, params ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        using var activity = Source.StartActivity(name);
        if (activity == null)
            return;
        activity.SetTag(UsageTag, "action");
        foreach (var tag in tags)
            activity.SetTag(tag.Key, tag.Value);
    }

    /// <summary>A tag for <see cref="Action"/>: a kind, an outcome or a count - never a name or a path.</summary>
    public static KeyValuePair<string, object?> Tag(string key, object? value) => new(key, value);

    /// <summary>A span around some work, ended by disposing it; null when nothing listens.</summary>
    public static Activity? Span(string name) => Source.StartActivity(name);

    /// <summary>Ends a span as it went: ok, cancelled, or failed with its exception's type (never its message).</summary>
    public static void End(this Activity? activity, string outcome, Exception? exception = null)
    {
        if (activity == null)
            return;
        activity.SetTag("outcome", outcome);
        if (exception != null)
        {
            activity.SetTag("error.type", exception.GetType().FullName);
            activity.SetStatus(ActivityStatusCode.Error);
        }
        else if (outcome is "ok" or "cancelled")
        {
            activity.SetStatus(ActivityStatusCode.Ok);
        }
        else
        {
            activity.SetStatus(ActivityStatusCode.Error);
        }
    }

    /// <summary>"ok", "cancelled" or "failed", for an exception that ended some work (null: it didn't).</summary>
    public static string Outcome(Exception? exception) => exception switch
    {
        null => "ok",
        OperationCanceledException => "cancelled",
        _ => "failed"
    };
}

/// <summary>
/// The app's metrics, made through <see cref="IMeterFactory"/> (Microsoft.Extensions.Diagnostics' <c>AddMetrics</c>) so the
/// meter belongs to the app's services. Same rules as <see cref="CommanderTelemetry"/>: kinds, protocols and outcomes as
/// tags, never names or paths.
/// </summary>
public sealed class CommanderMetrics
{
    public CommanderMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(CommanderTelemetry.SourceName);

        this.Jobs = meter.CreateCounter<long>("commander.jobs", "{job}", "Background jobs finished (copy, move, delete, pack, unpack, git), by kind and outcome");
        this.JobDuration = meter.CreateHistogram<double>("commander.job.duration", "s", "How long a background job took, by kind and outcome");
        this.JobItems = meter.CreateCounter<long>("commander.job.items", "{item}", "Items a background job processed, by kind");
        this.JobBytes = meter.CreateCounter<long>("commander.job.bytes", "By", "Bytes a background job moved, by kind");
        this.JobErrors = meter.CreateCounter<long>("commander.job.errors", "{error}", "Items a background job couldn't process, by kind");

        this.RemoteConnects = meter.CreateCounter<long>("commander.remote.connects", "{connection}", "Connections opened to servers and storage accounts, by protocol and outcome");
        this.RemoteConnectDuration = meter.CreateHistogram<double>("commander.remote.connect.duration", "s", "How long connecting took, by protocol and outcome");

        this.Searches = meter.CreateCounter<long>("commander.searches", "{search}", "Find Files runs, by kind (names or contents) and outcome");
        this.SearchDuration = meter.CreateHistogram<double>("commander.search.duration", "s", "How long a Find Files run took");
        this.SearchResults = meter.CreateHistogram<long>("commander.search.results", "{file}", "Files a Find Files run found");

        this.Compares = meter.CreateCounter<long>("commander.compares", "{comparison}", "Directory comparisons, by outcome");
        this.Renames = meter.CreateCounter<long>("commander.renames", "{file}", "Files renamed by Multi-Rename");
        this.UpdateChecks = meter.CreateCounter<long>("commander.update.checks", "{check}", "Checks for a new release, by outcome");
        this.Previews = meter.CreateCounter<long>("commander.previews", "{preview}", "Files shown in the preview pane, by previewer");
    }

    public Counter<long> Jobs { get; }
    public Histogram<double> JobDuration { get; }
    public Counter<long> JobItems { get; }
    public Counter<long> JobBytes { get; }
    public Counter<long> JobErrors { get; }

    public Counter<long> RemoteConnects { get; }
    public Histogram<double> RemoteConnectDuration { get; }

    public Counter<long> Searches { get; }
    public Histogram<double> SearchDuration { get; }
    public Histogram<long> SearchResults { get; }

    public Counter<long> Compares { get; }
    public Counter<long> Renames { get; }
    public Counter<long> UpdateChecks { get; }
    public Counter<long> Previews { get; }
}

using System.Reflection;
using System.Text.RegularExpressions;
using Shiny.Glint.Client;
using Shiny.Glint.Protocol;
using ShinyCommander.Core.Diagnostics;

namespace ShinyCommander.Services;

/// <summary>
/// Telemetry: crash and error reports, usage and traces to Glint (Shiny Software's monitor), and the app's metrics.
/// </summary>
/// <remarks>
/// <para>
/// Only a release build carries the Glint project's key (the GLINT_KEY secret, stamped by the release workflow): every
/// other build registers no client and sends nothing. The metrics (<see cref="CommanderMetrics"/>, through
/// <c>AddMetrics</c>' <see cref="System.Diagnostics.Metrics.IMeterFactory"/>) are always there for a listener, and cost
/// nothing without one.
/// </para>
/// <para>
/// What the user decides (Settings › About): crash and error reports are on unless turned off; usage - screens, actions
/// and the spans timing work - is off until turned on. Both are asked as each report is made, so a change applies at once.
/// </para>
/// <para>
/// Nothing that says what's on the computer is sent: messages go through <see cref="TelemetryScrubber"/>, the device's own
/// name and HTTP requests (private servers' addresses) are left out, and a tap's label is kept only when it reads like
/// an automation id (one word, no spaces) - text a control showed may be a bookmark's or folder's name.
/// </para>
/// </remarks>
public static partial class AppTelemetry
{
    /// <summary>The Glint project's ingest key this build was stamped with, or null (a local build: no telemetry).</summary>
    public static string? IngestKey { get; } = typeof(AppTelemetry).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(x => x.Key == "GlintKey")?.Value is { Length: > 0 } key ? key : DebugOverride("SHINYCOMMANDER_GLINT_KEY");

    /// <summary>
    /// A debug build only: SHINYCOMMANDER_GLINT_KEY and SHINYCOMMANDER_GLINT_ENDPOINT send to a server of your own (a
    /// capture server, to see exactly what leaves the app). A release build never reads them.
    /// </summary>
    static string? DebugOverride(string variable)
    {
#if DEBUG
        return Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value ? value : null;
#else
        return null;
#endif
    }

    /// <summary>Reports can be sent from this build: the switches in Settings mean something.</summary>
    public static bool IsConfigured => IngestKey != null;

    public static MauiAppBuilder UseAppTelemetry(this MauiAppBuilder builder)
    {
        builder.Services.AddMetrics();
        builder.Services.AddSingleton<CommanderMetrics>();

        if (IngestKey is not { } key)
            return builder;

        builder.UseGlint((sp, o) =>
        {
            var settings = sp.GetRequiredService<AppSettings>();
            o.ApiKey = key;
            if (DebugOverride("SHINYCOMMANDER_GLINT_ENDPOINT") is { } endpoint)
                o.Endpoint = new Uri(endpoint);
            o.IsEnabled = () => !settings.NoCrashReports;
            o.IsUsageEnabled = () => settings.ShareUsage;
            o.ActivitySources.Add(CommanderTelemetry.SourceName);
            o.InAppPrefixes.Add("ShinyCommander");
            o.SendDeviceName = false;
            o.Breadcrumbs.Http = false;
            o.ScrubText = TelemetryScrubber.Scrub;
            o.BeforeBreadcrumb = KeepOnlyNamedTaps;
        });
        return builder;
    }

    /// <summary>
    /// Screens as they're shown: every page that appears, by its type (MainPage, SettingsPage...). The panel modes (Git,
    /// Code hosting, Connections) aren't pages - MainViewModel reports those itself.
    /// </summary>
    public static void TrackScreens(Application app) => app.PageAppearing += OnPageAppearing;

    static void OnPageAppearing(object? sender, Page page)
    {
        if (page is not NavigationPage and not Shell)
            CommanderTelemetry.Screen(page.GetType().Name);
    }

    /// <summary>
    /// A tap's breadcrumb keeps its label - "Tapped \"ribbon-Copy\"" - only when it reads like an automation id; a
    /// button's or menu item's own text may be a folder's or bookmark's name, and becomes the element's type.
    /// </summary>
    static Breadcrumb? KeepOnlyNamedTaps(Breadcrumb crumb)
    {
        if (crumb.Type != BreadcrumbType.UserAction || crumb.Message is not { } message)
            return crumb;
        var quoted = QuotedLabel().Match(message);
        if (quoted.Success && !AutomationIdLike().IsMatch(quoted.Groups["label"].Value))
        {
            var element = crumb.Data?.GetValueOrDefault("element") ?? "element";
            crumb.Message = $"{message[..quoted.Index].TrimEnd()} {element}";
        }
        return crumb;
    }

    [GeneratedRegex("\"(?<label>[^\"]*)\"")]
    private static partial Regex QuotedLabel();

    // LeftPathEdit, ribbon-CheckForUpdates, SettingsShareUsage: one token, no spaces
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_\-.]*$")]
    private static partial Regex AutomationIdLike();
}

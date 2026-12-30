using ShinyCommander.Core.Platform;

namespace ShinyCommander.Services;

/// <summary>Opens a link in the default browser. Use this, not MAUI's <c>Launcher</c>, for every web link.</summary>
/// <remarks>
/// On Linux it starts xdg-open and leaves it to run on its own. maui-labs' Linux launcher waits on xdg-open and then
/// kills its process tree, and the browser it just started goes with it: seen with snap Firefox on Ubuntu 26.04,
/// where the link opened for a second and closed. Elsewhere it's MAUI's launcher.
/// </remarks>
public static class Links
{
    public static Task OpenAsync(Uri uri)
    {
        if (!OperatingSystem.IsLinux())
            return Launcher.Default.OpenAsync(uri);

        ShellLauncher.OpenWithDefaultApp(uri.ToString());
        return Task.CompletedTask;
    }
}

using System.Runtime.InteropServices;
using Microsoft.Maui.ApplicationModel;
using Shiny;
using ShinyCommander.Services;

namespace ShinyCommander;

/// <summary>
/// New releases on Windows: the update window's Download opens the release's installer for this architecture in the
/// browser. The installer is per-user with a fixed AppId, so running it upgrades this copy in place.
/// </summary>
/// <remarks>
/// Not installed from here: the installer is unsigned, so there's nothing to check a download against the way the Mac
/// updater checks its signing team - the user runs it, past SmartScreen, as they did the first one.
/// </remarks>
[Singleton]
sealed class WindowsReleaseDownload : IAppUpdater
{
    // the architecture this copy was installed for: the x64 build on an Arm PC stays x64 unless the user picks otherwise
    static readonly string Arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    // the release workflow's name for it (installers/windows/ShinyCommander.iss, OutputBaseFilename)
    public string AssetName(string version) => $"ShinyCommander-{version}-windows-{Arch}-setup.exe";

    public bool InstallsInPlace => false;

    public async Task InstallAsync(AppRelease release, IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (!await Launcher.Default.OpenAsync(release.Download).ConfigureAwait(true))
            throw new InvalidOperationException(release.Download.ToString());
    }
}

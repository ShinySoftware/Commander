using System.Runtime.InteropServices;
using Microsoft.Maui.ApplicationModel;
using Shiny;
using ShinyCommander.Services;

namespace ShinyCommander;

/// <summary>
/// New releases on Linux: the update window's Download opens the release's .deb or .rpm for this architecture in the
/// browser, for the software centre (or apt / dnf) to install over this one.
/// </summary>
/// <remarks>
/// Not installed from here: the packages put the app in /opt and /usr, which belong to root and to the package
/// manager - replacing the files itself would leave dpkg / rpm describing a version that isn't there.
/// </remarks>
[Singleton]
sealed class LinuxReleaseDownload : IAppUpdater
{
    static readonly string Arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
    static readonly string Format = PackageFormat();

    // the release workflow's name for it (the Package step of .github/workflows/release.yml)
    public string AssetName(string version) => $"ShinyCommander-{version}-linux-{Arch}.{Format}";

    public bool InstallsInPlace => false;

    public async Task InstallAsync(AppRelease release, IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (!await Launcher.Default.OpenAsync(release.Download).ConfigureAwait(true))
            throw new InvalidOperationException(release.Download.ToString());
    }

    /// <summary>
    /// The package this copy came in: dpkg's record of it when there is one, then the system's own kind - Debian and
    /// its family take a .deb, anything with rpm an .rpm. A .deb when nothing says otherwise.
    /// </summary>
    static string PackageFormat()
    {
        if (File.Exists("/var/lib/dpkg/info/shinycommander.list"))
            return "deb";
        if (File.Exists("/etc/debian_version"))
            return "deb";
        return File.Exists("/usr/bin/rpm") || File.Exists("/bin/rpm") ? "rpm" : "deb";
    }
}

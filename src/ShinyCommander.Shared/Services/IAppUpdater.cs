namespace ShinyCommander.Services;

/// <summary>
/// Where a head's releases come from, and how one is put in place. Optional - a head without one (the phone and
/// tablet apps, whose stores update them) never checks for updates.
/// </summary>
public interface IAppUpdater
{
    /// <summary>
    /// The release asset this head installs, for a version: ShinyCommander-1.2.0-macos-arm64.zip. A release without
    /// it - one still being built - isn't offered.
    /// </summary>
    string AssetName(string version);

    /// <summary>
    /// True where <see cref="InstallAsync"/> puts the release in place itself and restarts (macOS). False where it
    /// only opens the download in the browser for the user to run (Windows, Linux): the update window then says
    /// Download, not Install and Restart, and closes once it has.
    /// </summary>
    bool InstallsInPlace { get; }

    /// <summary>
    /// Downloads, checks and installs the release, then quits so it can start again as the new version - or, where
    /// it doesn't install in place, opens the release's download.
    /// Throws, with a message fit to show, when it can't.
    /// </summary>
    /// <param name="progress">The download, from 0 to 1.</param>
    Task InstallAsync(AppRelease release, IProgress<double> progress, CancellationToken cancellationToken);
}

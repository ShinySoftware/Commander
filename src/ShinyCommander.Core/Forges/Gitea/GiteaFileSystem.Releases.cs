using ShinyCommander.Core.GitHub;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Forges.Gitea;

/// <summary>
/// Releases as folders, as on GitHub: <c>/owner/repo/@releases/v1.2/app.zip</c>. Copying an attachment out downloads
/// it, copying a file into a release uploads it (replacing one of the same name), a new folder in @releases drafts a
/// release for that tag on the default branch, and deleting a release removes the release (its tag stays).
/// </summary>
public sealed partial class GiteaFileSystem
{
    /// <summary>The folder beside a repository's branches that holds its releases.</summary>
    public const string ReleasesFolder = GitHubFileSystem.ReleasesFolder;

    static bool IsReleases(GitHubPath at) => at.Level >= GitHubLevel.Branch && at.Branch == ReleasesFolder;

    /// <summary>"v1.2" or "v1.2/app.zip" under @releases: the release's tag and, if any, the attachment's name.</summary>
    static (string Tag, string? Asset) ReleasePart(GitHubPath at)
    {
        var parts = at.File.Split('/', 2);
        return (GitHubPath.DecodeBranch(parts[0]), parts.Length > 1 ? parts[1] : null);
    }

    public async Task<List<GiteaRelease>> GetReleasesAsync(GitHubPath at, CancellationToken ct = default)
        => await client.GetAllAsync($"repos/{at.RepoPath}/releases", J.ListGiteaRelease, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No repository {at.Owner}/{at.Repo}");

    async Task<GiteaRelease?> FindReleaseAsync(GitHubPath at, CancellationToken ct)
    {
        var (tag, _) = ReleasePart(at);
        var releases = await this.GetReleasesAsync(at, ct).ConfigureAwait(false);
        return releases.FirstOrDefault(x => x.TagName == tag);
    }

    static DateTime ReleaseDate(GiteaRelease r) => Local(r.PublishedAt ?? r.CreatedAt);

    static RemoteItem AssetItem(GiteaAsset a) => new(a.Name, false, a.Size, Local(a.CreatedAt));

    async Task<IReadOnlyList<RemoteItem>> ListReleasesAsync(GitHubPath at, CancellationToken ct)
    {
        if (at.Level == GitHubLevel.Branch)
        {
            var releases = await this.GetReleasesAsync(at, ct).ConfigureAwait(false);
            return releases.Select(x => new RemoteItem(GitHubPath.EncodeBranch(x.TagName), true, 0, ReleaseDate(x))).ToList();
        }

        var (_, asset) = ReleasePart(at);
        var release = asset == null ? await this.FindReleaseAsync(at, ct).ConfigureAwait(false) : null;
        if (release == null)
            throw new DirectoryNotFoundException($"No release {at.File}");
        return (release.Assets ?? []).Select(AssetItem).ToList();
    }

    async Task<RemoteItem?> GetReleaseItemAsync(GitHubPath at, CancellationToken ct)
    {
        if (at.Level == GitHubLevel.Branch)
            return new RemoteItem(ReleasesFolder, true, 0, DateTime.MinValue);

        var release = await this.FindReleaseAsync(at, ct).ConfigureAwait(false);
        if (release == null)
            return null;

        var (_, assetName) = ReleasePart(at);
        if (assetName == null)
            return new RemoteItem(GitHubPath.EncodeBranch(release.TagName), true, 0, ReleaseDate(release));

        var asset = release.Assets?.FirstOrDefault(x => x.Name == assetName);
        return asset == null ? null : AssetItem(asset);
    }

    async Task<(GiteaRelease Release, GiteaAsset? Asset, string Name)> FindAssetAsync(GitHubPath at, CancellationToken ct)
    {
        var (_, name) = ReleasePart(at);
        if (name == null || name.Contains('/'))
            throw new IOException("Release attachments are files directly inside a release folder");

        var release = await this.FindReleaseAsync(at, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No release {ReleasePart(at).Tag} - make the folder first to draft one");
        return (release, release.Assets?.FirstOrDefault(x => x.Name == name), name);
    }

    async Task<Stream> OpenAssetAsync(GitHubPath at, CancellationToken ct)
    {
        var (release, asset, name) = await this.FindAssetAsync(at, ct).ConfigureAwait(false);
        if (asset == null)
            throw new FileNotFoundException($"{name} not found");
        return await client.OpenStreamAsync(this.DownloadUrl(at, release, asset), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Where an attachment downloads from. browser_download_url is built from the server's ROOT_URL, which is often
    /// wrong on a LAN install - and the token goes with the request - so it's only used when it names this server.
    /// </summary>
    Uri DownloadUrl(GitHubPath at, GiteaRelease release, GiteaAsset asset)
    {
        var given = Absolute(asset.BrowserDownloadUrl);
        var ours = given != null
            && given.Scheme == client.WebBase.Scheme
            && String.Equals(given.Authority, client.WebBase.Authority, StringComparison.OrdinalIgnoreCase);
        if (ours)
            return given!;
        return new Uri(client.WebBase, $"{at.RepoPath}/releases/download/{Uri.EscapeDataString(release.TagName)}/{Uri.EscapeDataString(asset.Name)}");
    }

    static Uri? Absolute(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null;

    async Task UploadAssetAsync(GitHubPath at, Stream content, long length, CancellationToken ct)
    {
        var (release, existing, name) = await this.FindAssetAsync(at, ct).ConfigureAwait(false);
        // two attachments may share a name on Gitea - the old one goes first, the way a copy over a file replaces it
        if (existing != null)
            await client.SendAsync(HttpMethod.Delete, $"repos/{at.RepoPath}/releases/{release.Id}/assets/{existing.Id}", ct).ConfigureAwait(false);
        await client.UploadAttachmentAsync($"repos/{at.RepoPath}/releases/{release.Id}/assets", name, content, length, ct).ConfigureAwait(false);
    }

    async Task CreateReleaseAsync(GitHubPath at, CancellationToken ct)
    {
        var (tag, asset) = ReleasePart(at);
        if (at.Level == GitHubLevel.Branch || asset != null)
            throw new NotSupportedException("Make a folder inside @releases to draft a release");

        var repo = await this.GetRepoAsync(at, ct).ConfigureAwait(false);
        var body = new GiteaNewRelease(tag, tag, Draft: true, repo.DefaultBranch);
        await client.SendAsync(HttpMethod.Post, $"repos/{at.RepoPath}/releases", body, J.GiteaNewRelease, J.GiteaRelease, ct).ConfigureAwait(false);
    }

    async Task DeleteAssetAsync(GitHubPath at, CancellationToken ct)
    {
        var (release, asset, name) = await this.FindAssetAsync(at, ct).ConfigureAwait(false);
        if (asset == null)
            throw new FileNotFoundException($"{name} not found");
        await client.SendAsync(HttpMethod.Delete, $"repos/{at.RepoPath}/releases/{release.Id}/assets/{asset.Id}", ct).ConfigureAwait(false);
    }

    async Task DeleteReleaseAsync(GitHubPath at, CancellationToken ct)
    {
        if (at.Level == GitHubLevel.Branch)
            throw new NotSupportedException("@releases isn't a branch - delete the releases inside it");

        var release = await this.FindReleaseAsync(at, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No release {at.File}");
        await client.SendAsync(HttpMethod.Delete, $"repos/{at.RepoPath}/releases/{release.Id}", ct).ConfigureAwait(false);
    }

    async Task RenameAssetAsync(GitHubPath a, GitHubPath b, CancellationToken ct)
    {
        var (fromTag, fromName) = ReleasePart(a);
        var (toTag, toName) = ReleasePart(b);
        if (!IsReleases(a) || !IsReleases(b) || fromName == null || toName == null || fromTag != toTag || !a.SameBranch(b))
            throw new NotSupportedException("Attachments can only be renamed within their release");

        var (release, asset, _) = await this.FindAssetAsync(a, ct).ConfigureAwait(false);
        if (asset == null)
            throw new FileNotFoundException($"{fromName} not found");
        await client.SendAsync(HttpMethod.Patch, $"repos/{a.RepoPath}/releases/{release.Id}/assets/{asset.Id}", new GiteaAssetRename(toName), J.GiteaAssetRename, J.GiteaAsset, ct).ConfigureAwait(false);
    }
}

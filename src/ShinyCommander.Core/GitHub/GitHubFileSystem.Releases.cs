using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.GitHub;

/// <summary>
/// Releases as folders: <c>/owner/repo/@releases/v1.2/app.zip</c>. Copying an asset out downloads it, copying a file
/// into a release uploads it (replacing one of the same name), a new folder in @releases drafts a release for that
/// tag, and deleting a release removes the release (its tag stays).
/// </summary>
public sealed partial class GitHubFileSystem
{
    /// <summary>The folder beside a repository's branches that holds its releases.</summary>
    public const string ReleasesFolder = "@releases";

    static bool IsReleases(GitHubPath at) => at.Level >= GitHubLevel.Branch && at.Branch == ReleasesFolder;

    /// <summary>"v1.2" or "v1.2/app.zip" under @releases: the release's tag and, if any, the asset's name.</summary>
    static (string Tag, string? Asset) ReleasePart(GitHubPath at)
    {
        var parts = at.File.Split('/', 2);
        return (GitHubPath.DecodeBranch(parts[0]), parts.Length > 1 ? parts[1] : null);
    }

    public async Task<List<GitHubRelease>> GetReleasesAsync(GitHubPath at, CancellationToken ct = default)
        => await client.GetAllAsync($"repos/{at.RepoPath}/releases", GitHubJsonContext.Default.ListGitHubRelease, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No repository {at.Owner}/{at.Repo}");

    async Task<GitHubRelease?> FindReleaseAsync(GitHubPath at, CancellationToken ct)
    {
        var (tag, _) = ReleasePart(at);
        var releases = await this.GetReleasesAsync(at, ct).ConfigureAwait(false);
        return releases.FirstOrDefault(x => x.TagName == tag);
    }

    static DateTime ReleaseDate(GitHubRelease r) => Local(r.PublishedAt ?? r.CreatedAt);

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
        return release.Assets.Select(x => new RemoteItem(x.Name, false, x.Size, Local(x.UpdatedAt))).ToList();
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

        var asset = release.Assets.FirstOrDefault(x => x.Name == assetName);
        return asset == null ? null : new RemoteItem(asset.Name, false, asset.Size, Local(asset.UpdatedAt));
    }

    async Task<(GitHubRelease Release, GitHubAsset? Asset, string Name)> FindAssetAsync(GitHubPath at, CancellationToken ct)
    {
        var (_, name) = ReleasePart(at);
        if (name == null || name.Contains('/'))
            throw new IOException("Release assets are files directly inside a release folder");

        var release = await this.FindReleaseAsync(at, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No release {ReleasePart(at).Tag} - make the folder first to draft one");
        return (release, release.Assets.FirstOrDefault(x => x.Name == name), name);
    }

    async Task<Stream> OpenAssetAsync(GitHubPath at, CancellationToken ct)
    {
        var (_, asset, name) = await this.FindAssetAsync(at, ct).ConfigureAwait(false);
        if (asset == null)
            throw new FileNotFoundException($"{name} not found");
        return await client.OpenAssetAsync(at.RepoPath, asset.Id, ct).ConfigureAwait(false);
    }

    async Task UploadAssetAsync(GitHubPath at, Stream content, long length, CancellationToken ct)
    {
        var (release, existing, name) = await this.FindAssetAsync(at, ct).ConfigureAwait(false);
        // an asset's name is unique in its release - the old one goes first, the way a copy over a file replaces it
        if (existing != null)
            await client.SendAsync(HttpMethod.Delete, $"repos/{at.RepoPath}/releases/assets/{existing.Id}", ct).ConfigureAwait(false);
        await client.UploadAssetAsync(release.UploadUrl, name, content, length, ct).ConfigureAwait(false);
    }

    async Task CreateReleaseAsync(GitHubPath at, CancellationToken ct)
    {
        var (tag, asset) = ReleasePart(at);
        if (at.Level == GitHubLevel.Branch || asset != null)
            throw new NotSupportedException("Make a folder inside @releases to draft a release");

        await client.SendAsync(HttpMethod.Post, $"repos/{at.RepoPath}/releases", new NewRelease(tag, tag), GitHubJsonContext.Default.NewRelease, GitHubJsonContext.Default.GitHubRelease, ct).ConfigureAwait(false);
    }

    async Task DeleteAssetAsync(GitHubPath at, CancellationToken ct)
    {
        var (_, asset, name) = await this.FindAssetAsync(at, ct).ConfigureAwait(false);
        if (asset == null)
            throw new FileNotFoundException($"{name} not found");
        await client.SendAsync(HttpMethod.Delete, $"repos/{at.RepoPath}/releases/assets/{asset.Id}", ct).ConfigureAwait(false);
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
            throw new NotSupportedException("Assets can only be renamed within their release");

        var (_, asset, _) = await this.FindAssetAsync(a, ct).ConfigureAwait(false);
        if (asset == null)
            throw new FileNotFoundException($"{fromName} not found");
        await client.SendAsync(HttpMethod.Patch, $"repos/{a.RepoPath}/releases/assets/{asset.Id}", new AssetRename(toName), GitHubJsonContext.Default.AssetRename, GitHubJsonContext.Default.GitHubAsset, ct).ConfigureAwait(false);
    }
}

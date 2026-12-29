using System.Net;
using ShinyCommander.Core.Forges;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.GitHub;

/// <summary>
/// GitHub accounts, repositories and branches as folders: <c>gh://me/owner/repo/branch/src/app.cs</c>. Reading
/// fetches a branch's whole tree once (cached briefly) so folders open without a call each; every change - a file
/// written, deleted or renamed, a folder made - is one commit on the branch, made through the Git Data API.
/// Making a folder in a repository makes a branch; in an account, a (private) repository.
/// </summary>
public sealed class GitHubProvider(HttpMessageHandler? handler = null) : IForgeProvider
{
    public IReadOnlyList<RemoteProtocol> Protocols { get; } = [RemoteProtocol.GitHub];

    public ForgeKind Kind => ForgeKind.GitHub;

    public async Task<string> WhoAmIAsync(RemoteConnection connection, string token, CancellationToken ct = default)
    {
        using var client = new GitHubClient(token, connection.Host, handler);
        return (await client.GetUserAsync(ct).ConfigureAwait(false)).Login;
    }

    public ForgeLocation? Locate(string innerPath)
    {
        var at = GitHubPath.Parse(innerPath);
        if (at.Level < GitHubLevel.Repo)
            return null;
        var branch = at.Level == GitHubLevel.Repo || at.Branch == GitHubFileSystem.ReleasesFolder ? null : at.Branch;
        return new ForgeLocation($"{at.Owner}/{at.Repo}", branch, branch == null ? null : at.File);
    }

    public string PathOf(ForgeLocation at) => ForgePaths.OwnerRepo(at);

    public string? RepoFromRemote(RemoteConnection connection, string remoteUrl)
        => GitRemoteUrl.Parse(remoteUrl) is { Segments.Count: 2 } url && url.Host == GitHubClient.NormalizeHost(connection.Host)
            ? $"{url.Segments[0]}/{url.Segments[1]}"
            : null;

    public string GitAuthorization(RemoteConnection connection, string token) => GitRemoteUrl.Basic("x-access-token", token);

    public async Task<IRemoteFileSystem> ConnectAsync(RemoteConnection connection, string? secret, CancellationToken ct = default)
    {
        if (String.IsNullOrWhiteSpace(secret))
            throw new RemoteAuthenticationException("Sign in to GitHub first");

        var client = new GitHubClient(secret, connection.Host, handler);
        try
        {
            var user = await client.GetUserAsync(ct).ConfigureAwait(false);
            return new GitHubFileSystem(client, user.Login);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}

public sealed partial class GitHubFileSystem(GitHubClient client, string login) : IRemoteFileSystem, IForgeSession
{
    /// <summary>How long a branch's tree is trusted before the branch head is checked again.</summary>
    internal static TimeSpan SnapshotLifetime { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>The Git Data API takes blobs up to 100 MB.</summary>
    public const long MaxFileSize = 100L * 1024 * 1024;

    const string FileMode = "100644";
    const string ExecutableMode = "100755";
    const string CommitSuffix = " (via Shiny Commander)";

    readonly Dictionary<string, Snapshot> snapshots = new(StringComparer.OrdinalIgnoreCase);
    readonly object gate = new();

    public string Login => login;

    public GitHubClient Client => client;

    public IForgeService Forge => field ??= new GitHubForge(client, login);

    /// <summary>A branch's files at one commit: every entry by path, and each folder's children.</summary>
    sealed record Snapshot(string CommitSha, DateTime Date, Dictionary<string, GitHubTreeEntry> Entries, Dictionary<string, List<GitHubTreeEntry>> Children, bool Truncated)
    {
        public DateTime CheckedAt { get; set; } = DateTime.UtcNow;
    }

    static string SnapshotKey(GitHubPath at) => $"{at.Owner}/{at.Repo}/{at.Branch}";

    #region reading

    public async Task<IReadOnlyList<RemoteItem>> ListAsync(string path, CancellationToken ct = default)
    {
        var at = GitHubPath.Parse(path);
        if (IsReleases(at))
            return await this.ListReleasesAsync(at, ct).ConfigureAwait(false);

        return at.Level switch
        {
            GitHubLevel.Root => await this.ListOwnersAsync(ct).ConfigureAwait(false),
            GitHubLevel.Owner => await this.ListReposAsync(at.Owner, ct).ConfigureAwait(false),
            GitHubLevel.Repo => await this.ListBranchesAsync(at, ct).ConfigureAwait(false),
            _ => await this.ListTreeAsync(at, ct).ConfigureAwait(false)
        };
    }

    async Task<IReadOnlyList<RemoteItem>> ListOwnersAsync(CancellationToken ct)
    {
        var orgs = await client.GetAllAsync("user/orgs", GitHubJsonContext.Default.ListGitHubOwner, ct).ConfigureAwait(false) ?? [];
        return orgs.Select(x => x.Login)
            .Prepend(login)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(x => new RemoteItem(x, true, 0, DateTime.MinValue))
            .ToList();
    }

    /// <summary>An account's repositories: yours include private ones, an organisation's what you can see.</summary>
    public async Task<List<GitHubRepo>> GetReposAsync(string owner, CancellationToken ct = default)
    {
        var o = Uri.EscapeDataString(owner);
        var repos = String.Equals(owner, login, StringComparison.OrdinalIgnoreCase)
            ? await client.GetAllAsync("user/repos?affiliation=owner&sort=pushed", GitHubJsonContext.Default.ListGitHubRepo, ct).ConfigureAwait(false)
            : await client.GetAllAsync($"orgs/{o}/repos?type=all&sort=pushed", GitHubJsonContext.Default.ListGitHubRepo, ct).ConfigureAwait(false)
              ?? await client.GetAllAsync($"users/{o}/repos?sort=pushed", GitHubJsonContext.Default.ListGitHubRepo, ct).ConfigureAwait(false);
        return repos ?? throw new DirectoryNotFoundException($"No GitHub account named {owner}");
    }

    async Task<IReadOnlyList<RemoteItem>> ListReposAsync(string owner, CancellationToken ct)
    {
        var repos = await this.GetReposAsync(owner, ct).ConfigureAwait(false);
        return repos.Select(x => new RemoteItem(x.Name, true, 0, Local(x.PushedAt ?? x.UpdatedAt))).ToList();
    }

    async Task<IReadOnlyList<RemoteItem>> ListBranchesAsync(GitHubPath at, CancellationToken ct)
    {
        var branches = await client.GetAllAsync($"repos/{at.RepoPath}/branches", GitHubJsonContext.Default.ListGitHubBranch, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No repository {at.Owner}/{at.Repo}");
        return branches
            .Select(x => new RemoteItem(GitHubPath.EncodeBranch(x.Name), true, 0, DateTime.MinValue))
            .Append(new RemoteItem(ReleasesFolder, true, 0, DateTime.MinValue))
            .ToList();
    }

    async Task<IReadOnlyList<RemoteItem>> ListTreeAsync(GitHubPath at, CancellationToken ct)
    {
        var snapshot = await this.GetSnapshotAsync(at, ct).ConfigureAwait(false);
        if (snapshot.Children.TryGetValue(at.File, out var children))
            return children.Where(IsListed).Select(x => ToItem(x, snapshot.Date)).ToList();

        if (snapshot.Entries.TryGetValue(at.File, out var entry))
            throw new DirectoryNotFoundException(entry.Type == "tree" ? $"{at.File} is empty" : $"{at.File} is a file");

        if (!snapshot.Truncated)
            throw new DirectoryNotFoundException($"{at.File} not found");

        // a tree too big to fetch whole: this folder from the contents API instead
        var listing = await client.GetAllAsync($"repos/{at.RepoPath}/contents/{at.FileUrl}?ref={Uri.EscapeDataString(at.Branch)}", GitHubJsonContext.Default.ListGitHubContent, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"{at.File} not found");
        return listing
            .Where(x => x.Type is "file" or "dir" or "symlink")
            .Select(x => new RemoteItem(x.Name, x.Type == "dir", x.Size, snapshot.Date))
            .ToList();
    }

    static bool IsListed(GitHubTreeEntry entry) => entry.Type is "blob" or "tree";

    static RemoteItem ToItem(GitHubTreeEntry entry, DateTime date)
    {
        var name = entry.Path[(entry.Path.LastIndexOf('/') + 1)..];
        var isDir = entry.Type == "tree";
        UnixFileMode? mode = isDir ? null
            : entry.Mode == ExecutableMode ? (UnixFileMode)0b111_101_101
            : (UnixFileMode)0b110_100_100;
        return new RemoteItem(name, isDir, entry.Size ?? 0, date, mode);
    }

    static DateTime Local(DateTime? value) => value?.ToLocalTime() ?? DateTime.MinValue;

    public async Task<RemoteItem?> GetItemAsync(string path, CancellationToken ct = default)
    {
        var at = GitHubPath.Parse(path);
        if (IsReleases(at))
            return await this.GetReleaseItemAsync(at, ct).ConfigureAwait(false);

        switch (at.Level)
        {
            case GitHubLevel.Root:
                return new RemoteItem("/", true, 0, DateTime.MinValue);

            case GitHubLevel.Owner:
                var user = await client.GetAsync($"users/{Uri.EscapeDataString(at.Owner)}", GitHubJsonContext.Default.GitHubUser, ct).ConfigureAwait(false);
                return user == null ? null : new RemoteItem(user.Login, true, 0, DateTime.MinValue);

            case GitHubLevel.Repo:
                var repo = await client.GetAsync($"repos/{at.RepoPath}", GitHubJsonContext.Default.GitHubRepo, ct).ConfigureAwait(false);
                return repo == null ? null : new RemoteItem(repo.Name, true, 0, Local(repo.PushedAt));

            case GitHubLevel.Branch:
                var branch = await client.GetAsync($"repos/{at.RepoPath}/git/ref/heads/{at.BranchUrl}", GitHubJsonContext.Default.GitHubRef, ct).ConfigureAwait(false);
                return branch == null ? null : new RemoteItem(GitHubPath.EncodeBranch(at.Branch), true, 0, DateTime.MinValue);

            default:
                var snapshot = await this.TryGetSnapshotAsync(at, ct).ConfigureAwait(false);
                if (snapshot == null)
                    return null;
                var entry = await this.FindEntryAsync(at, snapshot, ct).ConfigureAwait(false);
                return entry == null ? null : ToItem(entry, snapshot.Date);
        }
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default)
    {
        var at = GitHubPath.Parse(path);
        if (IsReleases(at))
            return await this.OpenAssetAsync(at, ct).ConfigureAwait(false);
        if (at.Level != GitHubLevel.Tree)
            throw new FileNotFoundException($"{path} is a folder", path);

        var snapshot = await this.GetSnapshotAsync(at, ct).ConfigureAwait(false);
        var entry = await this.FindEntryAsync(at, snapshot, ct).ConfigureAwait(false);
        if (entry?.Sha == null || entry.Type != "blob")
            throw new FileNotFoundException($"{at.File} not found", path);

        return await client.OpenBlobAsync(at.Owner, at.Repo, entry.Sha, ct).ConfigureAwait(false);
    }

    /// <summary>The tree entry at a path - from the snapshot, or the contents API when the snapshot was cut short.</summary>
    async Task<GitHubTreeEntry?> FindEntryAsync(GitHubPath at, Snapshot snapshot, CancellationToken ct)
    {
        if (snapshot.Entries.TryGetValue(at.File, out var entry))
            return entry;
        if (!snapshot.Truncated)
            return null;

        var slash = at.File.LastIndexOf('/');
        var parent = slash < 0 ? String.Empty : at.File[..slash];
        var listing = await client.GetAllAsync($"repos/{at.RepoPath}/contents/{GitHubPath.EscapePath(parent)}?ref={Uri.EscapeDataString(at.Branch)}", GitHubJsonContext.Default.ListGitHubContent, ct).ConfigureAwait(false);
        var found = listing?.FirstOrDefault(x => x.Path == at.File);
        return found == null ? null : new GitHubTreeEntry(found.Path, found.Type == "dir" ? "040000" : FileMode, found.Type == "dir" ? "tree" : "blob", found.Sha, found.Size);
    }

    async Task<Snapshot?> TryGetSnapshotAsync(GitHubPath at, CancellationToken ct)
    {
        try
        {
            return await this.GetSnapshotAsync(at, ct).ConfigureAwait(false);
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    async Task<Snapshot> GetSnapshotAsync(GitHubPath at, CancellationToken ct)
    {
        var key = SnapshotKey(at);
        Snapshot? cached;
        lock (this.gate)
            this.snapshots.TryGetValue(key, out cached);

        if (cached != null && DateTime.UtcNow - cached.CheckedAt < SnapshotLifetime)
            return cached;

        var head = await this.GetHeadAsync(at, ct).ConfigureAwait(false);
        if (cached != null && cached.CommitSha == head)
        {
            cached.CheckedAt = DateTime.UtcNow;
            return cached;
        }

        var commit = await client.GetRequiredAsync($"repos/{at.RepoPath}/git/commits/{head}", GitHubJsonContext.Default.GitHubCommit, ct).ConfigureAwait(false);
        var tree = await client.GetRequiredAsync($"repos/{at.RepoPath}/git/trees/{commit.Tree.Sha}?recursive=1", GitHubJsonContext.Default.GitHubTree, ct).ConfigureAwait(false);
        var snapshot = BuildSnapshot(head, Local(commit.Committer?.Date), tree);
        lock (this.gate)
            this.snapshots[key] = snapshot;
        return snapshot;
    }

    static Snapshot BuildSnapshot(string commitSha, DateTime date, GitHubTree tree)
    {
        var entries = tree.Tree.ToDictionary(x => x.Path, StringComparer.Ordinal);
        var children = new Dictionary<string, List<GitHubTreeEntry>>(StringComparer.Ordinal) { [String.Empty] = [] };
        foreach (var dir in tree.Tree.Where(x => x.Type == "tree"))
            children[dir.Path] = [];
        foreach (var entry in tree.Tree)
        {
            var slash = entry.Path.LastIndexOf('/');
            var parent = slash < 0 ? String.Empty : entry.Path[..slash];
            if (children.TryGetValue(parent, out var list))
                list.Add(entry);
        }
        return new Snapshot(commitSha, date, entries, children, tree.Truncated);
    }

    async Task<string> GetHeadAsync(GitHubPath at, CancellationToken ct)
    {
        try
        {
            var head = await client.GetAsync($"repos/{at.RepoPath}/git/ref/heads/{at.BranchUrl}", GitHubJsonContext.Default.GitHubRef, ct).ConfigureAwait(false);
            return head?.Object.Sha ?? throw new DirectoryNotFoundException($"No branch {at.Branch} in {at.Owner}/{at.Repo}");
        }
        catch (GitHubException ex) when (ex.Status == HttpStatusCode.Conflict)
        {
            // 409 "Git Repository is empty"
            throw new DirectoryNotFoundException($"{at.Owner}/{at.Repo} has no commits yet", ex);
        }
    }

    void Forget(GitHubPath at)
    {
        lock (this.gate)
            this.snapshots.Remove(SnapshotKey(at));
    }

    #endregion

    #region writing

    public async Task WriteAsync(string path, Stream content, long length, DateTime? modified, CancellationToken ct = default)
    {
        var at = GitHubPath.Parse(path);
        if (IsReleases(at))
        {
            await this.UploadAssetAsync(at, content, length, ct).ConfigureAwait(false);
            return;
        }
        if (at.Level != GitHubLevel.Tree)
            throw new IOException("Files go inside a branch - open a repository, then a branch");
        if (length > MaxFileSize)
            throw new IOException($"GitHub takes files up to 100 MB through its API - {at.File} is bigger");

        using var buffer = new MemoryStream(length > 0 ? (int)length : 0);
        await content.CopyToAsync(buffer, ct).ConfigureAwait(false);
        if (buffer.Length > MaxFileSize)
            throw new IOException($"GitHub takes files up to 100 MB through its API - {at.File} is bigger");

        var blob = await this.CreateBlobAsync(at, buffer.GetBuffer().AsMemory(0, (int)buffer.Length), ct).ConfigureAwait(false);
        var snapshot = await this.TryGetSnapshotAsync(at, ct).ConfigureAwait(false);
        var existing = snapshot == null ? null : await this.FindEntryAsync(at, snapshot, ct).ConfigureAwait(false);
        var verb = existing == null ? "Add" : "Update";
        await this.CommitAsync(at, [new NewTreeEntry(at.File, existing?.Mode ?? FileMode, "blob", blob)], $"{verb} {at.File}", ct).ConfigureAwait(false);
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        var at = GitHubPath.Parse(path);
        if (IsReleases(at))
        {
            await this.CreateReleaseAsync(at, ct).ConfigureAwait(false);
            return;
        }
        switch (at.Level)
        {
            case GitHubLevel.Owner:
                throw new NotSupportedException("Accounts and organisations are made on github.com");

            case GitHubLevel.Repo:
                await this.CreateRepoAsync(at, ct).ConfigureAwait(false);
                return;

            case GitHubLevel.Branch:
                await this.CreateBranchAsync(at, ct).ConfigureAwait(false);
                return;

            case GitHubLevel.Tree:
                // git keeps no empty folders - a .gitkeep holds the new one open
                var blob = await this.CreateBlobAsync(at, ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false);
                await this.CommitAsync(at, [new NewTreeEntry(at.File + "/.gitkeep", FileMode, "blob", blob)], $"Add folder {at.File}", ct).ConfigureAwait(false);
                return;

            default:
                throw new NotSupportedException("That's the account list");
        }
    }

    async Task CreateRepoAsync(GitHubPath at, CancellationToken ct)
    {
        var path = String.Equals(at.Owner, login, StringComparison.OrdinalIgnoreCase) ? "user/repos" : $"orgs/{Uri.EscapeDataString(at.Owner)}/repos";
        await client.SendAsync(HttpMethod.Post, path, new NewRepo(at.Repo), GitHubJsonContext.Default.NewRepo, GitHubJsonContext.Default.GitHubRepo, ct).ConfigureAwait(false);
    }

    /// <summary>A new branch starts where the default branch is now.</summary>
    async Task CreateBranchAsync(GitHubPath at, CancellationToken ct)
    {
        var repo = await client.GetAsync($"repos/{at.RepoPath}", GitHubJsonContext.Default.GitHubRepo, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No repository {at.Owner}/{at.Repo}");
        var from = at with { Branch = repo.DefaultBranch };
        var head = await this.GetHeadAsync(from, ct).ConfigureAwait(false);
        await client.SendAsync(HttpMethod.Post, $"repos/{at.RepoPath}/git/refs", new NewRef("refs/heads/" + at.Branch, head), GitHubJsonContext.Default.NewRef, GitHubJsonContext.Default.GitHubRef, ct).ConfigureAwait(false);
    }

    public async Task DeleteFileAsync(string path, CancellationToken ct = default)
    {
        var at = GitHubPath.Parse(path);
        if (IsReleases(at))
        {
            await this.DeleteAssetAsync(at, ct).ConfigureAwait(false);
            return;
        }
        if (at.Level != GitHubLevel.Tree)
            throw new IOException($"{path} is a folder");

        await this.CommitAsync(at, [new NewTreeEntry(at.File, FileMode, "blob", null)], $"Delete {at.File}", ct).ConfigureAwait(false);
    }

    public async Task DeleteDirectoryAsync(string path, CancellationToken ct = default)
    {
        var at = GitHubPath.Parse(path);
        if (IsReleases(at))
        {
            await this.DeleteReleaseAsync(at, ct).ConfigureAwait(false);
            return;
        }
        switch (at.Level)
        {
            case GitHubLevel.Branch:
                await this.DeleteBranchAsync(at, ct).ConfigureAwait(false);
                return;

            case GitHubLevel.Tree:
                var files = await this.FilesUnderAsync(at, ct).ConfigureAwait(false);
                if (files.Count == 0)
                    return;
                var changes = files.Select(x => new NewTreeEntry(x.Path, x.Mode, x.Type, null)).ToList();
                await this.CommitAsync(at, changes, $"Delete {at.File}", ct).ConfigureAwait(false);
                return;

            default:
                // deleting a repository can't be undone - that stays a deliberate act on github.com
                throw new NotSupportedException("Repositories and accounts are deleted on github.com, not from here");
        }
    }

    async Task DeleteBranchAsync(GitHubPath at, CancellationToken ct)
    {
        var repo = await client.GetAsync($"repos/{at.RepoPath}", GitHubJsonContext.Default.GitHubRepo, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No repository {at.Owner}/{at.Repo}");
        if (repo.DefaultBranch == at.Branch)
            throw new IOException($"{at.Branch} is the default branch of {repo.FullName} - pick another default on github.com first");

        await client.SendAsync(HttpMethod.Delete, $"repos/{at.RepoPath}/git/refs/heads/{at.BranchUrl}", ct).ConfigureAwait(false);
        this.Forget(at);
    }

    public async Task RenameAsync(string from, string to, bool isDirectory, CancellationToken ct = default)
    {
        var a = GitHubPath.Parse(from);
        var b = GitHubPath.Parse(to);
        if (IsReleases(a) || IsReleases(b))
        {
            await this.RenameAssetAsync(a, b, ct).ConfigureAwait(false);
            return;
        }
        if (a.Level != b.Level)
            throw new NotSupportedException("GitHub can't move that there - copy it instead");

        switch (a.Level)
        {
            case GitHubLevel.Repo when String.Equals(a.Owner, b.Owner, StringComparison.OrdinalIgnoreCase):
                await client.SendAsync(HttpMethod.Patch, $"repos/{a.RepoPath}", new RepoRename(b.Repo), GitHubJsonContext.Default.RepoRename, GitHubJsonContext.Default.GitHubRepo, ct).ConfigureAwait(false);
                return;

            case GitHubLevel.Branch when a.Owner == b.Owner && a.Repo == b.Repo:
                await client.SendAsync(HttpMethod.Post, $"repos/{a.RepoPath}/branches/{a.BranchUrl}/rename", new BranchRename(b.Branch), GitHubJsonContext.Default.BranchRename, GitHubJsonContext.Default.GitHubBranch, ct).ConfigureAwait(false);
                this.Forget(a);
                return;

            case GitHubLevel.Tree when a.SameBranch(b):
                await this.MoveWithinBranchAsync(a, b, isDirectory, ct).ConfigureAwait(false);
                return;

            default:
                throw new NotSupportedException("GitHub moves files only within one branch - copy them across instead");
        }
    }

    /// <summary>A move is the same blobs at new paths and the old ones gone - one commit, no content sent.</summary>
    async Task MoveWithinBranchAsync(GitHubPath a, GitHubPath b, bool isDirectory, CancellationToken ct)
    {
        List<GitHubTreeEntry> files;
        if (isDirectory)
        {
            files = await this.FilesUnderAsync(a, ct).ConfigureAwait(false);
        }
        else
        {
            var snapshot = await this.GetSnapshotAsync(a, ct).ConfigureAwait(false);
            var entry = await this.FindEntryAsync(a, snapshot, ct).ConfigureAwait(false) ?? throw new FileNotFoundException($"{a.File} not found");
            files = [entry];
        }

        var changes = files
            .SelectMany(x => new[]
            {
                new NewTreeEntry(b.File + x.Path[a.File.Length..], x.Mode, x.Type, x.Sha),
                new NewTreeEntry(x.Path, x.Mode, x.Type, null)
            })
            .ToList();
        await this.CommitAsync(a, changes, $"Rename {a.File} to {b.File}", ct).ConfigureAwait(false);
    }

    /// <summary>Every file (and submodule) under a folder, from the snapshot or by walking the contents API.</summary>
    async Task<List<GitHubTreeEntry>> FilesUnderAsync(GitHubPath at, CancellationToken ct)
    {
        var snapshot = await this.GetSnapshotAsync(at, ct).ConfigureAwait(false);
        var prefix = at.File + "/";
        if (!snapshot.Truncated)
            return snapshot.Entries.Values.Where(x => x.Type != "tree" && x.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList();

        var found = new List<GitHubTreeEntry>();
        var pending = new Stack<string>([at.File]);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            var listing = await client.GetAllAsync($"repos/{at.RepoPath}/contents/{GitHubPath.EscapePath(dir)}?ref={Uri.EscapeDataString(at.Branch)}", GitHubJsonContext.Default.ListGitHubContent, ct).ConfigureAwait(false) ?? [];
            foreach (var sub in listing.Where(x => x.Type == "dir"))
                pending.Push(sub.Path);
            found.AddRange(listing.Where(x => x.Type != "dir").Select(x => new GitHubTreeEntry(x.Path, FileMode, "blob", x.Sha, x.Size)));
        }
        return found;
    }

    async Task<string> CreateBlobAsync(GitHubPath at, ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        var blob = await client.SendAsync(HttpMethod.Post, $"repos/{at.RepoPath}/git/blobs", new NewBlob(Convert.ToBase64String(bytes.Span)), GitHubJsonContext.Default.NewBlob, GitHubJsonContext.Default.GitHubSha, ct).ConfigureAwait(false);
        return blob.Sha;
    }

    /// <summary>
    /// One commit on the branch with these changes on top of its head. If someone pushes in between, the ref update
    /// isn't a fast-forward and fails - the changes are put on the new head and tried again.
    /// </summary>
    async Task CommitAsync(GitHubPath at, List<NewTreeEntry> changes, string message, CancellationToken ct)
    {
        const int attempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            var head = await this.GetHeadAsync(at, ct).ConfigureAwait(false);
            var parent = await client.GetRequiredAsync($"repos/{at.RepoPath}/git/commits/{head}", GitHubJsonContext.Default.GitHubCommit, ct).ConfigureAwait(false);
            var tree = await client.SendAsync(HttpMethod.Post, $"repos/{at.RepoPath}/git/trees", new NewTree(parent.Tree.Sha, changes), GitHubJsonContext.Default.NewTree, GitHubJsonContext.Default.GitHubTree, ct).ConfigureAwait(false);
            var commit = await client.SendAsync(HttpMethod.Post, $"repos/{at.RepoPath}/git/commits", new NewCommit(message + CommitSuffix, tree.Sha, [head]), GitHubJsonContext.Default.NewCommit, GitHubJsonContext.Default.GitHubCommit, ct).ConfigureAwait(false);
            try
            {
                await client.SendAsync(HttpMethod.Patch, $"repos/{at.RepoPath}/git/refs/heads/{at.BranchUrl}", new RefUpdate(commit.Sha), GitHubJsonContext.Default.RefUpdate, GitHubJsonContext.Default.GitHubRef, ct).ConfigureAwait(false);
                this.Forget(at);
                return;
            }
            catch (GitHubException ex) when (ex.Status == HttpStatusCode.UnprocessableEntity && attempt < attempts)
            {
                // the branch moved on - go round again from its new head
            }
        }
    }

    #endregion

    public ValueTask DisposeAsync()
    {
        client.Dispose();
        return ValueTask.CompletedTask;
    }
}

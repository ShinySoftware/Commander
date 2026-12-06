using System.Net;
using System.Text.Json;
using ShinyCommander.Core.GitHub;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Forges.Gitea;

/// <summary>
/// A connected Gitea server. Reading fetches a branch's whole tree once (cached briefly, keyed by the head commit) so
/// folders open without a call each; every change - a file written, deleted or renamed, a folder made or removed - is
/// one commit through ChangeFiles (POST /repos/:o/:r/contents, Gitea 1.20+). Making a folder in a repository makes a
/// branch; in an account, a (private) repository. Repositories and accounts are never deleted from here.
/// </summary>
public sealed partial class GiteaFileSystem(GiteaClient client, string login) : IRemoteFileSystem, IForgeSession
{
    /// <summary>How long a branch's tree is trusted before the branch head is checked again.</summary>
    internal static TimeSpan SnapshotLifetime { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Tree entries asked for per page - Gitea caps it at DEFAULT_GIT_TREES_PER_PAGE (1000 by default).</summary>
    internal static int TreePageSize { get; set; } = 1000;

    /// <summary>Pages of a tree fetched before giving up on it whole and listing folders one by one instead.</summary>
    internal static int MaxTreePages { get; set; } = 50;

    /// <summary>Files go through the API base64 encoded in one JSON body - past this that gets unreasonable.</summary>
    public const long MaxFileSize = 100L * 1024 * 1024;

    const string ExecutableMode = "100755";
    const string CommitSuffix = " (via Shiny Commander)";

    static GiteaJsonContext J => GiteaJsonContext.Default;

    readonly Dictionary<string, Snapshot> snapshots = new(StringComparer.OrdinalIgnoreCase);
    readonly object gate = new();

    public string Login => login;

    public GiteaClient Client => client;

    public IForgeService Forge => field ??= new GiteaForge(client, login);

    /// <summary>
    /// A branch's files at one commit: every entry by path, and each folder's children. <see cref="Incomplete"/> when
    /// the tree was too big to page through - folders not in it come from the contents API then.
    /// </summary>
    sealed record Snapshot(string CommitSha, DateTime Date, Dictionary<string, GiteaTreeEntry> Entries, Dictionary<string, List<GiteaTreeEntry>> Children, bool Incomplete)
    {
        public DateTime CheckedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>The files of one commit and its message.</summary>
    sealed record Change(List<GiteaFileOperation> Files, string Message);

    static string SnapshotKey(GitHubPath at) => $"{at.Owner}/{at.Repo}/{at.Branch}";

    static string Ref(GitHubPath at) => "ref=" + Uri.EscapeDataString(at.Branch);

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
        var orgs = await client.GetAllAsync("user/orgs", J.ListGiteaOrg, ct).ConfigureAwait(false) ?? [];
        return orgs.Select(x => x.Login)
            .Where(x => x.Length > 0)
            .Prepend(login)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(x => new RemoteItem(x, true, 0, DateTime.MinValue))
            .ToList();
    }

    /// <summary>
    /// An account's repositories: yours (user/repos also lists ones you only collaborate on - those are left to their
    /// owners' folders), an organisation's, or another user's public ones.
    /// </summary>
    public async Task<List<GiteaRepo>> GetReposAsync(string owner, CancellationToken ct = default)
    {
        var o = Uri.EscapeDataString(owner);
        if (String.Equals(owner, login, StringComparison.OrdinalIgnoreCase))
        {
            var mine = await client.GetAllAsync("user/repos", J.ListGiteaRepo, ct).ConfigureAwait(false) ?? [];
            return mine.Where(x => String.Equals(x.Owner.Login, login, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var repos = await client.GetAllAsync($"orgs/{o}/repos", J.ListGiteaRepo, ct).ConfigureAwait(false)
            ?? await client.GetAllAsync($"users/{o}/repos", J.ListGiteaRepo, ct).ConfigureAwait(false);
        return repos ?? throw new DirectoryNotFoundException($"No Gitea account named {owner}");
    }

    async Task<IReadOnlyList<RemoteItem>> ListReposAsync(string owner, CancellationToken ct)
    {
        var repos = await this.GetReposAsync(owner, ct).ConfigureAwait(false);
        return repos.Select(x => new RemoteItem(x.Name, true, 0, Local(x.UpdatedAt))).ToList();
    }

    async Task<IReadOnlyList<RemoteItem>> ListBranchesAsync(GitHubPath at, CancellationToken ct)
    {
        var branches = await client.GetAllAsync($"repos/{at.RepoPath}/branches", J.ListGiteaBranch, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No repository {at.Owner}/{at.Repo}");
        return branches
            .Select(x => new RemoteItem(GitHubPath.EncodeBranch(x.Name), true, 0, Local(x.Commit?.Timestamp)))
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

        if (!snapshot.Incomplete)
            throw new DirectoryNotFoundException($"{at.File} not found");

        var listing = await this.GetContentsAsync(at, at.File, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"{at.File} not found");
        return listing
            .Where(x => x.Type is "file" or "dir" or "symlink")
            .Select(x => new RemoteItem(x.Name, x.Type == "dir", x.Size, snapshot.Date))
            .ToList();
    }

    /// <summary>A folder from the contents API, or null when it isn't one (a file answers with an object, not a list).</summary>
    async Task<List<GiteaContent>?> GetContentsAsync(GitHubPath at, string dir, CancellationToken ct)
    {
        var path = dir.Length == 0 ? $"repos/{at.RepoPath}/contents" : $"repos/{at.RepoPath}/contents/{GitHubPath.EscapePath(dir)}";
        var text = await client.GetStringAsync($"{path}?{Ref(at)}", ct).ConfigureAwait(false);
        if (text == null || !text.TrimStart().StartsWith('['))
            return null;
        return JsonSerializer.Deserialize(text, J.ListGiteaContent);
    }

    static GiteaTreeEntry FromContent(GiteaContent c) => c.Type switch
    {
        "dir" => new GiteaTreeEntry(c.Path, "040000", "tree", c.Sha),
        "submodule" => new GiteaTreeEntry(c.Path, "160000", "commit", c.Sha),
        "symlink" => new GiteaTreeEntry(c.Path, "120000", "blob", c.Sha, c.Size),
        _ => new GiteaTreeEntry(c.Path, "100644", "blob", c.Sha, c.Size)
    };

    static bool IsListed(GiteaTreeEntry entry) => entry.Type is "blob" or "tree";

    static RemoteItem ToItem(GiteaTreeEntry entry, DateTime date)
    {
        var name = entry.Path[(entry.Path.LastIndexOf('/') + 1)..];
        var isDir = entry.Type == "tree";
        UnixFileMode? mode = isDir ? null
            : entry.Mode == ExecutableMode ? (UnixFileMode)0b111_101_101
            : (UnixFileMode)0b110_100_100;
        return new RemoteItem(name, isDir, entry.Size, date, mode);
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
                // organisations answer here too - Gitea keeps them with the users
                var user = await client.GetAsync($"users/{Uri.EscapeDataString(at.Owner)}", J.GiteaUser, ct).ConfigureAwait(false);
                return user == null ? null : new RemoteItem(user.Login, true, 0, DateTime.MinValue);

            case GitHubLevel.Repo:
                var repo = await this.FindRepoAsync(at, ct).ConfigureAwait(false);
                return repo == null ? null : new RemoteItem(repo.Name, true, 0, Local(repo.UpdatedAt));

            case GitHubLevel.Branch:
                var branch = await this.FindBranchAsync(at, ct).ConfigureAwait(false);
                return branch == null ? null : new RemoteItem(GitHubPath.EncodeBranch(branch.Name), true, 0, Local(branch.Commit?.Timestamp));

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
        if (entry == null || entry.Type != "blob")
            throw new FileNotFoundException($"{at.File} not found", path);

        return await this.OpenMediaAsync(at, at.File, ct).ConfigureAwait(false);
    }

    /// <summary>A file's bytes: the media endpoint serves LFS objects as their content, not their pointer.</summary>
    Task<Stream> OpenMediaAsync(GitHubPath at, string file, CancellationToken ct)
        => client.OpenStreamAsync($"repos/{at.RepoPath}/media/{GitHubPath.EscapePath(file)}?{Ref(at)}", ct);

    Task<GiteaRepo?> FindRepoAsync(GitHubPath at, CancellationToken ct)
        => client.GetAsync($"repos/{at.RepoPath}", J.GiteaRepo, ct);

    async Task<GiteaRepo> GetRepoAsync(GitHubPath at, CancellationToken ct)
        => await this.FindRepoAsync(at, ct).ConfigureAwait(false) ?? throw new DirectoryNotFoundException($"No repository {at.Owner}/{at.Repo}");

    /// <summary>The branch (Gitea routes branch names with slashes as they are), or null when there's none.</summary>
    async Task<GiteaBranch?> FindBranchAsync(GitHubPath at, CancellationToken ct)
    {
        var branch = await client.GetAsync($"repos/{at.RepoPath}/branches/{at.BranchUrl}", J.GiteaBranch, ct).ConfigureAwait(false);
        return branch?.Commit == null ? null : branch;
    }

    /// <summary>The tree entry at a path - from the snapshot, or the contents API when the snapshot is incomplete.</summary>
    async Task<GiteaTreeEntry?> FindEntryAsync(GitHubPath at, Snapshot snapshot, CancellationToken ct)
    {
        if (snapshot.Entries.TryGetValue(at.File, out var entry))
            return entry;
        if (!snapshot.Incomplete)
            return null;

        var slash = at.File.LastIndexOf('/');
        var parent = slash < 0 ? String.Empty : at.File[..slash];
        var listing = await this.GetContentsAsync(at, parent, ct).ConfigureAwait(false);
        var found = listing?.FirstOrDefault(x => x.Path == at.File);
        return found == null ? null : FromContent(found);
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

        var branch = await this.FindBranchAsync(at, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No branch {at.Branch} in {at.Owner}/{at.Repo}");
        var head = branch.Commit!.Id;
        if (cached != null && cached.CommitSha == head)
        {
            cached.CheckedAt = DateTime.UtcNow;
            return cached;
        }

        var (entries, incomplete) = await this.FetchTreeAsync(at, head, ct).ConfigureAwait(false);
        var snapshot = BuildSnapshot(head, Local(branch.Commit.Timestamp), entries, incomplete);
        lock (this.gate)
            this.snapshots[key] = snapshot;
        return snapshot;
    }

    /// <summary>
    /// A commit's recursive tree, page by page. Gitea flags every page of a big tree "truncated", so the total count
    /// decides when it's all there; past <see cref="MaxTreePages"/> the rest is left to the contents API.
    /// </summary>
    async Task<(List<GiteaTreeEntry> Entries, bool Incomplete)> FetchTreeAsync(GitHubPath at, string head, CancellationToken ct)
    {
        var entries = new List<GiteaTreeEntry>();
        var incomplete = true;
        var page = 1;
        while (incomplete && page <= MaxTreePages)
        {
            var tree = await client.GetAsync($"repos/{at.RepoPath}/git/trees/{head}?recursive=true&per_page={TreePageSize}&page={page}", J.GiteaTree, ct).ConfigureAwait(false)
                ?? throw new DirectoryNotFoundException($"{at.Owner}/{at.Repo} has no tree at {at.Branch}");
            var got = tree.Tree ?? [];
            entries.AddRange(got);
            incomplete = got.Count > 0 && tree.Truncated && (tree.TotalCount == 0 || entries.Count < tree.TotalCount);
            page++;
        }
        return (entries, incomplete);
    }

    static Snapshot BuildSnapshot(string commitSha, DateTime date, List<GiteaTreeEntry> tree, bool incomplete)
    {
        var entries = new Dictionary<string, GiteaTreeEntry>(StringComparer.Ordinal);
        foreach (var entry in tree)
            entries[entry.Path] = entry;
        var children = new Dictionary<string, List<GiteaTreeEntry>>(StringComparer.Ordinal) { [String.Empty] = [] };
        foreach (var dir in entries.Values.Where(x => x.Type == "tree"))
            children[dir.Path] = [];
        foreach (var entry in entries.Values)
        {
            var slash = entry.Path.LastIndexOf('/');
            var parent = slash < 0 ? String.Empty : entry.Path[..slash];
            if (children.TryGetValue(parent, out var list))
                list.Add(entry);
        }
        return new Snapshot(commitSha, date, entries, children, incomplete);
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
            throw new IOException($"Shiny Commander sends files up to 100 MB through Gitea's API - {at.File} is bigger");

        using var buffer = new MemoryStream(length > 0 ? (int)length : 0);
        await content.CopyToAsync(buffer, ct).ConfigureAwait(false);
        if (buffer.Length > MaxFileSize)
            throw new IOException($"Shiny Commander sends files up to 100 MB through Gitea's API - {at.File} is bigger");
        var base64 = Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);

        async Task<Change> Build(Snapshot snapshot)
        {
            var existing = await this.FindEntryAsync(at, snapshot, ct).ConfigureAwait(false);
            return existing?.Sha == null
                ? new Change([new GiteaFileOperation("create", at.File, base64)], $"Add {at.File}")
                : new Change([new GiteaFileOperation("update", at.File, base64, existing.Sha)], $"Update {at.File}");
        }

        await this.CommitAsync(at, Build, ct).ConfigureAwait(false);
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
                throw new NotSupportedException("Accounts and organisations are made on the Gitea server");

            case GitHubLevel.Repo:
                await this.CreateRepoAsync(at, ct).ConfigureAwait(false);
                return;

            case GitHubLevel.Branch:
                await this.CreateBranchAsync(at, ct).ConfigureAwait(false);
                return;

            case GitHubLevel.Tree:
                // git keeps no empty folders - a .gitkeep holds the new one open
                var keep = at with { File = at.File + "/.gitkeep" };
                async Task<Change> Build(Snapshot snapshot)
                {
                    var existing = await this.FindEntryAsync(keep, snapshot, ct).ConfigureAwait(false);
                    return new Change(existing == null ? [new GiteaFileOperation("create", keep.File, String.Empty)] : [], $"Add folder {at.File}");
                }
                await this.CommitAsync(at, Build, ct).ConfigureAwait(false);
                return;

            default:
                throw new NotSupportedException("That's the account list");
        }
    }

    async Task CreateRepoAsync(GitHubPath at, CancellationToken ct)
    {
        var path = String.Equals(at.Owner, login, StringComparison.OrdinalIgnoreCase) ? "user/repos" : $"orgs/{Uri.EscapeDataString(at.Owner)}/repos";
        await client.SendAsync(HttpMethod.Post, path, new GiteaNewRepo(at.Repo), J.GiteaNewRepo, J.GiteaRepo, ct).ConfigureAwait(false);
    }

    /// <summary>A new branch starts where the default branch is now.</summary>
    async Task CreateBranchAsync(GitHubPath at, CancellationToken ct)
    {
        var repo = await this.GetRepoAsync(at, ct).ConfigureAwait(false);
        var body = new GiteaNewBranch(at.Branch, repo.DefaultBranch);
        await client.SendAsync(HttpMethod.Post, $"repos/{at.RepoPath}/branches", body, J.GiteaNewBranch, J.GiteaBranch, ct).ConfigureAwait(false);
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

        async Task<Change> Build(Snapshot snapshot)
        {
            var entry = await this.FindEntryAsync(at, snapshot, ct).ConfigureAwait(false);
            if (entry?.Sha == null || entry.Type == "tree")
                throw new FileNotFoundException($"{at.File} not found", path);
            return new Change([new GiteaFileOperation("delete", at.File, Sha: entry.Sha)], $"Delete {at.File}");
        }

        await this.CommitAsync(at, Build, ct).ConfigureAwait(false);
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
                async Task<Change> Build(Snapshot snapshot)
                {
                    var files = await this.FilesUnderAsync(at, snapshot, ct).ConfigureAwait(false);
                    return new Change(files.Select(x => new GiteaFileOperation("delete", x.Path, Sha: x.Sha)).ToList(), $"Delete {at.File}");
                }
                await this.CommitAsync(at, Build, ct).ConfigureAwait(false);
                return;

            default:
                // deleting a repository can't be undone - that stays a deliberate act on the server
                throw new NotSupportedException("Repositories and accounts are deleted on the Gitea server, not from here");
        }
    }

    async Task DeleteBranchAsync(GitHubPath at, CancellationToken ct)
    {
        var repo = await this.GetRepoAsync(at, ct).ConfigureAwait(false);
        if (repo.DefaultBranch == at.Branch)
            throw new IOException($"{at.Branch} is the default branch of {repo.FullName} - pick another default on the server first");

        await client.SendAsync(HttpMethod.Delete, $"repos/{at.RepoPath}/branches/{at.BranchUrl}", ct).ConfigureAwait(false);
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
            throw new NotSupportedException("Gitea can't move that there - copy it instead");

        switch (a.Level)
        {
            case GitHubLevel.Repo when String.Equals(a.Owner, b.Owner, StringComparison.OrdinalIgnoreCase):
                await client.SendAsync(HttpMethod.Patch, $"repos/{a.RepoPath}", new GiteaRepoRename(b.Repo), J.GiteaRepoRename, J.GiteaRepo, ct).ConfigureAwait(false);
                return;

            case GitHubLevel.Branch when a.Owner == b.Owner && a.Repo == b.Repo:
                await this.RenameBranchAsync(a, b, ct).ConfigureAwait(false);
                return;

            case GitHubLevel.Tree when a.SameBranch(b):
                await this.MoveWithinBranchAsync(a, b, isDirectory, ct).ConfigureAwait(false);
                return;

            default:
                throw new NotSupportedException("Gitea moves files only within one branch - copy them across instead");
        }
    }

    /// <summary>Renaming a branch through the API came with Gitea 1.23 - older servers answer 404 or 405.</summary>
    async Task RenameBranchAsync(GitHubPath a, GitHubPath b, CancellationToken ct)
    {
        try
        {
            await client.SendAsync(HttpMethod.Patch, $"repos/{a.RepoPath}/branches/{a.BranchUrl}", new GiteaBranchRename(b.Branch), J.GiteaBranchRename, ct).ConfigureAwait(false);
            this.Forget(a);
        }
        catch (GiteaException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            throw new NotSupportedException("This Gitea server can't rename branches through its API (that needs 1.23 or newer)", ex);
        }
    }

    /// <summary>
    /// A move is an update with from_path for every file, in one commit. The API wants each file's content with it
    /// (an update without content would empty the file), so the files are read first.
    /// </summary>
    async Task MoveWithinBranchAsync(GitHubPath a, GitHubPath b, bool isDirectory, CancellationToken ct)
    {
        async Task<Change> Build(Snapshot snapshot)
        {
            List<GiteaTreeEntry> files;
            if (isDirectory)
            {
                files = await this.FilesUnderAsync(a, snapshot, ct).ConfigureAwait(false);
            }
            else
            {
                var entry = await this.FindEntryAsync(a, snapshot, ct).ConfigureAwait(false) ?? throw new FileNotFoundException($"{a.File} not found");
                files = [entry];
            }

            var changes = new List<GiteaFileOperation>(files.Count);
            foreach (var file in files)
            {
                var content = await this.ReadBase64Async(a, file.Path, ct).ConfigureAwait(false);
                changes.Add(new GiteaFileOperation("update", b.File + file.Path[a.File.Length..], content, file.Sha, file.Path));
            }
            return new Change(changes, $"Rename {a.File} to {b.File}");
        }

        await this.CommitAsync(a, Build, ct).ConfigureAwait(false);
    }

    async Task<string> ReadBase64Async(GitHubPath at, string file, CancellationToken ct)
    {
        await using var stream = await this.OpenMediaAsync(at, file, ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct).ConfigureAwait(false);
        return Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>Every file under a folder (submodules can't be moved or deleted through ChangeFiles), from the snapshot or by walking the contents API.</summary>
    async Task<List<GiteaTreeEntry>> FilesUnderAsync(GitHubPath at, Snapshot snapshot, CancellationToken ct)
    {
        var prefix = at.File + "/";
        if (!snapshot.Incomplete)
            return snapshot.Entries.Values.Where(x => x.Type == "blob" && x.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList();

        var found = new List<GiteaTreeEntry>();
        var pending = new Stack<string>([at.File]);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            var listing = await this.GetContentsAsync(at, dir, ct).ConfigureAwait(false) ?? [];
            foreach (var sub in listing.Where(x => x.Type == "dir"))
                pending.Push(sub.Path);
            found.AddRange(listing.Where(x => x.Type is "file" or "symlink").Select(FromContent));
        }
        return found;
    }

    /// <summary>
    /// One ChangeFiles commit on the branch. Gitea commits on the branch's current head and checks each sha sent; if
    /// one is stale (someone pushed since the tree was read) it answers 422 - the change is worked out again from a
    /// fresh tree and tried once more.
    /// </summary>
    async Task CommitAsync(GitHubPath at, Func<Snapshot, Task<Change>> build, CancellationToken ct)
    {
        const int attempts = 2;
        for (var attempt = 1; ; attempt++)
        {
            var snapshot = await this.GetSnapshotAsync(at, ct).ConfigureAwait(false);
            var change = await build(snapshot).ConfigureAwait(false);
            if (change.Files.Count == 0)
                return;

            var body = new GiteaChangeFiles(at.Branch, change.Message + CommitSuffix, change.Files);
            try
            {
                await client.SendAsync(HttpMethod.Post, $"repos/{at.RepoPath}/contents", body, J.GiteaChangeFiles, J.GiteaFilesResponse, ct).ConfigureAwait(false);
                this.Forget(at);
                return;
            }
            catch (GiteaException ex) when (ex.Status == HttpStatusCode.UnprocessableEntity && attempt < attempts)
            {
                // the tree we worked from is out of date - read it again
                this.Forget(at);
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

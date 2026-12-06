using System.Net;
using System.Text.Json;
using ShinyCommander.Core.GitHub;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Forges.AzureDevOps;

/// <summary>
/// An Azure DevOps organisation (or Server collection) as folders: projects, their git repositories, the branches,
/// then the files. Reading fetches a branch's whole tree once (cached briefly) so folders open without a call each;
/// every change - a file written, deleted or renamed, a folder made or removed - is one push to the branch. Making a
/// folder in a repository makes a branch; in a project, a repository.
/// </summary>
public sealed class AzureDevOpsFileSystem(AzureDevOpsClient client, string login, string userId) : IRemoteFileSystem, IForgeSession
{
    /// <summary>How long a branch's tree is trusted before the branch head is checked again.</summary>
    internal static TimeSpan SnapshotLifetime { get; set; } = TimeSpan.FromSeconds(20);

    const string CommitSuffix = " (via Shiny Commander)";
    const string ZeroId = "0000000000000000000000000000000000000000";
    const string HeadsPrefix = "refs/heads/";
    const int PushAttempts = 3;

    readonly Dictionary<string, Snapshot> snapshots = new(StringComparer.OrdinalIgnoreCase);
    readonly object gate = new();

    public string Login => login;

    /// <summary>The signed-in identity's id - what reviewer and creator searches take.</summary>
    public string UserId => userId;

    public AzureDevOpsClient Client => client;

    public IForgeService Forge => field ??= new AzureDevOpsForge(client, login, userId);

    /// <summary>A branch's files at one commit: every entry by path (no leading "/"), and each folder's children.</summary>
    sealed record Snapshot(string Head, DateTime Date, Dictionary<string, AdoItem> Entries, Dictionary<string, List<AdoItem>> Children)
    {
        public DateTime CheckedAt { get; set; } = DateTime.UtcNow;
    }

    static string SnapshotKey(AzureDevOpsPath at) => $"{at.Project}/{at.Repo}/{at.Branch}";

    static bool IsFolder(AdoItem item) => item.IsFolder || item.GitObjectType == "tree";

    #region reading

    public async Task<IReadOnlyList<RemoteItem>> ListAsync(string path, CancellationToken ct = default)
    {
        var at = AzureDevOpsPath.Parse(path);
        return at.Level switch
        {
            AzureDevOpsLevel.Root => await this.ListProjectsAsync(ct).ConfigureAwait(false),
            AzureDevOpsLevel.Project => await this.ListReposAsync(at, ct).ConfigureAwait(false),
            AzureDevOpsLevel.Repo => await this.ListBranchesAsync(at, ct).ConfigureAwait(false),
            _ => await this.ListTreeAsync(at, ct).ConfigureAwait(false)
        };
    }

    async Task<IReadOnlyList<RemoteItem>> ListProjectsAsync(CancellationToken ct)
    {
        var projects = await client.GetAllAsync("_apis/projects", AzureDevOpsJsonContext.Default.AdoListAdoProject, ct).ConfigureAwait(false) ?? [];
        return projects.Select(x => new RemoteItem(x.Name, true, 0, Local(x.LastUpdateTime))).ToList();
    }

    async Task<IReadOnlyList<RemoteItem>> ListReposAsync(AzureDevOpsPath at, CancellationToken ct)
    {
        var repos = await client.GetAllAsync($"{AzureDevOpsClient.Segment(at.Project)}/_apis/git/repositories", AzureDevOpsJsonContext.Default.AdoListAdoRepo, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No project {at.Project}");

        // a disabled repository answers every call with an error - leave it out
        return repos
            .Where(x => x.IsDisabled != true)
            .Select(x => new RemoteItem(x.Name, true, 0, DateTime.MinValue))
            .ToList();
    }

    async Task<IReadOnlyList<RemoteItem>> ListBranchesAsync(AzureDevOpsPath at, CancellationToken ct)
    {
        var refs = await client.GetAllAsync($"{at.RepoApi}/refs?filter=heads/", AzureDevOpsJsonContext.Default.AdoListAdoRef, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No repository {at.RepoName}");
        return refs
            .Where(x => x.Name.StartsWith(HeadsPrefix, StringComparison.Ordinal))
            .Select(x => new RemoteItem(GitHubPath.EncodeBranch(x.Name[HeadsPrefix.Length..]), true, 0, DateTime.MinValue))
            .ToList();
    }

    async Task<IReadOnlyList<RemoteItem>> ListTreeAsync(AzureDevOpsPath at, CancellationToken ct)
    {
        var snapshot = await this.GetSnapshotAsync(at, ct).ConfigureAwait(false);
        if (snapshot.Children.TryGetValue(at.File, out var children))
            return children.Where(IsListed).Select(x => ToItem(x, snapshot.Date)).ToList();

        if (snapshot.Entries.ContainsKey(at.File))
            throw new DirectoryNotFoundException($"{at.File} is a file");
        throw new DirectoryNotFoundException($"{at.File} not found");
    }

    /// <summary>Files and folders - not submodules ("commit" entries).</summary>
    static bool IsListed(AdoItem item) => IsFolder(item) || item.GitObjectType is null or "blob";

    static RemoteItem ToItem(AdoItem item, DateTime date, long size = 0)
        => new(item.Path[(item.Path.LastIndexOf('/') + 1)..], IsFolder(item), size, date);

    static DateTime Local(DateTime? value) => value?.ToLocalTime() ?? DateTime.MinValue;

    public async Task<RemoteItem?> GetItemAsync(string path, CancellationToken ct = default)
    {
        var at = AzureDevOpsPath.Parse(path);
        switch (at.Level)
        {
            case AzureDevOpsLevel.Root:
                return new RemoteItem("/", true, 0, DateTime.MinValue);

            case AzureDevOpsLevel.Project:
                var project = await client.GetAsync($"_apis/projects/{AzureDevOpsClient.Segment(at.Project)}", AzureDevOpsJsonContext.Default.AdoProject, ct).ConfigureAwait(false);
                return project == null ? null : new RemoteItem(project.Name, true, 0, Local(project.LastUpdateTime));

            case AzureDevOpsLevel.Repo:
                var repo = await this.GetRepoAsync(at, ct).ConfigureAwait(false);
                return repo == null ? null : new RemoteItem(repo.Name, true, 0, DateTime.MinValue);

            case AzureDevOpsLevel.Branch:
                var head = await this.FindHeadAsync(at, ct).ConfigureAwait(false);
                return head == null ? null : new RemoteItem(GitHubPath.EncodeBranch(at.Branch), true, 0, DateTime.MinValue);

            default:
                var snapshot = await this.TryGetSnapshotAsync(at, ct).ConfigureAwait(false);
                if (snapshot == null || !snapshot.Entries.TryGetValue(at.File, out var entry))
                    return null;
                var size = IsFolder(entry) ? 0 : await this.GetSizeAsync(at, entry, ct).ConfigureAwait(false);
                return ToItem(entry, snapshot.Date, size);
        }
    }

    /// <summary>The tree listing has no sizes; one file's comes from its blob's metadata.</summary>
    async Task<long> GetSizeAsync(AzureDevOpsPath at, AdoItem entry, CancellationToken ct)
    {
        if (entry.ObjectId == null)
            return 0;
        try
        {
            var blob = await client.GetAsync($"{at.RepoApi}/blobs/{entry.ObjectId}?$format=json", AzureDevOpsJsonContext.Default.AdoBlob, ct).ConfigureAwait(false);
            return blob?.Size ?? 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default)
    {
        var at = AzureDevOpsPath.Parse(path);
        if (at.Level != AzureDevOpsLevel.Tree)
            throw new FileNotFoundException($"{path} is a folder", path);

        var snapshot = await this.GetSnapshotAsync(at, ct).ConfigureAwait(false);
        var found = snapshot.Entries.TryGetValue(at.File, out var entry);
        if (!found || entry == null || IsFolder(entry))
            throw new FileNotFoundException($"{at.File} not found", path);

        var url = $"{at.RepoApi}/items?path={Uri.EscapeDataString(at.ServerPath)}&versionDescriptor.version={Uri.EscapeDataString(at.Branch)}&versionDescriptor.versionType=branch&$format=octetStream&download=true";
        return await client.OpenStreamAsync(url, "application/octet-stream", ct).ConfigureAwait(false);
    }

    Task<AdoRepo?> GetRepoAsync(AzureDevOpsPath at, CancellationToken ct)
        => client.GetAsync(at.RepoApi, AzureDevOpsJsonContext.Default.AdoRepo, ct);

    async Task<Snapshot?> TryGetSnapshotAsync(AzureDevOpsPath at, CancellationToken ct)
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

    async Task<Snapshot> GetSnapshotAsync(AzureDevOpsPath at, CancellationToken ct)
    {
        var key = SnapshotKey(at);
        Snapshot? cached;
        lock (this.gate)
            this.snapshots.TryGetValue(key, out cached);

        if (cached != null && DateTime.UtcNow - cached.CheckedAt < SnapshotLifetime)
            return cached;

        var head = await this.GetHeadAsync(at, ct).ConfigureAwait(false);
        if (cached != null && cached.Head == head)
        {
            cached.CheckedAt = DateTime.UtcNow;
            return cached;
        }

        var commit = await client.GetRequiredAsync($"{at.RepoApi}/commits/{head}", AzureDevOpsJsonContext.Default.AdoCommit, ct).ConfigureAwait(false);

        // the tree at the head commit (not "the branch") so the listing matches the head it's keyed by
        var items = await client.GetAllAsync($"{at.RepoApi}/items?scopePath=%2F&recursionLevel=Full&versionDescriptor.version={head}&versionDescriptor.versionType=commit", AzureDevOpsJsonContext.Default.AdoListAdoItem, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No branch {at.Branch} in {at.RepoName}");
        var snapshot = BuildSnapshot(head, Local(commit.Committer?.Date), items);
        lock (this.gate)
            this.snapshots[key] = snapshot;
        return snapshot;
    }

    static Snapshot BuildSnapshot(string head, DateTime date, List<AdoItem> items)
    {
        var inside = items.Where(x => x.Path.Length > 1).ToList();
        var entries = inside.ToDictionary(x => x.Path[1..], StringComparer.Ordinal);
        var children = new Dictionary<string, List<AdoItem>>(StringComparer.Ordinal) { [String.Empty] = [] };
        foreach (var dir in inside.Where(IsFolder))
            children[dir.Path[1..]] = [];
        foreach (var item in inside)
        {
            var slash = item.Path.LastIndexOf('/');
            var parent = slash <= 0 ? String.Empty : item.Path[1..slash];
            if (children.TryGetValue(parent, out var list))
                list.Add(item);
        }
        return new Snapshot(head, date, entries, children);
    }

    /// <summary>The branch's head commit, or null when the branch (or the repository) isn't there.</summary>
    async Task<string?> FindHeadAsync(AzureDevOpsPath at, CancellationToken ct)
    {
        // the filter is a prefix ("heads/main" finds "heads/main-old" too) - pick the exact name
        var refs = await client.GetAllAsync($"{at.RepoApi}/refs?filter={Uri.EscapeDataString("heads/" + at.Branch)}", AzureDevOpsJsonContext.Default.AdoListAdoRef, ct).ConfigureAwait(false);
        return refs?.FirstOrDefault(x => x.Name == at.RefName)?.ObjectId;
    }

    async Task<string> GetHeadAsync(AzureDevOpsPath at, CancellationToken ct)
        => await this.FindHeadAsync(at, ct).ConfigureAwait(false) ?? throw new DirectoryNotFoundException($"No branch {at.Branch} in {at.RepoName}");

    void Forget(AzureDevOpsPath at)
    {
        lock (this.gate)
            this.snapshots.Remove(SnapshotKey(at));
    }

    #endregion

    #region writing

    public async Task WriteAsync(string path, Stream content, long length, DateTime? modified, CancellationToken ct = default)
    {
        var at = AzureDevOpsPath.Parse(path);
        if (at.Level != AzureDevOpsLevel.Tree)
            throw new IOException("Files go inside a branch - open a project, a repository, then a branch");

        using var buffer = new MemoryStream(length > 0 ? (int)Math.Min(length, Int32.MaxValue) : 0);
        await content.CopyToAsync(buffer, ct).ConfigureAwait(false);

        var snapshot = await this.TryGetSnapshotAsync(at, ct).ConfigureAwait(false);
        AdoItem? existing = null;
        snapshot?.Entries.TryGetValue(at.File, out existing);
        if (existing != null && IsFolder(existing))
            throw new IOException($"{at.File} is a folder");

        var verb = existing == null ? "Add" : "Update";
        var change = new AdoChange(existing == null ? "add" : "edit", new AdoChangeItem(at.ServerPath), NewContent: Base64(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
        await this.PushAsync(at, [change], $"{verb} {at.File}", ct).ConfigureAwait(false);
    }

    static AdoNewContent Base64(ReadOnlySpan<byte> bytes) => new(Convert.ToBase64String(bytes));

    public async Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        var at = AzureDevOpsPath.Parse(path);
        switch (at.Level)
        {
            case AzureDevOpsLevel.Project:
                throw new NotSupportedException("Projects are made on the Azure DevOps site");

            case AzureDevOpsLevel.Repo:
                await this.CreateRepoAsync(at, ct).ConfigureAwait(false);
                return;

            case AzureDevOpsLevel.Branch:
                await this.CreateBranchAsync(at, ct).ConfigureAwait(false);
                return;

            case AzureDevOpsLevel.Tree:
                // git keeps no empty folders - a .gitkeep holds the new one open
                var keep = new AdoChange("add", new AdoChangeItem(at.ServerPath + "/.gitkeep"), NewContent: Base64([]));
                await this.PushAsync(at, [keep], $"Add folder {at.File}", ct).ConfigureAwait(false);
                return;

            default:
                throw new NotSupportedException("That's the project list");
        }
    }

    /// <summary>A new repository, with a first commit on "main" so it has a branch to open (like GitHub's auto_init).</summary>
    async Task CreateRepoAsync(AzureDevOpsPath at, CancellationToken ct)
    {
        var project = await client.GetAsync($"_apis/projects/{AzureDevOpsClient.Segment(at.Project)}", AzureDevOpsJsonContext.Default.AdoProject, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No project {at.Project}");
        await client.SendAsync(
            HttpMethod.Post,
            $"{AzureDevOpsClient.Segment(at.Project)}/_apis/git/repositories",
            new AdoNewRepo(at.Repo, new AdoProjectId(project.Id)),
            AzureDevOpsJsonContext.Default.AdoNewRepo,
            AzureDevOpsJsonContext.Default.AdoRepo,
            ct).ConfigureAwait(false);
        await this.InitialPushAsync(at with { Branch = "main" }, ct).ConfigureAwait(false);
    }

    async Task InitialPushAsync(AzureDevOpsPath at, CancellationToken ct)
    {
        var readme = new AdoChange("add", new AdoChangeItem("/README.md"), NewContent: Base64(System.Text.Encoding.UTF8.GetBytes("# " + at.Repo + "\n")));
        var push = new AdoPush([new AdoRefUpdate(at.RefName, ZeroId)], [new AdoPushCommit("Initial commit" + CommitSuffix, [readme])]);
        await client.SendAsync(HttpMethod.Post, $"{at.RepoApi}/pushes", push, AzureDevOpsJsonContext.Default.AdoPush, ct).ConfigureAwait(false);
    }

    /// <summary>A new branch starts where the default branch is now (an empty repository gets a first commit instead).</summary>
    async Task CreateBranchAsync(AzureDevOpsPath at, CancellationToken ct)
    {
        var repo = await this.GetRepoAsync(at, ct).ConfigureAwait(false) ?? throw new DirectoryNotFoundException($"No repository {at.RepoName}");
        if (repo.DefaultBranch == null)
        {
            await this.InitialPushAsync(at, ct).ConfigureAwait(false);
            return;
        }

        var from = at with { Branch = repo.DefaultBranch.StartsWith(HeadsPrefix, StringComparison.Ordinal) ? repo.DefaultBranch[HeadsPrefix.Length..] : repo.DefaultBranch };
        var head = await this.GetHeadAsync(from, ct).ConfigureAwait(false);
        await this.UpdateRefAsync(at, new AdoRefUpdate(at.RefName, ZeroId, head), ct).ConfigureAwait(false);
    }

    /// <summary>Creates, moves or deletes a ref; the server answers 200 even when it refused, so each result is checked.</summary>
    async Task UpdateRefAsync(AzureDevOpsPath at, AdoRefUpdate update, CancellationToken ct)
    {
        var results = await client.SendAsync(HttpMethod.Post, $"{at.RepoApi}/refs", [update], AzureDevOpsJsonContext.Default.ListAdoRefUpdate, AzureDevOpsJsonContext.Default.AdoListAdoRefUpdateResult, ct).ConfigureAwait(false);
        var failed = results.Value.FirstOrDefault(x => !x.Success);
        if (failed != null)
            throw new IOException(failed.CustomMessage ?? $"Azure DevOps refused to update {failed.Name} ({failed.UpdateStatus})");
        this.Forget(at);
    }

    public async Task DeleteFileAsync(string path, CancellationToken ct = default)
    {
        var at = AzureDevOpsPath.Parse(path);
        if (at.Level != AzureDevOpsLevel.Tree)
            throw new IOException($"{path} is a folder");

        await this.PushAsync(at, [new AdoChange("delete", new AdoChangeItem(at.ServerPath))], $"Delete {at.File}", ct).ConfigureAwait(false);
    }

    public async Task DeleteDirectoryAsync(string path, CancellationToken ct = default)
    {
        var at = AzureDevOpsPath.Parse(path);
        switch (at.Level)
        {
            case AzureDevOpsLevel.Branch:
                await this.DeleteBranchAsync(at, ct).ConfigureAwait(false);
                return;

            case AzureDevOpsLevel.Tree:
                var files = await this.FilesUnderAsync(at, ct).ConfigureAwait(false);
                if (files.Count == 0)
                    return;
                var changes = files.Select(x => new AdoChange("delete", new AdoChangeItem(x.Path))).ToList();
                await this.PushAsync(at, changes, $"Delete {at.File}", ct).ConfigureAwait(false);
                return;

            default:
                // deleting a repository or project can't be undone - that stays a deliberate act on the site
                throw new NotSupportedException("Repositories and projects are deleted on the Azure DevOps site, not from here");
        }
    }

    async Task DeleteBranchAsync(AzureDevOpsPath at, CancellationToken ct)
    {
        var repo = await this.GetRepoAsync(at, ct).ConfigureAwait(false) ?? throw new DirectoryNotFoundException($"No repository {at.RepoName}");
        if (repo.DefaultBranch == at.RefName)
            throw new IOException($"{at.Branch} is the default branch of {at.RepoName} - pick another default on the Azure DevOps site first");

        var head = await this.GetHeadAsync(at, ct).ConfigureAwait(false);
        await this.UpdateRefAsync(at, new AdoRefUpdate(at.RefName, head, ZeroId), ct).ConfigureAwait(false);
    }

    public async Task RenameAsync(string from, string to, bool isDirectory, CancellationToken ct = default)
    {
        var a = AzureDevOpsPath.Parse(from);
        var b = AzureDevOpsPath.Parse(to);
        if (a.Level != b.Level)
            throw new NotSupportedException("Azure DevOps can't move that there - copy it instead");

        switch (a.Level)
        {
            case AzureDevOpsLevel.Repo when String.Equals(a.Project, b.Project, StringComparison.OrdinalIgnoreCase):
                var repo = await this.GetRepoAsync(a, ct).ConfigureAwait(false) ?? throw new DirectoryNotFoundException($"No repository {a.RepoName}");
                await client.SendAsync(
                    HttpMethod.Patch,
                    $"{AzureDevOpsClient.Segment(a.Project)}/_apis/git/repositories/{repo.Id}",
                    new AdoRepoRename(b.Repo),
                    AzureDevOpsJsonContext.Default.AdoRepoRename,
                    ct).ConfigureAwait(false);
                return;

            case AzureDevOpsLevel.Branch:
                throw new NotSupportedException("Azure DevOps can't rename a branch - make a new one and delete the old");

            case AzureDevOpsLevel.Tree when a.SameBranch(b):
                await this.MoveWithinBranchAsync(a, b, isDirectory, ct).ConfigureAwait(false);
                return;

            default:
                throw new NotSupportedException("Azure DevOps moves files only within one branch - copy them across instead");
        }
    }

    /// <summary>A move is a rename change per file - one push, no content sent.</summary>
    async Task MoveWithinBranchAsync(AzureDevOpsPath a, AzureDevOpsPath b, bool isDirectory, CancellationToken ct)
    {
        List<AdoItem> files;
        if (isDirectory)
        {
            files = await this.FilesUnderAsync(a, ct).ConfigureAwait(false);
        }
        else
        {
            var snapshot = await this.GetSnapshotAsync(a, ct).ConfigureAwait(false);
            files = snapshot.Entries.TryGetValue(a.File, out var entry) ? [entry] : throw new FileNotFoundException($"{a.File} not found");
        }

        var changes = files
            .Select(x => new AdoChange("rename", new AdoChangeItem(b.ServerPath + x.Path[a.ServerPath.Length..]), SourceServerItem: x.Path))
            .ToList();
        await this.PushAsync(a, changes, $"Rename {a.File} to {b.File}", ct).ConfigureAwait(false);
    }

    /// <summary>Every file (and submodule) under a folder - folders themselves follow their files.</summary>
    async Task<List<AdoItem>> FilesUnderAsync(AzureDevOpsPath at, CancellationToken ct)
    {
        var snapshot = await this.GetSnapshotAsync(at, ct).ConfigureAwait(false);
        var prefix = at.File + "/";
        return snapshot.Entries
            .Where(x => !IsFolder(x.Value) && x.Key.StartsWith(prefix, StringComparison.Ordinal))
            .Select(x => x.Value)
            .ToList();
    }

    /// <summary>
    /// One push of one commit on top of the branch head. If someone pushed in between, the old head is stale and the
    /// server refuses it (409 / TF401028) - the changes are tried again on the new head.
    /// </summary>
    async Task PushAsync(AzureDevOpsPath at, List<AdoChange> changes, string message, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var head = await this.GetHeadAsync(at, ct).ConfigureAwait(false);
            var push = new AdoPush([new AdoRefUpdate(at.RefName, head)], [new AdoPushCommit(message + CommitSuffix, changes)]);
            try
            {
                await client.SendAsync(HttpMethod.Post, $"{at.RepoApi}/pushes", push, AzureDevOpsJsonContext.Default.AdoPush, ct).ConfigureAwait(false);
                this.Forget(at);
                return;
            }
            catch (AzureDevOpsException ex) when (IsStale(ex) && attempt < PushAttempts)
            {
                // the branch moved on - go round again from its new head
            }
        }
    }

    static bool IsStale(AzureDevOpsException ex)
        => ex.Status == HttpStatusCode.Conflict
        || ex.TypeKey == "GitReferenceStaleException"
        || ex.Message.Contains("TF401028", StringComparison.Ordinal);

    #endregion

    public ValueTask DisposeAsync()
    {
        client.Dispose();
        return ValueTask.CompletedTask;
    }
}

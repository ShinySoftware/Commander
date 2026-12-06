using System.Globalization;
using ShinyCommander.Core.GitHub;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Forges.GitLab;

/// <summary>
/// A GitLab account as folders. The root lists your namespace and groups (nested ones by full path), a namespace its
/// projects, a project its branches. Reading fetches a branch's whole tree once (cached briefly, by head commit) so
/// folders open without a call each; every change - a file written, deleted or moved, a folder made - is one commit
/// through the commits API. Making a folder in a project makes a branch; in a namespace, a (private) project.
/// </summary>
public sealed class GitLabFileSystem(GitLabClient client, string login) : IRemoteFileSystem, IForgeSession
{
    /// <summary>How long a branch's tree is trusted before the branch head is checked again.</summary>
    internal static TimeSpan SnapshotLifetime { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Contents travel base64 in one JSON body - keep it to what GitHub takes too.</summary>
    public const long MaxFileSize = 100L * 1024 * 1024;

    const string CommitSuffix = " (via Shiny Commander)";
    const string ExecutableMode = "100755";

    readonly Dictionary<string, Snapshot> snapshots = new(StringComparer.OrdinalIgnoreCase);
    readonly object gate = new();

    public string Login => login;

    public GitLabClient Client => client;

    public IForgeService Forge => field ??= new GitLabForge(client, login);

    /// <summary>A branch's files at one commit: every entry by path, and each folder's children.</summary>
    sealed record Snapshot(string CommitId, DateTime Date, Dictionary<string, GitLabTreeEntry> Entries, Dictionary<string, List<GitLabTreeEntry>> Children)
    {
        public DateTime CheckedAt { get; set; } = DateTime.UtcNow;
    }

    static string SnapshotKey(GitLabPath at) => $"{at.FullPath}/{at.Branch}";

    static string Repo(GitLabPath at) => $"projects/{at.ProjectId}/repository";

    #region reading

    public async Task<IReadOnlyList<RemoteItem>> ListAsync(string path, CancellationToken ct = default)
    {
        var at = GitLabPath.Parse(path);
        return at.Level switch
        {
            GitLabLevel.Root => await this.ListNamespacesAsync(ct).ConfigureAwait(false),
            GitLabLevel.Namespace => await this.ListProjectsAsync(at, ct).ConfigureAwait(false),
            GitLabLevel.Project => await this.ListBranchesAsync(at, ct).ConfigureAwait(false),
            _ => await this.ListTreeAsync(at, ct).ConfigureAwait(false)
        };
    }

    async Task<IReadOnlyList<RemoteItem>> ListNamespacesAsync(CancellationToken ct)
    {
        var namespaces = await client.GetAllAsync("namespaces", GitLabJsonContext.Default.ListGitLabNamespace, ct).ConfigureAwait(false) ?? [];
        return namespaces
            .OrderBy(x => x.Kind == "user" ? 0 : 1)
            .ThenBy(x => x.FullPath, StringComparer.OrdinalIgnoreCase)
            .Select(x => GitHubPath.EncodeBranch(x.FullPath))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(x => new RemoteItem(x, true, 0, DateTime.MinValue))
            .ToList();
    }

    /// <summary>A namespace's own projects: a group's (not its subgroups', not those shared with it), or a user's.</summary>
    public async Task<List<GitLabProject>> GetProjectsAsync(string fullPath, CancellationToken ct = default)
    {
        var id = GitLabClient.Id(fullPath);
        var projects = await client.GetAllAsync($"groups/{id}/projects?include_subgroups=false&with_shared=false&order_by=last_activity_at", GitLabJsonContext.Default.ListGitLabProject, ct).ConfigureAwait(false);
        if (projects == null && !fullPath.Contains('/'))
            projects = await client.GetAllAsync($"users/{id}/projects?order_by=last_activity_at", GitLabJsonContext.Default.ListGitLabProject, ct).ConfigureAwait(false);
        return projects ?? throw new DirectoryNotFoundException($"No GitLab group or user named {fullPath}");
    }

    async Task<IReadOnlyList<RemoteItem>> ListProjectsAsync(GitLabPath at, CancellationToken ct)
    {
        var projects = await this.GetProjectsAsync(at.Namespace, ct).ConfigureAwait(false);
        return projects.Select(x => new RemoteItem(x.Path, true, 0, Local(x.LastActivityAt))).ToList();
    }

    async Task<IReadOnlyList<RemoteItem>> ListBranchesAsync(GitLabPath at, CancellationToken ct)
    {
        var branches = await client.GetAllAsync($"{Repo(at)}/branches", GitLabJsonContext.Default.ListGitLabBranch, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No project {at.FullPath}");
        return branches.Select(x => new RemoteItem(GitHubPath.EncodeBranch(x.Name), true, 0, Local(x.Commit?.CommittedDate))).ToList();
    }

    async Task<IReadOnlyList<RemoteItem>> ListTreeAsync(GitLabPath at, CancellationToken ct)
    {
        var snapshot = await this.GetSnapshotAsync(at, fresh: false, ct).ConfigureAwait(false);
        if (snapshot.Children.TryGetValue(at.File, out var children))
            return children.Where(IsListed).Select(x => ToItem(x, snapshot.Date, 0)).ToList();

        var known = snapshot.Entries.TryGetValue(at.File, out var entry);
        throw new DirectoryNotFoundException(known && entry!.Type != "tree" ? $"{at.File} is a file" : $"{at.File} not found");
    }

    static bool IsListed(GitLabTreeEntry entry) => entry.Type is "blob" or "tree";

    static RemoteItem ToItem(GitLabTreeEntry entry, DateTime date, long size)
    {
        var isDir = entry.Type == "tree";
        UnixFileMode? mode = isDir ? null
            : entry.Mode == ExecutableMode ? (UnixFileMode)0b111_101_101
            : (UnixFileMode)0b110_100_100;
        return new RemoteItem(entry.Name, isDir, size, date, mode);
    }

    static DateTime Local(DateTime? value) => value?.ToLocalTime() ?? DateTime.MinValue;

    public async Task<RemoteItem?> GetItemAsync(string path, CancellationToken ct = default)
    {
        var at = GitLabPath.Parse(path);
        switch (at.Level)
        {
            case GitLabLevel.Root:
                return new RemoteItem("/", true, 0, DateTime.MinValue);

            case GitLabLevel.Namespace:
                var ns = await client.GetAsync($"namespaces/{at.NamespaceId}", GitLabJsonContext.Default.GitLabNamespace, ct).ConfigureAwait(false);
                return ns == null ? null : new RemoteItem(GitHubPath.EncodeBranch(ns.FullPath), true, 0, DateTime.MinValue);

            case GitLabLevel.Project:
                var project = await client.GetAsync($"projects/{at.ProjectId}", GitLabJsonContext.Default.GitLabProject, ct).ConfigureAwait(false);
                return project == null ? null : new RemoteItem(project.Path, true, 0, Local(project.LastActivityAt));

            case GitLabLevel.Branch:
                var branch = await this.GetBranchAsync(at, ct).ConfigureAwait(false);
                return branch == null ? null : new RemoteItem(GitHubPath.EncodeBranch(branch.Name), true, 0, Local(branch.Commit?.CommittedDate));

            default:
                var snapshot = await this.TryGetSnapshotAsync(at, ct).ConfigureAwait(false);
                if (snapshot == null || !snapshot.Entries.TryGetValue(at.File, out var entry))
                    return null;
                // the tree API has no sizes - a HEAD on the file has it
                var size = entry.Type == "blob" ? await this.GetSizeAsync(at, ct).ConfigureAwait(false) : 0;
                return ToItem(entry, snapshot.Date, size ?? 0);
        }
    }

    /// <summary>A file's size at the branch head, or null when there's no such file.</summary>
    async Task<long?> GetSizeAsync(GitLabPath at, CancellationToken ct)
    {
        var size = await client.HeadAsync($"{Repo(at)}/files/{at.FileId}?ref={at.BranchId}", "X-Gitlab-Size", ct).ConfigureAwait(false);
        if (size == null)
            return null;
        return Int64.TryParse(size, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default)
    {
        var at = GitLabPath.Parse(path);
        if (at.Level != GitLabLevel.Tree)
            throw new FileNotFoundException($"{path} is a folder", path);

        try
        {
            return await client.OpenStreamAsync($"{Repo(at)}/files/{at.FileId}/raw?ref={at.BranchId}", ct).ConfigureAwait(false);
        }
        catch (FileNotFoundException ex)
        {
            throw new FileNotFoundException($"{at.File} not found", path, ex);
        }
    }

    Task<GitLabBranch?> GetBranchAsync(GitLabPath at, CancellationToken ct)
        => client.GetAsync($"{Repo(at)}/branches/{at.BranchId}", GitLabJsonContext.Default.GitLabBranch, ct);

    async Task<Snapshot?> TryGetSnapshotAsync(GitLabPath at, CancellationToken ct)
    {
        try
        {
            return await this.GetSnapshotAsync(at, fresh: false, ct).ConfigureAwait(false);
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// The branch's tree. A cached one is trusted for <see cref="SnapshotLifetime"/>, then kept while the branch head
    /// hasn't moved; <paramref name="fresh"/> checks the head regardless (before a change that names many files).
    /// </summary>
    async Task<Snapshot> GetSnapshotAsync(GitLabPath at, bool fresh, CancellationToken ct)
    {
        var key = SnapshotKey(at);
        Snapshot? cached;
        lock (this.gate)
            this.snapshots.TryGetValue(key, out cached);

        if (cached != null && !fresh && DateTime.UtcNow - cached.CheckedAt < SnapshotLifetime)
            return cached;

        var branch = await this.GetBranchAsync(at, ct).ConfigureAwait(false);
        var head = branch?.Commit ?? throw new DirectoryNotFoundException($"No branch {at.Branch} in {at.FullPath}");
        if (cached != null && cached.CommitId == head.Id)
        {
            cached.CheckedAt = DateTime.UtcNow;
            return cached;
        }

        // the commit id, not the branch, pins the tree - a push mid-listing can't mix two commits' pages
        var tree = await client.GetAllAsync($"{Repo(at)}/tree?ref={Uri.EscapeDataString(head.Id)}&recursive=true&pagination=keyset", GitLabJsonContext.Default.ListGitLabTreeEntry, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No branch {at.Branch} in {at.FullPath}");
        var snapshot = BuildSnapshot(head.Id, Local(head.CommittedDate), tree);
        lock (this.gate)
            this.snapshots[key] = snapshot;
        return snapshot;
    }

    static Snapshot BuildSnapshot(string commitId, DateTime date, List<GitLabTreeEntry> tree)
    {
        var entries = new Dictionary<string, GitLabTreeEntry>(StringComparer.Ordinal);
        foreach (var entry in tree)
            entries[entry.Path] = entry;
        var children = new Dictionary<string, List<GitLabTreeEntry>>(StringComparer.Ordinal) { [String.Empty] = [] };
        foreach (var dir in entries.Values.Where(x => x.Type == "tree"))
            children[dir.Path] = [];
        foreach (var entry in entries.Values)
        {
            var slash = entry.Path.LastIndexOf('/');
            var parent = slash < 0 ? String.Empty : entry.Path[..slash];
            if (children.TryGetValue(parent, out var list))
                list.Add(entry);
        }
        return new Snapshot(commitId, date, entries, children);
    }

    void Forget(GitLabPath at)
    {
        lock (this.gate)
            this.snapshots.Remove(SnapshotKey(at));
    }

    #endregion

    #region writing

    public async Task WriteAsync(string path, Stream content, long length, DateTime? modified, CancellationToken ct = default)
    {
        var at = GitLabPath.Parse(path);
        if (at.Level != GitLabLevel.Tree)
            throw new IOException("Files go inside a branch - open a project, then a branch");
        if (length > MaxFileSize)
            throw new IOException($"Files up to 100 MB go to GitLab from here - {at.File} is bigger");

        using var buffer = new MemoryStream(length > 0 ? (int)length : 0);
        await content.CopyToAsync(buffer, ct).ConfigureAwait(false);
        if (buffer.Length > MaxFileSize)
            throw new IOException($"Files up to 100 MB go to GitLab from here - {at.File} is bigger");

        // the commits API wants to be told which: "create" fails on a file that's there, "update" on one that isn't
        var exists = await this.GetSizeAsync(at, ct).ConfigureAwait(false) != null;
        var base64 = Convert.ToBase64String(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        var action = new GitLabCommitAction(exists ? "update" : "create", at.File, Content: base64, Encoding: "base64");
        await this.CommitAsync(at, [action], $"{(exists ? "Update" : "Add")} {at.File}", ct).ConfigureAwait(false);
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        var at = GitLabPath.Parse(path);
        switch (at.Level)
        {
            case GitLabLevel.Namespace:
                throw new NotSupportedException("Groups are made on GitLab");

            case GitLabLevel.Project:
                await this.CreateProjectAsync(at, ct).ConfigureAwait(false);
                return;

            case GitLabLevel.Branch:
                await this.CreateBranchAsync(at, ct).ConfigureAwait(false);
                return;

            case GitLabLevel.Tree:
                // git keeps no empty folders - a .gitkeep holds the new one open
                var keep = new GitLabCommitAction("create", at.File + "/.gitkeep", Content: String.Empty, Encoding: "base64");
                await this.CommitAsync(at, [keep], $"Add folder {at.File}", ct).ConfigureAwait(false);
                return;

            default:
                throw new NotSupportedException("That's the namespace list");
        }
    }

    async Task CreateProjectAsync(GitLabPath at, CancellationToken ct)
    {
        var ns = await client.GetAsync($"namespaces/{at.NamespaceId}", GitLabJsonContext.Default.GitLabNamespace, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No GitLab namespace {at.Namespace}");
        var project = new GitLabNewProject(at.Project, at.Project, ns.Id);
        await client.SendAsync(HttpMethod.Post, "projects", project, GitLabJsonContext.Default.GitLabNewProject, ct).ConfigureAwait(false);
    }

    /// <summary>A new branch starts where the default branch is now.</summary>
    async Task CreateBranchAsync(GitLabPath at, CancellationToken ct)
    {
        var project = await this.GetProjectAsync(at, ct).ConfigureAwait(false);
        if (String.IsNullOrEmpty(project.DefaultBranch))
            throw new IOException($"{at.FullPath} has no commits yet - there's nothing to branch from");

        await client.SendAsync(HttpMethod.Post, $"{Repo(at)}/branches?branch={at.BranchId}&ref={Uri.EscapeDataString(project.DefaultBranch)}", ct).ConfigureAwait(false);
    }

    async Task<GitLabProject> GetProjectAsync(GitLabPath at, CancellationToken ct)
        => await client.GetAsync($"projects/{at.ProjectId}", GitLabJsonContext.Default.GitLabProject, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No project {at.FullPath}");

    public async Task DeleteFileAsync(string path, CancellationToken ct = default)
    {
        var at = GitLabPath.Parse(path);
        if (at.Level != GitLabLevel.Tree)
            throw new IOException($"{path} is a folder");

        await this.CommitAsync(at, [new GitLabCommitAction("delete", at.File)], $"Delete {at.File}", ct).ConfigureAwait(false);
    }

    public async Task DeleteDirectoryAsync(string path, CancellationToken ct = default)
    {
        var at = GitLabPath.Parse(path);
        switch (at.Level)
        {
            case GitLabLevel.Branch:
                await this.DeleteBranchAsync(at, ct).ConfigureAwait(false);
                return;

            case GitLabLevel.Tree:
                var files = await this.FilesUnderAsync(at, ct).ConfigureAwait(false);
                if (files.Count == 0)
                    return;
                var actions = files.Select(x => new GitLabCommitAction("delete", x)).ToList();
                await this.CommitAsync(at, actions, $"Delete {at.File}", ct).ConfigureAwait(false);
                return;

            default:
                // deleting a project can't be undone - that stays a deliberate act on GitLab
                throw new NotSupportedException("Projects and groups are deleted on GitLab, not from here");
        }
    }

    async Task DeleteBranchAsync(GitLabPath at, CancellationToken ct)
    {
        var project = await this.GetProjectAsync(at, ct).ConfigureAwait(false);
        if (project.DefaultBranch == at.Branch)
            throw new IOException($"{at.Branch} is the default branch of {project.PathWithNamespace} - pick another default on GitLab first");

        await client.SendAsync(HttpMethod.Delete, $"{Repo(at)}/branches/{at.BranchId}", ct).ConfigureAwait(false);
        this.Forget(at);
    }

    public async Task RenameAsync(string from, string to, bool isDirectory, CancellationToken ct = default)
    {
        var a = GitLabPath.Parse(from);
        var b = GitLabPath.Parse(to);
        if (a.Level != b.Level)
            throw new NotSupportedException("GitLab can't move that there - copy it instead");

        switch (a.Level)
        {
            case GitLabLevel.Project when String.Equals(a.Namespace, b.Namespace, StringComparison.OrdinalIgnoreCase):
                await client.SendAsync(HttpMethod.Put, $"projects/{a.ProjectId}", new GitLabProjectRename(b.Project, b.Project), GitLabJsonContext.Default.GitLabProjectRename, ct).ConfigureAwait(false);
                return;

            case GitLabLevel.Branch:
                throw new NotSupportedException("GitLab can't rename a branch - make a new one and delete the old");

            case GitLabLevel.Tree when a.SameBranch(b):
                await this.MoveWithinBranchAsync(a, b, isDirectory, ct).ConfigureAwait(false);
                return;

            default:
                throw new NotSupportedException("GitLab moves files only within one branch - copy them across instead");
        }
    }

    /// <summary>A move is a "move" action per file - one commit, no content sent.</summary>
    async Task MoveWithinBranchAsync(GitLabPath a, GitLabPath b, bool isDirectory, CancellationToken ct)
    {
        var files = isDirectory ? await this.FilesUnderAsync(a, ct).ConfigureAwait(false) : [a.File];
        if (files.Count == 0)
            throw new DirectoryNotFoundException($"{a.File} not found");

        var actions = files
            .Select(x => new GitLabCommitAction("move", b.File + x[a.File.Length..], PreviousPath: x))
            .ToList();
        await this.CommitAsync(a, actions, $"Rename {a.File} to {b.File}", ct).ConfigureAwait(false);
    }

    /// <summary>Every file under a folder at the branch head (submodules can't be changed through the commits API).</summary>
    async Task<List<string>> FilesUnderAsync(GitLabPath at, CancellationToken ct)
    {
        var snapshot = await this.GetSnapshotAsync(at, fresh: true, ct).ConfigureAwait(false);
        var prefix = at.File + "/";
        return snapshot.Entries.Values
            .Where(x => x.Type == "blob" && x.Path.StartsWith(prefix, StringComparison.Ordinal))
            .Select(x => x.Path)
            .ToList();
    }

    /// <summary>One commit on the branch's head; GitLab applies it there (or refuses it whole).</summary>
    async Task CommitAsync(GitLabPath at, List<GitLabCommitAction> actions, string message, CancellationToken ct)
    {
        var commit = new GitLabNewCommit(at.Branch, message + CommitSuffix, actions);
        try
        {
            await client.SendAsync(HttpMethod.Post, $"{Repo(at)}/commits", commit, GitLabJsonContext.Default.GitLabNewCommit, ct).ConfigureAwait(false);
        }
        finally
        {
            this.Forget(at);
        }
    }

    #endregion

    public ValueTask DisposeAsync()
    {
        client.Dispose();
        return ValueTask.CompletedTask;
    }
}

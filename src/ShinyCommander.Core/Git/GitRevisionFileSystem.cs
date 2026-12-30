using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Git;

/// <summary>
/// A local repository's files as they were at one commit, as a read-only folder: <c>gitrev://repo-a4eec9d1c2/src/app.cs</c>.
/// The whole tree is read once (git ls-tree); a file's contents come from git cat-file - an LFS pointer's real
/// contents through git-lfs when it's installed. Copying out, viewing and comparing work as on a server; changing
/// anything doesn't - a commit is history.
/// </summary>
public sealed class GitRevisionFileSystem(string root, string sha, DateTime date) : IRemoteFileSystem
{
    readonly SemaphoreSlim loading = new(1, 1);
    Dictionary<string, List<RemoteItem>>? folders;
    Dictionary<string, RemoteItem>? items;

    /// <summary>The work tree the commit is from.</summary>
    public string Root => root;

    /// <summary>The commit's full SHA.</summary>
    public string Sha => sha;

    public async Task<IReadOnlyList<RemoteItem>> ListAsync(string path, CancellationToken ct = default)
    {
        await this.LoadAsync(ct).ConfigureAwait(false);
        var key = Key(path);
        if (this.folders!.TryGetValue(key, out var list))
            return list;
        if (key.Length == 0)
            return [];
        throw new DirectoryNotFoundException($"{path} isn't in commit {sha[..8]}");
    }

    public async Task<RemoteItem?> GetItemAsync(string path, CancellationToken ct = default)
    {
        await this.LoadAsync(ct).ConfigureAwait(false);
        var key = Key(path);
        if (key.Length == 0)
            return new RemoteItem("/", true, 0, date);
        return this.items!.GetValueOrDefault(key);
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default)
    {
        var key = Key(path);
        var bytes = await GitCli.RunBytesAsync(root, ["cat-file", "blob", $"{sha}:{key}"], null, ct).ConfigureAwait(false);
        if (GitManage.IsLfsPointer(bytes) && await GitManage.HasLfsAsync(ct).ConfigureAwait(false))
        {
            try
            {
                bytes = await GitCli.RunBytesAsync(root, ["lfs", "smudge", "--", key], bytes, ct).ConfigureAwait(false);
            }
            catch (GitException)
            {
                // not downloaded and no server to ask: the pointer is still the committed file
            }
        }
        return new MemoryStream(bytes, writable: false);
    }

    public Task WriteAsync(string path, Stream content, long length, DateTime? modified, CancellationToken ct = default) => throw ReadOnly();

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => throw ReadOnly();

    public Task DeleteFileAsync(string path, CancellationToken ct = default) => throw ReadOnly();

    public Task DeleteDirectoryAsync(string path, CancellationToken ct = default) => throw ReadOnly();

    public Task RenameAsync(string from, string to, bool isDirectory, CancellationToken ct = default) => throw ReadOnly();

    static IOException ReadOnly() => new("A commit's files can't be changed - copy them out first");

    public ValueTask DisposeAsync()
    {
        this.loading.Dispose();
        return ValueTask.CompletedTask;
    }

    static string Key(string path) => path.Replace('\\', '/').Trim('/');

    async Task LoadAsync(CancellationToken ct)
    {
        if (this.folders != null)
            return;

        await this.loading.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (this.folders != null)
                return;
            var output = await GitCli.RunCheckedAsync(root, ["ls-tree", "-r", "-t", "-l", "-z", "--full-tree", sha], ct).ConfigureAwait(false);
            var (folders, items) = Parse(output, date);
            this.items = items;
            this.folders = folders;
        }
        finally
        {
            this.loading.Release();
        }
    }

    /// <summary>
    /// Parses <c>git ls-tree -r -t -l -z</c>: "mode type object size\tpath" records - folders ("tree") as well as files,
    /// a submodule ("commit") shown as an empty folder.
    /// </summary>
    public static (Dictionary<string, List<RemoteItem>> Folders, Dictionary<string, RemoteItem> Items) Parse(string output, DateTime date)
    {
        var folders = new Dictionary<string, List<RemoteItem>>(StringComparer.Ordinal) { [String.Empty] = [] };
        var items = new Dictionary<string, RemoteItem>(StringComparer.Ordinal);
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = record.IndexOf('\t');
            if (tab > 0)
            {
                var fields = record[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var path = record[(tab + 1)..];
                var isDir = fields.Length > 1 && fields[1] is "tree" or "commit";
                var size = fields.Length > 3 && Int64.TryParse(fields[3], out var s) ? s : 0;
                UnixFileMode? mode = fields[0] switch
                {
                    "100755" => (UnixFileMode)0b111_101_101,
                    "100644" => (UnixFileMode)0b110_100_100,
                    _ => null
                };
                var slash = path.LastIndexOf('/');
                var parent = slash < 0 ? String.Empty : path[..slash];
                var item = new RemoteItem(path[(slash + 1)..], isDir, isDir ? 0 : size, date, mode);
                items[path] = item;
                if (!folders.TryGetValue(parent, out var siblings))
                    folders[parent] = siblings = [];
                siblings.Add(item);
                if (isDir && !folders.ContainsKey(path))
                    folders[path] = [];
            }
        }
        return (folders, items);
    }
}

/// <summary>Opens commits as folders: makes the <see cref="GitRevisionFileSystem"/> and its place in the panels.</summary>
public static class GitRevisions
{
    public const string Scheme = "gitrev";

    public static bool IsRevisionPath(string? path) => path != null && path.StartsWith(Scheme + "://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The panel path of <paramref name="revision"/> (a SHA, a branch, a tag, HEAD~2) in the work tree at
    /// <paramref name="root"/> - registered with <paramref name="sessions"/> so the panels can open it. Plus where
    /// <paramref name="relativeFolder"/> is in it, when given.
    /// </summary>
    public static async Task<string> OpenAsync(RemoteSessions sessions, string root, string revision, string? label = null, string? relativeFolder = null, CancellationToken ct = default)
    {
        var sha = await GitManage.ResolveCommitAsync(root, revision, ct).ConfigureAwait(false)
            ?? throw new GitException($"There's no commit '{revision}'");
        var unix = await GitCli.RunCheckedAsync(root, ["show", "-s", "--format=%ct", sha], ct).ConfigureAwait(false);
        var date = Int64.TryParse(unix.Trim(), out var seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime : DateTime.Now;

        var repo = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var authority = $"{RemoteConnection.Slug(repo)}-{sha[..10]}";
        var name = $"{repo} @ {label ?? sha[..8]}";
        var connection = new RemoteConnection { Id = Scheme + ":" + authority, Name = name, Protocol = RemoteProtocol.GitRevision, Host = authority };
        // the same commit opened again keeps its session (and its read tree)
        if (sessions.FindTransient(connection.Root) == null)
            sessions.AddTransient(connection, new GitRevisionFileSystem(root, sha, date));

        var inner = String.IsNullOrEmpty(relativeFolder) ? String.Empty : "/" + relativeFolder.Replace('\\', '/').Trim('/');
        return connection.Root + (inner.Length == 0 ? "/" : inner);
    }

    /// <summary>The work tree and commit behind a gitrev:// path that's open, or null.</summary>
    public static (string Root, string Sha)? Find(RemoteSessions sessions, string path)
    {
        if (!IsRevisionPath(path) || sessions.Find(path) is not { } connection || !sessions.IsConnected(connection))
            return null;
        var (fs, _) = sessions.Get(path);
        return fs is GitRevisionFileSystem rev ? (rev.Root, rev.Sha) : null;
    }
}

namespace ShinyCommander.Core.Git;

/// <summary>A file's state in the work tree, as the panel's badge shows it.</summary>
public enum GitFileState
{
    None,
    Modified,
    Added,
    Deleted,
    Renamed,
    Untracked,
    Conflicted
}

/// <summary>
/// One <c>git status</c>: the branch and how far it is from its upstream, and every changed path (relative to the
/// work tree's root, "/" separated).
/// </summary>
public sealed record GitStatus(
    string Root,
    string? Branch,
    string? Upstream,
    int Ahead,
    int Behind,
    IReadOnlyDictionary<string, GitFileState> Changes,
    IReadOnlySet<string> Staged)
{
    public bool IsDetached => this.Branch == null;

    public bool IsClean => this.Changes.Count == 0;

    /// <summary>
    /// A path's badge: a file its own state; a folder the most pressing state of anything under it (a conflict over
    /// a change over a new file), or None when nothing below it changed.
    /// </summary>
    public GitFileState StateOf(string fullPath, bool isDirectory)
    {
        var relative = GitRepository.Relative(this.Root, fullPath);
        if (relative == null)
            return GitFileState.None;
        // a new folder is listed once ("? dir/"), not file by file
        if (this.Changes.TryGetValue(relative, out var own))
            return own;
        if (this.InUntrackedFolder(relative))
            return GitFileState.Untracked;
        if (!isDirectory)
            return GitFileState.None;

        var prefix = relative.Length == 0 ? String.Empty : relative + "/";
        var states = this.Changes.Where(x => x.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(x => x.Value).ToList();
        if (states.Count == 0)
            return GitFileState.None;
        if (states.Contains(GitFileState.Conflicted))
            return GitFileState.Conflicted;
        return states.All(x => x == GitFileState.Untracked) ? GitFileState.Untracked : GitFileState.Modified;
    }

    bool InUntrackedFolder(string relative)
    {
        for (var slash = relative.LastIndexOf('/'); slash > 0; slash = relative.LastIndexOf('/', slash - 1))
        {
            if (this.Changes.GetValueOrDefault(relative[..slash]) == GitFileState.Untracked)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Parses <c>git status --porcelain=v2 --branch -z</c>: NUL separated records - "# branch.*" headers, "1"
    /// ordinary changes, "2" renames (followed by the original path as its own record), "u" conflicts, "?" new files.
    /// </summary>
    public static GitStatus Parse(string root, string output)
    {
        string? branch = null, upstream = null;
        int ahead = 0, behind = 0;
        var changes = new Dictionary<string, GitFileState>(StringComparer.Ordinal);
        var staged = new HashSet<string>(StringComparer.Ordinal);
        var records = output.Split('\0');
        for (var i = 0; i < records.Length; i++)
        {
            var r = records[i];
            if (r.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                var head = r["# branch.head ".Length..];
                branch = head == "(detached)" ? null : head;
            }
            else if (r.StartsWith("# branch.upstream ", StringComparison.Ordinal))
            {
                upstream = r["# branch.upstream ".Length..];
            }
            else if (r.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                var parts = r["# branch.ab ".Length..].Split(' ');
                ahead = Int32.Parse(parts[0].TrimStart('+'));
                behind = Int32.Parse(parts[1].TrimStart('-'));
            }
            else if (r.StartsWith("1 ", StringComparison.Ordinal) || r.StartsWith("2 ", StringComparison.Ordinal))
            {
                // "1 XY sub mH mI mW hH hI path" / "2 XY sub mH mI mW hH hI Xscore path"
                var fields = r[0] == '1' ? 8 : 9;
                var path = Field(r, fields);
                var xy = r.Substring(2, 2);
                changes[path] = r[0] == '2' ? GitFileState.Renamed : FromXy(xy);
                if (xy[0] != '.')
                    staged.Add(path);
                if (r[0] == '2')
                    i++; // the original path
            }
            else if (r.StartsWith("u ", StringComparison.Ordinal))
            {
                changes[Field(r, 10)] = GitFileState.Conflicted;
            }
            else if (r.StartsWith("? ", StringComparison.Ordinal))
            {
                changes[r[2..].TrimEnd('/')] = GitFileState.Untracked;
            }
        }
        return new GitStatus(root, branch, upstream, ahead, behind, changes, staged);
    }

    /// <summary>The rest of the record after <paramref name="count"/> space separated fields - the path, which may hold spaces.</summary>
    static string Field(string record, int count)
    {
        var at = 0;
        for (var i = 0; i < count; i++)
            at = record.IndexOf(' ', at) + 1;
        return record[at..];
    }

    static GitFileState FromXy(string xy)
    {
        if (xy.Contains('D'))
            return GitFileState.Deleted;
        if (xy[0] == 'A')
            return GitFileState.Added;
        return GitFileState.Modified;
    }
}

/// <summary>A local branch or a remote-tracking one ("origin/main").</summary>
public sealed record GitBranch(string Name, bool IsRemote, bool IsCurrent);

/// <summary>A GitHub repository a remote points at.</summary>
public sealed record GitHubRemote(string Host, string Owner, string Repo)
{
    public string FullName => $"{this.Owner}/{this.Repo}";
}

/// <summary>Git work trees on disk: finding them, asking their status, and the everyday commands.</summary>
public static class GitRepository
{
    /// <summary>The work tree holding <paramref name="path"/> (its folder with ".git"), or null outside any.</summary>
    public static string? FindRoot(string? path)
    {
        if (String.IsNullOrEmpty(path) || !System.IO.Path.IsPathRooted(path))
            return null;

        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
        {
            var marker = System.IO.Path.Combine(dir.FullName, ".git");
            // a folder in a normal clone, a file ("gitdir: ...") in a worktree or submodule
            if (Directory.Exists(marker) || File.Exists(marker))
                return dir.FullName;
        }
        return null;
    }

    /// <summary>A full path relative to the root, "/" separated; "" for the root itself, null when it's outside.</summary>
    public static string? Relative(string root, string fullPath)
    {
        var rel = System.IO.Path.GetRelativePath(root, fullPath);
        if (rel == ".")
            return String.Empty;
        if (rel.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(rel))
            return null;
        return rel.Replace('\\', '/');
    }

    public static async Task<GitStatus> GetStatusAsync(string root, CancellationToken ct = default)
    {
        var output = await GitCli.RunCheckedAsync(root, ["status", "--porcelain=v2", "--branch", "-z", "--untracked-files=normal"], ct).ConfigureAwait(false);
        return GitStatus.Parse(root, output);
    }

    public static async Task<IReadOnlyList<GitBranch>> GetBranchesAsync(string root, CancellationToken ct = default)
    {
        var output = await GitCli.RunCheckedAsync(root, ["for-each-ref", "--format=%(HEAD)%09%(refname)", "refs/heads", "refs/remotes"], ct).ConfigureAwait(false);
        return ParseBranches(output);
    }

    public static IReadOnlyList<GitBranch> ParseBranches(string output)
        => output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t'))
            .Where(x => x.Length == 2 && !x[1].EndsWith("/HEAD", StringComparison.Ordinal))
            .Select(x => x[1].StartsWith("refs/heads/", StringComparison.Ordinal)
                ? new GitBranch(x[1]["refs/heads/".Length..], false, x[0] == "*")
                : new GitBranch(x[1]["refs/remotes/".Length..], true, false))
            .ToList();

    /// <summary>Commits the given paths (relative to the root) - or every change when none are given.</summary>
    public static async Task CommitAsync(string root, string message, IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        IEnumerable<string> add = paths.Count == 0 ? ["add", "--all"] : ["add", "--all", "--", .. paths];
        await GitCli.RunCheckedAsync(root, add, ct).ConfigureAwait(false);
        IEnumerable<string> commit = paths.Count == 0 ? ["commit", "-m", message] : ["commit", "-m", message, "--", .. paths];
        await GitCli.RunCheckedAsync(root, commit, ct).ConfigureAwait(false);
    }

    public static Task PullAsync(string root, Action<string>? progress, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["pull", "--progress"], ct, progress);

    public static Task FetchAsync(string root, Action<string>? progress, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["fetch", "--all", "--prune", "--progress"], ct, progress);

    /// <summary>Pushes the branch; one with no upstream yet is published to origin and tracks it.</summary>
    public static async Task PushAsync(string root, bool hasUpstream, Action<string>? progress, CancellationToken ct = default)
    {
        IEnumerable<string> args = hasUpstream ? ["push", "--progress"] : ["push", "--progress", "--set-upstream", "origin", "HEAD"];
        await GitCli.RunCheckedAsync(root, args, ct, progress).ConfigureAwait(false);
    }

    /// <summary>Switches to a branch - a remote one ("origin/x") gets a local branch that tracks it.</summary>
    public static Task SwitchAsync(string root, GitBranch branch, CancellationToken ct = default)
    {
        if (!branch.IsRemote)
            return GitCli.RunCheckedAsync(root, ["switch", branch.Name], ct);

        var local = branch.Name[(branch.Name.IndexOf('/') + 1)..];
        return GitCli.RunCheckedAsync(root, ["switch", "--track", "-c", local, branch.Name], ct);
    }

    public static Task CreateBranchAsync(string root, string name, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["switch", "-c", name], ct);

    /// <summary>What changed against the last commit - one file, or the whole work tree - as a unified diff.</summary>
    public static async Task<string> DiffAsync(string root, string? relativePath, bool untracked, CancellationToken ct = default)
    {
        if (relativePath != null && untracked)
        {
            // a new file isn't in HEAD: diff it against nothing (exit code 1 just means "they differ")
            var result = await GitCli.RunAsync(root, ["diff", "--no-index", "--", OperatingSystem.IsWindows() ? "NUL" : "/dev/null", relativePath], ct).ConfigureAwait(false);
            return result.Output;
        }
        IEnumerable<string> args = relativePath == null ? ["diff", "HEAD"] : ["diff", "HEAD", "--", relativePath];
        return await GitCli.RunCheckedAsync(root, args, ct).ConfigureAwait(false);
    }

    /// <summary>The URL of a remote ("origin"), or null.</summary>
    public static async Task<string?> GetRemoteUrlAsync(string root, string remote = "origin", CancellationToken ct = default)
    {
        var result = await GitCli.RunAsync(root, ["remote", "get-url", remote], ct).ConfigureAwait(false);
        return result.Ok ? result.Output.Trim() : null;
    }

    /// <summary>
    /// The GitHub repository behind a remote URL - https://github.com/o/r(.git), git@github.com:o/r.git,
    /// ssh://git@host/o/r. Any host is taken (Enterprise servers); null for anything that isn't owner/repo shaped.
    /// </summary>
    public static GitHubRemote? ParseGitHubRemote(string? url)
    {
        if (String.IsNullOrWhiteSpace(url))
            return null;

        var u = url.Trim();
        string host, path;
        var scheme = u.IndexOf("://", StringComparison.Ordinal);
        if (scheme > 0)
        {
            var rest = u[(scheme + 3)..];
            var slash = rest.IndexOf('/');
            if (slash < 0)
                return null;
            host = rest[..slash];
            path = rest[(slash + 1)..];
        }
        else
        {
            // scp style: git@github.com:owner/repo.git
            var colon = u.IndexOf(':');
            if (colon < 0)
                return null;
            host = u[..colon];
            path = u[(colon + 1)..];
        }

        host = host[(host.LastIndexOf('@') + 1)..];
        var port = host.IndexOf(':');
        if (port >= 0)
            host = host[..port];
        var parts = path.Trim('/').Split('/');
        if (parts.Length != 2 || host.Length == 0)
            return null;

        var repo = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
        return parts[0].Length == 0 || repo.Length == 0 ? null : new GitHubRemote(host.ToLowerInvariant(), parts[0], repo);
    }

    /// <summary>
    /// Clones into <paramref name="parent"/>/<paramref name="folder"/>. An Authorization header (from a saved forge
    /// connection - <c>IForgeProvider.GitAuthorization</c>) goes to git through the environment for that server only,
    /// never on the command line, where other programs could read it.
    /// </summary>
    public static Task CloneAsync(string parent, string url, string folder, string? authorization, Action<string>? progress, CancellationToken ct = default)
    {
        Dictionary<string, string>? env = null;
        var remote = Forges.GitRemoteUrl.Parse(url);
        var scheme = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "http" : "https";
        if (authorization != null && remote != null && url.StartsWith(scheme + "://", StringComparison.OrdinalIgnoreCase))
        {
            env = new Dictionary<string, string>
            {
                ["GIT_CONFIG_COUNT"] = "1",
                ["GIT_CONFIG_KEY_0"] = $"http.{scheme}://{remote.Host}/.extraheader",
                ["GIT_CONFIG_VALUE_0"] = "AUTHORIZATION: " + authorization
            };
        }
        return GitCli.RunCheckedAsync(parent, ["clone", "--progress", url, folder], ct, progress, env);
    }

    /// <summary>The folder a clone of <paramref name="url"/> lands in by default: the repository's name.</summary>
    public static string CloneFolderName(string url)
    {
        var trimmed = url.Trim().TrimEnd('/');
        var name = trimmed[(trimmed.LastIndexOfAny(['/', ':']) + 1)..];
        return name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}

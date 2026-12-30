namespace ShinyCommander.Core.Git;

/// <summary>A work tree of the repository - the main one, or one added with <c>git worktree add</c>.</summary>
public sealed record GitWorktree(string Path, string? Branch, string Sha, bool IsMain, bool IsLocked);

/// <summary>A submodule: where it sits in the work tree, the commit it's pinned at, and whether it's checked out.</summary>
public sealed record GitSubmodule(string Path, string Sha, bool IsInitialized, bool IsModified);

/// <summary>
/// Branches, tags and remotes - making, renaming, deleting, pushing - and the repository's extra parts: work trees,
/// submodules, LFS, ignore files, pull and push with options, and a commit's page on the code host.
/// </summary>
public static class GitManage
{
    // ---- branches and tags --------------------------------------------------------------------------

    /// <summary>A branch at <paramref name="at"/> (a commit, a branch, a tag); <paramref name="checkout"/> switches to it as well.</summary>
    public static Task CreateBranchAsync(string root, string name, string at, bool checkout, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, checkout ? ["switch", "-c", name, at] : ["branch", name, at], ct);

    public static Task RenameBranchAsync(string root, string from, string to, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["branch", "-m", from, to], ct);

    /// <summary>Deletes a local branch; without <paramref name="force"/> git refuses one that isn't merged anywhere.</summary>
    public static Task DeleteBranchAsync(string root, string name, bool force, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["branch", force ? "-D" : "-d", name], ct);

    /// <summary>"origin/feature" -> deletes "feature" on origin.</summary>
    public static Task DeleteRemoteBranchAsync(string root, string remoteBranch, CancellationToken ct = default)
    {
        var (remote, branch) = SplitRemote(remoteBranch);
        return GitCli.RunCheckedAsync(root, ["push", remote, "--delete", branch], ct);
    }

    /// <summary>"origin/feature/x" -> ("origin", "feature/x").</summary>
    public static (string Remote, string Branch) SplitRemote(string remoteBranch)
    {
        var slash = remoteBranch.IndexOf('/');
        return slash <= 0 ? ("origin", remoteBranch) : (remoteBranch[..slash], remoteBranch[(slash + 1)..]);
    }

    /// <summary>A tag at <paramref name="at"/>: annotated when it has a message, lightweight when not.</summary>
    public static Task CreateTagAsync(string root, string name, string at, string? message, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, String.IsNullOrWhiteSpace(message) ? ["tag", name, at] : ["tag", "-a", name, "-m", message, at], ct);

    public static Task DeleteTagAsync(string root, string name, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["tag", "-d", name], ct);

    public static Task DeleteRemoteTagAsync(string root, string name, string remote = "origin", CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["push", remote, "--delete", "refs/tags/" + name], ct);

    /// <summary>One tag to the remote - or, with no name, every tag.</summary>
    public static Task PushTagsAsync(string root, string? name, Action<string>? progress, string remote = "origin", CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, name == null ? ["push", "--progress", remote, "--tags"] : ["push", "--progress", remote, "refs/tags/" + name], ct, progress);

    // ---- pull and push with options -----------------------------------------------------------------

    public static Task PullAsync(string root, GitPullMode mode, Action<string>? progress, CancellationToken ct = default)
    {
        IEnumerable<string> args = mode switch
        {
            GitPullMode.Rebase => ["pull", "--progress", "--rebase"],
            GitPullMode.FastForwardOnly => ["pull", "--progress", "--ff-only"],
            _ => ["pull", "--progress", "--no-rebase"]
        };
        return GitCli.RunCheckedAsync(root, args, ct, progress);
    }

    /// <summary>
    /// Pushes over what's on the server - but only if the server still has what was last fetched (--force-with-lease),
    /// so someone else's newer commits aren't thrown away unseen.
    /// </summary>
    public static Task ForcePushAsync(string root, Action<string>? progress, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["push", "--progress", "--force-with-lease"], ct, progress);

    // ---- work trees and submodules ------------------------------------------------------------------

    public static async Task<IReadOnlyList<GitWorktree>> GetWorktreesAsync(string root, CancellationToken ct = default)
    {
        var result = await GitCli.RunAsync(root, ["worktree", "list", "--porcelain"], ct).ConfigureAwait(false);
        return result.Ok ? ParseWorktrees(result.Output) : [];
    }

    /// <summary>Parses <c>git worktree list --porcelain</c>: blocks of "worktree", "HEAD", "branch"/"detached", "locked".</summary>
    public static IReadOnlyList<GitWorktree> ParseWorktrees(string output)
    {
        var list = new List<GitWorktree>();
        var blocks = output.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        foreach (var block in blocks)
        {
            var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var path = lines.FirstOrDefault(x => x.StartsWith("worktree ", StringComparison.Ordinal))?["worktree ".Length..];
            if (path == null)
                break;
            var sha = lines.FirstOrDefault(x => x.StartsWith("HEAD ", StringComparison.Ordinal))?["HEAD ".Length..] ?? String.Empty;
            var branch = lines.FirstOrDefault(x => x.StartsWith("branch ", StringComparison.Ordinal))?["branch ".Length..];
            if (branch != null && branch.StartsWith("refs/heads/", StringComparison.Ordinal))
                branch = branch["refs/heads/".Length..];
            var locked = lines.Any(x => x == "locked" || x.StartsWith("locked ", StringComparison.Ordinal));
            list.Add(new GitWorktree(path.Replace('/', System.IO.Path.DirectorySeparatorChar), branch, sha, list.Count == 0, locked));
        }
        return list;
    }

    /// <summary>A new work tree at <paramref name="path"/> with <paramref name="branch"/> checked out (made from HEAD when <paramref name="create"/>).</summary>
    public static Task AddWorktreeAsync(string root, string path, string branch, bool create, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, create ? ["worktree", "add", "-b", branch, path] : ["worktree", "add", path, branch], ct);

    public static Task RemoveWorktreeAsync(string root, string path, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["worktree", "remove", path], ct);

    public static async Task<IReadOnlyList<GitSubmodule>> GetSubmodulesAsync(string root, CancellationToken ct = default)
    {
        if (!File.Exists(System.IO.Path.Combine(root, ".gitmodules")))
            return [];
        var result = await GitCli.RunAsync(root, ["submodule", "status"], ct).ConfigureAwait(false);
        return result.Ok ? ParseSubmodules(result.Output) : [];
    }

    /// <summary>Parses <c>git submodule status</c>: "[ -+U]sha path (describe)".</summary>
    public static IReadOnlyList<GitSubmodule> ParseSubmodules(string output)
        => output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(x => x.Length > 42)
            .Select(x =>
            {
                var flag = x[0];
                var rest = x[1..];
                var space = rest.IndexOf(' ');
                var sha = space < 0 ? rest : rest[..space];
                var path = space < 0 ? String.Empty : rest[(space + 1)..];
                var paren = path.LastIndexOf(" (", StringComparison.Ordinal);
                if (paren > 0)
                    path = path[..paren];
                return new GitSubmodule(path, sha, flag != '-', flag == '+');
            })
            .Where(x => x.Path.Length > 0)
            .ToList();

    /// <summary>Checks out every submodule at its pinned commit (and theirs, all the way down).</summary>
    public static Task UpdateSubmodulesAsync(string root, Action<string>? progress, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["submodule", "update", "--init", "--recursive", "--progress"], ct, progress);

    // ---- LFS ----------------------------------------------------------------------------------------

    static bool? lfs;

    /// <summary>Whether git-lfs is installed (asked once).</summary>
    public static async Task<bool> HasLfsAsync(CancellationToken ct = default)
    {
        if (lfs is { } known)
            return known;
        try
        {
            var result = await GitCli.RunAsync(Environment.CurrentDirectory, ["lfs", "version"], ct).ConfigureAwait(false);
            lfs = result.Ok;
        }
        catch (Exception ex) when (ex is GitException or IOException or System.ComponentModel.Win32Exception)
        {
            lfs = false;
        }
        return lfs.Value;
    }

    /// <summary>The files LFS keeps (their real contents live on the LFS server), relative to the root.</summary>
    public static async Task<IReadOnlyList<string>> GetLfsFilesAsync(string root, CancellationToken ct = default)
    {
        if (!await HasLfsAsync(ct).ConfigureAwait(false))
            return [];
        var result = await GitCli.RunAsync(root, ["lfs", "ls-files", "--name-only"], ct).ConfigureAwait(false);
        return result.Ok ? result.Output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries) : [];
    }

    /// <summary>Downloads the LFS files' real contents into the work tree.</summary>
    public static Task LfsPullAsync(string root, Action<string>? progress, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["lfs", "pull"], ct, progress);

    /// <summary>An LFS pointer file - what's committed in place of a large file's contents.</summary>
    public static bool IsLfsPointer(ReadOnlySpan<byte> content)
        => content.Length < 1024 && content.StartsWith("version https://git-lfs.github.com/spec/v1"u8);

    // ---- ignore files -------------------------------------------------------------------------------

    /// <summary>
    /// Adds <paramref name="pattern"/> to the root's .gitignore (made if there's none) unless it's there already. A file
    /// git already tracks stays tracked: <paramref name="untrack"/> takes it out of the repository (but not off disk).
    /// </summary>
    public static async Task IgnoreAsync(string root, string pattern, string? untrack = null, CancellationToken ct = default)
    {
        var file = System.IO.Path.Combine(root, ".gitignore");
        var existing = File.Exists(file) ? await File.ReadAllTextAsync(file, ct).ConfigureAwait(false) : String.Empty;
        var lines = existing.Replace("\r\n", "\n").Split('\n').Select(x => x.Trim());
        if (!lines.Contains(pattern))
        {
            var prefix = existing.Length == 0 || existing.EndsWith('\n') ? String.Empty : Environment.NewLine;
            await File.AppendAllTextAsync(file, prefix + pattern + Environment.NewLine, ct).ConfigureAwait(false);
        }
        if (untrack != null)
            await GitCli.RunAsync(root, ["rm", "-r", "--cached", "-q", "--", untrack], ct).ConfigureAwait(false);
    }

    /// <summary>Whether git tracks <paramref name="relativePath"/> (or anything under it).</summary>
    public static async Task<bool> IsTrackedAsync(string root, string relativePath, CancellationToken ct = default)
    {
        var result = await GitCli.RunAsync(root, ["ls-files", "--", relativePath], ct).ConfigureAwait(false);
        return result.Ok && result.Output.Trim().Length > 0;
    }

    /// <summary>
    /// Patterns for a path, the way people write them: "/build/" for a folder at the root, "/notes.txt" for one file,
    /// "*.log" for every file with its extension.
    /// </summary>
    public static IReadOnlyList<string> IgnorePatterns(string relativePath, bool isDirectory)
    {
        var anchored = "/" + relativePath.TrimStart('/') + (isDirectory ? "/" : String.Empty);
        var list = new List<string> { anchored };
        var name = System.IO.Path.GetFileName(relativePath.TrimEnd('/'));
        if (isDirectory)
        {
            list.Add(name + "/");
        }
        else
        {
            var ext = System.IO.Path.GetExtension(name);
            if (ext.Length > 1)
                list.Add("*" + ext);
            if (relativePath.Contains('/'))
                list.Add(name);
        }
        return list.Distinct().ToList();
    }

    // ---- the code host's page -----------------------------------------------------------------------

    /// <summary>
    /// A commit's page on the code host, from the remote's URL: GitHub, GitLab, Gitea and Bitbucket put it at
    /// ".../commit/sha" (Bitbucket ".../commits/sha"), Azure DevOps at ".../_git/repo/commit/sha". Null for other hosts.
    /// </summary>
    public static Uri? CommitWebUrl(string? remoteUrl, string sha)
    {
        if (Forges.GitRemoteUrl.Parse(remoteUrl) is not { } url)
            return null;

        var host = url.Host;
        var segments = url.Segments.ToList();
        if (host == "ssh.dev.azure.com" && segments.Count >= 4 && segments[0] == "v3")
        {
            // ssh.dev.azure.com:v3/org/project/repo
            return new Uri($"https://dev.azure.com/{segments[1]}/{segments[2]}/_git/{segments[3]}/commit/{sha}");
        }
        if (host.EndsWith("dev.azure.com", StringComparison.Ordinal) || host.EndsWith("visualstudio.com", StringComparison.Ordinal))
            return new Uri($"https://{host}/{String.Join('/', segments)}/commit/{sha}");
        if (host == "bitbucket.org")
            return new Uri($"https://{host}/{String.Join('/', segments)}/commits/{sha}");
        return new Uri($"https://{host}/{String.Join('/', segments)}/commit/{sha}");
    }

    /// <summary>The revision's full SHA, or null when there's no such commit.</summary>
    public static async Task<string?> ResolveCommitAsync(string root, string revision, CancellationToken ct = default)
    {
        var result = await GitCli.RunAsync(root, ["rev-parse", "--verify", "-q", revision + "^{commit}"], ct).ConfigureAwait(false);
        return result.Ok ? result.Output.Trim() : null;
    }
}

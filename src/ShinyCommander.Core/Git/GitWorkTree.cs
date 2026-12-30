using System.Globalization;
using System.Text;

namespace ShinyCommander.Core.Git;

/// <summary>
/// A changed path as the staging area sees it: what's staged for the next commit (<see cref="Index"/>) and what's
/// changed in the work tree on top of that (<see cref="WorkTree"/>). A path can be both - part staged.
/// </summary>
public sealed record GitWorkChange(string Path, GitFileState Index, GitFileState WorkTree, string? OldPath = null)
{
    public bool IsStaged => this.Index != GitFileState.None && !this.IsConflicted;
    public bool IsUnstaged => this.WorkTree != GitFileState.None && !this.IsConflicted;
    public bool IsConflicted => this.Index == GitFileState.Conflicted || this.WorkTree == GitFileState.Conflicted;
    public bool IsUntracked => this.WorkTree == GitFileState.Untracked;
}

/// <summary>A merge, rebase, cherry-pick or revert that stopped part way - on a conflict, usually.</summary>
public enum GitOperation
{
    None,
    Merge,
    Rebase,
    CherryPick,
    Revert
}

/// <summary>The work tree's changes, split into staged and not, and the operation it's in the middle of.</summary>
public sealed record GitWorkState(
    string Root,
    string? Branch,
    IReadOnlyList<GitWorkChange> Changes,
    GitOperation Operation,
    bool HasCommits)
{
    public IEnumerable<GitWorkChange> Staged => this.Changes.Where(x => x.IsStaged);
    public IEnumerable<GitWorkChange> Unstaged => this.Changes.Where(x => x.IsUnstaged);
    public IEnumerable<GitWorkChange> Conflicts => this.Changes.Where(x => x.IsConflicted);
}

/// <summary>A stash entry: <see cref="Index"/> is its place in the list ("stash@{0}" is the newest).</summary>
public sealed record GitStash(int Index, string Sha, DateTimeOffset Date, string Message)
{
    public string Name => $"stash@{{{this.Index}}}";
}

/// <summary>Who commits: git's user.name and user.email.</summary>
public sealed record GitIdentity(string? Name, string? Email)
{
    public bool IsComplete => !String.IsNullOrWhiteSpace(this.Name) && !String.IsNullOrWhiteSpace(this.Email);
}

/// <summary>How a reset moves the branch: soft keeps everything staged, mixed keeps the files changed, hard throws the changes away.</summary>
public enum GitResetMode
{
    Soft,
    Mixed,
    Hard
}

/// <summary>How a pull brings in the upstream's commits.</summary>
public enum GitPullMode
{
    Merge,
    Rebase,
    FastForwardOnly
}

/// <summary>
/// The work tree side of a repository: staging files and single hunks, throwing changes away, committing (amending,
/// signing), stashes, and finishing or abandoning a merge, rebase, cherry-pick or revert - with its conflicts.
/// </summary>
public static class GitWorkTree
{
    // ---- status -------------------------------------------------------------------------------------

    public static async Task<GitWorkState> GetStateAsync(string root, CancellationToken ct = default)
    {
        var output = await GitCli.RunCheckedAsync(root, ["status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all"], ct).ConfigureAwait(false);
        var operation = await GetOperationAsync(root, ct).ConfigureAwait(false);
        var head = await GitCli.RunAsync(root, ["rev-parse", "--verify", "-q", "HEAD"], ct).ConfigureAwait(false);
        var (branch, changes) = ParseStatus(output);
        return new GitWorkState(root, branch, changes, operation, head.Ok);
    }

    /// <summary>Parses <c>git status --porcelain=v2 -z</c> into per-path index and work tree states.</summary>
    public static (string? Branch, IReadOnlyList<GitWorkChange> Changes) ParseStatus(string output)
    {
        string? branch = null;
        var changes = new List<GitWorkChange>();
        var records = output.Split('\0');
        for (var i = 0; i < records.Length; i++)
        {
            var r = records[i];
            if (r.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                var head = r["# branch.head ".Length..];
                branch = head == "(detached)" ? null : head;
            }
            else if (r.StartsWith("1 ", StringComparison.Ordinal))
            {
                changes.Add(new GitWorkChange(Field(r, 8), Letter(r[2]), Letter(r[3])));
            }
            else if (r.StartsWith("2 ", StringComparison.Ordinal))
            {
                var path = Field(r, 9);
                var old = i + 1 < records.Length ? records[++i] : null;
                var index = r[2] == 'R' ? GitFileState.Renamed : Letter(r[2]);
                changes.Add(new GitWorkChange(path, index, Letter(r[3]), old));
            }
            else if (r.StartsWith("u ", StringComparison.Ordinal))
            {
                changes.Add(new GitWorkChange(Field(r, 10), GitFileState.Conflicted, GitFileState.Conflicted));
            }
            else if (r.StartsWith("? ", StringComparison.Ordinal))
            {
                changes.Add(new GitWorkChange(r[2..], GitFileState.None, GitFileState.Untracked));
            }
        }
        return (branch, changes.OrderBy(x => x.Path, StringComparer.Ordinal).ToList());
    }

    static GitFileState Letter(char c) => c switch
    {
        'M' or 'T' => GitFileState.Modified,
        'A' => GitFileState.Added,
        'D' => GitFileState.Deleted,
        'R' or 'C' => GitFileState.Renamed,
        'U' => GitFileState.Conflicted,
        _ => GitFileState.None
    };

    static string Field(string record, int count)
    {
        var at = 0;
        for (var i = 0; i < count; i++)
            at = record.IndexOf(' ', at) + 1;
        return record[at..];
    }

    /// <summary>The operation that's stopped part way, from the marker files git leaves in the repository.</summary>
    public static async Task<GitOperation> GetOperationAsync(string root, CancellationToken ct = default)
    {
        var dir = await GitDirAsync(root, ct).ConfigureAwait(false);
        if (Directory.Exists(Path.Combine(dir, "rebase-merge")) || Directory.Exists(Path.Combine(dir, "rebase-apply")))
            return GitOperation.Rebase;
        if (File.Exists(Path.Combine(dir, "MERGE_HEAD")))
            return GitOperation.Merge;
        if (File.Exists(Path.Combine(dir, "CHERRY_PICK_HEAD")))
            return GitOperation.CherryPick;
        if (File.Exists(Path.Combine(dir, "REVERT_HEAD")))
            return GitOperation.Revert;
        return GitOperation.None;
    }

    /// <summary>The repository's own folder (".git", or a worktree's folder inside the main one).</summary>
    public static async Task<string> GitDirAsync(string root, CancellationToken ct = default)
    {
        var dir = (await GitCli.RunCheckedAsync(root, ["rev-parse", "--git-dir"], ct).ConfigureAwait(false)).Trim();
        return Path.IsPathRooted(dir) ? dir : Path.GetFullPath(Path.Combine(root, dir));
    }

    // ---- staging ------------------------------------------------------------------------------------

    public static Task StageAsync(string root, IReadOnlyList<string> paths, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["add", "--all", "--", .. paths], ct);

    /// <summary>Takes paths out of the next commit; their changes stay in the work tree.</summary>
    public static async Task UnstageAsync(string root, IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        var head = await GitCli.RunAsync(root, ["rev-parse", "--verify", "-q", "HEAD"], ct).ConfigureAwait(false);
        // before the first commit there's no HEAD to restore the index from: just forget them
        IEnumerable<string> args = head.Ok ? ["restore", "--staged", "--", .. paths] : ["rm", "--cached", "-r", "-q", "--", .. paths];
        await GitCli.RunCheckedAsync(root, args, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Throws a change away: a changed file goes back to its last commit (staged or not), a new one is deleted.
    /// </summary>
    public static async Task DiscardAsync(string root, IReadOnlyList<GitWorkChange> changes, CancellationToken ct = default)
    {
        var untracked = changes.Where(x => x.IsUntracked).Select(x => x.Path).ToList();
        var added = changes.Where(x => !x.IsUntracked && x.Index == GitFileState.Added).Select(x => x.Path).ToList();
        var tracked = changes.Where(x => !x.IsUntracked && x.Index != GitFileState.Added).ToList();

        if (untracked.Count > 0)
            await GitCli.RunCheckedAsync(root, ["clean", "-f", "-q", "--", .. untracked], ct).ConfigureAwait(false);
        if (added.Count > 0)
            await GitCli.RunCheckedAsync(root, ["rm", "-f", "-q", "--", .. added], ct).ConfigureAwait(false);
        if (tracked.Count > 0)
        {
            // a staged rename: put the old name back and drop the new one
            var paths = tracked.SelectMany(x => x.OldPath == null ? [x.Path] : new[] { x.Path, x.OldPath }).Distinct().ToList();
            await GitCli.RunCheckedAsync(root, ["restore", "--source=HEAD", "--staged", "--worktree", "--", .. paths], ct).ConfigureAwait(false);
            var renamedTo = tracked.Where(x => x.OldPath != null).Select(x => Path.Combine(root, x.Path)).Where(File.Exists).ToList();
            foreach (var file in renamedTo)
                File.Delete(file);
        }
    }

    /// <summary>
    /// A file's diff: what's staged (<paramref name="staged"/>) or what isn't yet; a new file against nothing.
    /// </summary>
    public static async Task<string> GetDiffAsync(string root, GitWorkChange change, bool staged, bool ignoreWhitespace = false, CancellationToken ct = default)
    {
        IEnumerable<string> ws = ignoreWhitespace ? ["-w"] : [];
        if (!staged && change.IsUntracked)
        {
            var empty = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            var result = await GitCli.RunAsync(root, ["diff", "--no-index", .. ws, "--", empty, change.Path], ct).ConfigureAwait(false);
            return result.Output;
        }
        if (change.IsConflicted)
            return await GitCli.RunCheckedAsync(root, ["diff", .. ws, "--", change.Path], ct).ConfigureAwait(false);

        IEnumerable<string> paths = change.OldPath != null && staged ? ["--", change.OldPath, change.Path] : ["--", change.Path];
        IEnumerable<string> args = staged ? ["diff", "--cached", "-M", .. ws, .. paths] : ["diff", .. ws, .. paths];
        return await GitCli.RunCheckedAsync(root, args, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Stages one hunk of a file's unstaged diff - or, with <paramref name="reverse"/> on its staged diff, unstages it.
    /// <paramref name="patch"/> is the file's whole diff; <paramref name="hunk"/> counts its "@@" headers from 0.
    /// </summary>
    public static Task StageHunkAsync(string root, string patch, int hunk, bool reverse, CancellationToken ct = default)
        => ApplyAsync(root, HunkPatch(patch, hunk), reverse ? ["apply", "--cached", "-R"] : ["apply", "--cached"], ct);

    /// <summary>Throws one unstaged hunk away: the work tree loses it.</summary>
    public static Task DiscardHunkAsync(string root, string patch, int hunk, CancellationToken ct = default)
        => ApplyAsync(root, HunkPatch(patch, hunk), ["apply", "-R"], ct);

    static async Task ApplyAsync(string root, string patch, IEnumerable<string> args, CancellationToken ct)
    {
        var file = Path.Combine(Path.GetTempPath(), $"shiny-hunk-{Guid.NewGuid():N}.patch");
        await File.WriteAllTextAsync(file, patch, new UTF8Encoding(false), ct).ConfigureAwait(false);
        try
        {
            await GitCli.RunCheckedAsync(root, [.. args, "--whitespace=nowarn", file], ct).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>The file's header ("diff --git", "---", "+++") and one of its hunks - a patch of its own.</summary>
    public static string HunkPatch(string patch, int hunk)
    {
        var lines = patch.Replace("\r\n", "\n").Split('\n');
        var starts = lines.Select((line, i) => (line, i)).Where(x => x.line.StartsWith("@@", StringComparison.Ordinal)).Select(x => x.i).ToList();
        if (hunk < 0 || hunk >= starts.Count)
            throw new GitException("That part of the file has changed - refresh and try again");

        var end = hunk + 1 < starts.Count ? starts[hunk + 1] : lines.Length;
        // git's "\ No newline at end of file" belongs to the hunk; a trailing empty split element doesn't
        var body = lines[starts[hunk]..end].Where((line, i) => i == 0 || line.Length > 0).ToList();
        var header = lines[..starts[0]];
        return String.Join('\n', header.Concat(body)) + "\n";
    }

    /// <summary>How many hunks a diff has.</summary>
    public static int CountHunks(string patch) => patch.Replace("\r\n", "\n").Split('\n').Count(x => x.StartsWith("@@", StringComparison.Ordinal));

    // ---- committing ---------------------------------------------------------------------------------

    /// <summary>
    /// Commits what's staged. <paramref name="amend"/> replaces the last commit (with this message), <paramref name="sign"/>
    /// signs it with the configured GPG or SSH key.
    /// </summary>
    public static async Task CommitAsync(string root, string message, bool amend, bool sign, CancellationToken ct = default)
    {
        var file = Path.Combine(Path.GetTempPath(), $"shiny-commit-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, message, new UTF8Encoding(false), ct).ConfigureAwait(false);
        try
        {
            IEnumerable<string> args = ["commit", "-F", file, "--cleanup=strip"];
            if (amend)
                args = args.Append("--amend");
            if (sign)
                args = args.Append("-S");
            await GitCli.RunCheckedAsync(root, args, ct).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>The last commit's message (to amend it), or null before the first.</summary>
    public static async Task<string?> GetLastMessageAsync(string root, CancellationToken ct = default)
    {
        var result = await GitCli.RunAsync(root, ["log", "-1", "--format=%B"], ct).ConfigureAwait(false);
        return result.Ok ? result.Output.TrimEnd() : null;
    }

    /// <summary>Undoes the last commit but keeps its changes, staged - as if it had never been made.</summary>
    public static Task UndoLastCommitAsync(string root, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["reset", "--soft", "HEAD~1"], ct);

    public static async Task<GitIdentity> GetIdentityAsync(string root, CancellationToken ct = default)
        => new(await ConfigAsync(root, "user.name", ct).ConfigureAwait(false), await ConfigAsync(root, "user.email", ct).ConfigureAwait(false));

    /// <summary>Sets who commits, for every repository (git config --global).</summary>
    public static async Task SetIdentityAsync(string root, string name, string email, CancellationToken ct = default)
    {
        await GitCli.RunCheckedAsync(root, ["config", "--global", "user.name", name], ct).ConfigureAwait(false);
        await GitCli.RunCheckedAsync(root, ["config", "--global", "user.email", email], ct).ConfigureAwait(false);
    }

    /// <summary>Whether commits are signed by default (commit.gpgsign), and whether a signing key is set at all.</summary>
    public static async Task<(bool SignByDefault, bool HasKey)> GetSigningAsync(string root, CancellationToken ct = default)
    {
        var sign = await ConfigAsync(root, "commit.gpgsign", ct).ConfigureAwait(false);
        var key = await ConfigAsync(root, "user.signingkey", ct).ConfigureAwait(false);
        return (String.Equals(sign, "true", StringComparison.OrdinalIgnoreCase), !String.IsNullOrWhiteSpace(key));
    }

    /// <summary>Signs with an SSH key from now on (git 2.34+): gpg.format ssh and the key's public half, for every repository.</summary>
    public static async Task SetSshSigningKeyAsync(string root, string publicKeyFile, CancellationToken ct = default)
    {
        await GitCli.RunCheckedAsync(root, ["config", "--global", "gpg.format", "ssh"], ct).ConfigureAwait(false);
        await GitCli.RunCheckedAsync(root, ["config", "--global", "user.signingkey", publicKeyFile], ct).ConfigureAwait(false);
    }

    static async Task<string?> ConfigAsync(string root, string key, CancellationToken ct)
    {
        var result = await GitCli.RunAsync(root, ["config", "--get", key], ct).ConfigureAwait(false);
        return result.Ok ? result.Output.Trim() : null;
    }

    // ---- stashes ------------------------------------------------------------------------------------

    public static async Task<IReadOnlyList<GitStash>> GetStashesAsync(string root, CancellationToken ct = default)
    {
        var result = await GitCli.RunAsync(root, ["stash", "list", "--format=%gd%x1f%H%x1f%at%x1f%gs%x1e"], ct).ConfigureAwait(false);
        return result.Ok ? ParseStashes(result.Output) : [];
    }

    public static IReadOnlyList<GitStash> ParseStashes(string output)
        => output.Split('\x1e')
            .Select(x => x.Trim('\n', '\r'))
            .Where(x => x.Length > 0)
            .Select(x => x.Split('\x1f'))
            .Where(x => x.Length >= 4)
            .Select(x => new GitStash(StashIndex(x[0]), x[1], FromUnix(x[2]), x[3]))
            .ToList();

    static int StashIndex(string name)
    {
        var open = name.IndexOf('{');
        var close = name.IndexOf('}');
        return open >= 0 && close > open && Int32.TryParse(name.AsSpan(open + 1, close - open - 1), out var i) ? i : 0;
    }

    /// <summary>Puts the changes aside (new files too) and leaves the work tree as the last commit.</summary>
    public static Task StashAsync(string root, string? message, IReadOnlyList<string>? paths = null, CancellationToken ct = default)
    {
        IEnumerable<string> args = ["stash", "push", "--include-untracked"];
        if (!String.IsNullOrWhiteSpace(message))
            args = args.Concat(["-m", message]);
        if (paths is { Count: > 0 })
            args = args.Concat(["--", .. paths]);
        return GitCli.RunCheckedAsync(root, args, ct);
    }

    /// <summary>Brings a stash's changes back; <paramref name="drop"/> (pop) removes it from the list when that worked.</summary>
    public static Task ApplyStashAsync(string root, GitStash stash, bool drop, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["stash", drop ? "pop" : "apply", "--index", stash.Name], ct);

    public static Task DropStashAsync(string root, GitStash stash, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["stash", "drop", stash.Name], ct);

    /// <summary>The files a stash holds - tracked changes, and new files (kept in its third parent).</summary>
    public static async Task<IReadOnlyList<GitChange>> GetStashChangesAsync(string root, GitStash stash, CancellationToken ct = default)
    {
        var tracked = GitHistory.ParseNameStatus(await GitCli.RunCheckedAsync(root, ["diff", "-z", "-M", "--name-status", stash.Sha + "^1", stash.Sha], ct).ConfigureAwait(false));
        var untracked = await GitCli.RunAsync(root, ["ls-tree", "-r", "-z", "--name-only", stash.Sha + "^3"], ct).ConfigureAwait(false);
        var added = untracked.Ok
            ? untracked.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(x => new GitChange(GitFileState.Untracked, x))
            : [];
        return tracked.Concat(added).ToList();
    }

    public static async Task<string> GetStashPatchAsync(string root, GitStash stash, GitChange change, CancellationToken ct = default)
    {
        if (change.State == GitFileState.Untracked)
            return await GitCli.RunCheckedAsync(root, ["show", "--format=", stash.Sha + "^3", "--", change.Path], ct).ConfigureAwait(false);
        return await GitCli.RunCheckedAsync(root, ["diff", "-M", stash.Sha + "^1", stash.Sha, "--", change.Path], ct).ConfigureAwait(false);
    }

    // ---- commits onto the branch: cherry-pick, revert, reset, merge, rebase -------------------------

    public static Task CherryPickAsync(string root, string sha, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["cherry-pick", sha], ct);

    /// <summary>A new commit that undoes <paramref name="sha"/> (a merge is undone against its first parent).</summary>
    public static Task RevertAsync(string root, string sha, bool isMerge, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, isMerge ? ["revert", "--no-edit", "-m", "1", sha] : ["revert", "--no-edit", sha], ct);

    public static Task ResetAsync(string root, string revision, GitResetMode mode, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["reset", "--" + mode.ToString().ToLowerInvariant(), revision], ct);

    /// <summary>Merges <paramref name="revision"/> into the current branch (a merge commit unless it's a fast-forward).</summary>
    public static Task MergeAsync(string root, string revision, bool noFastForward = false, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, noFastForward ? ["merge", "--no-edit", "--no-ff", revision] : ["merge", "--no-edit", revision], ct);

    /// <summary>Replays the current branch's own commits on top of <paramref name="onto"/>.</summary>
    public static Task RebaseAsync(string root, string onto, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["rebase", onto], ct);

    /// <summary>Goes on with the stopped operation once its conflicts are resolved (and staged).</summary>
    public static Task ContinueAsync(string root, GitOperation operation, CancellationToken ct = default)
    {
        // git would open an editor for the message: keep the one it prepared
        var env = new Dictionary<string, string> { ["GIT_EDITOR"] = "true" };
        IEnumerable<string> args = operation switch
        {
            GitOperation.Merge => ["commit", "--no-edit"],
            GitOperation.Rebase => ["rebase", "--continue"],
            GitOperation.CherryPick => ["cherry-pick", "--continue"],
            GitOperation.Revert => ["revert", "--continue"],
            _ => throw new GitException("Nothing to continue")
        };
        return GitCli.RunCheckedAsync(root, args, ct, null, env);
    }

    /// <summary>Gives up the stopped operation: the branch goes back to where it was before it began.</summary>
    public static Task AbortAsync(string root, GitOperation operation, CancellationToken ct = default)
    {
        IEnumerable<string> args = operation switch
        {
            GitOperation.Merge => ["merge", "--abort"],
            GitOperation.Rebase => ["rebase", "--abort"],
            GitOperation.CherryPick => ["cherry-pick", "--abort"],
            GitOperation.Revert => ["revert", "--abort"],
            _ => throw new GitException("Nothing to abort")
        };
        return GitCli.RunCheckedAsync(root, args, ct);
    }

    /// <summary>
    /// Settles a conflicted file with one side's version - <paramref name="ours"/> the branch you're on (in a rebase,
    /// the one being rebased onto), otherwise the incoming one - and marks it resolved.
    /// </summary>
    public static async Task ResolveWithAsync(string root, string path, bool ours, CancellationToken ct = default)
    {
        await GitCli.RunCheckedAsync(root, ["checkout", ours ? "--ours" : "--theirs", "--", path], ct).ConfigureAwait(false);
        await GitCli.RunCheckedAsync(root, ["add", "--", path], ct).ConfigureAwait(false);
    }

    /// <summary>The file was fixed by hand: stage it as resolved.</summary>
    public static Task MarkResolvedAsync(string root, string path, CancellationToken ct = default)
        => GitCli.RunCheckedAsync(root, ["add", "--", path], ct);

    /// <summary>
    /// A conflicted file's two sides (git's stages 2 and 3) saved to <paramref name="folder"/> - for comparing them.
    /// A side that doesn't have the file (deleted there) is left out.
    /// </summary>
    public static async Task<(string? Ours, string? Theirs)> SaveConflictSidesAsync(string root, string path, string folder, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var name = Path.GetFileName(path);
        var ext = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        async Task<string?> Save(int stage, string label)
        {
            var target = Path.Combine(folder, $"{stem}.{label}{ext}");
            try
            {
                await GitCli.SaveOutputAsync(root, ["show", $":{stage}:{path}"], target, ct).ConfigureAwait(false);
                return target;
            }
            catch (GitException)
            {
                return null;
            }
        }
        return (await Save(2, "ours").ConfigureAwait(false), await Save(3, "theirs").ConfigureAwait(false));
    }

    static DateTimeOffset FromUnix(string seconds)
        => Int64.TryParse(seconds.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeSeconds(s) : DateTimeOffset.MinValue;
}

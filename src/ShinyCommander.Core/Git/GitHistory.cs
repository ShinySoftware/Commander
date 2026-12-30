using System.Globalization;

namespace ShinyCommander.Core.Git;

/// <summary>A commit as the history lists it: its parents (first is the one it was made on), who and when, its refs.</summary>
public sealed record GitCommit(
    string Sha,
    IReadOnlyList<string> Parents,
    string Author,
    string Email,
    DateTimeOffset Date,
    string Subject,
    IReadOnlyList<string> Refs)
{
    public string ShortSha => this.Sha.Length > 8 ? this.Sha[..8] : this.Sha;

    public bool IsMerge => this.Parents.Count > 1;
}

/// <summary>A commit's whole message and who committed it (which may not be who wrote it).</summary>
public sealed record GitCommitDetail(GitCommit Commit, string Message, string Committer, DateTimeOffset CommitDate);

/// <summary>A file a commit (or a comparison) changed. <see cref="OldPath"/> is where a renamed or copied one was.</summary>
public sealed record GitChange(GitFileState State, string Path, string? OldPath = null)
{
    /// <summary>The letter git uses: M, A, D, R.</summary>
    public string Letter => this.State switch
    {
        GitFileState.Added => "A",
        GitFileState.Deleted => "D",
        GitFileState.Renamed => "R",
        GitFileState.Conflicted => "U",
        _ => "M"
    };
}

/// <summary>A branch or tag with where it points, and - a local branch - its upstream and how far it is from it.</summary>
public sealed record GitRef(
    string Name,
    GitRefKind Kind,
    bool IsCurrent,
    string Sha,
    string? Upstream,
    int Ahead,
    int Behind,
    bool UpstreamGone,
    DateTimeOffset? Date,
    string Subject)
{
    public bool HasUpstream => this.Upstream != null && !this.UpstreamGone;
}

public enum GitRefKind
{
    Local,
    Remote,
    Tag,
    /// <summary>Not a ref: another work tree of the repository (its path is the name).</summary>
    Worktree,
    /// <summary>Not a ref: a submodule (its path in the work tree is the name).</summary>
    Submodule
}

/// <summary>What the history is narrowed to: commits touching a path, and words in the message, the author or the code.</summary>
public sealed record GitLogFilter
{
    /// <summary>A file or folder, relative to the root ("/" separated) - a single file's history follows it through renames.</summary>
    public string? Path { get; init; }

    /// <summary>The file is one file (not a folder): its history follows renames.</summary>
    public bool PathIsFile { get; init; }

    /// <summary>Words in the commit message (any case).</summary>
    public string? Message { get; init; }

    /// <summary>Part of the author's name or email.</summary>
    public string? Author { get; init; }

    /// <summary>Code added or removed: commits where the count of this text changed (git log -S).</summary>
    public string? Content { get; init; }

    public bool IsEmpty => String.IsNullOrEmpty(this.Path) && String.IsNullOrEmpty(this.Message) && String.IsNullOrEmpty(this.Author) && String.IsNullOrEmpty(this.Content);

    internal IEnumerable<string> Options()
    {
        if (!String.IsNullOrEmpty(this.Message))
            yield return "--regexp-ignore-case";
        if (!String.IsNullOrEmpty(this.Message))
            yield return "--fixed-strings";
        if (!String.IsNullOrEmpty(this.Message))
            yield return "--grep=" + this.Message;
        if (!String.IsNullOrEmpty(this.Author))
            yield return "--author=" + this.Author;
        if (!String.IsNullOrEmpty(this.Content))
            yield return "-S" + this.Content;
        if (this.PathIsFile && !String.IsNullOrEmpty(this.Path))
            yield return "--follow";
    }
}

/// <summary>A line of a file and the commit that last changed it.</summary>
public sealed record GitBlameLine(int Number, string Text, string Sha, string Author, DateTimeOffset Date, string Summary)
{
    public string ShortSha => this.Sha.Length > 8 ? this.Sha[..8] : this.Sha;

    /// <summary>Not committed yet - git's all-zero SHA.</summary>
    public bool IsUncommitted => this.Sha.All(c => c == '0');
}

/// <summary>How far two refs have gone apart: commits only in the base (behind) and only in the other (ahead).</summary>
public sealed record GitAheadBehind(int Ahead, int Behind);

/// <summary>
/// The history side of a work tree: the log, a commit's files and diffs, branches and tags with their tracking, and
/// comparing any two refs - what's incoming and outgoing.
/// </summary>
public static class GitHistory
{
    // fields and records split by unit / record separators: nothing in a name or a subject holds them
    const string Format = "%H%x1f%P%x1f%an%x1f%ae%x1f%at%x1f%D%x1f%s%x1e";

    /// <summary>Every branch, remote branch and tag (and HEAD, detached or not).</summary>
    public static readonly IReadOnlyList<string> AllRefs = ["--branches", "--remotes", "--tags", "HEAD"];

    /// <summary>
    /// Commits reachable from <paramref name="revisions"/> ("main", "origin/main..HEAD", <see cref="AllRefs"/>),
    /// children before their parents - the order the graph is drawn in - newest first where that leaves a choice.
    /// </summary>
    public static Task<IReadOnlyList<GitCommit>> GetLogAsync(string root, IReadOnlyList<string> revisions, int max, int skip = 0, CancellationToken ct = default)
        => GetLogAsync(root, revisions, null, max, skip, ct);

    /// <summary>The same, narrowed by <paramref name="filter"/> - a file's history, or a search.</summary>
    public static async Task<IReadOnlyList<GitCommit>> GetLogAsync(string root, IReadOnlyList<string> revisions, GitLogFilter? filter, int max, int skip = 0, CancellationToken ct = default)
    {
        // --follow only follows one file - and only without --topo-order's rewriting of the walk
        var follow = filter is { PathIsFile: true, Path.Length: > 0 };
        IEnumerable<string> order = follow ? [] : ["--topo-order", "--date-order"];
        IEnumerable<string> paths = String.IsNullOrEmpty(filter?.Path) ? [] : [filter.Path];
        IEnumerable<string> args = ["log", .. order, $"--format={Format}", $"--max-count={max}", $"--skip={skip}", .. filter?.Options() ?? [], .. revisions, "--", .. paths];
        var result = await GitCli.RunAsync(root, args, ct).ConfigureAwait(false);
        if (!result.Ok)
        {
            // a repository without commits yet has no HEAD to log: nothing to show, not an error
            var head = await GitCli.RunAsync(root, ["rev-parse", "--verify", "-q", "HEAD"], ct).ConfigureAwait(false);
            if (!head.Ok)
                return [];
            throw new GitException(result.Message);
        }
        return ParseLog(result.Output);
    }

    public static IReadOnlyList<GitCommit> ParseLog(string output)
        => output.Split('\x1e')
            .Select(x => x.Trim('\n', '\r'))
            .Where(x => x.Length > 0)
            .Select(x => x.Split('\x1f'))
            .Where(x => x.Length >= 7)
            .Select(x => new GitCommit(
                x[0],
                x[1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
                x[2],
                x[3],
                FromUnix(x[4]),
                x[6],
                ParseDecorations(x[5])))
            .ToList();

    /// <summary>"HEAD -> main, origin/main, tag: v1.0" -> ["HEAD", "main", "origin/main", "tag: v1.0"].</summary>
    public static IReadOnlyList<string> ParseDecorations(string decorations)
        => decorations.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .SelectMany(x => x.StartsWith("HEAD -> ", StringComparison.Ordinal) ? ["HEAD", x["HEAD -> ".Length..]] : new[] { x })
            .Where(x => !x.EndsWith("/HEAD", StringComparison.Ordinal))
            .ToList();

    public static async Task<GitCommitDetail> GetCommitAsync(string root, string sha, CancellationToken ct = default)
    {
        var output = await GitCli.RunCheckedAsync(root, ["show", "-s", "--format=%H%x1f%P%x1f%an%x1f%ae%x1f%at%x1f%D%x1f%s%x1f%cn%x1f%ct%x1f%B", sha], ct).ConfigureAwait(false);
        var x = output.Split('\x1f');
        if (x.Length < 10)
            throw new GitException($"no commit {sha}");
        var commit = new GitCommit(x[0], x[1].Split(' ', StringSplitOptions.RemoveEmptyEntries), x[2], x[3], FromUnix(x[4]), x[6], ParseDecorations(x[5]));
        return new GitCommitDetail(commit, x[9].TrimEnd(), x[7], FromUnix(x[8]));
    }

    /// <summary>What a commit changed: against its first parent (a merge shows what it brought in), or everything for the first commit.</summary>
    public static async Task<IReadOnlyList<GitChange>> GetChangesAsync(string root, GitCommit commit, CancellationToken ct = default)
    {
        IEnumerable<string> args = commit.Parents.Count == 0
            ? ["diff-tree", "--root", "--no-commit-id", "-r", "-z", "-M", "--name-status", commit.Sha]
            : ["diff", "-z", "-M", "--name-status", commit.Parents[0], commit.Sha];
        return ParseNameStatus(await GitCli.RunCheckedAsync(root, args, ct).ConfigureAwait(false));
    }

    /// <summary>One file's diff in a commit.</summary>
    public static Task<string> GetPatchAsync(string root, GitCommit commit, GitChange change, CancellationToken ct = default)
        => GetPatchAsync(root, commit, change, false, ct);

    /// <summary>The same; <paramref name="ignoreWhitespace"/> leaves out lines that only changed their spacing.</summary>
    public static Task<string> GetPatchAsync(string root, GitCommit commit, GitChange change, bool ignoreWhitespace, CancellationToken ct = default)
    {
        IEnumerable<string> paths = change.OldPath == null ? ["--", change.Path] : ["--", change.OldPath, change.Path];
        IEnumerable<string> ws = ignoreWhitespace ? ["-w"] : [];
        IEnumerable<string> args = commit.Parents.Count == 0
            ? ["show", "--format=", "-M", .. ws, commit.Sha, .. paths]
            : ["diff", "-M", .. ws, commit.Parents[0], commit.Sha, .. paths];
        return GitCli.RunCheckedAsync(root, args, ct);
    }

    /// <summary>
    /// What <paramref name="head"/> changed since it left <paramref name="baseRef"/> (from their merge base, the way a
    /// pull request shows it).
    /// </summary>
    public static async Task<IReadOnlyList<GitChange>> GetRangeChangesAsync(string root, string baseRef, string head, CancellationToken ct = default)
        => ParseNameStatus(await GitCli.RunCheckedAsync(root, ["diff", "-z", "-M", "--name-status", $"{baseRef}...{head}"], ct).ConfigureAwait(false));

    public static Task<string> GetRangePatchAsync(string root, string baseRef, string head, GitChange change, CancellationToken ct = default)
        => GetRangePatchAsync(root, baseRef, head, change, false, ct);

    public static Task<string> GetRangePatchAsync(string root, string baseRef, string head, GitChange change, bool ignoreWhitespace, CancellationToken ct = default)
    {
        IEnumerable<string> paths = change.OldPath == null ? ["--", change.Path] : ["--", change.OldPath, change.Path];
        IEnumerable<string> ws = ignoreWhitespace ? ["-w"] : [];
        return GitCli.RunCheckedAsync(root, ["diff", "-M", .. ws, $"{baseRef}...{head}", .. paths], ct);
    }

    /// <summary>One commit as the history lists it.</summary>
    public static async Task<GitCommit?> GetCommitRowAsync(string root, string revision, CancellationToken ct = default)
    {
        var result = await GitCli.RunAsync(root, ["log", "-1", $"--format={Format}", revision, "--"], ct).ConfigureAwait(false);
        return result.Ok ? ParseLog(result.Output).FirstOrDefault() : null;
    }

    /// <summary>
    /// Who last changed each line of <paramref name="path"/> - at <paramref name="revision"/>, or in the work tree
    /// (uncommitted lines get the all-zero SHA).
    /// </summary>
    public static async Task<IReadOnlyList<GitBlameLine>> BlameAsync(string root, string path, string? revision = null, CancellationToken ct = default)
    {
        IEnumerable<string> rev = revision == null ? [] : [revision];
        var output = await GitCli.RunCheckedAsync(root, ["blame", "--porcelain", .. rev, "--", path], ct).ConfigureAwait(false);
        return ParseBlame(output);
    }

    /// <summary>
    /// Parses <c>git blame --porcelain</c>: per line a header "sha orig final [count]", the commit's fields the first
    /// time it's seen (author, author-time, summary...), then the line itself after a tab.
    /// </summary>
    public static IReadOnlyList<GitBlameLine> ParseBlame(string output)
    {
        var commits = new Dictionary<string, (string Author, DateTimeOffset Date, string Summary)>(StringComparer.Ordinal);
        var lines = new List<GitBlameLine>();
        string? sha = null;
        var number = 0;
        string author = String.Empty, summary = String.Empty;
        var date = DateTimeOffset.MinValue;
        foreach (var line in output.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.StartsWith('\t') && sha != null)
            {
                if (!commits.TryGetValue(sha, out var known))
                    commits[sha] = known = (author, date, summary);
                lines.Add(new GitBlameLine(number, line[1..], sha, known.Author, known.Date, known.Summary));
                sha = null;
            }
            else if (line.StartsWith('\t'))
            {
                // a line without its header: nothing to say about it
            }
            else if (sha == null)
            {
                var parts = line.Split(' ');
                if (parts.Length >= 3 && parts[0].Length >= 40 && Int32.TryParse(parts[2], out var final))
                {
                    sha = parts[0];
                    number = final;
                    (author, date, summary) = commits.TryGetValue(sha, out var seen) ? seen : (String.Empty, DateTimeOffset.MinValue, String.Empty);
                }
            }
            else if (line.StartsWith("author ", StringComparison.Ordinal))
            {
                author = line["author ".Length..];
            }
            else if (line.StartsWith("author-time ", StringComparison.Ordinal))
            {
                date = FromUnix(line["author-time ".Length..]);
            }
            else if (line.StartsWith("summary ", StringComparison.Ordinal))
            {
                summary = line["summary ".Length..];
            }
        }
        return lines;
    }

    /// <summary>Commits in <paramref name="head"/> not in <paramref name="baseRef"/> (ahead) and the other way round (behind).</summary>
    public static async Task<GitAheadBehind> GetAheadBehindAsync(string root, string baseRef, string head, CancellationToken ct = default)
    {
        var output = await GitCli.RunCheckedAsync(root, ["rev-list", "--left-right", "--count", $"{baseRef}...{head}"], ct).ConfigureAwait(false);
        var parts = output.Split(['\t', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 && Int32.TryParse(parts[0], out var behind) && Int32.TryParse(parts[1], out var ahead)
            ? new GitAheadBehind(ahead, behind)
            : new GitAheadBehind(0, 0);
    }

    /// <summary>Local branches, remote branches and tags - the current branch first, then newest first.</summary>
    public static async Task<IReadOnlyList<GitRef>> GetRefsAsync(string root, CancellationToken ct = default)
    {
        var output = await GitCli.RunCheckedAsync(root,
            ["for-each-ref", "--sort=-committerdate", "--format=%(HEAD)%1f%(refname)%1f%(objectname)%1f%(upstream:short)%1f%(upstream:track,nobracket)%1f%(committerdate:unix)%1f%(*committerdate:unix)%1f%(contents:subject)",
             "refs/heads", "refs/remotes", "refs/tags"], ct).ConfigureAwait(false);
        return ParseRefs(output);
    }

    public static IReadOnlyList<GitRef> ParseRefs(string output)
        => output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\x1f'))
            .Where(x => x.Length >= 8 && !x[1].EndsWith("/HEAD", StringComparison.Ordinal))
            .Select(ToRef)
            .Where(x => x != null)
            .Select(x => x!)
            .OrderByDescending(x => x.IsCurrent)
            .ToList();

    static GitRef? ToRef(string[] x)
    {
        var (kind, name) = x[1] switch
        {
            var r when r.StartsWith("refs/heads/", StringComparison.Ordinal) => (GitRefKind.Local, r["refs/heads/".Length..]),
            var r when r.StartsWith("refs/remotes/", StringComparison.Ordinal) => (GitRefKind.Remote, r["refs/remotes/".Length..]),
            var r when r.StartsWith("refs/tags/", StringComparison.Ordinal) => (GitRefKind.Tag, r["refs/tags/".Length..]),
            _ => (GitRefKind.Local, String.Empty)
        };
        if (name.Length == 0)
            return null;

        var (ahead, behind, gone) = ParseTrack(x[4]);
        // an annotated tag's own date is empty for committerdate - its commit's (*) has it
        var date = x[5].Length > 0 ? x[5] : x[6];
        return new GitRef(
            name,
            kind,
            x[0] == "*",
            x[2],
            x[3].Length > 0 ? x[3] : null,
            ahead,
            behind,
            gone,
            date.Length > 0 ? FromUnix(date) : null,
            x[7]);
    }

    /// <summary>"ahead 2, behind 1" / "gone" / "" -> (2, 1, false) / (0, 0, true) / (0, 0, false).</summary>
    public static (int Ahead, int Behind, bool Gone) ParseTrack(string track)
    {
        if (track.Trim() == "gone")
            return (0, 0, true);

        int ahead = 0, behind = 0;
        foreach (var part in track.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var words = part.Split(' ');
            if (words.Length == 2 && Int32.TryParse(words[1], out var n))
            {
                if (words[0] == "ahead")
                    ahead = n;
                else if (words[0] == "behind")
                    behind = n;
            }
        }
        return (ahead, behind, false);
    }

    /// <summary>`git diff --name-status -z` output: "M\0path\0", "R100\0old\0new\0".</summary>
    public static IReadOnlyList<GitChange> ParseNameStatus(string output)
    {
        var parts = output.Split('\0');
        var list = new List<GitChange>();
        var i = 0;
        while (i < parts.Length && parts[i].Length > 0)
        {
            var status = parts[i];
            var twoPaths = status[0] is 'R' or 'C';
            if (twoPaths && i + 2 < parts.Length)
            {
                list.Add(new GitChange(status[0] == 'R' ? GitFileState.Renamed : GitFileState.Added, parts[i + 2], status[0] == 'R' ? parts[i + 1] : null));
                i += 3;
            }
            else if (!twoPaths && i + 1 < parts.Length)
            {
                list.Add(new GitChange(StateOf(status[0]), parts[i + 1]));
                i += 2;
            }
            else
            {
                i = parts.Length;
            }
        }
        return list;
    }

    static GitFileState StateOf(char status) => status switch
    {
        'A' => GitFileState.Added,
        'D' => GitFileState.Deleted,
        'U' => GitFileState.Conflicted,
        _ => GitFileState.Modified
    };

    /// <summary>
    /// Writes a file as it was at <paramref name="revision"/> to <paramref name="target"/> - byte for byte (git show
    /// rev:path), so images and binaries come out whole.
    /// </summary>
    public static Task SaveFileAtAsync(string root, string revision, string path, string target, CancellationToken ct = default)
        => GitCli.SaveOutputAsync(root, ["show", $"{revision}:{path}"], target, ct);

    static DateTimeOffset FromUnix(string seconds)
        => Int64.TryParse(seconds.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeSeconds(s) : DateTimeOffset.MinValue;
}

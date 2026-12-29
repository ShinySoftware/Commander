namespace ShinyCommander.Core.Forges;

/// <summary>A code hosting service the app can talk to.</summary>
public enum ForgeKind
{
    GitHub,
    GitLab,
    Gitea,
    AzureDevOps
}

/// <summary>Which list the review page shows.</summary>
public enum ForgeList
{
    /// <summary>Pull requests (merge requests on GitLab).</summary>
    Pulls,
    /// <summary>Issues (work items on Azure DevOps).</summary>
    Issues,
    /// <summary>Notifications (to-dos on GitLab).</summary>
    Notifications,
    /// <summary>CI runs: GitHub Actions / Gitea Actions runs, GitLab pipelines, Azure Pipelines builds.</summary>
    Runs
}

/// <summary>
/// What to list. <see cref="Filter"/> is one of <see cref="ForgeFilters"/>; <see cref="Repo"/> narrows it to one
/// repository (in the forge's own spelling - see <see cref="IForgeService.RepoHint"/>). Notifications use
/// <see cref="IncludeRead"/>; runs need a repository.
/// </summary>
public sealed record ForgeQuery(ForgeList List, string Filter, string? Repo, bool IncludeRead = false);

public static class ForgeFilters
{
    /// <summary>Pulls: waiting for my review.</summary>
    public const string Review = "review";
    /// <summary>Opened by me.</summary>
    public const string Mine = "mine";
    /// <summary>Pulls: anything I'm part of.</summary>
    public const string Involved = "involved";
    /// <summary>Issues: assigned to me.</summary>
    public const string Assigned = "assigned";
    /// <summary>Issues: mentioning me.</summary>
    public const string Mentioned = "mentioned";
    /// <summary>Everything open in <see cref="ForgeQuery.Repo"/>.</summary>
    public const string All = "all";
}

/// <summary>
/// One row of a list. <see cref="Kind"/> is "pull", "issue", "notification" or "run". <see cref="Number"/> is the
/// pull / issue number (or the run / notification id). States: "open", "closed", "merged", "draft" for pulls and
/// issues; for runs "queued", "running", "success", "failure", "cancelled", "skipped".
/// </summary>
public sealed record ForgeItem
{
    public required string Kind { get; init; }
    public required string Repo { get; init; }
    public required string Number { get; init; }
    public required string Title { get; init; }
    public string Author { get; init; } = String.Empty;
    public DateTime Updated { get; init; }
    public string State { get; init; } = "open";
    public string HtmlUrl { get; init; } = String.Empty;
    public int Comments { get; init; }

    /// <summary>Notifications: not seen yet.</summary>
    public bool Unread { get; init; }
    /// <summary>Notifications: why ("review requested", "mentioned"...).</summary>
    public string? Reason { get; init; }
    /// <summary>Notifications: what it's about - "pull", "issue" or something else - and its number.</summary>
    public string? TargetKind { get; init; }
    public string? TargetNumber { get; init; }

    /// <summary>Runs: the workflow / pipeline name, branch and trigger.</summary>
    public string? Workflow { get; init; }
    public string? Branch { get; init; }
    public string? Event { get; init; }

    public bool IsPull => this.Kind == "pull";
    public bool IsRun => this.Kind == "run";
    public bool IsNotification => this.Kind == "notification";

    /// <summary>The pull / issue this row opens: itself, or a notification's target.</summary>
    public ForgeItem? Target => this.Kind is "pull" or "issue" ? this
        : this.IsNotification && this.TargetKind is "pull" or "issue" && this.TargetNumber != null
            ? this with { Kind = this.TargetKind, Number = this.TargetNumber }
            : null;
}

/// <summary>
/// A repository the signed-in account can clone: <see cref="Repo"/> in the forge's spelling (what
/// <see cref="IForgeService.CloneUrl"/> takes), <see cref="Name"/> the folder a clone lands in.
/// </summary>
public sealed record ForgeRepo(string Repo, string Name, string? Description, bool Private, bool Fork, bool Archived, DateTime? Updated);

public sealed record ForgeFile(string Name, int Additions, int Deletions, string? Patch);

/// <summary>A CI check or pipeline job on a pull request: status "queued"/"running"/"completed", conclusion "success"/"failure"/...</summary>
public sealed record ForgeCheck(string Name, string Status, string? Conclusion, string? Url);

public sealed record ForgeComment(string Author, DateTime Created, string Body);

/// <summary>A pull request or issue, opened: its description and comments, and for a pull its branches, diff and checks.</summary>
public sealed record ForgeDetail
{
    public required string Title { get; init; }
    public required string Repo { get; init; }
    public required string Number { get; init; }
    public string Author { get; init; } = String.Empty;
    public DateTime Created { get; init; }
    /// <summary>Markdown (or plain text) - empty when there's no description.</summary>
    public string Body { get; init; } = String.Empty;
    /// <summary>"open", "closed" or "merged".</summary>
    public required string State { get; init; }
    public bool IsPull { get; init; }
    public bool IsDraft { get; init; }
    public string HtmlUrl { get; init; } = String.Empty;
    public string? SourceBranch { get; init; }
    public string? TargetBranch { get; init; }
    public int Additions { get; init; }
    public int Deletions { get; init; }
    public int ChangedFiles { get; init; }
    public IReadOnlyList<ForgeComment> Comments { get; init; } = [];
    public IReadOnlyList<ForgeFile> Files { get; init; } = [];
    public IReadOnlyList<ForgeCheck> Checks { get; init; } = [];

    public bool CanMerge => this.IsPull && this.State == "open" && !this.IsDraft;
    public bool CanReview => this.IsPull && this.State == "open";
}

public enum ForgeReview
{
    Approve,
    RequestChanges
}

public enum ForgeMerge
{
    Merge,
    Squash,
    Rebase
}

[Flags]
public enum ForgeFeatures
{
    None = 0,
    Notifications = 1,
    Runs = 2,
    /// <summary>Approve (and request changes, when <see cref="RequestChanges"/> too).</summary>
    Approve = 4,
    RequestChanges = 8,
    Rerun = 16,
    CancelRun = 32,
    RunLogs = 64,
    SquashMerge = 128,
    RebaseMerge = 256
}

/// <summary>
/// The review side of a forge: pull requests, issues, notifications and CI runs, for the signed-in account.
/// Implementations throw <see cref="Remote.RemoteAuthenticationException"/> when the token is refused.
/// </summary>
public interface IForgeService
{
    ForgeKind Kind { get; }

    /// <summary>The server ("github.com", "gitlab.example.com", "dev.azure.com/org").</summary>
    string Host { get; }

    /// <summary>The signed-in account's login.</summary>
    string Login { get; }

    ForgeFeatures Features { get; }

    /// <summary>How a repository is written here - "owner/repo", "group/sub/project", "project/repo".</summary>
    string RepoHint { get; }

    Task<IReadOnlyList<ForgeItem>> ListAsync(ForgeQuery query, CancellationToken ct = default);

    /// <summary>Every repository the account can clone - its own, its organisations' / groups' and shared ones - most recently active first.</summary>
    Task<IReadOnlyList<ForgeRepo>> ListReposAsync(CancellationToken ct = default);

    /// <summary>A pull or issue (pass <see cref="ForgeItem.Target"/> for a notification).</summary>
    Task<ForgeDetail> GetDetailAsync(ForgeItem item, CancellationToken ct = default);

    Task MarkReadAsync(ForgeItem notification, CancellationToken ct = default);

    Task CommentAsync(ForgeItem item, string body, CancellationToken ct = default);

    Task ReviewAsync(ForgeItem pull, ForgeReview review, string? body, CancellationToken ct = default);

    Task MergeAsync(ForgeItem pull, ForgeMerge method, CancellationToken ct = default);

    /// <summary>Closes (false) or reopens (true).</summary>
    Task SetOpenAsync(ForgeItem item, bool open, CancellationToken ct = default);

    Task RerunAsync(ForgeItem run, CancellationToken ct = default);

    Task CancelRunAsync(ForgeItem run, CancellationToken ct = default);

    /// <summary>A run's logs: a zip (<see cref="LogsExtension"/> ".zip") or plain text (".log").</summary>
    Task<Stream> OpenRunLogsAsync(ForgeItem run, CancellationToken ct = default);

    string LogsExtension { get; }

    /// <summary>The web page for a repository, or a file / folder on a branch of it.</summary>
    Uri WebUrl(string repo, string? branch = null, string? path = null);

    /// <summary>What <c>git clone</c> takes for a repository (https).</summary>
    string CloneUrl(string repo);
}

/// <summary>A connected forge file system (<see cref="Remote.IRemoteFileSystem"/>) also offers its review side.</summary>
public interface IForgeSession
{
    IForgeService Forge { get; }
}

/// <summary>
/// Where a panel path points on a forge: <see cref="Repo"/> in the forge's spelling, and the branch and the path
/// inside it when the path is inside a branch.
/// </summary>
public sealed record ForgeLocation(string Repo, string? Branch, string? File);

/// <summary>
/// A forge's provider: it opens the file system (<see cref="Remote.IRemoteProvider"/>) and answers the questions that
/// need no session - whose a token is, where a panel path points, which repository a git remote URL names.
/// </summary>
public interface IForgeProvider : Remote.IRemoteProvider
{
    ForgeKind Kind { get; }

    /// <summary>The login a token belongs to - how the connection editor checks a pasted token.</summary>
    Task<string> WhoAmIAsync(Remote.RemoteConnection connection, string token, CancellationToken ct = default);

    /// <summary>The repository (and branch / file) an inner panel path is in, or null above any repository.</summary>
    ForgeLocation? Locate(string innerPath);

    /// <summary>
    /// The inner panel path of a repository, branch or file - <see cref="Locate"/> the other way round. With no branch
    /// it's the repository (its branches), and a file needs a branch.
    /// </summary>
    string PathOf(ForgeLocation at);

    /// <summary>
    /// The repository a git remote names, when it's on this connection's server - "https://host/a/b.git",
    /// "git@host:a/b.git" and the forge's own forms. Null for another server or a URL it can't read.
    /// </summary>
    string? RepoFromRemote(Remote.RemoteConnection connection, string remoteUrl);

    /// <summary>The Authorization header git sends to clone over https with this token ("basic ...").</summary>
    string GitAuthorization(Remote.RemoteConnection connection, string token);
}

/// <summary>A git remote URL split into its host and path segments (no ".git", no user, no port).</summary>
public sealed record GitRemoteUrl(string Host, IReadOnlyList<string> Segments)
{
    /// <summary>https://user@host:port/a/b.git, ssh://git@host/a/b, git@host:a/b.git - or null.</summary>
    public static GitRemoteUrl? Parse(string? url)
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
            var colon = u.IndexOf(':');
            if (colon < 0 || u.StartsWith('/'))
                return null;
            host = u[..colon];
            path = u[(colon + 1)..];
        }

        host = host[(host.LastIndexOf('@') + 1)..];
        var port = host.IndexOf(':');
        if (port >= 0)
            host = host[..port];
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (segments.Count > 0 && segments[^1].EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            segments[^1] = segments[^1][..^4];
        return host.Length == 0 || segments.Count == 0 ? null : new GitRemoteUrl(host.ToLowerInvariant(), segments);
    }

    public static string Basic(string user, string password)
        => "basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(user + ":" + password));
}

/// <summary>Builds the inner panel paths of forge connections (<see cref="IForgeProvider.PathOf"/>).</summary>
public static class ForgePaths
{
    /// <summary>"/owner/repo[/branch[/file]]" for a repository named "owner/repo".</summary>
    public static string OwnerRepo(ForgeLocation at)
    {
        var slash = at.Repo.IndexOf('/');
        return slash < 0 ? Join(at.Repo, String.Empty, at) : Join(at.Repo[..slash], at.Repo[(slash + 1)..], at);
    }

    /// <summary>The two repository segments, then the branch (one segment, "∕" for its slashes) and the file.</summary>
    public static string Join(string first, string second, ForgeLocation at)
    {
        var parts = new List<string> { first };
        if (second.Length > 0)
            parts.Add(second);
        if (!String.IsNullOrEmpty(at.Branch))
        {
            parts.Add(GitHub.GitHubPath.EncodeBranch(at.Branch));
            if (!String.IsNullOrEmpty(at.File))
                parts.Add(at.File.Trim('/'));
        }
        return "/" + String.Join('/', parts);
    }
}

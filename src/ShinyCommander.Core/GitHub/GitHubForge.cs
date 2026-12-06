using System.Globalization;
using ShinyCommander.Core.Forges;

namespace ShinyCommander.Core.GitHub;

/// <summary>GitHub's review side through the shared forge model (<see cref="IForgeService"/>).</summary>
public sealed class GitHubForge(GitHubClient client, string login) : IForgeService
{
    public ForgeKind Kind => ForgeKind.GitHub;
    public string Host => client.Host;
    public string Login => login;
    public string RepoHint => "owner/repo";
    public string LogsExtension => ".zip";

    public ForgeFeatures Features => ForgeFeatures.Notifications | ForgeFeatures.Runs | ForgeFeatures.Approve | ForgeFeatures.RequestChanges
        | ForgeFeatures.Rerun | ForgeFeatures.CancelRun | ForgeFeatures.RunLogs | ForgeFeatures.SquashMerge | ForgeFeatures.RebaseMerge;

    static int N(ForgeItem item) => Int32.Parse(item.Number, CultureInfo.InvariantCulture);

    public async Task<IReadOnlyList<ForgeItem>> ListAsync(ForgeQuery query, CancellationToken ct = default)
    {
        switch (query.List)
        {
            case ForgeList.Pulls:
            case ForgeList.Issues:
                var pulls = query.List == ForgeList.Pulls;
                var issues = await client.SearchIssuesAsync(GitHubApi.Query(pulls, query.Filter, query.Repo), ct).ConfigureAwait(false);
                return issues.Select(IssueItem).ToList();

            case ForgeList.Notifications:
                var notes = await client.GetNotificationsAsync(query.IncludeRead, ct).ConfigureAwait(false);
                return notes
                    .Where(x => query.Repo == null || String.Equals(x.Repository.FullName, query.Repo, StringComparison.OrdinalIgnoreCase))
                    .Select(NotificationItem)
                    .ToList();

            default:
                if (query.Repo == null)
                    return [];
                var runs = await client.GetRunsAsync(query.Repo, ct).ConfigureAwait(false);
                return runs.Select(r => RunItem(query.Repo, r)).ToList();
        }
    }

    public async Task<IReadOnlyList<ForgeRepo>> ListReposAsync(CancellationToken ct = default)
    {
        var repos = await client.GetAllAsync("user/repos?affiliation=owner,collaborator,organization_member&sort=pushed", GitHubJsonContext.Default.ListGitHubRepo, ct).ConfigureAwait(false) ?? [];
        return repos
            .Select(x => new ForgeRepo(x.FullName, x.Name, x.Description, x.Private, x.Fork, x.Archived, x.PushedAt ?? x.UpdatedAt))
            .OrderByDescending(x => x.Updated)
            .ToList();
    }

    static ForgeItem IssueItem(GitHubIssue i) => new()
    {
        Kind = i.IsPullRequest ? "pull" : "issue",
        Repo = i.Repo,
        Number = i.Number.ToString(CultureInfo.InvariantCulture),
        Title = i.Title,
        Author = i.User.Login,
        Updated = i.UpdatedAt,
        State = i.State == "open" ? (i.Draft == true ? "draft" : "open") : i.PullRequest?.MergedAt != null ? "merged" : "closed",
        HtmlUrl = i.HtmlUrl,
        Comments = i.Comments
    };

    static ForgeItem NotificationItem(GitHubNotification n) => new()
    {
        Kind = "notification",
        Repo = n.Repository.FullName,
        Number = n.Id,
        Title = n.Subject.Title,
        Updated = n.UpdatedAt,
        Unread = n.Unread,
        Reason = n.Reason,
        TargetKind = n.Subject.Type switch { "PullRequest" => "pull", "Issue" => "issue", _ => n.Subject.Type },
        TargetNumber = n.Number?.ToString(CultureInfo.InvariantCulture)
    };

    static ForgeItem RunItem(string repo, GitHubWorkflowRun r) => new()
    {
        Kind = "run",
        Repo = repo,
        Number = r.Id.ToString(CultureInfo.InvariantCulture),
        Title = r.DisplayTitle ?? r.Name ?? $"#{r.RunNumber}",
        Author = r.Actor?.Login ?? String.Empty,
        Updated = r.CreatedAt,
        State = RunState(r.Status, r.Conclusion),
        HtmlUrl = r.HtmlUrl,
        Workflow = $"{r.Name} #{r.RunNumber}",
        Branch = r.HeadBranch,
        Event = r.Event
    };

    /// <summary>GitHub's status / conclusion pair as one forge run state.</summary>
    public static string RunState(string status, string? conclusion) => status switch
    {
        "queued" or "waiting" or "pending" or "requested" => "queued",
        "completed" => conclusion switch
        {
            "success" => "success",
            "cancelled" => "cancelled",
            "skipped" or "neutral" => "skipped",
            _ => "failure"
        },
        _ => "running"
    };

    public async Task<ForgeDetail> GetDetailAsync(ForgeItem item, CancellationToken ct = default)
    {
        var target = item.Target ?? throw new NotSupportedException("Only pull requests and issues open here");
        var number = N(target);
        var issue = await client.GetIssueAsync(target.Repo, number, ct).ConfigureAwait(false);
        var comments = await client.GetCommentsAsync(target.Repo, number, ct).ConfigureAwait(false);
        var detail = new ForgeDetail
        {
            Title = issue.Title,
            Repo = target.Repo,
            Number = target.Number,
            Author = issue.User.Login,
            Created = issue.CreatedAt,
            Body = issue.Body ?? String.Empty,
            State = issue.State,
            HtmlUrl = issue.HtmlUrl,
            Comments = comments.Select(c => new ForgeComment(c.User.Login, c.CreatedAt, c.Body ?? String.Empty)).ToList()
        };
        if (!issue.IsPullRequest)
            return detail;

        var pull = await client.GetPullAsync(target.Repo, number, ct).ConfigureAwait(false);
        var files = await client.GetPullFilesAsync(target.Repo, number, ct).ConfigureAwait(false);
        var checks = await client.GetChecksAsync(target.Repo, pull.Head.Sha, ct).ConfigureAwait(false);
        return detail with
        {
            IsPull = true,
            IsDraft = pull.Draft,
            State = pull.Merged ? "merged" : pull.State,
            HtmlUrl = pull.HtmlUrl,
            SourceBranch = pull.Head.Ref,
            TargetBranch = pull.Base.Ref,
            Additions = pull.Additions,
            Deletions = pull.Deletions,
            ChangedFiles = pull.ChangedFiles,
            Files = files.Select(f => new ForgeFile(f.Filename, f.Additions, f.Deletions, f.Patch)).ToList(),
            Checks = checks.Select(c => new ForgeCheck(c.Name, c.Status, c.Conclusion, c.HtmlUrl)).ToList()
        };
    }

    public Task MarkReadAsync(ForgeItem notification, CancellationToken ct = default)
        => client.MarkNotificationReadAsync(notification.Number, ct);

    public Task CommentAsync(ForgeItem item, string body, CancellationToken ct = default)
        => client.AddCommentAsync(item.Repo, N(item), body, ct);

    public Task ReviewAsync(ForgeItem pull, ForgeReview review, string? body, CancellationToken ct = default)
        => client.ReviewAsync(pull.Repo, N(pull), review == ForgeReview.Approve ? "APPROVE" : "REQUEST_CHANGES", body, ct);

    public Task MergeAsync(ForgeItem pull, ForgeMerge method, CancellationToken ct = default)
        => client.MergeAsync(pull.Repo, N(pull), method.ToString().ToLowerInvariant(), ct);

    public Task SetOpenAsync(ForgeItem item, bool open, CancellationToken ct = default)
        => client.SetStateAsync(item.Repo, N(item), open ? "open" : "closed", ct);

    public Task RerunAsync(ForgeItem run, CancellationToken ct = default)
        => client.RerunAsync(run.Repo, Int64.Parse(run.Number, CultureInfo.InvariantCulture), failedOnly: run.State == "failure", ct);

    public Task CancelRunAsync(ForgeItem run, CancellationToken ct = default)
        => client.CancelRunAsync(run.Repo, Int64.Parse(run.Number, CultureInfo.InvariantCulture), ct);

    public Task<Stream> OpenRunLogsAsync(ForgeItem run, CancellationToken ct = default)
        => client.OpenRunLogsAsync(run.Repo, Int64.Parse(run.Number, CultureInfo.InvariantCulture), ct);

    public Uri WebUrl(string repo, string? branch = null, string? path = null) => branch == null
        ? GitHubClient.WebUrl(this.Host, repo)
        : GitHubClient.WebUrl(this.Host, $"{repo}/tree/{GitHubPath.EscapePath(branch)}/{GitHubPath.EscapePath(path ?? String.Empty)}".TrimEnd('/'));

    public string CloneUrl(string repo) => $"https://{this.Host}/{repo}.git";
}

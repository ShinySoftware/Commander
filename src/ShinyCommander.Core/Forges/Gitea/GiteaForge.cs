using System.Globalization;
using System.Text;
using ShinyCommander.Core.GitHub;

namespace ShinyCommander.Core.Forges.Gitea;

/// <summary>
/// Gitea's (and Forgejo's) review side through the shared forge model. Repositories are "owner/repo" and numbers are
/// issue / pull indexes. Runs come from the Actions runs list where the server has it (Gitea 1.24+) and are an empty
/// list elsewhere; rerunning, cancelling and logs aren't offered - the API has no stable calls for them.
/// </summary>
public sealed class GiteaForge(GiteaClient client, string login) : IForgeService
{
    /// <summary>One page of a search or list - the newest-updated first, like the GitHub page.</summary>
    const int ListSize = 50;

    static GiteaJsonContext J => GiteaJsonContext.Default;

    public ForgeKind Kind => ForgeKind.Gitea;
    public string Host => client.Host;
    public string Login => login;
    public string RepoHint => "owner/repo";
    public string LogsExtension => ".log";

    public ForgeFeatures Features => ForgeFeatures.Notifications | ForgeFeatures.Runs | ForgeFeatures.Approve | ForgeFeatures.RequestChanges
        | ForgeFeatures.SquashMerge | ForgeFeatures.RebaseMerge;

    static int N(ForgeItem item) => Int32.Parse(item.Number, CultureInfo.InvariantCulture);

    static string R(string repo) => GiteaClient.RepoPath(repo);

    public async Task<IReadOnlyList<ForgeItem>> ListAsync(ForgeQuery query, CancellationToken ct = default)
    {
        switch (query.List)
        {
            case ForgeList.Pulls:
            case ForgeList.Issues:
                var issues = await this.ListIssuesAsync(query.List == ForgeList.Pulls, query.Filter, query.Repo, ct).ConfigureAwait(false);
                return issues.Select(IssueItem).ToList();

            case ForgeList.Notifications:
                var types = query.IncludeRead ? "status-types=unread&status-types=read" : "status-types=unread";
                var notes = await client.GetAllAsync($"notifications?{types}", J.ListGiteaNotification, ct).ConfigureAwait(false) ?? [];
                return notes
                    .Where(x => query.Repo == null || String.Equals(x.Repository?.FullName, query.Repo, StringComparison.OrdinalIgnoreCase))
                    .Select(NotificationItem)
                    .ToList();

            default:
                if (query.Repo == null)
                    return [];
                // GET /repos/:o/:r/actions/runs came with Gitea 1.24 - an older server (or Actions turned off) has no runs to show
                var runs = await client.GetAsync($"repos/{R(query.Repo)}/actions/runs?limit={ListSize}", J.GiteaRuns, ct).ConfigureAwait(false);
                return (runs?.WorkflowRuns ?? []).Select(r => RunItem(query.Repo, r)).ToList();
        }
    }

    /// <summary>
    /// A repository's open pulls / issues for "all"; otherwise the cross-repository search, once per role the filter
    /// covers ("involved" is review requested + created + assigned + mentioned), narrowed to the repository's owner
    /// and then the repository when one is given.
    /// </summary>
    async Task<List<GiteaIssue>> ListIssuesAsync(bool pulls, string filter, string? repo, CancellationToken ct)
    {
        var type = pulls ? "pulls" : "issues";
        if (repo != null && filter == ForgeFilters.All)
            return await client.GetAsync($"repos/{R(repo)}/issues?state=open&type={type}&limit={ListSize}", J.ListGiteaIssue, ct).ConfigureAwait(false)
                ?? throw new DirectoryNotFoundException($"No repository {repo}");

        string[] roles = filter switch
        {
            ForgeFilters.Review => ["review_requested"],
            ForgeFilters.Mine => ["created"],
            ForgeFilters.Assigned => ["assigned"],
            ForgeFilters.Mentioned => ["mentioned"],
            _ => pulls ? ["review_requested", "created", "assigned", "mentioned"] : ["created", "assigned", "mentioned"]
        };
        var owner = repo == null ? String.Empty : "&owner=" + Uri.EscapeDataString(repo.Split('/')[0]);

        var found = new List<GiteaIssue>();
        foreach (var role in roles)
        {
            var page = await client.GetAsync($"repos/issues/search?type={type}&state=open&{role}=true{owner}&limit={ListSize}", J.ListGiteaIssue, ct).ConfigureAwait(false) ?? [];
            found.AddRange(page);
        }
        return found
            .Where(x => repo == null || String.Equals(x.Repository?.FullName, repo, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(x => (x.Repository?.FullName?.ToLowerInvariant(), x.Number))
            .OrderByDescending(x => x.UpdatedAt)
            .ToList();
    }

    /// <summary>Gitea marks a work-in-progress pull with a title prefix; newer servers also send a draft flag.</summary>
    public static bool IsDraft(string title, bool? draft)
        => draft == true
        || title.StartsWith("WIP:", StringComparison.OrdinalIgnoreCase)
        || title.StartsWith("[WIP]", StringComparison.OrdinalIgnoreCase);

    static ForgeItem IssueItem(GiteaIssue i) => new()
    {
        Kind = i.IsPullRequest ? "pull" : "issue",
        Repo = i.Repository?.FullName ?? String.Empty,
        Number = i.Number.ToString(CultureInfo.InvariantCulture),
        Title = i.Title,
        Author = i.User?.Login ?? String.Empty,
        Updated = i.UpdatedAt,
        State = i.State == "open"
            ? (i.IsPullRequest && IsDraft(i.Title, i.PullRequest!.Draft) ? "draft" : "open")
            : i.PullRequest?.Merged == true ? "merged" : "closed",
        HtmlUrl = i.HtmlUrl ?? String.Empty,
        Comments = i.Comments
    };

    static ForgeItem NotificationItem(GiteaNotification n) => new()
    {
        Kind = "notification",
        Repo = n.Repository?.FullName ?? String.Empty,
        Number = n.Id.ToString(CultureInfo.InvariantCulture),
        Title = n.Subject.Title,
        Updated = n.UpdatedAt,
        Unread = n.Unread,
        HtmlUrl = n.Subject.HtmlUrl ?? String.Empty,
        TargetKind = n.Subject.Type switch { "Pull" => "pull", "Issue" => "issue", _ => n.Subject.Type.ToLowerInvariant() },
        TargetNumber = n.Number?.ToString(CultureInfo.InvariantCulture)
    };

    static ForgeItem RunItem(string repo, GiteaRun r)
    {
        // the workflow is known by its file - ".gitea/workflows/ci.yml" (sometimes with "@ref" after it)
        var path = r.Path ?? String.Empty;
        var at = path.IndexOf('@');
        var file = (at < 0 ? path : path[..at]).Split('/')[^1];
        return new ForgeItem
        {
            Kind = "run",
            Repo = repo,
            Number = r.Id.ToString(CultureInfo.InvariantCulture),
            Title = r.DisplayTitle ?? $"#{r.RunNumber}",
            Author = r.Actor?.Login ?? String.Empty,
            Updated = r.RunStartedAt ?? DateTime.MinValue,
            State = GitHubForge.RunState(r.Status ?? "queued", r.Conclusion),
            HtmlUrl = r.HtmlUrl ?? String.Empty,
            Workflow = file.Length == 0 ? $"#{r.RunNumber}" : $"{file} #{r.RunNumber}",
            Branch = r.HeadBranch,
            Event = r.Event
        };
    }

    public async Task<ForgeDetail> GetDetailAsync(ForgeItem item, CancellationToken ct = default)
    {
        var target = item.Target ?? throw new NotSupportedException("Only pull requests and issues open here");
        var number = N(target);
        var repo = R(target.Repo);
        var issue = await client.GetRequiredAsync($"repos/{repo}/issues/{number}", J.GiteaIssue, ct).ConfigureAwait(false);
        var comments = await client.GetAllAsync($"repos/{repo}/issues/{number}/comments", J.ListGiteaComment, ct).ConfigureAwait(false) ?? [];
        var detail = new ForgeDetail
        {
            Title = issue.Title,
            Repo = target.Repo,
            Number = target.Number,
            Author = issue.User?.Login ?? String.Empty,
            Created = issue.CreatedAt,
            Body = issue.Body ?? String.Empty,
            State = issue.State,
            HtmlUrl = issue.HtmlUrl ?? String.Empty,
            Comments = comments.Select(c => new ForgeComment(c.User?.Login ?? String.Empty, c.CreatedAt, c.Body ?? String.Empty)).ToList()
        };
        if (!issue.IsPullRequest)
            return detail;

        var pull = await client.GetRequiredAsync($"repos/{repo}/pulls/{number}", J.GiteaPull, ct).ConfigureAwait(false);
        var files = await this.GetFilesAsync(repo, number, ct).ConfigureAwait(false);
        List<ForgeCheck> checks = pull.Head == null ? [] : await this.GetChecksAsync(repo, pull.Head.Sha, ct).ConfigureAwait(false);
        return detail with
        {
            IsPull = true,
            IsDraft = IsDraft(pull.Title, pull.Draft),
            State = pull.Merged ? "merged" : pull.State,
            HtmlUrl = pull.HtmlUrl ?? detail.HtmlUrl,
            SourceBranch = pull.Head?.Ref,
            TargetBranch = pull.Base?.Ref,
            Additions = pull.Additions ?? files.Sum(x => x.Additions),
            Deletions = pull.Deletions ?? files.Sum(x => x.Deletions),
            ChangedFiles = pull.ChangedFiles ?? files.Count,
            Files = files,
            Checks = checks
        };
    }

    /// <summary>
    /// The changed files: the files list has the counts but no patches, so the pull's whole diff is fetched and cut
    /// up per file. A server without the files list (older than 1.19) gets everything from the diff.
    /// </summary>
    async Task<List<ForgeFile>> GetFilesAsync(string repo, int number, CancellationToken ct)
    {
        var listed = await client.GetAllAsync($"repos/{repo}/pulls/{number}/files", J.ListGiteaPullFile, ct).ConfigureAwait(false);
        var diff = await client.GetStringAsync($"repos/{repo}/pulls/{number}.diff", ct).ConfigureAwait(false);
        var patches = SplitDiff(diff ?? String.Empty);
        if (listed == null)
            return patches.Select(x => new ForgeFile(x.Key, x.Value.Additions, x.Value.Deletions, x.Value.Patch)).ToList();

        return listed
            .Select(f => new ForgeFile(f.Filename, f.Additions, f.Deletions, patches.TryGetValue(f.Filename, out var p) ? p.Patch : null))
            .ToList();
    }

    /// <summary>
    /// A unified diff cut into files: each file's hunks from its first "@@" (the shape GitHub's per-file patch has),
    /// with lines added and removed counted. A binary file has no hunks and no patch.
    /// </summary>
    public static Dictionary<string, (string? Patch, int Additions, int Deletions)> SplitDiff(string diff)
    {
        var files = new Dictionary<string, (string? Patch, int Additions, int Deletions)>(StringComparer.Ordinal);
        string? name = null;
        StringBuilder? patch = null;
        int additions = 0, deletions = 0;

        void Flush()
        {
            if (name != null)
                files[name] = (patch?.ToString().TrimEnd('\n'), additions, deletions);
        }

        foreach (var raw in diff.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Flush();
                // "diff --git a/x b/x" - the "+++"/"---" lines below say it better when there are any
                var b = line.LastIndexOf(" b/", StringComparison.Ordinal);
                name = b < 0 ? line["diff --git ".Length..] : line[(b + 3)..];
                patch = null;
                additions = deletions = 0;
            }
            else if (patch != null)
            {
                patch.Append(line).Append('\n');
                if (line.StartsWith('+'))
                    additions++;
                else if (line.StartsWith('-'))
                    deletions++;
            }
            else if (line.StartsWith("@@", StringComparison.Ordinal) && name != null)
            {
                patch = new StringBuilder().Append(line).Append('\n');
            }
            else if (line.StartsWith("+++ b/", StringComparison.Ordinal))
            {
                name = line["+++ b/".Length..];
            }
        }
        Flush();
        return files;
    }

    /// <summary>The head commit's statuses, the latest per context (the combined status).</summary>
    async Task<List<ForgeCheck>> GetChecksAsync(string repo, string sha, CancellationToken ct)
    {
        var combined = await client.GetAsync($"repos/{repo}/commits/{Uri.EscapeDataString(sha)}/status", J.GiteaCombinedStatus, ct).ConfigureAwait(false);
        return (combined?.Statuses ?? []).Select(Check).ToList();
    }

    /// <summary>A commit status as a check: pending is still running, warning finished without failing.</summary>
    static ForgeCheck Check(GiteaStatus s)
    {
        var (status, conclusion) = (s.Status ?? s.State) switch
        {
            "pending" => ("running", (string?)null),
            "success" => ("completed", "success"),
            "warning" => ("completed", "neutral"),
            "error" or "failure" => ("completed", "failure"),
            _ => ("queued", null)
        };
        return new ForgeCheck(s.Context ?? s.Description ?? "status", status, conclusion, s.TargetUrl);
    }

    public Task MarkReadAsync(ForgeItem notification, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Patch, $"notifications/threads/{Uri.EscapeDataString(notification.Number)}", ct);

    public Task CommentAsync(ForgeItem item, string body, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Post, $"repos/{R(item.Repo)}/issues/{N(item)}/comments", new GiteaNewComment(body), J.GiteaNewComment, ct);

    public Task ReviewAsync(ForgeItem pull, ForgeReview review, string? body, CancellationToken ct = default)
    {
        var verdict = new GiteaNewReview(review == ForgeReview.Approve ? "APPROVED" : "REQUEST_CHANGES", body);
        return client.SendAsync(HttpMethod.Post, $"repos/{R(pull.Repo)}/pulls/{N(pull)}/reviews", verdict, J.GiteaNewReview, ct);
    }

    public Task MergeAsync(ForgeItem pull, ForgeMerge method, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Post, $"repos/{R(pull.Repo)}/pulls/{N(pull)}/merge", new GiteaMerge(method.ToString().ToLowerInvariant()), J.GiteaMerge, ct);

    public Task SetOpenAsync(ForgeItem item, bool open, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Patch, $"repos/{R(item.Repo)}/issues/{N(item)}", new GiteaIssueState(open ? "open" : "closed"), J.GiteaIssueState, ct);

    public Task RerunAsync(ForgeItem run, CancellationToken ct = default)
        => throw new NotSupportedException("Gitea's API can't rerun Actions runs - rerun it on the server's page");

    public Task CancelRunAsync(ForgeItem run, CancellationToken ct = default)
        => throw new NotSupportedException("Gitea's API can't cancel Actions runs - cancel it on the server's page");

    public Task<Stream> OpenRunLogsAsync(ForgeItem run, CancellationToken ct = default)
        => throw new NotSupportedException("Gitea's API doesn't hand out run logs - open the run on the server's page");

    public Uri WebUrl(string repo, string? branch = null, string? path = null) => branch == null
        ? new Uri(client.WebBase, R(repo))
        : new Uri(client.WebBase, $"{R(repo)}/src/branch/{GitHubPath.EscapePath(branch)}/{GitHubPath.EscapePath(path ?? String.Empty)}".TrimEnd('/'));

    public async Task<IReadOnlyList<ForgeRepo>> ListReposAsync(CancellationToken ct = default)
    {
        // user/repos covers your own, your organisations' and ones you collaborate on
        var repos = await client.GetAllAsync("user/repos", GiteaJsonContext.Default.ListGiteaRepo, ct).ConfigureAwait(false) ?? [];
        return repos
            .Select(x => new ForgeRepo(x.FullName, x.Name, String.IsNullOrEmpty(x.Description) ? null : x.Description, x.Private, x.Fork, x.Archived, x.UpdatedAt))
            .OrderByDescending(x => x.Updated)
            .ToList();
    }

    public string CloneUrl(string repo) => new Uri(client.WebBase, R(repo) + ".git").ToString();
}

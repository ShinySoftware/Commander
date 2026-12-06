using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ShinyCommander.Core.GitHub;

namespace ShinyCommander.Core.Forges.AzureDevOps;

/// <summary>
/// Azure DevOps' review side through the shared forge model: pull requests (repo "project/repo", number = the pull
/// request id), work items as issues (repo = the project, number = the work item id) and Azure Pipelines builds as
/// runs. There are no notifications in the API.
/// </summary>
public sealed partial class AzureDevOpsForge(AzureDevOpsClient client, string login, string userId) : IForgeService
{
    const string HeadsPrefix = "refs/heads/";
    const int WorkItemLimit = 50;

    /// <summary>States that count as done across the Agile, Scrum, CMMI and Basic processes.</summary>
    static readonly string[] ClosedStates = ["Closed", "Done", "Removed", "Resolved"];

    public ForgeKind Kind => ForgeKind.AzureDevOps;
    public string Host => client.Host;
    public string Login => login;
    public string RepoHint => "project/repo";
    public string LogsExtension => ".zip";

    public ForgeFeatures Features => ForgeFeatures.Runs | ForgeFeatures.Approve | ForgeFeatures.RequestChanges
        | ForgeFeatures.Rerun | ForgeFeatures.CancelRun | ForgeFeatures.RunLogs | ForgeFeatures.SquashMerge | ForgeFeatures.RebaseMerge;

    static int N(ForgeItem item) => Int32.Parse(item.Number, CultureInfo.InvariantCulture);

    static string Seg(string name) => AzureDevOpsClient.Segment(name);

    /// <summary>"project/repo" split in two (neither can hold a "/"); a bare project has an empty repo.</summary>
    static (string Project, string Repo) SplitRepo(string repo)
    {
        var slash = repo.IndexOf('/');
        return slash < 0 ? (repo, String.Empty) : (repo[..slash], repo[(slash + 1)..]);
    }

    static string RepoApi(string repo)
    {
        var (project, name) = SplitRepo(repo);
        return $"{Seg(project)}/_apis/git/repositories/{Seg(name)}";
    }

    static string Branch(string? refName)
        => refName != null && refName.StartsWith(HeadsPrefix, StringComparison.Ordinal) ? refName[HeadsPrefix.Length..] : refName ?? String.Empty;

    Uri Web(string relative) => new(client.WebBase, relative);

    public async Task<IReadOnlyList<ForgeItem>> ListAsync(ForgeQuery query, CancellationToken ct = default) => query.List switch
    {
        ForgeList.Pulls => await this.ListPullsAsync(query, ct).ConfigureAwait(false),
        ForgeList.Issues => await this.ListWorkItemsAsync(query, ct).ConfigureAwait(false),
        ForgeList.Runs => await this.ListBuildsAsync(query, ct).ConfigureAwait(false),
        _ => []
    };

    #region pull requests

    async Task<IReadOnlyList<ForgeItem>> ListPullsAsync(ForgeQuery query, CancellationToken ct)
    {
        string[] criteria = query.Filter switch
        {
            ForgeFilters.Review => ["&searchCriteria.reviewerId=" + userId],
            ForgeFilters.Mine => ["&searchCriteria.creatorId=" + userId],
            ForgeFilters.All when query.Repo != null => [String.Empty],
            _ => ["&searchCriteria.reviewerId=" + userId, "&searchCriteria.creatorId=" + userId]
        };

        var found = new List<AdoPullRequest>();
        foreach (var criterion in criteria)
            found.AddRange(await this.GetPullsAsync(query.Repo, criterion, ct).ConfigureAwait(false));

        return found
            .Select(this.PullItem)
            .DistinctBy(x => (x.Repo, x.Number))
            .OrderByDescending(x => x.Updated)
            .ToList();
    }

    /// <summary>
    /// Active pull requests matching one search criterion: in a repository, or across the organisation - and when the
    /// organisation-wide route isn't there (older Servers), project by project.
    /// </summary>
    async Task<List<AdoPullRequest>> GetPullsAsync(string? repo, string criterion, CancellationToken ct)
    {
        const string search = "/pullrequests?searchCriteria.status=active&$top=100";
        if (repo != null)
        {
            var (project, name) = SplitRepo(repo);
            var path = name.Length == 0 ? $"{Seg(project)}/_apis/git" : RepoApi(repo);
            return await client.GetAllAsync(path + search + criterion, AzureDevOpsJsonContext.Default.AdoListAdoPullRequest, ct).ConfigureAwait(false) ?? [];
        }

        var all = await client.GetAllAsync("_apis/git" + search + criterion, AzureDevOpsJsonContext.Default.AdoListAdoPullRequest, ct).ConfigureAwait(false);
        if (all != null)
            return all;

        var projects = await client.GetAllAsync("_apis/projects", AzureDevOpsJsonContext.Default.AdoListAdoProject, ct).ConfigureAwait(false) ?? [];
        var pulls = new List<AdoPullRequest>();
        foreach (var p in projects)
            pulls.AddRange(await client.GetAllAsync($"{Seg(p.Name)}/_apis/git" + search + criterion, AzureDevOpsJsonContext.Default.AdoListAdoPullRequest, ct).ConfigureAwait(false) ?? []);
        return pulls;
    }

    static string PullRepo(AdoPullRequest p) => $"{p.Repository.Project?.Name}/{p.Repository.Name}";

    static string PullState(AdoPullRequest p) => p.Status switch
    {
        "abandoned" => "closed",
        "completed" => "merged",
        _ => p.IsDraft ? "draft" : "open"
    };

    Uri PullUrl(string repo, int id)
    {
        var (project, name) = SplitRepo(repo);
        return this.Web($"{Seg(project)}/_git/{Seg(name)}/pullrequest/{id}");
    }

    ForgeItem PullItem(AdoPullRequest p) => new()
    {
        Kind = "pull",
        Repo = PullRepo(p),
        Number = p.PullRequestId.ToString(CultureInfo.InvariantCulture),
        Title = p.Title,
        Author = p.CreatedBy?.DisplayName ?? String.Empty,
        // the list carries no "last updated" - the closing or creation date stands in
        Updated = p.ClosedDate ?? p.CreationDate,
        State = PullState(p),
        HtmlUrl = this.PullUrl(PullRepo(p), p.PullRequestId).AbsoluteUri
    };

    async Task<ForgeDetail> GetPullDetailAsync(ForgeItem target, CancellationToken ct)
    {
        var api = $"{RepoApi(target.Repo)}/pullRequests/{N(target)}";
        var pull = await client.GetRequiredAsync(api, AzureDevOpsJsonContext.Default.AdoPullRequest, ct).ConfigureAwait(false);
        var threads = await client.GetAllAsync(api + "/threads", AzureDevOpsJsonContext.Default.AdoListAdoThread, ct).ConfigureAwait(false) ?? [];
        var files = await this.GetPullFilesAsync(api, ct).ConfigureAwait(false);
        var statuses = await client.GetAllAsync(api + "/statuses", AzureDevOpsJsonContext.Default.AdoListAdoStatus, ct).ConfigureAwait(false) ?? [];

        // threads the server writes itself (votes, pushes, policy) carry a CodeReviewThreadType property
        var comments = threads
            .Where(x => !x.IsDeleted && (x.Properties == null || !x.Properties.ContainsKey("CodeReviewThreadType")))
            .SelectMany(x => x.Comments ?? [])
            .Where(x => !x.IsDeleted && x.CommentType != "system" && !String.IsNullOrWhiteSpace(x.Content))
            .OrderBy(x => x.PublishedDate)
            .Select(x => new ForgeComment(x.Author?.DisplayName ?? String.Empty, x.PublishedDate, x.Content!))
            .ToList();

        // each context reports again on every push - its latest word counts
        var checks = statuses
            .GroupBy(StatusName)
            .Select(g => CheckOf(g.Key, g.Last()))
            .ToList();

        return new ForgeDetail
        {
            Title = pull.Title,
            Repo = target.Repo,
            Number = target.Number,
            Author = pull.CreatedBy?.DisplayName ?? String.Empty,
            Created = pull.CreationDate,
            Body = pull.Description ?? String.Empty,
            State = pull.Status switch { "abandoned" => "closed", "completed" => "merged", _ => "open" },
            IsPull = true,
            IsDraft = pull.IsDraft,
            HtmlUrl = this.PullUrl(target.Repo, pull.PullRequestId).AbsoluteUri,
            SourceBranch = Branch(pull.SourceRefName),
            TargetBranch = Branch(pull.TargetRefName),
            ChangedFiles = files.Count,
            Comments = comments,
            Files = files,
            Checks = checks
        };
    }

    /// <summary>The files the latest iteration (push) changes. There's no diff API, so no patch or line counts.</summary>
    async Task<List<ForgeFile>> GetPullFilesAsync(string api, CancellationToken ct)
    {
        var iterations = await client.GetAllAsync(api + "/iterations", AzureDevOpsJsonContext.Default.AdoListAdoIteration, ct).ConfigureAwait(false) ?? [];
        if (iterations.Count == 0)
            return [];

        var last = iterations.Max(x => x.Id);
        var changes = await client.GetAsync($"{api}/iterations/{last}/changes", AzureDevOpsJsonContext.Default.AdoIterationChanges, ct).ConfigureAwait(false);
        return (changes?.ChangeEntries ?? [])
            .Where(x => x.Item != null && !x.Item.IsFolder && x.Item.GitObjectType != "tree")
            .Select(x => new ForgeFile(x.Item!.Path.TrimStart('/'), 0, 0, null))
            .ToList();
    }

    static string StatusName(AdoStatus s)
        => String.IsNullOrEmpty(s.Context?.Genre) ? s.Context?.Name ?? "status" : $"{s.Context.Genre}/{s.Context.Name}";

    static ForgeCheck CheckOf(string name, AdoStatus s) => s.State switch
    {
        "succeeded" => new ForgeCheck(name, "completed", "success", s.TargetUrl),
        "failed" or "error" => new ForgeCheck(name, "completed", "failure", s.TargetUrl),
        "notApplicable" => new ForgeCheck(name, "completed", "skipped", s.TargetUrl),
        _ => new ForgeCheck(name, "running", null, s.TargetUrl)
    };

    #endregion

    #region work items

    /// <summary>
    /// Open work items through WIQL. "Mentioned" uses the @RecentMentions macro (mentions in the last 30 days - the
    /// closest the query language has); anything else not named is "assigned to or created by me".
    /// </summary>
    internal static string WorkItemQuery(string filter, string? project)
    {
        var who = filter switch
        {
            ForgeFilters.Assigned => "[System.AssignedTo] = @Me",
            ForgeFilters.Mine => "[System.CreatedBy] = @Me",
            ForgeFilters.Mentioned => "[System.Id] IN (@RecentMentions)",
            ForgeFilters.All when project != null => String.Empty,
            _ => "([System.AssignedTo] = @Me OR [System.CreatedBy] = @Me)"
        };
        var closed = String.Join(", ", ClosedStates.Select(x => $"'{x}'"));
        var parts = new[]
        {
            who,
            $"[System.State] NOT IN ({closed})",
            project == null ? String.Empty : $"[System.TeamProject] = '{project.Replace("'", "''")}'"
        };
        return $"SELECT [System.Id] FROM WorkItems WHERE {String.Join(" AND ", parts.Where(x => x.Length > 0))} ORDER BY [System.ChangedDate] DESC";
    }

    async Task<IReadOnlyList<ForgeItem>> ListWorkItemsAsync(ForgeQuery query, CancellationToken ct)
    {
        var project = query.Repo == null ? null : SplitRepo(query.Repo).Project;
        var route = project == null ? "_apis/wit/wiql" : $"{Seg(project)}/_apis/wit/wiql";
        var result = await client.SendAsync(
            HttpMethod.Post,
            $"{route}?$top={WorkItemLimit}",
            new AdoWiql(WorkItemQuery(query.Filter, project)),
            AzureDevOpsJsonContext.Default.AdoWiql,
            AzureDevOpsJsonContext.Default.AdoWiqlResult,
            ct).ConfigureAwait(false);

        var ids = (result.WorkItems ?? []).Select(x => x.Id).Take(WorkItemLimit).ToList();
        if (ids.Count == 0)
            return [];

        const string fields = "System.Title,System.State,System.CreatedBy,System.ChangedDate,System.TeamProject,System.CommentCount";
        var items = await client.GetAllAsync(
            $"_apis/wit/workitems?ids={String.Join(',', ids)}&fields={fields}&errorPolicy=omit",
            AzureDevOpsJsonContext.Default.AdoListAdoWorkItem,
            ct).ConfigureAwait(false) ?? [];

        // the batch answer isn't in query order - put it back
        var byId = items.Where(x => x != null).ToDictionary(x => x.Id);
        return ids.Where(byId.ContainsKey).Select(x => this.WorkItemRow(byId[x])).ToList();
    }

    ForgeItem WorkItemRow(AdoWorkItem w)
    {
        var project = Field(w, "System.TeamProject");
        return new ForgeItem
        {
            Kind = "issue",
            Repo = project,
            Number = w.Id.ToString(CultureInfo.InvariantCulture),
            Title = Field(w, "System.Title"),
            Author = Field(w, "System.CreatedBy"),
            Updated = DateField(w, "System.ChangedDate"),
            State = IsClosed(Field(w, "System.State")) ? "closed" : "open",
            HtmlUrl = this.WorkItemUrl(project, w.Id).AbsoluteUri,
            Comments = Int32.TryParse(Field(w, "System.CommentCount"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0
        };
    }

    Uri WorkItemUrl(string project, int id) => this.Web($"{Seg(project)}/_workitems/edit/{id}");

    static bool IsClosed(string state) => ClosedStates.Contains(state, StringComparer.OrdinalIgnoreCase);

    /// <summary>A field as text: strings as they are, identities by display name, numbers in invariant form.</summary>
    static string Field(AdoWorkItem w, string name)
    {
        if (w.Fields == null || !w.Fields.TryGetValue(name, out var value))
            return String.Empty;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? String.Empty,
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.Object when value.TryGetProperty("displayName", out var d) => d.GetString() ?? String.Empty,
            _ => String.Empty
        };
    }

    static DateTime DateField(AdoWorkItem w, string name)
        => DateTime.TryParse(Field(w, name), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : DateTime.MinValue;

    async Task<ForgeDetail> GetWorkItemDetailAsync(ForgeItem target, CancellationToken ct)
    {
        var w = await client.GetRequiredAsync($"_apis/wit/workitems/{N(target)}", AzureDevOpsJsonContext.Default.AdoWorkItem, ct).ConfigureAwait(false);
        var project = Field(w, "System.TeamProject");
        if (project.Length == 0)
            project = SplitRepo(target.Repo).Project;

        var comments = await client.GetAsync(
            $"{Seg(project)}/_apis/wit/workItems/{w.Id}/comments?api-version={AzureDevOpsClient.CommentsVersion}",
            AzureDevOpsJsonContext.Default.AdoWorkItemComments,
            ct).ConfigureAwait(false);

        return new ForgeDetail
        {
            Title = Field(w, "System.Title"),
            Repo = project,
            Number = target.Number,
            Author = Field(w, "System.CreatedBy"),
            Created = DateField(w, "System.CreatedDate"),
            Body = HtmlToText(Field(w, "System.Description")),
            State = IsClosed(Field(w, "System.State")) ? "closed" : "open",
            HtmlUrl = this.WorkItemUrl(project, w.Id).AbsoluteUri,
            Comments = (comments?.Comments ?? [])
                .OrderBy(x => x.CreatedDate)
                .Select(x => new ForgeComment(x.CreatedBy?.DisplayName ?? String.Empty, x.CreatedDate, HtmlToText(x.Text ?? String.Empty)))
                .ToList()
        };
    }

    /// <summary>Work item text is HTML; a crude plain-text version - line breaks kept, tags dropped, entities decoded.</summary>
    internal static string HtmlToText(string html)
    {
        if (html.Length == 0)
            return html;
        var breaks = LineBreakTags().Replace(html, "\n");
        var text = WebUtility.HtmlDecode(AnyTag().Replace(breaks, String.Empty));
        return BlankLines().Replace(text, "\n\n").Trim();
    }

    [GeneratedRegex(@"<\s*(br\s*/?|/p|/div|/li|/h[1-6]|/tr)\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreakTags();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();

    #endregion

    #region builds

    async Task<IReadOnlyList<ForgeItem>> ListBuildsAsync(ForgeQuery query, CancellationToken ct)
    {
        if (query.Repo == null || SplitRepo(query.Repo).Repo.Length == 0)
            return [];

        var repo = await client.GetAsync(RepoApi(query.Repo), AzureDevOpsJsonContext.Default.AdoRepo, ct).ConfigureAwait(false);
        if (repo == null)
            return [];

        var project = SplitRepo(query.Repo).Project;
        var builds = await client.GetAsync(
            $"{Seg(project)}/_apis/build/builds?repositoryId={repo.Id}&repositoryType=TfsGit&$top=50&queryOrder=queueTimeDescending",
            AzureDevOpsJsonContext.Default.AdoListAdoBuild,
            ct).ConfigureAwait(false);
        return (builds?.Value ?? []).Select(x => this.BuildItem(query.Repo, x)).ToList();
    }

    ForgeItem BuildItem(string repo, AdoBuild b) => new()
    {
        Kind = "run",
        Repo = repo,
        Number = b.Id.ToString(CultureInfo.InvariantCulture),
        Title = $"{b.Definition?.Name} {b.BuildNumber}".Trim(),
        Author = b.RequestedFor?.DisplayName ?? String.Empty,
        Updated = b.FinishTime ?? b.StartTime ?? b.QueueTime ?? DateTime.MinValue,
        State = RunState(b.Status, b.Result),
        HtmlUrl = b.Links?.Web?.Href ?? this.Web($"{Seg(SplitRepo(repo).Project)}/_build/results?buildId={b.Id}").AbsoluteUri,
        Workflow = b.Definition?.Name,
        Branch = Branch(b.SourceBranch),
        Event = b.Reason
    };

    /// <summary>A build's status / result pair as one forge run state.</summary>
    public static string RunState(string? status, string? result) => status switch
    {
        "inProgress" or "cancelling" => "running",
        "completed" => result switch
        {
            "succeeded" => "success",
            "canceled" => "cancelled",
            "none" => "skipped",
            _ => "failure"
        },
        _ => "queued"
    };

    string BuildApi(ForgeItem run) => $"{Seg(SplitRepo(run.Repo).Project)}/_apis/build/builds";

    /// <summary>Queues the same pipeline again on the same branch.</summary>
    public async Task RerunAsync(ForgeItem run, CancellationToken ct = default)
    {
        var build = await client.GetRequiredAsync($"{this.BuildApi(run)}/{N(run)}", AzureDevOpsJsonContext.Default.AdoBuild, ct).ConfigureAwait(false);
        var definition = build.Definition ?? throw new IOException($"Build {run.Number} has no pipeline to queue again");
        await client.SendAsync(
            HttpMethod.Post,
            this.BuildApi(run),
            new AdoQueueBuild(new AdoDefinitionId(definition.Id), build.SourceBranch),
            AzureDevOpsJsonContext.Default.AdoQueueBuild,
            ct).ConfigureAwait(false);
    }

    public Task CancelRunAsync(ForgeItem run, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Patch, $"{this.BuildApi(run)}/{N(run)}", new AdoBuildUpdate("cancelling"), AzureDevOpsJsonContext.Default.AdoBuildUpdate, ct);

    public Task<Stream> OpenRunLogsAsync(ForgeItem run, CancellationToken ct = default)
        => client.OpenStreamAsync($"{this.BuildApi(run)}/{N(run)}/logs?$format=zip", "application/zip", ct);

    #endregion

    public Task<ForgeDetail> GetDetailAsync(ForgeItem item, CancellationToken ct = default)
    {
        var target = item.Target ?? throw new NotSupportedException("Only pull requests and work items open here");
        return target.IsPull ? this.GetPullDetailAsync(target, ct) : this.GetWorkItemDetailAsync(target, ct);
    }

    public Task MarkReadAsync(ForgeItem notification, CancellationToken ct = default)
        => throw new NotSupportedException("Azure DevOps has no notifications to mark");

    public Task CommentAsync(ForgeItem item, string body, CancellationToken ct = default) => item.IsPull
        ? this.AddThreadAsync(item, body, ct)
        : client.SendAsync(
            HttpMethod.Post,
            $"{Seg(SplitRepo(item.Repo).Project)}/_apis/wit/workItems/{N(item)}/comments?api-version={AzureDevOpsClient.CommentsVersion}",
            new AdoNewWorkItemComment(body),
            AzureDevOpsJsonContext.Default.AdoNewWorkItemComment,
            ct);

    Task AddThreadAsync(ForgeItem pull, string body, CancellationToken ct)
        => client.SendAsync(HttpMethod.Post, $"{RepoApi(pull.Repo)}/pullRequests/{N(pull)}/threads", new AdoNewThread([new AdoNewComment(body)]), AzureDevOpsJsonContext.Default.AdoNewThread, ct);

    /// <summary>A vote: 10 approves, -5 is "waiting for author". The text, if any, goes in as a comment thread.</summary>
    public async Task ReviewAsync(ForgeItem pull, ForgeReview review, string? body, CancellationToken ct = default)
    {
        var vote = review == ForgeReview.Approve ? 10 : -5;
        await client.SendAsync(HttpMethod.Put, $"{RepoApi(pull.Repo)}/pullRequests/{N(pull)}/reviewers/{userId}", new AdoVote(vote), AzureDevOpsJsonContext.Default.AdoVote, ct).ConfigureAwait(false);
        if (!String.IsNullOrWhiteSpace(body))
            await this.AddThreadAsync(pull, body, ct).ConfigureAwait(false);
    }

    /// <summary>Completing needs the source commit the merge is for - read fresh so nobody's later push is merged unseen.</summary>
    public async Task MergeAsync(ForgeItem pull, ForgeMerge method, CancellationToken ct = default)
    {
        var api = $"{RepoApi(pull.Repo)}/pullrequests/{N(pull)}";
        var current = await client.GetRequiredAsync(api, AzureDevOpsJsonContext.Default.AdoPullRequest, ct).ConfigureAwait(false);
        var commit = current.LastMergeSourceCommit ?? throw new IOException($"Pull request {pull.Number} has no source commit to merge");
        var strategy = method switch
        {
            ForgeMerge.Squash => "squash",
            ForgeMerge.Rebase => "rebase",
            _ => "noFastForward"
        };
        await client.SendAsync(HttpMethod.Patch, api, new AdoPullUpdate("completed", commit, new AdoCompletionOptions(strategy)), AzureDevOpsJsonContext.Default.AdoPullUpdate, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A pull request is abandoned or reactivated. A work item moves to "Closed" or "Active" - the Agile process's
    /// names; other processes name their states differently and the server's refusal says so.
    /// </summary>
    public Task SetOpenAsync(ForgeItem item, bool open, CancellationToken ct = default) => item.IsPull
        ? client.SendAsync(HttpMethod.Patch, $"{RepoApi(item.Repo)}/pullrequests/{N(item)}", new AdoPullUpdate(open ? "active" : "abandoned"), AzureDevOpsJsonContext.Default.AdoPullUpdate, ct)
        : client.SendAsync(
            HttpMethod.Patch,
            $"_apis/wit/workitems/{N(item)}",
            [new AdoPatchOperation("add", "/fields/System.State", open ? "Active" : "Closed")],
            AzureDevOpsJsonContext.Default.ListAdoPatchOperation,
            ct,
            "application/json-patch+json");

    public Uri WebUrl(string repo, string? branch = null, string? path = null)
    {
        var (project, name) = SplitRepo(repo);
        var page = name.Length == 0 ? Seg(project) : $"{Seg(project)}/_git/{Seg(name)}";
        return branch == null
            ? this.Web(page)
            : this.Web($"{page}?version=GB{GitHubPath.EscapePath(branch)}&path={GitHubPath.EscapePath("/" + (path ?? String.Empty))}");
    }

    public async Task<IReadOnlyList<ForgeRepo>> ListReposAsync(CancellationToken ct = default)
    {
        // the organisation-wide list covers every project; a disabled repository can't be cloned
        var repos = await client.GetAllAsync("_apis/git/repositories", AzureDevOpsJsonContext.Default.AdoListAdoRepo, ct).ConfigureAwait(false) ?? [];
        return repos
            .Where(x => x.IsDisabled != true && x.Project != null)
            .Select(x => new ForgeRepo($"{x.Project!.Name}/{x.Name}", x.Name, null, x.Project.Visibility != "public", false, false, null))
            .OrderBy(x => x.Repo, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public string CloneUrl(string repo) => this.WebUrl(repo).AbsoluteUri;
}

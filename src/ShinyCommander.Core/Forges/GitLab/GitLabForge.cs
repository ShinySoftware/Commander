using System.Globalization;
using System.Text;
using ShinyCommander.Core.GitHub;

namespace ShinyCommander.Core.Forges.GitLab;

/// <summary>
/// GitLab's review side through the shared forge model (<see cref="IForgeService"/>): merge requests as pulls, to-dos
/// as notifications, pipelines as runs. Repositories are project full paths ("group/sub/project"); numbers are the
/// merge request / issue iid, the to-do id or the pipeline id.
/// </summary>
public sealed class GitLabForge(GitLabClient client, string login) : IForgeService
{
    const int PageSize = 50;

    static GitLabJsonContext J => GitLabJsonContext.Default;

    public ForgeKind Kind => ForgeKind.GitLab;
    public string Host => client.Host;
    public string Login => login;
    public string RepoHint => "group/sub/project";
    public string LogsExtension => ".log";

    public ForgeFeatures Features => ForgeFeatures.Notifications | ForgeFeatures.Runs | ForgeFeatures.Approve
        | ForgeFeatures.Rerun | ForgeFeatures.CancelRun | ForgeFeatures.RunLogs | ForgeFeatures.SquashMerge;

    static string P(string repo) => "projects/" + GitLabClient.Id(repo);

    static string Iid(ForgeItem item) => Uri.EscapeDataString(item.Number);

    /// <summary>A merge request's or issue's own path ("projects/g%2Fp/merge_requests/3").</summary>
    static string ItemPath(ForgeItem item) => $"{P(item.Repo)}/{(item.IsPull ? "merge_requests" : "issues")}/{Iid(item)}";

    #region lists

    public async Task<IReadOnlyList<ForgeItem>> ListAsync(ForgeQuery query, CancellationToken ct = default)
    {
        switch (query.List)
        {
            case ForgeList.Pulls:
                return await this.ListMergeRequestsAsync(query, ct).ConfigureAwait(false);

            case ForgeList.Issues:
                return await this.ListIssuesAsync(query, ct).ConfigureAwait(false);

            case ForgeList.Notifications:
                var todos = await this.GetTodosAsync(query.IncludeRead, String.Empty, ct).ConfigureAwait(false);
                return todos
                    .Where(x => query.Repo == null || String.Equals(x.Project?.PathWithNamespace, query.Repo, StringComparison.OrdinalIgnoreCase))
                    .Select(TodoItem)
                    .ToList();

            default:
                if (query.Repo == null)
                    return [];
                var pipelines = await client.GetAsync($"{P(query.Repo)}/pipelines?per_page={PageSize}", J.ListGitLabPipeline, ct).ConfigureAwait(false)
                    ?? throw new DirectoryNotFoundException($"No project {query.Repo}");
                return pipelines.Select(x => RunItem(query.Repo, x)).ToList();
        }
    }

    /// <summary>
    /// review: I'm a reviewer; mine: I opened it; involved: those two plus assigned to me; all: everything open in the
    /// project (or involved, with no project given).
    /// </summary>
    async Task<IReadOnlyList<ForgeItem>> ListMergeRequestsAsync(ForgeQuery query, CancellationToken ct)
    {
        var searches = query.Filter switch
        {
            ForgeFilters.Review => [$"scope=all&reviewer_username={Uri.EscapeDataString(login)}"],
            ForgeFilters.Mine => ["scope=created_by_me"],
            ForgeFilters.All when query.Repo != null => ["scope=all"],
            _ => new[] { "scope=assigned_to_me", $"scope=all&reviewer_username={Uri.EscapeDataString(login)}", "scope=created_by_me" }
        };
        var path = query.Repo == null ? "merge_requests" : $"{P(query.Repo)}/merge_requests";
        var found = new List<GitLabMergeRequest>();
        foreach (var search in searches)
            found.AddRange(await this.GetPageAsync($"{path}?state=opened&{search}&order_by=updated_at", J.ListGitLabMergeRequest, query.Repo, ct).ConfigureAwait(false));

        return found
            .Select(x => MergeRequestItem(x, query.Repo))
            .DistinctBy(x => (x.Repo, x.Number))
            .OrderByDescending(x => x.Updated)
            .ToList();
    }

    /// <summary>
    /// assigned / mine: GitLab's scopes. mentioned: GitLab can't search issues by mention, so it's the issues behind
    /// your "mentioned" and "directly addressed" to-dos (pending and done) that are still open - the nearest it has.
    /// all: everything open in the project (or assigned plus mine, with no project given).
    /// </summary>
    async Task<IReadOnlyList<ForgeItem>> ListIssuesAsync(ForgeQuery query, CancellationToken ct)
    {
        if (query.Filter == ForgeFilters.Mentioned)
            return await this.ListMentionedIssuesAsync(query.Repo, ct).ConfigureAwait(false);

        var searches = query.Filter switch
        {
            ForgeFilters.Assigned => ["scope=assigned_to_me"],
            ForgeFilters.Mine => ["scope=created_by_me"],
            ForgeFilters.All when query.Repo != null => ["scope=all"],
            _ => new[] { "scope=assigned_to_me", "scope=created_by_me" }
        };
        var path = query.Repo == null ? "issues" : $"{P(query.Repo)}/issues";
        var found = new List<GitLabIssue>();
        foreach (var search in searches)
            found.AddRange(await this.GetPageAsync($"{path}?state=opened&{search}&order_by=updated_at", J.ListGitLabIssue, query.Repo, ct).ConfigureAwait(false));

        return found
            .Select(x => IssueItem(x, query.Repo))
            .DistinctBy(x => (x.Repo, x.Number))
            .OrderByDescending(x => x.Updated)
            .ToList();
    }

    async Task<IReadOnlyList<ForgeItem>> ListMentionedIssuesAsync(string? repo, CancellationToken ct)
    {
        var todos = await this.GetTodosAsync(includeDone: true, "&type=Issue", ct).ConfigureAwait(false);
        return todos
            .Where(x => x.ActionName is "mentioned" or "directly_addressed")
            .Where(x => x.Target?.Iid != null && x.Target.State == "opened")
            .Where(x => repo == null || String.Equals(x.Project?.PathWithNamespace, repo, StringComparison.OrdinalIgnoreCase))
            .Select(x => new ForgeItem
            {
                Kind = "issue",
                Repo = x.Project?.PathWithNamespace ?? String.Empty,
                Number = x.Target!.Iid!.Value.ToString(CultureInfo.InvariantCulture),
                Title = x.Target.Title ?? x.Body ?? String.Empty,
                Author = x.Target.Author?.Username ?? String.Empty,
                Updated = x.Target.UpdatedAt ?? x.UpdatedAt ?? x.CreatedAt,
                HtmlUrl = x.Target.WebUrl ?? x.TargetUrl ?? String.Empty,
                Comments = x.Target.UserNotesCount
            })
            .DistinctBy(x => (x.Repo, x.Number))
            .OrderByDescending(x => x.Updated)
            .ToList();
    }

    /// <summary>One page of a list - a project that isn't there is <see cref="DirectoryNotFoundException"/>.</summary>
    async Task<List<T>> GetPageAsync<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<List<T>> type, string? repo, CancellationToken ct)
        => await client.GetAsync($"{path}&per_page={PageSize}", type, ct).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException($"No project {repo}");

    /// <summary>Pending to-dos, plus done ones when asked - the newest page of each.</summary>
    async Task<List<GitLabTodo>> GetTodosAsync(bool includeDone, string extra, CancellationToken ct)
    {
        var states = includeDone ? new[] { "pending", "done" } : ["pending"];
        var all = new List<GitLabTodo>();
        foreach (var state in states)
            all.AddRange(await client.GetAsync($"todos?state={state}{extra}&per_page={PageSize}", J.ListGitLabTodo, ct).ConfigureAwait(false) ?? []);
        return all;
    }

    static string PullState(string state, bool draft) => state switch
    {
        "opened" => draft ? "draft" : "open",
        "merged" => "merged",
        _ => "closed"
    };

    static string DetailState(string state) => state switch
    {
        "opened" => "open",
        "merged" => "merged",
        _ => "closed"
    };

    /// <summary>
    /// The project of a list result: "group/sub/project!12" in its references, else its web page
    /// ("…/group/sub/project/-/merge_requests/12"), else the project the list was for.
    /// </summary>
    internal static string RepoOf(GitLabReferences? references, string webUrl, string? fallback)
    {
        var full = references?.Full;
        var mark = full?.LastIndexOfAny(['!', '#']) ?? -1;
        if (full != null && mark > 0)
            return full[..mark];

        var dash = webUrl.IndexOf("/-/", StringComparison.Ordinal);
        var parsed = dash > 0 && Uri.TryCreate(webUrl[..dash], UriKind.Absolute, out var uri) ? uri.AbsolutePath.Trim('/') : null;
        return parsed ?? fallback ?? String.Empty;
    }

    static ForgeItem MergeRequestItem(GitLabMergeRequest mr, string? repo) => new()
    {
        Kind = "pull",
        Repo = RepoOf(mr.References, mr.WebUrl, repo),
        Number = mr.Iid.ToString(CultureInfo.InvariantCulture),
        Title = mr.Title,
        Author = mr.Author.Username,
        Updated = mr.UpdatedAt,
        State = PullState(mr.State, mr.Draft || mr.WorkInProgress),
        HtmlUrl = mr.WebUrl,
        Comments = mr.UserNotesCount
    };

    static ForgeItem IssueItem(GitLabIssue issue, string? repo) => new()
    {
        Kind = "issue",
        Repo = RepoOf(issue.References, issue.WebUrl, repo),
        Number = issue.Iid.ToString(CultureInfo.InvariantCulture),
        Title = issue.Title,
        Author = issue.Author.Username,
        Updated = issue.UpdatedAt,
        State = PullState(issue.State, false),
        HtmlUrl = issue.WebUrl,
        Comments = issue.UserNotesCount
    };

    static ForgeItem TodoItem(GitLabTodo todo) => new()
    {
        Kind = "notification",
        Repo = todo.Project?.PathWithNamespace ?? String.Empty,
        Number = todo.Id.ToString(CultureInfo.InvariantCulture),
        Title = todo.Target?.Title ?? todo.Body ?? String.Empty,
        Author = todo.Author?.Username ?? String.Empty,
        Updated = todo.UpdatedAt ?? todo.CreatedAt,
        HtmlUrl = todo.TargetUrl ?? String.Empty,
        Unread = todo.State == "pending",
        Reason = todo.ActionName.Replace('_', ' '),
        TargetKind = todo.TargetType switch { "MergeRequest" => "pull", "Issue" => "issue", _ => todo.TargetType },
        TargetNumber = todo.Target?.Iid?.ToString(CultureInfo.InvariantCulture)
    };

    static ForgeItem RunItem(string repo, GitLabPipeline p) => new()
    {
        Kind = "run",
        Repo = repo,
        Number = p.Id.ToString(CultureInfo.InvariantCulture),
        Title = p.Name ?? $"Pipeline #{p.Iid ?? p.Id}",
        Author = p.User?.Username ?? String.Empty,
        Updated = p.UpdatedAt ?? p.CreatedAt ?? DateTime.MinValue,
        State = RunState(p.Status),
        HtmlUrl = p.WebUrl ?? String.Empty,
        Workflow = $"{p.Name ?? "Pipeline"} #{p.Iid ?? p.Id}",
        Branch = p.Ref,
        Event = p.Source
    };

    /// <summary>A pipeline's status as one forge run state.</summary>
    public static string RunState(string status) => status switch
    {
        "created" or "pending" or "waiting_for_resource" or "preparing" or "scheduled" or "waiting_for_callback" => "queued",
        "running" => "running",
        "success" => "success",
        "canceled" or "canceling" => "cancelled",
        "skipped" or "manual" => "skipped",
        _ => "failure"
    };

    /// <summary>A job's status as a check's status and conclusion.</summary>
    static ForgeCheck JobCheck(GitLabJob job)
    {
        var state = RunState(job.Status);
        return state is "queued" or "running"
            ? new ForgeCheck(job.Name, state, null, job.WebUrl)
            : new ForgeCheck(job.Name, "completed", state, job.WebUrl);
    }

    #endregion

    #region detail

    public async Task<ForgeDetail> GetDetailAsync(ForgeItem item, CancellationToken ct = default)
    {
        var target = item.Target ?? throw new NotSupportedException("Only merge requests and issues open here");
        var path = ItemPath(target);
        var notes = await client.GetAllAsync($"{path}/notes?sort=asc&order_by=created_at", J.ListGitLabNote, ct).ConfigureAwait(false) ?? [];
        var comments = notes
            .Where(x => !x.System)
            .Select(x => new ForgeComment(x.Author.Username, x.CreatedAt, x.Body ?? String.Empty))
            .ToList();

        if (!target.IsPull)
        {
            var issue = await client.GetRequiredAsync(path, J.GitLabIssue, ct).ConfigureAwait(false);
            return new ForgeDetail
            {
                Title = issue.Title,
                Repo = target.Repo,
                Number = target.Number,
                Author = issue.Author.Username,
                Created = issue.CreatedAt,
                Body = issue.Description ?? String.Empty,
                State = DetailState(issue.State),
                HtmlUrl = issue.WebUrl,
                Comments = comments
            };
        }

        var mr = await client.GetRequiredAsync(path, J.GitLabMergeRequest, ct).ConfigureAwait(false);
        var diffs = await this.GetDiffsAsync(path, ct).ConfigureAwait(false);
        var files = diffs.Select(ToFile).ToList();
        var jobs = mr.HeadPipeline == null
            ? []
            : await client.GetAllAsync($"{P(target.Repo)}/pipelines/{mr.HeadPipeline.Id}/jobs", J.ListGitLabJob, ct).ConfigureAwait(false) ?? [];
        return new ForgeDetail
        {
            Title = mr.Title,
            Repo = target.Repo,
            Number = target.Number,
            Author = mr.Author.Username,
            Created = mr.CreatedAt,
            Body = mr.Description ?? String.Empty,
            State = DetailState(mr.State),
            IsPull = true,
            IsDraft = mr.Draft || mr.WorkInProgress,
            HtmlUrl = mr.WebUrl,
            SourceBranch = mr.SourceBranch,
            TargetBranch = mr.TargetBranch,
            Additions = files.Sum(x => x.Additions),
            Deletions = files.Sum(x => x.Deletions),
            ChangedFiles = files.Count,
            Comments = comments,
            Files = files,
            Checks = jobs.OrderBy(x => x.Id).Select(JobCheck).ToList()
        };
    }

    /// <summary>The paged /diffs (GitLab 15.7+), else the older /changes.</summary>
    async Task<List<GitLabDiff>> GetDiffsAsync(string path, CancellationToken ct)
    {
        var diffs = await client.GetAllAsync($"{path}/diffs", J.ListGitLabDiff, ct).ConfigureAwait(false);
        if (diffs != null)
            return diffs;

        var changes = await client.GetAsync($"{path}/changes", J.GitLabChanges, ct).ConfigureAwait(false);
        return changes?.Changes ?? [];
    }

    static ForgeFile ToFile(GitLabDiff diff)
    {
        var (added, removed) = CountLines(diff.Diff);
        return new ForgeFile(diff.DeletedFile ? diff.OldPath : diff.NewPath, added, removed, diff.Diff);
    }

    /// <summary>Lines added and removed in a unified diff, counted from its first hunk on.</summary>
    internal static (int Added, int Removed) CountLines(string? patch)
    {
        if (String.IsNullOrEmpty(patch))
            return (0, 0);

        var lines = patch.Split('\n').SkipWhile(x => !x.StartsWith("@@", StringComparison.Ordinal)).ToList();
        return (lines.Count(x => x.StartsWith('+')), lines.Count(x => x.StartsWith('-')));
    }

    #endregion

    #region actions

    public Task MarkReadAsync(ForgeItem notification, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Post, $"todos/{Iid(notification)}/mark_as_done", ct);

    public Task CommentAsync(ForgeItem item, string body, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Post, $"{ItemPath(item)}/notes", new GitLabNewNote(body), J.GitLabNewNote, ct);

    /// <summary>Approves (with the body as a comment first). GitLab has no "request changes" here.</summary>
    public async Task ReviewAsync(ForgeItem pull, ForgeReview review, string? body, CancellationToken ct = default)
    {
        if (review != ForgeReview.Approve)
            throw new NotSupportedException("GitLab approves merge requests - leave a comment to ask for changes");

        if (!String.IsNullOrWhiteSpace(body))
            await this.CommentAsync(pull, body, ct).ConfigureAwait(false);
        await client.SendAsync(HttpMethod.Post, $"{ItemPath(pull)}/approve", ct).ConfigureAwait(false);
    }

    public Task MergeAsync(ForgeItem pull, ForgeMerge method, CancellationToken ct = default)
    {
        if (method == ForgeMerge.Rebase)
            throw new NotSupportedException("GitLab merges here with a merge commit or a squash");

        var options = new GitLabMergeOptions(method == ForgeMerge.Squash ? true : null);
        return client.SendAsync(HttpMethod.Put, $"{ItemPath(pull)}/merge", options, J.GitLabMergeOptions, ct);
    }

    public Task SetOpenAsync(ForgeItem item, bool open, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Put, ItemPath(item), new GitLabStateEvent(open ? "reopen" : "close"), J.GitLabStateEvent, ct);

    /// <summary>Retries the pipeline's failed and cancelled jobs.</summary>
    public Task RerunAsync(ForgeItem run, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Post, $"{P(run.Repo)}/pipelines/{Iid(run)}/retry", ct);

    public Task CancelRunAsync(ForgeItem run, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Post, $"{P(run.Repo)}/pipelines/{Iid(run)}/cancel", ct);

    /// <summary>Every job's log in the order they ran, one after another under a header each.</summary>
    public async Task<Stream> OpenRunLogsAsync(ForgeItem run, CancellationToken ct = default)
    {
        var project = P(run.Repo);
        var jobs = await client.GetAllAsync($"{project}/pipelines/{Iid(run)}/jobs", J.ListGitLabJob, ct).ConfigureAwait(false)
            ?? throw new FileNotFoundException($"No pipeline {run.Number} in {run.Repo}");

        var output = new MemoryStream();
        foreach (var job in jobs.OrderBy(x => x.Id))
        {
            var stage = String.IsNullOrEmpty(job.Stage) ? String.Empty : job.Stage + " / ";
            var header = Encoding.UTF8.GetBytes($"{(output.Length == 0 ? String.Empty : "\n")}===== {stage}{job.Name} ({job.Status}) =====\n");
            await output.WriteAsync(header, ct).ConfigureAwait(false);
            await this.AppendTraceAsync(output, $"{project}/jobs/{job.Id}/trace", ct).ConfigureAwait(false);
        }
        output.Position = 0;
        return output;
    }

    async Task AppendTraceAsync(Stream output, string path, CancellationToken ct)
    {
        try
        {
            await using var trace = await client.OpenStreamAsync(path, ct).ConfigureAwait(false);
            await trace.CopyToAsync(output, ct).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            // a job that never started has no log
            await output.WriteAsync("(no log)\n"u8.ToArray(), ct).ConfigureAwait(false);
        }
    }

    #endregion

    public Uri WebUrl(string repo, string? branch = null, string? path = null) => branch == null
        ? new Uri(client.WebBase, repo)
        : new Uri(client.WebBase, $"{repo}/-/tree/{GitHubPath.EscapePath(branch)}/{GitHubPath.EscapePath(path ?? String.Empty)}".TrimEnd('/'));

    public async Task<IReadOnlyList<ForgeRepo>> ListReposAsync(CancellationToken ct = default)
    {
        var projects = await client.GetAllAsync("projects?membership=true&order_by=last_activity_at", GitLabJsonContext.Default.ListGitLabProject, ct).ConfigureAwait(false) ?? [];
        return projects
            .Select(x => new ForgeRepo(x.PathWithNamespace, x.Path, x.Description, x.Visibility != "public", x.ForkedFromProject != null, x.Archived, x.LastActivityAt))
            .OrderByDescending(x => x.Updated)
            .ToList();
    }

    public string CloneUrl(string repo) => new Uri(client.WebBase, repo + ".git").ToString();
}

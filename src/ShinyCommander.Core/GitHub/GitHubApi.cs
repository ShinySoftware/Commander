using System.Net.Http.Headers;
using System.Text.Json.Serialization;

namespace ShinyCommander.Core.GitHub;

// pull requests, issues, notifications and Actions - what the GitHub page reads and does

public sealed record GitHubLabel(string Name, string? Color);

public sealed record GitHubIssue(
    long Id,
    int Number,
    string Title,
    string State,
    GitHubUser User,
    [property: JsonPropertyName("html_url")] string HtmlUrl,
    [property: JsonPropertyName("repository_url")] string? RepositoryUrl,
    [property: JsonPropertyName("created_at")] DateTime CreatedAt,
    [property: JsonPropertyName("updated_at")] DateTime UpdatedAt,
    int Comments,
    string? Body,
    List<GitHubLabel>? Labels,
    [property: JsonPropertyName("pull_request")] GitHubPullLink? PullRequest,
    bool? Draft = null)
{
    public bool IsPullRequest => this.PullRequest != null;

    /// <summary>"owner/repo", from the API URL search results carry ("…/repos/owner/repo").</summary>
    public string Repo
    {
        get
        {
            var url = this.RepositoryUrl ?? String.Empty;
            var at = url.IndexOf("/repos/", StringComparison.Ordinal);
            return at < 0 ? String.Empty : url[(at + "/repos/".Length)..];
        }
    }
}

public sealed record GitHubPullLink([property: JsonPropertyName("merged_at")] DateTime? MergedAt);

public sealed record GitHubIssueSearch([property: JsonPropertyName("total_count")] int TotalCount, List<GitHubIssue> Items);

public sealed record GitHubPullRef(string Ref, string Sha, string? Label);

public sealed record GitHubPull(
    int Number,
    string Title,
    string State,
    string? Body,
    GitHubUser User,
    GitHubPullRef Head,
    [property: JsonPropertyName("base")] GitHubPullRef Base,
    bool Merged,
    bool? Mergeable,
    [property: JsonPropertyName("mergeable_state")] string? MergeableState,
    bool Draft,
    [property: JsonPropertyName("html_url")] string HtmlUrl,
    int Additions,
    int Deletions,
    [property: JsonPropertyName("changed_files")] int ChangedFiles,
    [property: JsonPropertyName("created_at")] DateTime CreatedAt);

public sealed record GitHubPullFile(string Filename, string Status, int Additions, int Deletions, string? Patch);

public sealed record GitHubComment(long Id, GitHubUser User, string? Body, [property: JsonPropertyName("created_at")] DateTime CreatedAt);

public sealed record GitHubCheckRun(string Name, string Status, string? Conclusion, [property: JsonPropertyName("html_url")] string? HtmlUrl);

public sealed record GitHubCheckRuns([property: JsonPropertyName("total_count")] int TotalCount, [property: JsonPropertyName("check_runs")] List<GitHubCheckRun> CheckRuns);

public sealed record GitHubNotificationSubject(string Title, string Type, string? Url);

public sealed record GitHubNotificationRepo([property: JsonPropertyName("full_name")] string FullName);

public sealed record GitHubNotification(
    string Id,
    bool Unread,
    string Reason,
    [property: JsonPropertyName("updated_at")] DateTime UpdatedAt,
    GitHubNotificationSubject Subject,
    GitHubNotificationRepo Repository)
{
    /// <summary>The issue or PR number from the subject's API URL ("…/pulls/12"), when it has one.</summary>
    public int? Number => this.Subject.Url is { } url && Int32.TryParse(url[(url.LastIndexOf('/') + 1)..], out var n) ? n : null;
}

public sealed record GitHubWorkflowRun(
    long Id,
    string? Name,
    [property: JsonPropertyName("display_title")] string? DisplayTitle,
    string Status,
    string? Conclusion,
    [property: JsonPropertyName("head_branch")] string? HeadBranch,
    string? Event,
    [property: JsonPropertyName("run_number")] int RunNumber,
    [property: JsonPropertyName("created_at")] DateTime CreatedAt,
    [property: JsonPropertyName("html_url")] string HtmlUrl,
    GitHubUser? Actor = null);

public sealed record GitHubWorkflowRuns([property: JsonPropertyName("total_count")] int TotalCount, [property: JsonPropertyName("workflow_runs")] List<GitHubWorkflowRun> WorkflowRuns);

public sealed record NewComment(string Body);

/// <summary>APPROVE, REQUEST_CHANGES or COMMENT.</summary>
public sealed record NewReview(string Event, string? Body);

public sealed record MergeRequest([property: JsonPropertyName("merge_method")] string MergeMethod);

public sealed record MergeResult(bool Merged, string? Message, string? Sha);

public sealed record IssueState(string State);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(GitHubIssueSearch))]
[JsonSerializable(typeof(GitHubIssue))]
[JsonSerializable(typeof(GitHubPull))]
[JsonSerializable(typeof(List<GitHubPullFile>))]
[JsonSerializable(typeof(List<GitHubComment>))]
[JsonSerializable(typeof(GitHubComment))]
[JsonSerializable(typeof(GitHubCheckRuns))]
[JsonSerializable(typeof(List<GitHubNotification>))]
[JsonSerializable(typeof(GitHubWorkflowRuns))]
[JsonSerializable(typeof(NewComment))]
[JsonSerializable(typeof(NewReview))]
[JsonSerializable(typeof(MergeRequest))]
[JsonSerializable(typeof(MergeResult))]
[JsonSerializable(typeof(IssueState))]
[JsonSerializable(typeof(GitHubSha))]
public partial class GitHubApiJsonContext : JsonSerializerContext;

/// <summary>The calls behind the GitHub page. Repositories are "owner/repo".</summary>
public static class GitHubApi
{
    static GitHubApiJsonContext J => GitHubApiJsonContext.Default;

    static string RepoPath(string repo) => String.Join('/', repo.Split('/').Select(Uri.EscapeDataString));

    /// <summary>Issue search (issues and PRs share it): the newest-updated first, one page.</summary>
    public static async Task<List<GitHubIssue>> SearchIssuesAsync(this GitHubClient client, string query, CancellationToken ct = default)
    {
        var result = await client.GetRequiredAsync($"search/issues?q={Uri.EscapeDataString(query)}&sort=updated&order=desc&per_page=50", J.GitHubIssueSearch, ct).ConfigureAwait(false);
        return result.Items;
    }

    /// <summary>The search for one of the page's lists - <paramref name="repo"/> narrows it to one repository.</summary>
    public static string Query(bool pulls, string filter, string? repo)
    {
        var kind = pulls ? "is:pr" : "is:issue";
        var who = filter switch
        {
            "review" => "review-requested:@me",
            "mine" => "author:@me",
            "assigned" => "assignee:@me",
            "mentioned" => "mentions:@me",
            "all" when repo != null => String.Empty,
            _ => "involves:@me"
        };
        var parts = new[] { kind, "is:open", who, repo == null ? String.Empty : "repo:" + repo, "archived:false" };
        return String.Join(' ', parts.Where(x => x.Length > 0));
    }

    public static Task<GitHubPull> GetPullAsync(this GitHubClient client, string repo, int number, CancellationToken ct = default)
        => client.GetRequiredAsync($"repos/{RepoPath(repo)}/pulls/{number}", J.GitHubPull, ct);

    public static Task<GitHubIssue> GetIssueAsync(this GitHubClient client, string repo, int number, CancellationToken ct = default)
        => client.GetRequiredAsync($"repos/{RepoPath(repo)}/issues/{number}", J.GitHubIssue, ct);

    public static async Task<List<GitHubPullFile>> GetPullFilesAsync(this GitHubClient client, string repo, int number, CancellationToken ct = default)
        => await client.GetAllAsync($"repos/{RepoPath(repo)}/pulls/{number}/files", J.ListGitHubPullFile, ct).ConfigureAwait(false) ?? [];

    public static async Task<List<GitHubComment>> GetCommentsAsync(this GitHubClient client, string repo, int number, CancellationToken ct = default)
        => await client.GetAllAsync($"repos/{RepoPath(repo)}/issues/{number}/comments", J.ListGitHubComment, ct).ConfigureAwait(false) ?? [];

    public static Task<GitHubComment> AddCommentAsync(this GitHubClient client, string repo, int number, string body, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Post, $"repos/{RepoPath(repo)}/issues/{number}/comments", new NewComment(body), J.NewComment, J.GitHubComment, ct);

    /// <summary>A review: "APPROVE", "REQUEST_CHANGES" (needs a body) or "COMMENT".</summary>
    public static Task ReviewAsync(this GitHubClient client, string repo, int number, string reviewEvent, string? body, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Post, $"repos/{RepoPath(repo)}/pulls/{number}/reviews", new NewReview(reviewEvent, body), J.NewReview, J.GitHubSha, ct);

    /// <summary>Merges with "merge", "squash" or "rebase".</summary>
    public static Task<MergeResult> MergeAsync(this GitHubClient client, string repo, int number, string method, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Put, $"repos/{RepoPath(repo)}/pulls/{number}/merge", new MergeRequest(method), J.MergeRequest, J.MergeResult, ct);

    /// <summary>Closes ("closed") or reopens ("open") an issue or pull request.</summary>
    public static Task SetStateAsync(this GitHubClient client, string repo, int number, string state, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Patch, $"repos/{RepoPath(repo)}/issues/{number}", new IssueState(state), J.IssueState, J.GitHubIssue, ct);

    public static async Task<List<GitHubCheckRun>> GetChecksAsync(this GitHubClient client, string repo, string sha, CancellationToken ct = default)
    {
        var runs = await client.GetAsync($"repos/{RepoPath(repo)}/commits/{sha}/check-runs?per_page=100", J.GitHubCheckRuns, ct).ConfigureAwait(false);
        return runs?.CheckRuns ?? [];
    }

    public static async Task<List<GitHubNotification>> GetNotificationsAsync(this GitHubClient client, bool all, CancellationToken ct = default)
        => await client.GetAllAsync(all ? "notifications?all=true" : "notifications", J.ListGitHubNotification, ct).ConfigureAwait(false) ?? [];

    public static Task MarkNotificationReadAsync(this GitHubClient client, string id, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Patch, $"notifications/threads/{Uri.EscapeDataString(id)}", ct);

    public static async Task<List<GitHubWorkflowRun>> GetRunsAsync(this GitHubClient client, string repo, CancellationToken ct = default)
    {
        var runs = await client.GetAsync($"repos/{RepoPath(repo)}/actions/runs?per_page=50", J.GitHubWorkflowRuns, ct).ConfigureAwait(false);
        return runs?.WorkflowRuns ?? throw new DirectoryNotFoundException($"No repository {repo}");
    }

    public static Task RerunAsync(this GitHubClient client, string repo, long runId, bool failedOnly, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Post, $"repos/{RepoPath(repo)}/actions/runs/{runId}/{(failedOnly ? "rerun-failed-jobs" : "rerun")}", ct);

    public static Task CancelRunAsync(this GitHubClient client, string repo, long runId, CancellationToken ct = default)
        => client.SendAsync(HttpMethod.Post, $"repos/{RepoPath(repo)}/actions/runs/{runId}/cancel", ct);

    /// <summary>A run's logs, a zip of one text file per job step (the API redirects to storage).</summary>
    public static Task<Stream> OpenRunLogsAsync(this GitHubClient client, string repo, long runId, CancellationToken ct = default)
        => client.OpenStreamAsync($"repos/{RepoPath(repo)}/actions/runs/{runId}/logs", new MediaTypeWithQualityHeaderValue("application/vnd.github+json"), ct);
}

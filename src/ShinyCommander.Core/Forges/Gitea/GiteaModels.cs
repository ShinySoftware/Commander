using System.Text.Json.Serialization;

namespace ShinyCommander.Core.Forges.Gitea;

// The slices of Gitea's (and Forgejo's) API v1 payloads the app reads - snake_case through the context below.

public sealed record GiteaUser(string Login, long Id = 0, string? FullName = null, string? AvatarUrl = null);

/// <summary>An organisation: "name" on current servers, "username" (deprecated, still sent) on older ones.</summary>
public sealed record GiteaOrg(string? Name, string? Username)
{
    public string Login => this.Name ?? this.Username ?? String.Empty;
}

public sealed record GiteaRepo(
    string Name,
    string FullName,
    GiteaUser Owner,
    bool Private,
    bool Archived,
    bool Fork,
    bool Empty,
    string DefaultBranch,
    DateTime? UpdatedAt,
    string? Description = null);

public sealed record GiteaPayloadCommit(string Id, string? Message, DateTime? Timestamp);

public sealed record GiteaBranch(string Name, GiteaPayloadCommit? Commit, bool Protected = false);

/// <summary>
/// One page of a recursive tree. <see cref="Truncated"/> is set on every page of a tree bigger than a page, so
/// <see cref="TotalCount"/> is what says whether more pages follow.
/// </summary>
public sealed record GiteaTree(string Sha, List<GiteaTreeEntry>? Tree, bool Truncated, int Page, int TotalCount);

public sealed record GiteaTreeEntry(string Path, string Mode, string Type, string? Sha, long Size = 0);

/// <summary>A directory entry from the contents API - the fallback for trees too big to fetch whole.</summary>
public sealed record GiteaContent(string Name, string Path, string Type, string? Sha, long Size);

/// <summary>One change in a ChangeFiles commit: "create", "update" or "delete" (update with <see cref="FromPath"/> moves).</summary>
public sealed record GiteaFileOperation(string Operation, string Path, string? Content = null, string? Sha = null, string? FromPath = null);

public sealed record GiteaChangeFiles(string Branch, string Message, List<GiteaFileOperation> Files);

public sealed record GiteaShaRef(string? Sha);

public sealed record GiteaFilesResponse(GiteaShaRef? Commit);

public sealed record GiteaNewBranch(string NewBranchName, string OldBranchName);

public sealed record GiteaBranchRename(string Name);

public sealed record GiteaRepoRename(string Name);

public sealed record GiteaNewRepo(string Name, bool Private = true, bool AutoInit = true);

public sealed record GiteaError(string? Message);

public sealed record GiteaAsset(long Id, string Name, long Size, DateTime? CreatedAt, string? BrowserDownloadUrl = null);

public sealed record GiteaRelease(
    long Id,
    string TagName,
    string? Name,
    bool Draft,
    bool Prerelease,
    DateTime? CreatedAt,
    DateTime? PublishedAt,
    List<GiteaAsset>? Assets);

public sealed record GiteaNewRelease(string TagName, string Name, bool Draft, string? TargetCommitish);

public sealed record GiteaAssetRename(string Name);

// pull requests, issues, notifications and Actions - what the review page reads and does

/// <summary>How an issue names its repository; "owner" is a plain string here.</summary>
public sealed record GiteaRepoMeta(string? FullName, string? Name = null, string? Owner = null);

/// <summary>Set on an issue that is a pull request. <see cref="Draft"/> only comes from newer servers.</summary>
public sealed record GiteaPullMeta(bool Merged, DateTime? MergedAt, bool? Draft = null);

public sealed record GiteaIssue(
    long Id,
    int Number,
    string Title,
    string State,
    GiteaUser? User,
    string? HtmlUrl,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    int Comments,
    string? Body,
    GiteaPullMeta? PullRequest,
    GiteaRepoMeta? Repository)
{
    public bool IsPullRequest => this.PullRequest != null;
}

public sealed record GiteaPullRef(string Ref, string Sha, string? Label = null);

public sealed record GiteaPull(
    int Number,
    string Title,
    string State,
    string? Body,
    GiteaUser? User,
    GiteaPullRef? Head,
    GiteaPullRef? Base,
    bool Merged,
    bool Mergeable,
    string? HtmlUrl,
    DateTime CreatedAt,
    bool? Draft = null,
    int? Additions = null,
    int? Deletions = null,
    int? ChangedFiles = null);

public sealed record GiteaPullFile(string Filename, string? Status, int Additions, int Deletions);

public sealed record GiteaComment(long Id, GiteaUser? User, string? Body, DateTime CreatedAt);

/// <summary>A commit status: Gitea calls its state "status" (the combined status calls it "state").</summary>
public sealed record GiteaStatus(string? Context, string? Status, string? State, string? TargetUrl, string? Description);

public sealed record GiteaCombinedStatus(string? State, List<GiteaStatus>? Statuses);

public sealed record GiteaNotificationSubject(string Title, string? Url, string? HtmlUrl, string Type, string? State);

public sealed record GiteaRepoName(string FullName);

public sealed record GiteaNotification(long Id, bool Unread, bool Pinned, DateTime UpdatedAt, GiteaNotificationSubject Subject, GiteaRepoName? Repository)
{
    /// <summary>The issue or pull number from the subject's URL ("…/pulls/12"), when it has one.</summary>
    public int? Number
    {
        get
        {
            var url = (this.Subject.Url ?? this.Subject.HtmlUrl ?? String.Empty).TrimEnd('/');
            return Int32.TryParse(url[(url.LastIndexOf('/') + 1)..], out var n) ? n : null;
        }
    }
}

public sealed record GiteaRun(
    long Id,
    string? DisplayTitle,
    string? Path,
    string? Event,
    int RunNumber,
    string? Status,
    string? Conclusion,
    string? HeadBranch,
    DateTime? RunStartedAt,
    string? HtmlUrl,
    GiteaUser? Actor = null);

public sealed record GiteaRuns(long TotalCount, List<GiteaRun>? WorkflowRuns);

public sealed record GiteaNewComment(string Body);

/// <summary>"APPROVED", "REQUEST_CHANGES" or "COMMENT".</summary>
public sealed record GiteaNewReview(string Event, string? Body);

/// <summary>"merge", "squash" or "rebase" - the API spells the field with a capital D.</summary>
public sealed record GiteaMerge([property: JsonPropertyName("Do")] string Do);

public sealed record GiteaIssueState(string State);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(GiteaUser))]
[JsonSerializable(typeof(List<GiteaOrg>))]
[JsonSerializable(typeof(GiteaRepo))]
[JsonSerializable(typeof(List<GiteaRepo>))]
[JsonSerializable(typeof(GiteaBranch))]
[JsonSerializable(typeof(List<GiteaBranch>))]
[JsonSerializable(typeof(GiteaTree))]
[JsonSerializable(typeof(List<GiteaContent>))]
[JsonSerializable(typeof(GiteaChangeFiles))]
[JsonSerializable(typeof(GiteaFilesResponse))]
[JsonSerializable(typeof(GiteaNewBranch))]
[JsonSerializable(typeof(GiteaBranchRename))]
[JsonSerializable(typeof(GiteaRepoRename))]
[JsonSerializable(typeof(GiteaNewRepo))]
[JsonSerializable(typeof(GiteaError))]
[JsonSerializable(typeof(GiteaAsset))]
[JsonSerializable(typeof(GiteaRelease))]
[JsonSerializable(typeof(List<GiteaRelease>))]
[JsonSerializable(typeof(GiteaNewRelease))]
[JsonSerializable(typeof(GiteaAssetRename))]
[JsonSerializable(typeof(GiteaIssue))]
[JsonSerializable(typeof(List<GiteaIssue>))]
[JsonSerializable(typeof(GiteaPull))]
[JsonSerializable(typeof(List<GiteaPullFile>))]
[JsonSerializable(typeof(GiteaComment))]
[JsonSerializable(typeof(List<GiteaComment>))]
[JsonSerializable(typeof(GiteaCombinedStatus))]
[JsonSerializable(typeof(List<GiteaNotification>))]
[JsonSerializable(typeof(GiteaRuns))]
[JsonSerializable(typeof(GiteaNewComment))]
[JsonSerializable(typeof(GiteaNewReview))]
[JsonSerializable(typeof(GiteaMerge))]
[JsonSerializable(typeof(GiteaIssueState))]
public partial class GiteaJsonContext : JsonSerializerContext;

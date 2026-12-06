using System.Text.Json.Serialization;

namespace ShinyCommander.Core.GitHub;

// The slices of GitHub's REST payloads the app reads - property names follow the API (snake_case via the context).

public sealed record GitHubUser(string Login, string? Name = null, [property: JsonPropertyName("avatar_url")] string? AvatarUrl = null);

public sealed record GitHubOwner(string Login, string? Type = null);

public sealed record GitHubRepo(
    string Name,
    [property: JsonPropertyName("full_name")] string FullName,
    GitHubOwner Owner,
    bool Private,
    bool Archived,
    bool Fork,
    [property: JsonPropertyName("default_branch")] string DefaultBranch,
    [property: JsonPropertyName("pushed_at")] DateTime? PushedAt,
    [property: JsonPropertyName("updated_at")] DateTime? UpdatedAt,
    string? Description = null,
    GitHubPermissions? Permissions = null);

public sealed record GitHubPermissions(bool Admin, bool Push, bool Pull);

public sealed record GitHubBranch(string Name, GitHubSha Commit, bool Protected = false);

public sealed record GitHubSha(string Sha);

public sealed record GitHubRef(string Ref, GitHubRefObject Object);

public sealed record GitHubRefObject(string Sha, string Type);

public sealed record GitHubCommit(string Sha, GitHubSha Tree, GitHubCommitter? Committer = null, GitHubCommitter? Author = null, string? Message = null);

public sealed record GitHubCommitter(string? Name, string? Email, DateTime? Date);

public sealed record GitHubTree(string Sha, List<GitHubTreeEntry> Tree, bool Truncated);

public sealed record GitHubTreeEntry(string Path, string Mode, string Type, string? Sha, long? Size = null);

/// <summary>A directory listing from the contents API - the fallback for trees too big to fetch whole.</summary>
public sealed record GitHubContent(string Name, string Path, string Type, string Sha, long Size);

// requests

public sealed record NewBlob(string Content, string Encoding = "base64");

public sealed record NewTree([property: JsonPropertyName("base_tree")] string BaseTree, List<NewTreeEntry> Tree);

/// <summary>A change in a commit: <see cref="Sha"/> null deletes the path (JSON keeps the null - the API needs it).</summary>
public sealed record NewTreeEntry(string Path, string Mode, string Type, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Sha);

public sealed record NewCommit(string Message, string Tree, List<string> Parents);

public sealed record RefUpdate(string Sha, bool Force = false);

public sealed record NewRef(string Ref, string Sha);

public sealed record NewRepo(string Name, bool Private = true, [property: JsonPropertyName("auto_init")] bool AutoInit = true);

public sealed record RepoRename(string Name);

public sealed record BranchRename([property: JsonPropertyName("new_name")] string NewName);

// device flow (github.com/login/...) - form posts answered in JSON

public sealed record DeviceCodeResponse(
    [property: JsonPropertyName("device_code")] string DeviceCode,
    [property: JsonPropertyName("user_code")] string UserCode,
    [property: JsonPropertyName("verification_uri")] string VerificationUri,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    int Interval);

public sealed record DeviceTokenResponse(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("token_type")] string? TokenType,
    string? Scope,
    string? Error,
    [property: JsonPropertyName("error_description")] string? ErrorDescription,
    int? Interval);

public sealed record GitHubError(string? Message);

public sealed record GitHubRelease(
    long Id,
    [property: JsonPropertyName("tag_name")] string TagName,
    string? Name,
    bool Draft,
    bool Prerelease,
    [property: JsonPropertyName("created_at")] DateTime? CreatedAt,
    [property: JsonPropertyName("published_at")] DateTime? PublishedAt,
    [property: JsonPropertyName("upload_url")] string UploadUrl,
    [property: JsonPropertyName("html_url")] string? HtmlUrl,
    string? Body,
    List<GitHubAsset> Assets);

public sealed record GitHubAsset(
    long Id,
    string Name,
    long Size,
    [property: JsonPropertyName("updated_at")] DateTime? UpdatedAt,
    [property: JsonPropertyName("browser_download_url")] string? BrowserDownloadUrl = null);

public sealed record NewRelease([property: JsonPropertyName("tag_name")] string TagName, string Name, bool Draft = true);

public sealed record AssetRename(string Name);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(GitHubUser))]
[JsonSerializable(typeof(List<GitHubOwner>))]
[JsonSerializable(typeof(GitHubRepo))]
[JsonSerializable(typeof(List<GitHubRepo>))]
[JsonSerializable(typeof(List<GitHubBranch>))]
[JsonSerializable(typeof(GitHubBranch))]
[JsonSerializable(typeof(GitHubRef))]
[JsonSerializable(typeof(GitHubCommit))]
[JsonSerializable(typeof(GitHubTree))]
[JsonSerializable(typeof(List<GitHubContent>))]
[JsonSerializable(typeof(GitHubSha))]
[JsonSerializable(typeof(NewBlob))]
[JsonSerializable(typeof(NewTree))]
[JsonSerializable(typeof(NewCommit))]
[JsonSerializable(typeof(RefUpdate))]
[JsonSerializable(typeof(NewRef))]
[JsonSerializable(typeof(NewRepo))]
[JsonSerializable(typeof(RepoRename))]
[JsonSerializable(typeof(BranchRename))]
[JsonSerializable(typeof(DeviceCodeResponse))]
[JsonSerializable(typeof(DeviceTokenResponse))]
[JsonSerializable(typeof(GitHubError))]
[JsonSerializable(typeof(List<GitHubRelease>))]
[JsonSerializable(typeof(GitHubRelease))]
[JsonSerializable(typeof(GitHubAsset))]
[JsonSerializable(typeof(NewRelease))]
[JsonSerializable(typeof(AssetRename))]
public partial class GitHubJsonContext : JsonSerializerContext;

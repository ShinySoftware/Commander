using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShinyCommander.Core.Forges.AzureDevOps;

// The slices of Azure DevOps' REST payloads the app reads - camelCase like the API.

/// <summary>Azure DevOps wraps every list as { count, value: [...] }.</summary>
public sealed record AdoList<T>(List<T> Value, int Count = 0);

public sealed record AdoError(string? Message, string? TypeKey = null);

public sealed record AdoConnectionData(AdoIdentity AuthenticatedUser);

/// <summary>The signed-in identity: <see cref="Properties"/> holds "Account" (the email / UPN) as { "$value": ... }.</summary>
public sealed record AdoIdentity(string Id, string? ProviderDisplayName = null, Dictionary<string, JsonElement>? Properties = null);

public sealed record AdoIdentityRef(string? DisplayName = null, string? UniqueName = null, string? Id = null);

public sealed record AdoProject(string Id, string Name, DateTime? LastUpdateTime = null);

public sealed record AdoProjectRef(string Id, string Name, string? Visibility = null);

public sealed record AdoRepo(string Id, string Name, AdoProjectRef? Project = null, string? DefaultBranch = null, bool? IsDisabled = null);

public sealed record AdoRef(string Name, string ObjectId);

public sealed record AdoGitUser(string? Name, string? Email, DateTime? Date);

public sealed record AdoCommit(string CommitId, AdoGitUser? Committer = null, AdoGitUser? Author = null, string? Comment = null);

/// <summary>An entry of a branch's tree: <see cref="Path"/> starts with "/" ("/" itself is the root folder).</summary>
public sealed record AdoItem(string Path, string? ObjectId = null, string? GitObjectType = null, bool IsFolder = false);

public sealed record AdoBlob(string ObjectId, long Size);

public sealed record AdoRefUpdateResult(string Name, bool Success, string? UpdateStatus = null, string? CustomMessage = null);

// pushes and refs

public sealed record AdoPush(List<AdoRefUpdate> RefUpdates, List<AdoPushCommit> Commits);

public sealed record AdoRefUpdate(string Name, string OldObjectId, string? NewObjectId = null);

public sealed record AdoPushCommit(string Comment, List<AdoChange> Changes);

/// <summary>One change in a push: "add", "edit", "delete" or "rename" (from <see cref="SourceServerItem"/>).</summary>
public sealed record AdoChange(string ChangeType, AdoChangeItem Item, string? SourceServerItem = null, AdoNewContent? NewContent = null);

public sealed record AdoChangeItem(string Path);

public sealed record AdoNewContent(string Content, string ContentType = "base64encoded");

public sealed record AdoNewRepo(string Name, AdoProjectId Project);

public sealed record AdoProjectId(string Id);

public sealed record AdoRepoRename(string Name);

// pull requests

public sealed record AdoCommitRef(string CommitId);

public sealed record AdoPullRequest(
    int PullRequestId,
    string Title,
    string Status,
    AdoRepo Repository,
    bool IsDraft = false,
    AdoIdentityRef? CreatedBy = null,
    DateTime CreationDate = default,
    DateTime? ClosedDate = null,
    string? SourceRefName = null,
    string? TargetRefName = null,
    string? Description = null,
    AdoCommitRef? LastMergeSourceCommit = null);

public sealed record AdoThread(int Id, List<AdoComment>? Comments = null, bool IsDeleted = false, Dictionary<string, JsonElement>? Properties = null);

/// <summary>A thread comment: <see cref="CommentType"/> is "text", "codeChange" or "system" (votes, pushes...).</summary>
public sealed record AdoComment(AdoIdentityRef? Author, DateTime PublishedDate, string? Content, string? CommentType = null, bool IsDeleted = false);

public sealed record AdoIteration(int Id);

public sealed record AdoIterationChanges(List<AdoChangeEntry>? ChangeEntries);

public sealed record AdoChangeEntry(AdoItem? Item, string? ChangeType = null);

public sealed record AdoStatus(string? State, AdoStatusContext? Context = null, string? Description = null, string? TargetUrl = null);

public sealed record AdoStatusContext(string? Name, string? Genre = null);

public sealed record AdoNewThread(List<AdoNewComment> Comments, string Status = "active");

/// <summary>commentType 1 is plain text.</summary>
public sealed record AdoNewComment(string Content, int CommentType = 1, int ParentCommentId = 0);

public sealed record AdoVote(int Vote);

public sealed record AdoPullUpdate(string Status, AdoCommitRef? LastMergeSourceCommit = null, AdoCompletionOptions? CompletionOptions = null);

public sealed record AdoCompletionOptions(string MergeStrategy);

// work items

public sealed record AdoWiql(string Query);

public sealed record AdoWiqlResult(List<AdoWorkItemRef>? WorkItems);

public sealed record AdoWorkItemRef(int Id);

public sealed record AdoWorkItem(int Id, Dictionary<string, JsonElement>? Fields = null);

public sealed record AdoWorkItemComments(List<AdoWorkItemComment>? Comments);

public sealed record AdoWorkItemComment(string? Text, AdoIdentityRef? CreatedBy = null, DateTime CreatedDate = default);

public sealed record AdoNewWorkItemComment(string Text);

/// <summary>One JSON Patch operation - how work item fields change.</summary>
public sealed record AdoPatchOperation(string Op, string Path, string Value);

// builds

public sealed record AdoBuildDefinition(int Id, string? Name = null);

public sealed record AdoLink(string Href);

public sealed record AdoBuildLinks(AdoLink? Web);

public sealed record AdoBuild(
    int Id,
    string? BuildNumber = null,
    string? Status = null,
    string? Result = null,
    AdoBuildDefinition? Definition = null,
    string? SourceBranch = null,
    string? Reason = null,
    AdoIdentityRef? RequestedFor = null,
    DateTime? QueueTime = null,
    DateTime? StartTime = null,
    DateTime? FinishTime = null,
    [property: JsonPropertyName("_links")] AdoBuildLinks? Links = null);

public sealed record AdoQueueBuild(AdoDefinitionId Definition, string? SourceBranch);

public sealed record AdoDefinitionId(int Id);

public sealed record AdoBuildUpdate(string Status);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AdoError))]
[JsonSerializable(typeof(AdoConnectionData))]
[JsonSerializable(typeof(AdoProject))]
[JsonSerializable(typeof(AdoList<AdoProject>))]
[JsonSerializable(typeof(AdoRepo))]
[JsonSerializable(typeof(AdoList<AdoRepo>))]
[JsonSerializable(typeof(AdoList<AdoRef>))]
[JsonSerializable(typeof(AdoCommit))]
[JsonSerializable(typeof(AdoList<AdoItem>))]
[JsonSerializable(typeof(AdoBlob))]
[JsonSerializable(typeof(AdoList<AdoRefUpdateResult>))]
[JsonSerializable(typeof(AdoPush))]
[JsonSerializable(typeof(List<AdoRefUpdate>))]
[JsonSerializable(typeof(AdoNewRepo))]
[JsonSerializable(typeof(AdoRepoRename))]
[JsonSerializable(typeof(AdoPullRequest))]
[JsonSerializable(typeof(AdoList<AdoPullRequest>))]
[JsonSerializable(typeof(AdoList<AdoThread>))]
[JsonSerializable(typeof(AdoList<AdoIteration>))]
[JsonSerializable(typeof(AdoIterationChanges))]
[JsonSerializable(typeof(AdoList<AdoStatus>))]
[JsonSerializable(typeof(AdoNewThread))]
[JsonSerializable(typeof(AdoThread))]
[JsonSerializable(typeof(AdoVote))]
[JsonSerializable(typeof(AdoPullUpdate))]
[JsonSerializable(typeof(AdoWiql))]
[JsonSerializable(typeof(AdoWiqlResult))]
[JsonSerializable(typeof(AdoWorkItem))]
[JsonSerializable(typeof(AdoList<AdoWorkItem>))]
[JsonSerializable(typeof(AdoWorkItemComments))]
[JsonSerializable(typeof(AdoWorkItemComment))]
[JsonSerializable(typeof(AdoNewWorkItemComment))]
[JsonSerializable(typeof(List<AdoPatchOperation>))]
[JsonSerializable(typeof(AdoBuild))]
[JsonSerializable(typeof(AdoList<AdoBuild>))]
[JsonSerializable(typeof(AdoQueueBuild))]
[JsonSerializable(typeof(AdoBuildUpdate))]
[JsonSerializable(typeof(JsonElement))]
public partial class AzureDevOpsJsonContext : JsonSerializerContext;

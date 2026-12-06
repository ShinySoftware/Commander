using System.Text.Json.Serialization;

namespace ShinyCommander.Core.Forges.GitLab;

// The slices of GitLab's REST (v4) payloads the app reads - property names follow the API (snake_case via the context).

public sealed record GitLabUser(long Id, string Username, string? Name = null, string? AvatarUrl = null, string? WebUrl = null);

/// <summary>A user's own namespace (<see cref="Kind"/> "user") or a group / subgroup ("group").</summary>
public sealed record GitLabNamespace(long Id, string Name, string Path, string Kind, string FullPath);

public sealed record GitLabProject(
    long Id,
    string Name,
    string Path,
    string PathWithNamespace,
    string? DefaultBranch = null,
    DateTime? LastActivityAt = null,
    string? WebUrl = null,
    string? Description = null,
    string? Visibility = null,
    bool Archived = false,
    GitLabForkedFrom? ForkedFromProject = null);

public sealed record GitLabForkedFrom(long Id);

public sealed record GitLabCommit(string Id, DateTime? CommittedDate = null, string? Title = null);

public sealed record GitLabBranch(string Name, GitLabCommit? Commit, bool Default = false, bool Protected = false);

/// <summary>A tree entry: <see cref="Type"/> "blob", "tree" or "commit" (a submodule).</summary>
public sealed record GitLabTreeEntry(string Id, string Name, string Type, string Path, string Mode);

/// <summary>The commit the commits API made.</summary>
public sealed record GitLabCommitResult(string Id);

// review side

/// <summary>"group/sub/project!12" - how list results name their project.</summary>
public sealed record GitLabReferences(string? Full);

public sealed record GitLabPipelineRef(long Id, string? Status = null, string? WebUrl = null);

public sealed record GitLabMergeRequest(
    long Id,
    long Iid,
    string Title,
    string State,
    GitLabUser Author,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    string WebUrl,
    string SourceBranch,
    string TargetBranch,
    string? Description = null,
    bool Draft = false,
    bool WorkInProgress = false,
    int UserNotesCount = 0,
    GitLabReferences? References = null,
    GitLabPipelineRef? HeadPipeline = null);

public sealed record GitLabIssue(
    long Id,
    long Iid,
    string Title,
    string State,
    GitLabUser Author,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    string WebUrl,
    string? Description = null,
    int UserNotesCount = 0,
    GitLabReferences? References = null);

public sealed record GitLabNote(long Id, string? Body, GitLabUser Author, DateTime CreatedAt, bool System = false);

/// <summary>A merge request's file change; <see cref="Diff"/> is the unified diff from its first "@@" hunk.</summary>
public sealed record GitLabDiff(string OldPath, string NewPath, string? Diff = null, bool NewFile = false, bool RenamedFile = false, bool DeletedFile = false);

/// <summary>The older (pre-15.7) way to read a merge request's diffs.</summary>
public sealed record GitLabChanges(List<GitLabDiff> Changes);

public sealed record GitLabTodoProject(string PathWithNamespace);

/// <summary>What a to-do points at - the issue or merge request itself, as far as the app reads it.</summary>
public sealed record GitLabTodoTarget(
    long? Iid = null,
    string? Title = null,
    string? State = null,
    GitLabUser? Author = null,
    DateTime? UpdatedAt = null,
    string? WebUrl = null,
    int UserNotesCount = 0);

public sealed record GitLabTodo(
    long Id,
    string ActionName,
    string TargetType,
    string State,
    DateTime CreatedAt,
    GitLabTodoProject? Project = null,
    GitLabUser? Author = null,
    GitLabTodoTarget? Target = null,
    string? TargetUrl = null,
    string? Body = null,
    DateTime? UpdatedAt = null);

public sealed record GitLabPipeline(
    long Id,
    string Status,
    long? Iid = null,
    string? Ref = null,
    string? Sha = null,
    string? Source = null,
    string? Name = null,
    DateTime? CreatedAt = null,
    DateTime? UpdatedAt = null,
    string? WebUrl = null,
    GitLabUser? User = null);

public sealed record GitLabJob(long Id, string Name, string Status, string? Stage = null, string? WebUrl = null);

// requests

/// <summary>One change in a commit: "create", "update", "delete" or "move" (a move without content keeps the file's).</summary>
public sealed record GitLabCommitAction(string Action, string FilePath, string? PreviousPath = null, string? Content = null, string? Encoding = null);

public sealed record GitLabNewCommit(string Branch, string CommitMessage, List<GitLabCommitAction> Actions);

public sealed record GitLabNewProject(string Name, string Path, long NamespaceId, string Visibility = "private", bool InitializeWithReadme = true);

public sealed record GitLabProjectRename(string Name, string Path);

public sealed record GitLabNewNote(string Body);

/// <summary>Merge options: <see cref="Squash"/> null leaves the project's setting alone.</summary>
public sealed record GitLabMergeOptions(bool? Squash = null);

/// <summary>"close" or "reopen".</summary>
public sealed record GitLabStateEvent(string StateEvent);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(GitLabUser))]
[JsonSerializable(typeof(GitLabNamespace))]
[JsonSerializable(typeof(List<GitLabNamespace>))]
[JsonSerializable(typeof(GitLabProject))]
[JsonSerializable(typeof(List<GitLabProject>))]
[JsonSerializable(typeof(GitLabBranch))]
[JsonSerializable(typeof(List<GitLabBranch>))]
[JsonSerializable(typeof(List<GitLabTreeEntry>))]
[JsonSerializable(typeof(GitLabCommitResult))]
[JsonSerializable(typeof(GitLabMergeRequest))]
[JsonSerializable(typeof(List<GitLabMergeRequest>))]
[JsonSerializable(typeof(GitLabIssue))]
[JsonSerializable(typeof(List<GitLabIssue>))]
[JsonSerializable(typeof(List<GitLabNote>))]
[JsonSerializable(typeof(List<GitLabDiff>))]
[JsonSerializable(typeof(GitLabChanges))]
[JsonSerializable(typeof(List<GitLabTodo>))]
[JsonSerializable(typeof(List<GitLabPipeline>))]
[JsonSerializable(typeof(List<GitLabJob>))]
[JsonSerializable(typeof(GitLabNewCommit))]
[JsonSerializable(typeof(GitLabNewProject))]
[JsonSerializable(typeof(GitLabProjectRename))]
[JsonSerializable(typeof(GitLabNewNote))]
[JsonSerializable(typeof(GitLabMergeOptions))]
[JsonSerializable(typeof(GitLabStateEvent))]
public partial class GitLabJsonContext : JsonSerializerContext;

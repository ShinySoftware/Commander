using ShinyCommander.Core.GitHub;

namespace ShinyCommander.Core.Forges.AzureDevOps;

public enum AzureDevOpsLevel
{
    /// <summary>"/" - the organisation's projects.</summary>
    Root,
    /// <summary>"/project" - its git repositories.</summary>
    Project,
    /// <summary>"/project/repo" - the repository's branches.</summary>
    Repo,
    /// <summary>"/project/repo/branch" - the top of the branch's files.</summary>
    Branch,
    /// <summary>"/project/repo/branch/dir/file" - something inside the branch.</summary>
    Tree
}

/// <summary>
/// Where an inner path of an <c>ado://</c> connection points: <c>/project/repo/branch/path/in/repo</c>. Branch names
/// show with "∕" for "/" the way GitHub's do (<see cref="GitHubPath.EncodeBranch"/>).
/// </summary>
public readonly record struct AzureDevOpsPath(string Project, string Repo, string Branch, string File)
{
    public AzureDevOpsLevel Level => this.Project.Length == 0 ? AzureDevOpsLevel.Root
        : this.Repo.Length == 0 ? AzureDevOpsLevel.Project
        : this.Branch.Length == 0 ? AzureDevOpsLevel.Repo
        : this.File.Length == 0 ? AzureDevOpsLevel.Branch
        : AzureDevOpsLevel.Tree;

    /// <summary>"project/repo" - how the forge names the repository.</summary>
    public string RepoName => $"{this.Project}/{this.Repo}";

    /// <summary>The repository's API path: "{project}/_apis/git/repositories/{repo}".</summary>
    public string RepoApi => $"{AzureDevOpsClient.Segment(this.Project)}/_apis/git/repositories/{AzureDevOpsClient.Segment(this.Repo)}";

    /// <summary>The file as the API writes it: "/src/a.cs".</summary>
    public string ServerPath => "/" + this.File;

    /// <summary>"refs/heads/branch".</summary>
    public string RefName => "refs/heads/" + this.Branch;

    public static AzureDevOpsPath Parse(string inner)
    {
        var parts = inner.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string Part(int i) => parts.Length > i ? parts[i] : String.Empty;
        return new AzureDevOpsPath(Part(0), Part(1), GitHubPath.DecodeBranch(Part(2)), String.Join('/', parts.Skip(3)));
    }

    public bool SameBranch(AzureDevOpsPath other)
        => String.Equals(this.Project, other.Project, StringComparison.OrdinalIgnoreCase)
        && String.Equals(this.Repo, other.Repo, StringComparison.OrdinalIgnoreCase)
        && this.Branch == other.Branch;
}

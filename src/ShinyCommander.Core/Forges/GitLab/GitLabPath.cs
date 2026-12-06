using ShinyCommander.Core.GitHub;

namespace ShinyCommander.Core.Forges.GitLab;

public enum GitLabLevel
{
    /// <summary>"/" - your namespace and your groups.</summary>
    Root,
    /// <summary>"/group∕sub" - a namespace's projects.</summary>
    Namespace,
    /// <summary>"/group∕sub/project" - the project's branches.</summary>
    Project,
    /// <summary>"/group∕sub/project/branch" - the top of the branch's files.</summary>
    Branch,
    /// <summary>"/group∕sub/project/branch/dir/file" - something inside the branch.</summary>
    Tree
}

/// <summary>
/// Where an inner path of a <c>gl://</c> connection points: <c>/namespace/project/branch/path/in/repo</c>. Nested
/// groups and branch names hold "/" but a path segment can't, so both show with "∕" (U+2215) in its place, the way
/// GitHub's branches do (<see cref="GitHubPath.EncodeBranch"/>).
/// </summary>
public readonly record struct GitLabPath(string Namespace, string Project, string Branch, string File)
{
    public GitLabLevel Level => this.Namespace.Length == 0 ? GitLabLevel.Root
        : this.Project.Length == 0 ? GitLabLevel.Namespace
        : this.Branch.Length == 0 ? GitLabLevel.Project
        : this.File.Length == 0 ? GitLabLevel.Branch
        : GitLabLevel.Tree;

    /// <summary>"group/sub/project".</summary>
    public string FullPath => this.Namespace + "/" + this.Project;

    /// <summary>The project as the API takes it in a URL ("group%2Fsub%2Fproject").</summary>
    public string ProjectId => GitLabClient.Id(this.FullPath);

    /// <summary>The namespace as the API takes it in a URL.</summary>
    public string NamespaceId => GitLabClient.Id(this.Namespace);

    /// <summary>The branch escaped whole, for a URL segment or a query value.</summary>
    public string BranchId => Uri.EscapeDataString(this.Branch);

    /// <summary>The file path escaped whole - the files API wants its "/"s as %2F.</summary>
    public string FileId => Uri.EscapeDataString(this.File);

    public static GitLabPath Parse(string inner)
    {
        var parts = inner.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string Part(int i) => parts.Length > i ? parts[i] : String.Empty;
        return new GitLabPath(GitHubPath.DecodeBranch(Part(0)), Part(1), GitHubPath.DecodeBranch(Part(2)), String.Join('/', parts.Skip(3)));
    }

    public bool SameBranch(GitLabPath other) => this.SameProject(other) && this.Branch == other.Branch;

    public bool SameProject(GitLabPath other)
        => String.Equals(this.Namespace, other.Namespace, StringComparison.OrdinalIgnoreCase)
        && String.Equals(this.Project, other.Project, StringComparison.OrdinalIgnoreCase);
}

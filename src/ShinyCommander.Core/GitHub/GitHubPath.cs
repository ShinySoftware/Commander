namespace ShinyCommander.Core.GitHub;

public enum GitHubLevel
{
    /// <summary>"/" - the signed-in account and its organisations.</summary>
    Root,
    /// <summary>"/owner" - an account's repositories.</summary>
    Owner,
    /// <summary>"/owner/repo" - the repository's branches.</summary>
    Repo,
    /// <summary>"/owner/repo/branch" - the top of the branch's files.</summary>
    Branch,
    /// <summary>"/owner/repo/branch/dir/file" - something inside the branch.</summary>
    Tree
}

/// <summary>
/// Where an inner path of a <c>gh://</c> connection points: <c>/owner/repo/branch/path/in/repo</c>. Branch names
/// can hold "/" ("feature/login") but a path segment can't, so a branch shows with "∕" (U+2215, division slash) in
/// its place - it looks the same and goes back exactly.
/// </summary>
public readonly record struct GitHubPath(string Owner, string Repo, string Branch, string File)
{
    public const char BranchSlash = '∕';

    public GitHubLevel Level => this.Owner.Length == 0 ? GitHubLevel.Root
        : this.Repo.Length == 0 ? GitHubLevel.Owner
        : this.Branch.Length == 0 ? GitHubLevel.Repo
        : this.File.Length == 0 ? GitHubLevel.Branch
        : GitHubLevel.Tree;

    /// <summary>"owner/repo" - how the API names the repository.</summary>
    public string RepoPath => $"{Uri.EscapeDataString(this.Owner)}/{Uri.EscapeDataString(this.Repo)}";

    /// <summary>The branch, escaped for a URL but with its slashes kept ("refs/heads/feature/x" style).</summary>
    public string BranchUrl => EscapePath(this.Branch);

    /// <summary>The file path, escaped segment by segment.</summary>
    public string FileUrl => EscapePath(this.File);

    public static GitHubPath Parse(string inner)
    {
        var parts = inner.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string Part(int i) => parts.Length > i ? parts[i] : String.Empty;
        return new GitHubPath(Part(0), Part(1), DecodeBranch(Part(2)), String.Join('/', parts.Skip(3)));
    }

    /// <summary>A branch name as one path segment.</summary>
    public static string EncodeBranch(string branch) => branch.Replace('/', BranchSlash);

    public static string DecodeBranch(string segment) => segment.Replace(BranchSlash, '/');

    public static string EscapePath(string path) => String.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    public bool SameBranch(GitHubPath other)
        => String.Equals(this.Owner, other.Owner, StringComparison.OrdinalIgnoreCase)
        && String.Equals(this.Repo, other.Repo, StringComparison.OrdinalIgnoreCase)
        && this.Branch == other.Branch;
}

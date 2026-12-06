using ShinyCommander.Core.Git;
using ShinyCommander.Core.GitHub;

namespace ShinyCommander.Services;

/// <summary>
/// A GitHub repository something in a panel belongs to: a <c>gh://</c> path, or a local work tree whose origin is on
/// GitHub. <see cref="Connection"/> is the saved account for its server, when there is one.
/// </summary>
public sealed record GitHubTarget(RemoteConnection? Connection, string Host, string Repo, string? Branch, string? File)
{
    /// <summary>The page on the website: the repository, or the file / folder on its branch.</summary>
    public Uri WebUrl => this.Branch == null
        ? GitHubClient.WebUrl(this.Host, this.Repo)
        : GitHubClient.WebUrl(this.Host, $"{this.Repo}/tree/{GitHubPath.EscapePath(this.Branch)}/{GitHubPath.EscapePath(this.File ?? String.Empty)}".TrimEnd('/'));

    /// <summary>What <c>git clone</c> takes.</summary>
    public string CloneUrl => $"https://{this.Host}/{this.Repo}.git";
}

/// <summary>The saved GitHub accounts (connections), signed-in clients for them, and which repo a path is in.</summary>
[Singleton]
public sealed class GitHubAccounts(RemoteConnections connections)
{
    public IReadOnlyList<RemoteConnection> All => connections.All.Where(x => x.IsGitHub).ToList();

    /// <summary>The saved account for a server ("github.com" or an Enterprise host).</summary>
    public RemoteConnection? ForHost(string host)
    {
        var h = GitHubClient.NormalizeHost(host);
        return this.All.FirstOrDefault(x => GitHubClient.NormalizeHost(x.Host) == h);
    }

    /// <summary>A signed-in session for the account - asking to sign in (device flow) when it has no working token.</summary>
    public async Task<GitHubFileSystem> OpenAsync(RemoteConnection connection, CancellationToken ct = default)
        => (GitHubFileSystem)await connections.Sessions.ConnectAsync(connection, interactive: true, ct);

    /// <summary>The saved token, for git to clone a private repository with. Null when none is saved.</summary>
    public string? Token(RemoteConnection connection) => connections.Sessions.Secrets.Get(connection.Id);

    /// <summary>
    /// The repository <paramref name="path"/> is in - a <c>gh://</c> path at or below a repository, or a local file or
    /// folder in a work tree with a GitHub origin. Null for anything else.
    /// </summary>
    public async Task<GitHubTarget?> ResolveAsync(string path, CancellationToken ct = default)
    {
        if (RemotePath.IsRemote(path))
        {
            var connection = connections.Sessions.Find(path);
            if (connection is not { IsGitHub: true })
                return null;

            var at = GitHubPath.Parse(RemotePath.Split(path).Inner);
            if (at.Level < GitHubLevel.Repo)
                return null;
            var branch = at.Level == GitHubLevel.Repo || at.Branch == GitHubFileSystem.ReleasesFolder ? null : at.Branch;
            return new GitHubTarget(connection, GitHubClient.NormalizeHost(connection.Host), $"{at.Owner}/{at.Repo}", branch, branch == null ? null : at.File);
        }

        var root = GitRepository.FindRoot(File.Exists(path) ? System.IO.Path.GetDirectoryName(path) : path);
        if (root == null || !GitCli.IsAvailable)
            return null;

        var remote = GitRepository.ParseGitHubRemote(await GitRepository.GetRemoteUrlAsync(root, ct: ct));
        if (remote == null)
            return null;

        var head = await GitCli.RunAsync(root, ["rev-parse", "--abbrev-ref", "HEAD"], ct);
        var branchName = head.Ok && head.Output.Trim() is { Length: > 0 } b && b != "HEAD" ? b : null;
        return new GitHubTarget(this.ForHost(remote.Host), remote.Host, remote.FullName, branchName, branchName == null ? null : GitRepository.Relative(root, path));
    }
}

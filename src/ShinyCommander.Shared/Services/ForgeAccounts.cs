using ShinyCommander.Core.Forges;
using ShinyCommander.Core.Git;

namespace ShinyCommander.Services;

/// <summary>
/// A repository something in a panel belongs to: a forge path (<c>gh://</c>, <c>gl://</c>, <c>gitea://</c>,
/// <c>ado://</c>), or a local work tree whose origin is on one. <see cref="Connection"/> is the saved account for its
/// server - null when there's none (then only <see cref="RemoteUrl"/> is known).
/// </summary>
public sealed record ForgeTarget(RemoteConnection? Connection, string? Repo, string? Branch, string? File, string? RemoteUrl = null);

/// <summary>The saved forge accounts (connections), signed-in sessions for them, and which repository a path is in.</summary>
[Singleton]
public sealed class ForgeAccounts(RemoteConnections connections)
{
    public IReadOnlyList<RemoteConnection> All => connections.All.Where(x => x.IsForge).ToList();

    public IForgeProvider? Provider(RemoteConnection connection) => connections.Sessions.ProviderFor(connection.Protocol) as IForgeProvider;

    /// <summary>A signed-in session's review side - asking to sign in when the account has no working token.</summary>
    public async Task<IForgeService> OpenAsync(RemoteConnection connection, CancellationToken ct = default)
    {
        var fs = await connections.Sessions.ConnectAsync(connection, interactive: true, ct);
        return (fs as IForgeSession)?.Forge ?? throw new NotSupportedException($"{connection.Name} isn't a code hosting account");
    }

    /// <summary>The panel path of a repository, branch or file on the account: <c>gh://me/owner/repo/branch/src/a.cs</c>.</summary>
    public string? PathFor(RemoteConnection connection, ForgeLocation at)
        => this.Provider(connection) is { } provider ? RemotePath.Normalize(connection.Root + provider.PathOf(at)) : null;

    /// <summary>The Authorization header git clones with for this account, or null without a saved token.</summary>
    public string? GitAuthorization(RemoteConnection connection)
        => connections.Sessions.Secrets.Get(connection.Id) is { Length: > 0 } token ? this.Provider(connection)?.GitAuthorization(connection, token) : null;

    /// <summary>The saved account a git remote URL is on, and the repository it names there.</summary>
    public (RemoteConnection Connection, string Repo)? ForRemote(string url)
    {
        foreach (var connection in this.All)
        {
            var repo = this.Provider(connection)?.RepoFromRemote(connection, url);
            if (repo != null)
                return (connection, repo);
        }
        return null;
    }

    /// <summary>
    /// The repository <paramref name="path"/> is in - a forge path at or below a repository, or a local file or
    /// folder in a work tree with an origin. Null for anything else.
    /// </summary>
    public async Task<ForgeTarget?> ResolveAsync(string path, CancellationToken ct = default)
    {
        if (RemotePath.IsRemote(path))
        {
            var connection = connections.Sessions.Find(path);
            if (connection is not { IsForge: true } || this.Provider(connection) is not { } provider)
                return null;

            var at = provider.Locate(RemotePath.Split(path).Inner);
            return at == null ? null : new ForgeTarget(connection, at.Repo, at.Branch, at.File);
        }

        var root = GitRepository.FindRoot(File.Exists(path) ? System.IO.Path.GetDirectoryName(path) : path);
        if (root == null || !GitCli.IsAvailable)
            return null;

        var url = await GitRepository.GetRemoteUrlAsync(root, ct: ct);
        if (url == null)
            return null;

        var head = await GitCli.RunAsync(root, ["rev-parse", "--abbrev-ref", "HEAD"], ct);
        var branch = head.Ok && head.Output.Trim() is { Length: > 0 } b && b != "HEAD" ? b : null;
        var file = branch == null ? null : GitRepository.Relative(root, path);
        return this.ForRemote(url) is { } known
            ? new ForgeTarget(known.Connection, known.Repo, branch, file, url)
            : new ForgeTarget(null, null, branch, file, url);
    }

    /// <summary>
    /// The web page for a target: the forge's own URL for its repository / branch / file when an account knows it,
    /// else the remote URL turned into https (right for GitHub, GitLab and Gitea style servers).
    /// </summary>
    public async Task<Uri?> WebUrlAsync(ForgeTarget target, CancellationToken ct = default)
    {
        if (target is { Connection: { } connection, Repo: { } repo })
        {
            var forge = await this.OpenAsync(connection, ct);
            return forge.WebUrl(repo, target.Branch, target.File);
        }

        var remote = GitRemoteUrl.Parse(target.RemoteUrl);
        return remote == null ? null : new Uri($"https://{remote.Host}/{String.Join('/', remote.Segments)}");
    }
}

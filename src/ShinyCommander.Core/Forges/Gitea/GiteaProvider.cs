using ShinyCommander.Core.GitHub;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Forges.Gitea;

/// <summary>
/// A Gitea (or Forgejo) server's accounts, repositories and branches as folders:
/// <c>gitea://me@git.example.com/owner/repo/branch/src/app.cs</c> - the same layout as GitHub's. Needs Gitea 1.21 or
/// newer (Forgejo 1.21+): every change is one commit through the ChangeFiles API.
/// </summary>
public sealed class GiteaProvider(HttpMessageHandler? handler = null) : IForgeProvider
{
    public IReadOnlyList<RemoteProtocol> Protocols { get; } = [RemoteProtocol.Gitea];

    public ForgeKind Kind => ForgeKind.Gitea;

    public async Task<string> WhoAmIAsync(RemoteConnection connection, string token, CancellationToken ct = default)
    {
        using var client = new GiteaClient(token, connection.Host, handler);
        return (await client.GetUserAsync(ct).ConfigureAwait(false)).Login;
    }

    public ForgeLocation? Locate(string innerPath)
    {
        var at = GitHubPath.Parse(innerPath);
        if (at.Level < GitHubLevel.Repo)
            return null;
        var branch = at.Level == GitHubLevel.Repo || at.Branch == GiteaFileSystem.ReleasesFolder ? null : at.Branch;
        return new ForgeLocation($"{at.Owner}/{at.Repo}", branch, branch == null ? null : at.File);
    }

    public string PathOf(ForgeLocation at) => ForgePaths.OwnerRepo(at);

    /// <summary>
    /// Matched on the host name alone: ssh remotes usually go to another port than the web server. A server under a
    /// sub-path ("host/git") has that path in front of owner/repo in its https remotes.
    /// </summary>
    public string? RepoFromRemote(RemoteConnection connection, string remoteUrl)
    {
        var url = GitRemoteUrl.Parse(remoteUrl);
        var server = ForgeHosts.Normalize(ForgeKind.Gitea, connection.Host);
        if (url == null || server.Length == 0)
            return null;

        if (server.StartsWith("http://", StringComparison.Ordinal))
            server = server["http://".Length..];
        var slash = server.IndexOf('/');
        var authority = slash < 0 ? server : server[..slash];
        string[] prefix = slash < 0 ? [] : server[(slash + 1)..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        var colon = authority.IndexOf(':');
        var hostName = colon < 0 ? authority : authority[..colon];
        if (url.Host != hostName)
            return null;

        var segments = url.Segments;
        var underPrefix = prefix.Length > 0
            && segments.Count == prefix.Length + 2
            && segments.Take(prefix.Length).SequenceEqual(prefix, StringComparer.OrdinalIgnoreCase);
        if (underPrefix)
            return $"{segments[^2]}/{segments[^1]}";
        return segments.Count == 2 ? $"{segments[0]}/{segments[1]}" : null;
    }

    public string GitAuthorization(RemoteConnection connection, string token) => GitRemoteUrl.Basic(connection.UserName, token);

    public async Task<IRemoteFileSystem> ConnectAsync(RemoteConnection connection, string? secret, CancellationToken ct = default)
    {
        if (String.IsNullOrWhiteSpace(secret))
            throw new RemoteAuthenticationException("Paste a Gitea access token first");

        var client = new GiteaClient(secret, connection.Host, handler);
        try
        {
            var user = await client.GetUserAsync(ct).ConfigureAwait(false);
            return new GiteaFileSystem(client, user.Login);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}

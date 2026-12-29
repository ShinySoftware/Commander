using ShinyCommander.Core.Remote;
using ShinyCommander.Core.GitHub;

namespace ShinyCommander.Core.Forges.GitLab;

/// <summary>
/// GitLab namespaces, projects and branches as folders: <c>gl://me/group∕sub/project/main/src/app.cs</c>, signed in
/// with a personal access token (the "api" scope). See <see cref="GitLabFileSystem"/>.
/// </summary>
public sealed class GitLabProvider(HttpMessageHandler? handler = null) : IForgeProvider
{
    public IReadOnlyList<RemoteProtocol> Protocols { get; } = [RemoteProtocol.GitLab];

    public ForgeKind Kind => ForgeKind.GitLab;

    public async Task<string> WhoAmIAsync(RemoteConnection connection, string token, CancellationToken ct = default)
    {
        using var client = new GitLabClient(token, connection.Host, handler);
        return (await client.GetUserAsync(ct).ConfigureAwait(false)).Username;
    }

    public ForgeLocation? Locate(string innerPath)
    {
        var at = GitLabPath.Parse(innerPath);
        if (at.Level < GitLabLevel.Project)
            return null;
        var branch = at.Level == GitLabLevel.Project ? null : at.Branch;
        return new ForgeLocation(at.FullPath, branch, branch == null ? null : at.File);
    }

    // "group/sub/project": the groups are one segment, with "∕" for their slashes
    public string PathOf(ForgeLocation at)
    {
        var slash = at.Repo.LastIndexOf('/');
        var ns = slash < 0 ? at.Repo : at.Repo[..slash];
        var project = slash < 0 ? String.Empty : at.Repo[(slash + 1)..];
        return ForgePaths.Join(GitHubPath.EncodeBranch(ns), project, at);
    }

    public string? RepoFromRemote(RemoteConnection connection, string remoteUrl)
    {
        var url = GitRemoteUrl.Parse(remoteUrl);
        if (url == null || url.Segments.Count < 2)
            return null;

        // the remote's host comes without scheme or port - compare like with like
        var host = ForgeHosts.Normalize(ForgeKind.GitLab, connection.Host);
        if (host.StartsWith("http://", StringComparison.Ordinal))
            host = host["http://".Length..];
        var port = host.IndexOf(':');
        if (port >= 0)
            host = host[..port];
        return url.Host == host ? String.Join('/', url.Segments) : null;
    }

    /// <summary>GitLab takes a personal access token as the password for any user name; "oauth2" is the convention.</summary>
    public string GitAuthorization(RemoteConnection connection, string token) => GitRemoteUrl.Basic("oauth2", token);

    public async Task<IRemoteFileSystem> ConnectAsync(RemoteConnection connection, string? secret, CancellationToken ct = default)
    {
        if (String.IsNullOrWhiteSpace(secret))
            throw new RemoteAuthenticationException("Add a GitLab personal access token first");

        var client = new GitLabClient(secret, connection.Host, handler);
        try
        {
            var user = await client.GetUserAsync(ct).ConfigureAwait(false);
            return new GitLabFileSystem(client, user.Username);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}

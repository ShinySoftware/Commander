using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Forges.AzureDevOps;

/// <summary>
/// Azure DevOps projects, repositories and branches as folders: <c>ado://me@org/Project/repo/main/src/app.cs</c>, on
/// dev.azure.com or an Azure DevOps Server collection, signed in with a personal access token.
/// </summary>
public sealed class AzureDevOpsProvider(HttpMessageHandler? handler = null) : IForgeProvider
{
    public IReadOnlyList<RemoteProtocol> Protocols { get; } = [RemoteProtocol.AzureDevOps];

    public ForgeKind Kind => ForgeKind.AzureDevOps;

    public async Task<string> WhoAmIAsync(RemoteConnection connection, string token, CancellationToken ct = default)
    {
        using var client = new AzureDevOpsClient(token, connection.Host, handler);
        var data = await client.GetConnectionDataAsync(ct).ConfigureAwait(false);
        return LoginOf(data.AuthenticatedUser);
    }

    /// <summary>The account's email / UPN when the server shares it, else its display name.</summary>
    internal static string LoginOf(AdoIdentity user)
    {
        var account = user.Properties != null && user.Properties.TryGetValue("Account", out var a)
            && a.ValueKind == System.Text.Json.JsonValueKind.Object
            && a.TryGetProperty("$value", out var v)
            && v.ValueKind == System.Text.Json.JsonValueKind.String
                ? v.GetString()
                : null;
        return String.IsNullOrWhiteSpace(account) ? user.ProviderDisplayName ?? String.Empty : account;
    }

    public ForgeLocation? Locate(string innerPath)
    {
        var at = AzureDevOpsPath.Parse(innerPath);
        if (at.Level < AzureDevOpsLevel.Repo)
            return null;
        var branch = at.Level == AzureDevOpsLevel.Repo ? null : at.Branch;
        return new ForgeLocation(at.RepoName, branch, branch == null ? null : at.File);
    }

    // "project/repo" - the same two levels as GitHub's owner and repository
    public string PathOf(ForgeLocation at) => ForgePaths.OwnerRepo(at);

    /// <summary>
    /// https://dev.azure.com/{org}/{project}/_git/{repo} (with or without "{org}@"), git@ssh.dev.azure.com:v3/{org}/{project}/{repo},
    /// https://{org}.visualstudio.com/[DefaultCollection/]{project}/_git/{repo}, or a Server's https://host/{collection}/{project}/_git/{repo} -
    /// when it's this connection's organisation or collection.
    /// </summary>
    public string? RepoFromRemote(RemoteConnection connection, string remoteUrl)
    {
        var url = GitRemoteUrl.Parse(remoteUrl);
        var found = url == null ? null : Split(url);
        if (found == null)
            return null;

        var (server, project, repo) = found.Value;
        return String.Equals(server, ServerKey(ForgeHosts.Normalize(ForgeKind.AzureDevOps, connection.Host)), StringComparison.OrdinalIgnoreCase)
            ? $"{project}/{repo}"
            : null;
    }

    /// <summary>The server ("dev.azure.com/org" or "host/collection"), project and repository a remote names.</summary>
    static (string Server, string Project, string Repo)? Split(GitRemoteUrl url)
    {
        var seg = url.Segments.Select(Uri.UnescapeDataString).ToList();
        if (url.Host is "ssh.dev.azure.com" or "vs-ssh.visualstudio.com")
            return seg is ["v3", var org, var p, var r] ? ("dev.azure.com/" + org, p, r) : null;

        var git = seg.IndexOf("_git");
        if (git < 1 || git != seg.Count - 2)
            return null;

        var project = seg[git - 1];
        var repo = seg[git + 1];
        var prefix = seg.Take(git - 1).ToList();
        if (url.Host == "dev.azure.com")
            return prefix.Count == 1 ? ("dev.azure.com/" + prefix[0], project, repo) : null;

        if (url.Host.EndsWith(".visualstudio.com", StringComparison.Ordinal))
        {
            var collectionOk = prefix.Count == 0 || (prefix.Count == 1 && String.Equals(prefix[0], "DefaultCollection", StringComparison.OrdinalIgnoreCase));
            return collectionOk ? ("dev.azure.com/" + url.Host[..url.Host.IndexOf('.')], project, repo) : null;
        }

        return prefix.Count == 0 ? null : (url.Host + "/" + String.Join('/', prefix), project, repo);
    }

    /// <summary>A normalized host without "http://" or a port - remote URLs carry neither reliably.</summary>
    static string ServerKey(string normalized)
    {
        var h = normalized.StartsWith("http://", StringComparison.Ordinal) ? normalized["http://".Length..] : normalized;
        var slash = h.IndexOf('/');
        var authority = slash < 0 ? h : h[..slash];
        var port = authority.IndexOf(':');
        return port < 0 ? h : authority[..port] + (slash < 0 ? String.Empty : h[slash..]);
    }

    public string GitAuthorization(RemoteConnection connection, string token) => GitRemoteUrl.Basic("pat", token);

    public async Task<IRemoteFileSystem> ConnectAsync(RemoteConnection connection, string? secret, CancellationToken ct = default)
    {
        if (String.IsNullOrWhiteSpace(secret))
            throw new RemoteAuthenticationException("Azure DevOps needs a personal access token");

        var client = new AzureDevOpsClient(secret, connection.Host, handler);
        try
        {
            var data = await client.GetConnectionDataAsync(ct).ConfigureAwait(false);
            return new AzureDevOpsFileSystem(client, LoginOf(data.AuthenticatedUser), data.AuthenticatedUser.Id);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}

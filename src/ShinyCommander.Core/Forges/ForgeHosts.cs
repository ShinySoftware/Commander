using ShinyCommander.Core.GitHub;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Forges;

/// <summary>
/// How each forge's connection names its server. <c>Host</c> in a <see cref="RemoteConnection"/> is what the user
/// typed; these turn it into one spelling, the API's base URL and the part of the panel path that names it.
/// </summary>
public static class ForgeHosts
{
    public static ForgeKind? KindOf(RemoteProtocol protocol) => protocol switch
    {
        RemoteProtocol.GitHub => ForgeKind.GitHub,
        RemoteProtocol.GitLab => ForgeKind.GitLab,
        RemoteProtocol.Gitea => ForgeKind.Gitea,
        RemoteProtocol.AzureDevOps => ForgeKind.AzureDevOps,
        _ => null
    };

    public static string Name(ForgeKind kind) => kind switch
    {
        ForgeKind.GitHub => "GitHub",
        ForgeKind.GitLab => "GitLab",
        ForgeKind.Gitea => "Gitea",
        _ => "Azure DevOps"
    };

    /// <summary>The server when none is typed - Gitea has none (it's always self-hosted).</summary>
    public static string? DefaultHost(ForgeKind kind) => kind switch
    {
        ForgeKind.GitHub => "github.com",
        ForgeKind.GitLab => "gitlab.com",
        _ => null
    };

    /// <summary>
    /// One spelling per server: lower case, no trailing slash, "https://" dropped (an explicit "http://" is kept -
    /// a Gitea on the local network often has no TLS). Azure DevOps: "dev.azure.com/org" for an organisation
    /// (typed as "org", its URL or the old org.visualstudio.com), else the Server's "host/collection".
    /// </summary>
    public static string Normalize(ForgeKind kind, string? host)
    {
        if (kind == ForgeKind.GitHub)
            return GitHubClient.NormalizeHost(host);

        var h = (host ?? String.Empty).Trim().TrimEnd('/');
        var http = h.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        var scheme = h.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
            h = h[(scheme + 3)..];
        h = h.ToLowerInvariant();

        if (kind == ForgeKind.AzureDevOps)
        {
            if (h.Length > 0 && !h.Contains('/') && !h.Contains('.'))
                return "dev.azure.com/" + h;
            if (h.EndsWith(".visualstudio.com", StringComparison.Ordinal) && !h.Contains('/'))
                return "dev.azure.com/" + h[..h.IndexOf('.')];
        }

        if (h.Length == 0)
            return DefaultHost(kind) ?? String.Empty;
        return http ? "http://" + h : h;
    }

    /// <summary>The server's web address: https unless the host says http.</summary>
    public static Uri WebBase(ForgeKind kind, string? host)
    {
        var h = Normalize(kind, host);
        return new Uri((h.StartsWith("http://", StringComparison.Ordinal) ? h : "https://" + h).TrimEnd('/') + "/");
    }

    public static bool IsDefault(ForgeKind kind, string normalizedHost) => normalizedHost == DefaultHost(kind);

    /// <summary>
    /// The authority of the connection's panel path: the login, plus "@server" unless it's the forge's own cloud.
    /// Azure DevOps names the organisation (or the Server collection) instead of a host.
    /// </summary>
    public static string Authority(ForgeKind kind, string? host, string login)
    {
        var user = login.Length == 0 ? Name(kind).ToLowerInvariant().Replace(" ", "") : Uri.EscapeDataString(login.ToLowerInvariant());
        var h = Normalize(kind, host);
        if (kind == ForgeKind.AzureDevOps)
        {
            var org = h.StartsWith("dev.azure.com/", StringComparison.Ordinal) ? h["dev.azure.com/".Length..] : RemoteConnection.Slug(h);
            return user + "@" + org;
        }
        if (IsDefault(kind, h))
            return user;
        var plain = h.StartsWith("http://", StringComparison.Ordinal) ? h["http://".Length..] : h;
        return user + "@" + plain.Replace('/', '-');
    }
}

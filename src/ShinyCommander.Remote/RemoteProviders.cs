using ShinyCommander.Core.Remote;

namespace ShinyCommander.Remote;

public static class RemoteProviders
{
    /// <summary>Every protocol this build can open.</summary>
    public static IEnumerable<IRemoteProvider> All() =>
    [
        new SftpProvider(),
        new FtpProvider(),
        new WebDavProvider(),
        new S3Provider(),
        new AzureBlobProvider(),
        new SmbProvider(),
        new ShinyCommander.Core.GitHub.GitHubProvider(),
        new ShinyCommander.Core.Forges.GitLab.GitLabProvider(),
        new ShinyCommander.Core.Forges.AzureDevOps.AzureDevOpsProvider(),
        new ShinyCommander.Core.Forges.Gitea.GiteaProvider()
    ];
}

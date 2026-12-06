using ShinyCommander.Core.Forges;
using ShinyCommander.Core.GitHub;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Tests;

public class ForgeHostTests
{
    [Theory]
    [InlineData(ForgeKind.GitLab, null, "gitlab.com")]
    [InlineData(ForgeKind.GitLab, "https://GitLab.Example.com/", "gitlab.example.com")]
    [InlineData(ForgeKind.Gitea, "http://nas.local:3000", "http://nas.local:3000")]
    [InlineData(ForgeKind.Gitea, "https://git.example.com", "git.example.com")]
    [InlineData(ForgeKind.AzureDevOps, "contoso", "dev.azure.com/contoso")]
    [InlineData(ForgeKind.AzureDevOps, "https://dev.azure.com/Contoso/", "dev.azure.com/contoso")]
    [InlineData(ForgeKind.AzureDevOps, "https://contoso.visualstudio.com", "dev.azure.com/contoso")]
    [InlineData(ForgeKind.AzureDevOps, "https://tfs.corp.com/DefaultCollection", "tfs.corp.com/defaultcollection")]
    public void Normalizes(ForgeKind kind, string? host, string expected) => ForgeHosts.Normalize(kind, host).ShouldBe(expected);

    [Fact]
    public void Roots()
    {
        new RemoteConnection { Name = "x", Protocol = RemoteProtocol.GitLab, UserName = "me" }.Root.ShouldBe("gl://me");
        new RemoteConnection { Name = "x", Protocol = RemoteProtocol.GitLab, UserName = "me", Host = "git.corp.com" }.Root.ShouldBe("gl://me@git.corp.com");
        new RemoteConnection { Name = "x", Protocol = RemoteProtocol.Gitea, UserName = "me", Host = "http://nas:3000" }.Root.ShouldBe("gitea://me@nas:3000");
        new RemoteConnection { Name = "x", Protocol = RemoteProtocol.AzureDevOps, UserName = "me@corp.com", Host = "contoso" }.Root.ShouldBe("ado://me%40corp.com@contoso");
        RemotePath.Split("ado://me%40corp.com@contoso/Project/repo").Inner.ShouldBe("/Project/repo");
    }

    [Theory]
    [InlineData("https://user@gitlab.com:443/group/sub/project.git", "gitlab.com", "group/sub/project")]
    [InlineData("git@gitlab.com:group/project.git", "gitlab.com", "group/project")]
    [InlineData("ssh://git@git.corp.com:2222/team/app", "git.corp.com", "team/app")]
    [InlineData("https://contoso@dev.azure.com/contoso/Proj/_git/Repo", "dev.azure.com", "contoso/Proj/_git/Repo")]
    public void RemoteUrls(string url, string host, string path)
    {
        var parsed = GitRemoteUrl.Parse(url)!;
        parsed.Host.ShouldBe(host);
        String.Join('/', parsed.Segments).ShouldBe(path);
    }

    [Fact]
    public void GitHubLocatesRepositories()
    {
        var provider = new GitHubProvider();
        provider.Locate("/octo").ShouldBeNull();
        provider.Locate("/octo/app").ShouldBe(new ForgeLocation("octo/app", null, null));
        provider.Locate("/octo/app/feature∕x/src/a.cs").ShouldBe(new ForgeLocation("octo/app", "feature/x", "src/a.cs"));
        provider.Locate("/octo/app/@releases/v1").ShouldBe(new ForgeLocation("octo/app", null, null));

        var connection = new RemoteConnection { Name = "GitHub", Protocol = RemoteProtocol.GitHub, UserName = "octo" };
        provider.RepoFromRemote(connection, "git@github.com:octo/app.git").ShouldBe("octo/app");
        provider.RepoFromRemote(connection, "https://gitlab.com/octo/app.git").ShouldBeNull();
    }

    [Fact]
    public void NotificationTargets()
    {
        var note = new ForgeItem { Kind = "notification", Repo = "o/r", Number = "99", Title = "t", TargetKind = "pull", TargetNumber = "12" };
        note.Target!.Kind.ShouldBe("pull");
        note.Target.Number.ShouldBe("12");
        (note with { TargetKind = "Release" }).Target.ShouldBeNull();
    }
}

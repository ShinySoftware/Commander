using System.Net;
using System.Text;
using ShinyCommander.Core.GitHub;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Tests;

public class GitHubPathTests
{
    [Theory]
    [InlineData("/", GitHubLevel.Root)]
    [InlineData("/octo", GitHubLevel.Owner)]
    [InlineData("/octo/app", GitHubLevel.Repo)]
    [InlineData("/octo/app/main", GitHubLevel.Branch)]
    [InlineData("/octo/app/main/src/a.cs", GitHubLevel.Tree)]
    public void Levels(string inner, GitHubLevel level) => GitHubPath.Parse(inner).Level.ShouldBe(level);

    [Fact]
    public void BranchSlashesRoundTrip()
    {
        var at = GitHubPath.Parse("/octo/app/feature∕login/src/a.cs");
        at.Branch.ShouldBe("feature/login");
        at.File.ShouldBe("src/a.cs");
        at.BranchUrl.ShouldBe("feature/login");
        GitHubPath.EncodeBranch("feature/login").ShouldBe("feature∕login");
    }

    [Fact]
    public void EscapesSegments() => GitHubPath.Parse("/octo/app/main/my docs/#1.md").FileUrl.ShouldBe("my%20docs/%231.md");

    [Theory]
    [InlineData(null, "github.com")]
    [InlineData("", "github.com")]
    [InlineData("https://GitHub.Example.com/", "github.example.com")]
    [InlineData("api.github.com", "github.com")]
    public void Hosts(string? host, string expected) => GitHubClient.NormalizeHost(host).ShouldBe(expected);

    [Fact]
    public void ConnectionRoots()
    {
        new RemoteConnection { Name = "GitHub", Protocol = RemoteProtocol.GitHub, UserName = "Octo" }.Root.ShouldBe("gh://octo");
        new RemoteConnection { Name = "Work", Protocol = RemoteProtocol.GitHub, UserName = "octo", Host = "git.corp.com" }.Root.ShouldBe("gh://octo@git.corp.com");
    }

    [Fact]
    public void FollowsNextLink()
    {
        using var response = new HttpResponseMessage();
        response.Headers.Add("Link", "<https://api.github.com/user/repos?page=2>; rel=\"next\", <https://api.github.com/user/repos?page=5>; rel=\"last\"");
        GitHubClient.NextLink(response).ShouldBe("https://api.github.com/user/repos?page=2");
    }
}

public class GitHubFileSystemTests : IAsyncLifetime
{
    readonly FakeGitHub github = new();
    IRemoteFileSystem fs = null!;

    public async ValueTask InitializeAsync()
    {
        GitHubFileSystem.SnapshotLifetime = TimeSpan.Zero;
        this.github.AddRepo("octo/app", new Dictionary<string, string>
        {
            ["README.md"] = "hello",
            ["src/a.cs"] = "class A {}",
            ["src/deep/b.cs"] = "class B {}"
        });
        this.github.Refs["octo/app"]["feature/login"] = this.github.Refs["octo/app"]["main"];
        this.github.AddRepo("shinyorg/lib", new Dictionary<string, string> { ["x.txt"] = "x" });

        var connection = new RemoteConnection { Name = "GitHub", Protocol = RemoteProtocol.GitHub, UserName = FakeGitHub.Login };
        this.fs = await new GitHubProvider(this.github).ConnectAsync(connection, FakeGitHub.Token, TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync() => await this.fs.DisposeAsync();

    static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ListsEveryRepositoryToClone()
    {
        var forge = ((ShinyCommander.Core.Forges.IForgeSession)this.fs).Forge;
        var repos = await forge.ListReposAsync(Ct);
        var app = repos.ShouldHaveSingleItem();
        app.Repo.ShouldBe("octo/app");
        app.Name.ShouldBe("app");
        forge.CloneUrl(app.Repo).ShouldBe("https://github.com/octo/app.git");
    }

    async Task<string[]> Names(string path) => (await this.fs.ListAsync(path, Ct)).Select(x => x.Name).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task BadTokenAsksToSignInAgain()
    {
        var connection = new RemoteConnection { Name = "GitHub", Protocol = RemoteProtocol.GitHub, UserName = FakeGitHub.Login };
        await Should.ThrowAsync<RemoteAuthenticationException>(() => new GitHubProvider(this.github).ConnectAsync(connection, "nope", Ct));
        await Should.ThrowAsync<RemoteAuthenticationException>(() => new GitHubProvider(this.github).ConnectAsync(connection, null, Ct));
    }

    [Fact]
    public async Task ListsAccountsReposBranchesAndFiles()
    {
        (await this.Names("/")).ShouldBe(["octo", "shinyorg"]);
        (await this.Names("/octo")).ShouldBe(["app"]);
        (await this.Names("/shinyorg")).ShouldBe(["lib"]);
        (await this.Names("/octo/app")).ShouldBe(["@releases", "feature∕login", "main"]);
        (await this.Names("/octo/app/main")).ShouldBe(["README.md", "src"]);
        (await this.Names("/octo/app/feature∕login/src")).ShouldBe(["a.cs", "deep"]);

        var readme = (await this.fs.ListAsync("/octo/app/main", Ct)).Single(x => x.Name == "README.md");
        readme.IsDirectory.ShouldBeFalse();
        readme.Size.ShouldBe(5);
        readme.Modified.ShouldBe(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).ToLocalTime());
    }

    [Fact]
    public async Task MissingThingsAreNotFound()
    {
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/octo/nope", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/octo/app/nope", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/octo/app/main/nope", Ct));
        (await this.fs.GetItemAsync("/octo/app/main/nope.txt", Ct)).ShouldBeNull();
        (await this.fs.GetItemAsync("/octo/app/main/src", Ct))!.IsDirectory.ShouldBeTrue();
        (await this.fs.GetItemAsync("/octo/app/nope", Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task ReadsFiles()
    {
        await using var stream = await this.fs.OpenReadAsync("/octo/app/main/src/deep/b.cs", Ct);
        (await new StreamReader(stream).ReadToEndAsync(Ct)).ShouldBe("class B {}");
    }

    [Fact]
    public async Task WritingCommitsOnce()
    {
        var bytes = Encoding.UTF8.GetBytes("new text");
        await this.fs.WriteAsync("/octo/app/main/src/c.cs", new MemoryStream(bytes), bytes.Length, null, Ct);
        await this.fs.WriteAsync("/octo/app/main/README.md", new MemoryStream(bytes), bytes.Length, null, Ct);

        this.github.Read("octo/app", "main", "src/c.cs").ShouldBe("new text");
        this.github.Read("octo/app", "main", "README.md").ShouldBe("new text");
        this.github.CommitCount("octo/app", "main").ShouldBe(3);
        var head = this.github.Commits[this.github.Refs["octo/app"]["main"]];
        head.Message.ShouldStartWith("Update README.md");
        this.github.Commits[head.Parent!].Message.ShouldStartWith("Add src/c.cs");

        // the other branch is untouched, and the new file lists straight away
        this.github.Read("octo/app", "feature/login", "src/c.cs").ShouldBeNull();
        (await this.Names("/octo/app/main/src")).ShouldContain("c.cs");
    }

    [Fact]
    public async Task WritesToBranchesWithSlashes()
    {
        var bytes = Encoding.UTF8.GetBytes("x");
        await this.fs.WriteAsync("/octo/app/feature∕login/x.txt", new MemoryStream(bytes), 1, null, Ct);
        this.github.Read("octo/app", "feature/login", "x.txt").ShouldBe("x");
    }

    [Fact]
    public async Task RetriesWhenTheBranchMovesUnderneath()
    {
        // someone else pushes a README change between our commit and our ref update
        this.github.BeforeRefUpdate = () =>
        {
            var head = this.github.Refs["octo/app"]["main"];
            var sha = "f".PadLeft(40, 'f');
            this.github.Commits[sha] = new FakeGitHub.Commit(this.github.Commits[head].Tree, head, "theirs", DateTime.UtcNow);
            this.github.Refs["octo/app"]["main"] = sha;
        };

        var bytes = Encoding.UTF8.GetBytes("mine");
        await this.fs.WriteAsync("/octo/app/main/mine.txt", new MemoryStream(bytes), bytes.Length, null, Ct);

        this.github.Read("octo/app", "main", "mine.txt").ShouldBe("mine");
        var head = this.github.Commits[this.github.Refs["octo/app"]["main"]];
        this.github.Commits[head.Parent!].Message.ShouldBe("theirs");
    }

    [Fact]
    public async Task DeletesAndRenamesInOneCommit()
    {
        await this.fs.RenameAsync("/octo/app/main/src", "/octo/app/main/lib", true, Ct);
        this.github.Read("octo/app", "main", "lib/deep/b.cs").ShouldBe("class B {}");
        this.github.Read("octo/app", "main", "src/a.cs").ShouldBeNull();
        this.github.CommitCount("octo/app", "main").ShouldBe(2);

        await this.fs.DeleteDirectoryAsync("/octo/app/main/lib", Ct);
        (await this.Names("/octo/app/main")).ShouldBe(["README.md"]);

        await this.fs.DeleteFileAsync("/octo/app/main/README.md", Ct);
        this.github.Read("octo/app", "main", "README.md").ShouldBeNull();
        this.github.CommitCount("octo/app", "main").ShouldBe(4);
    }

    [Fact]
    public async Task NewFolderKeepsAGitkeep()
    {
        await this.fs.CreateDirectoryAsync("/octo/app/main/docs", Ct);
        this.github.Read("octo/app", "main", "docs/.gitkeep").ShouldBe(String.Empty);
    }

    [Fact]
    public async Task BranchesAreMadeRenamedAndDeleted()
    {
        await this.fs.CreateDirectoryAsync("/octo/app/fix∕typo", Ct);
        this.github.Refs["octo/app"]["fix/typo"].ShouldBe(this.github.Refs["octo/app"]["main"]);

        await this.fs.RenameAsync("/octo/app/fix∕typo", "/octo/app/fix∕spelling", true, Ct);
        (await this.Names("/octo/app")).ShouldContain("fix∕spelling");

        await this.fs.DeleteDirectoryAsync("/octo/app/fix∕spelling", Ct);
        (await this.Names("/octo/app")).ShouldNotContain("fix∕spelling");

        await Should.ThrowAsync<IOException>(() => this.fs.DeleteDirectoryAsync("/octo/app/main", Ct));
    }

    [Fact]
    public async Task RepositoriesAreMadeButNeverDeleted()
    {
        await this.fs.CreateDirectoryAsync("/octo/notes", Ct);
        (await this.Names("/octo")).ShouldContain("notes");
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.DeleteDirectoryAsync("/octo/notes", Ct));
    }

    [Fact]
    public async Task FilesOnlyGoInsideBranches()
    {
        await Should.ThrowAsync<IOException>(() => this.fs.WriteAsync("/octo/app/x.txt", new MemoryStream(), 0, null, Ct));
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.RenameAsync("/octo/app/main/README.md", "/octo/app/feature∕login/README.md", false, Ct));
    }
}

public class GitHubReleaseTests : IAsyncLifetime
{
    readonly FakeGitHub github = new();
    IRemoteFileSystem fs = null!;
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        this.github.AddRepo("octo/app", new Dictionary<string, string> { ["README.md"] = "hi" });
        this.github.Releases["octo/app"] = [new FakeGitHub.Release { Id = 1, Tag = "v1.0", Assets = { ["app.zip"] = (11, Encoding.UTF8.GetBytes("zip bytes")) } }];
        var connection = new RemoteConnection { Name = "GitHub", Protocol = RemoteProtocol.GitHub, UserName = FakeGitHub.Login };
        this.fs = await new GitHubProvider(this.github).ConnectAsync(connection, FakeGitHub.Token, Ct);
    }

    public async ValueTask DisposeAsync() => await this.fs.DisposeAsync();

    [Fact]
    public async Task ReleasesAreFoldersOfAssets()
    {
        (await this.fs.ListAsync("/octo/app/@releases", Ct)).Select(x => x.Name).ShouldBe(["v1.0"]);
        var assets = await this.fs.ListAsync("/octo/app/@releases/v1.0", Ct);
        assets.Single().Name.ShouldBe("app.zip");
        assets.Single().Size.ShouldBe(9);

        await using var stream = await this.fs.OpenReadAsync("/octo/app/@releases/v1.0/app.zip", Ct);
        (await new StreamReader(stream).ReadToEndAsync(Ct)).ShouldBe("zip bytes");
        (await this.fs.GetItemAsync("/octo/app/@releases/v1.0/nope.zip", Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task UploadsReplaceRenameAndDelete()
    {
        var bytes = Encoding.UTF8.GetBytes("new");
        await this.fs.WriteAsync("/octo/app/@releases/v1.0/notes.txt", new MemoryStream(bytes), bytes.Length, null, Ct);
        await this.fs.WriteAsync("/octo/app/@releases/v1.0/app.zip", new MemoryStream(bytes), bytes.Length, null, Ct);
        var release = this.github.Releases["octo/app"][0];
        release.Assets.Keys.Order().ShouldBe(["app.zip", "notes.txt"]);
        Encoding.UTF8.GetString(release.Assets["app.zip"].Bytes).ShouldBe("new");

        await this.fs.RenameAsync("/octo/app/@releases/v1.0/notes.txt", "/octo/app/@releases/v1.0/NOTES.md", false, Ct);
        release.Assets.Keys.ShouldContain("NOTES.md");

        await this.fs.DeleteFileAsync("/octo/app/@releases/v1.0/NOTES.md", Ct);
        release.Assets.Keys.ShouldBe(["app.zip"]);
    }

    [Fact]
    public async Task NewFolderDraftsARelease()
    {
        await this.fs.CreateDirectoryAsync("/octo/app/@releases/v2.0", Ct);
        var draft = this.github.Releases["octo/app"].Single(x => x.Tag == "v2.0");
        draft.Draft.ShouldBeTrue();

        await this.fs.DeleteDirectoryAsync("/octo/app/@releases/v2.0", Ct);
        this.github.Releases["octo/app"].ShouldNotContain(x => x.Tag == "v2.0");
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.DeleteDirectoryAsync("/octo/app/@releases", Ct));
    }
}

public class GitHubDeviceFlowTests
{
    sealed class Script(params string[] answers) : HttpMessageHandler
    {
        int at;
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            this.Bodies.Add(request.RequestUri!.AbsolutePath + "?" + await request.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answers[this.at++], Encoding.UTF8, "application/json") };
        }
    }

    const string Code = """{"device_code":"dc","user_code":"ABCD-1234","verification_uri":"https://github.com/login/device","expires_in":900,"interval":5}""";

    [Fact]
    public async Task PollsUntilApproved()
    {
        var script = new Script(Code, """{"error":"authorization_pending"}""", """{"error":"slow_down","interval":10}""", """{"access_token":"gho_x","token_type":"bearer"}""");
        var waits = new List<TimeSpan>();
        var flow = new GitHubDeviceFlow("client", handler: script) { Delay = (t, _) => { waits.Add(t); return Task.CompletedTask; } };

        var code = await flow.StartAsync(TestContext.Current.CancellationToken);
        code.UserCode.ShouldBe("ABCD-1234");
        (await flow.WaitForTokenAsync(code, TestContext.Current.CancellationToken)).ShouldBe("gho_x");

        waits.ShouldBe([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)]);
        script.Bodies[0].ShouldStartWith("/login/device/code?client_id=client&scope=repo");
        script.Bodies[1].ShouldContain("device_code=dc");
    }

    [Fact]
    public async Task DeclinedOnGitHub()
    {
        var flow = new GitHubDeviceFlow("client", handler: new Script(Code, """{"error":"access_denied"}""")) { Delay = (_, _) => Task.CompletedTask };
        var code = await flow.StartAsync(TestContext.Current.CancellationToken);
        await Should.ThrowAsync<GitHubSignInException>(() => flow.WaitForTokenAsync(code, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NeedsAClientId() => await Should.ThrowAsync<GitHubSignInException>(() => new GitHubDeviceFlow("").StartAsync(TestContext.Current.CancellationToken));
}

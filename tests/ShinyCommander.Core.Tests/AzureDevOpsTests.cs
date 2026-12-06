using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ShinyCommander.Core.Forges;
using ShinyCommander.Core.Forges.AzureDevOps;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Tests;

public class AzureDevOpsProviderTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    static RemoteConnection Connection(string host = FakeAzureDevOps.Org)
        => new() { Name = "ADO", Protocol = RemoteProtocol.AzureDevOps, UserName = FakeAzureDevOps.Account, Host = host };

    [Fact]
    public async Task BadTokensAskToSignInAgain()
    {
        var provider = new AzureDevOpsProvider(new FakeAzureDevOps());
        await Should.ThrowAsync<RemoteAuthenticationException>(() => provider.ConnectAsync(Connection(), null, Ct));
        await Should.ThrowAsync<RemoteAuthenticationException>(() => provider.ConnectAsync(Connection(), "nope", Ct));
        await Should.ThrowAsync<RemoteAuthenticationException>(() => provider.ConnectAsync(Connection(), FakeAzureDevOps.SignInPageToken, Ct));
        await Should.ThrowAsync<RemoteAuthenticationException>(() => provider.WhoAmIAsync(Connection(), FakeAzureDevOps.SignInPageToken, Ct));
    }

    [Fact]
    public async Task WhoAmIPrefersTheAccount()
    {
        var fake = new FakeAzureDevOps();
        (await new AzureDevOpsProvider(fake).WhoAmIAsync(Connection(), FakeAzureDevOps.Token, Ct)).ShouldBe(FakeAzureDevOps.Account);
        fake.Log.ShouldHaveSingleItem().ShouldStartWith("GET /contoso/_apis/connectionData?api-version=7.1-preview");

        var bare = JsonSerializer.Deserialize("""{"id":"x","providerDisplayName":"Server User","properties":{}}""", AzureDevOpsJsonContext.Default.AdoIdentity)!;
        AzureDevOpsProvider.LoginOf(bare).ShouldBe("Server User");
    }

    [Fact]
    public void LocatesRepositories()
    {
        var provider = new AzureDevOpsProvider();
        provider.Locate("/").ShouldBeNull();
        provider.Locate("/My Project").ShouldBeNull();
        provider.Locate("/My Project/app").ShouldBe(new ForgeLocation("My Project/app", null, null));
        provider.Locate("/My Project/app/main").ShouldBe(new ForgeLocation("My Project/app", "main", String.Empty));
        provider.Locate("/My Project/app/feature∕x/src/a.cs").ShouldBe(new ForgeLocation("My Project/app", "feature/x", "src/a.cs"));
    }

    [Theory]
    [InlineData("https://dev.azure.com/contoso/My%20Project/_git/app", "My Project/app")]
    [InlineData("https://contoso@dev.azure.com/contoso/My%20Project/_git/app", "My Project/app")]
    [InlineData("https://dev.azure.com/Contoso/Tools/_git/lib.git", "Tools/lib")]
    [InlineData("git@ssh.dev.azure.com:v3/contoso/My%20Project/app", "My Project/app")]
    [InlineData("contoso@vs-ssh.visualstudio.com:v3/contoso/Tools/lib", "Tools/lib")]
    [InlineData("https://contoso.visualstudio.com/Tools/_git/lib", "Tools/lib")]
    [InlineData("https://contoso.visualstudio.com/DefaultCollection/My%20Project/_git/app", "My Project/app")]
    [InlineData("https://dev.azure.com/fabrikam/Tools/_git/lib", null)]
    [InlineData("git@ssh.dev.azure.com:v3/fabrikam/Tools/lib", null)]
    [InlineData("https://fabrikam.visualstudio.com/Tools/_git/lib", null)]
    [InlineData("https://github.com/contoso/lib.git", null)]
    [InlineData("https://dev.azure.com/contoso/Tools/_git", null)]
    public void ReadsCloudRemotes(string url, string? repo)
        => new AzureDevOpsProvider().RepoFromRemote(Connection(), url).ShouldBe(repo);

    [Theory]
    [InlineData("https://tfs.corp.com/DefaultCollection/My%20Project/_git/app", "My Project/app")]
    [InlineData("https://tfs.corp.com:8080/defaultcollection/Tools/_git/lib", "Tools/lib")]
    [InlineData("https://tfs.corp.com/OtherCollection/Tools/_git/lib", null)]
    [InlineData("https://dev.azure.com/defaultcollection/Tools/_git/lib", null)]
    public void ReadsServerRemotes(string url, string? repo)
        => new AzureDevOpsProvider().RepoFromRemote(Connection("https://tfs.corp.com/DefaultCollection"), url).ShouldBe(repo);

    [Fact]
    public void GitSignsInWithThePat()
        => new AzureDevOpsProvider().GitAuthorization(Connection(), "secret").ShouldBe("basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("pat:secret")));
}

public class AzureDevOpsFileSystemTests : IAsyncLifetime
{
    readonly FakeAzureDevOps ado = new();
    AzureDevOpsFileSystem fs = null!;

    public async ValueTask InitializeAsync()
    {
        AzureDevOpsFileSystem.SnapshotLifetime = TimeSpan.Zero;
        var app = this.ado.AddRepo("My Project", "app", new Dictionary<string, string>
        {
            ["README.md"] = "hello",
            ["src/a.cs"] = "class A {}",
            ["src/deep/b.cs"] = "class B {}"
        });
        app.Refs["feature/login"] = app.Refs["main"];
        app.Refs["main-old"] = app.Refs["main"];
        this.ado.AddRepo("Tools", "lib", new Dictionary<string, string> { ["x.txt"] = "x" });

        var connection = new RemoteConnection { Name = "ADO", Protocol = RemoteProtocol.AzureDevOps, UserName = FakeAzureDevOps.Account, Host = "https://dev.azure.com/contoso" };
        this.fs = (AzureDevOpsFileSystem)await new AzureDevOpsProvider(this.ado).ConnectAsync(connection, FakeAzureDevOps.Token, Ct);
    }

    public async ValueTask DisposeAsync() => await this.fs.DisposeAsync();

    static CancellationToken Ct => TestContext.Current.CancellationToken;

    async Task<string[]> Names(string path) => (await this.fs.ListAsync(path, Ct)).Select(x => x.Name).Order(StringComparer.Ordinal).ToArray();

    static MemoryStream Text(string text) => new(Encoding.UTF8.GetBytes(text));

    JsonArray Changes(int push) => this.ado.Pushes[push]["commits"]![0]!["changes"]!.AsArray();

    [Fact]
    public void KnowsWhoSignedIn()
    {
        this.fs.Login.ShouldBe(FakeAzureDevOps.Account);
        this.fs.UserId.ShouldBe(FakeAzureDevOps.UserId);
        this.fs.Forge.Host.ShouldBe("dev.azure.com/contoso");
        this.fs.Forge.Features.HasFlag(ForgeFeatures.Notifications).ShouldBeFalse();
    }

    [Fact]
    public async Task ListsProjectsReposBranchesAndFiles()
    {
        (await this.Names("/")).ShouldBe(["My Project", "Tools"]);
        (await this.Names("/My Project")).ShouldBe(["app"]);
        (await this.Names("/Tools")).ShouldBe(["lib"]);
        (await this.Names("/My Project/app")).ShouldBe(["feature∕login", "main", "main-old"]);
        (await this.Names("/My Project/app/main")).ShouldBe(["README.md", "src"]);
        (await this.Names("/My Project/app/feature∕login/src")).ShouldBe(["a.cs", "deep"]);
        (await this.Names("/My Project/app/main/src/deep")).ShouldBe(["b.cs"]);

        var items = await this.fs.ListAsync("/My Project/app/main", Ct);
        items.Single(x => x.Name == "src").IsDirectory.ShouldBeTrue();
        var readme = items.Single(x => x.Name == "README.md");
        readme.IsDirectory.ShouldBeFalse();
        readme.Modified.ShouldBe(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).ToLocalTime());

        this.ado.Unversioned.ShouldBeEmpty();
        this.ado.Log.ShouldContain(x => x.Contains("/My%20Project/_apis/git/repositories/app/items?scopePath=%2F&recursionLevel=Full"));
    }

    [Fact]
    public async Task MissingThingsAreNotFound()
    {
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/Nope", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/My Project/nope", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/My Project/app/nope", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/My Project/app/main/nope", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/My Project/app/main/README.md", Ct));

        (await this.fs.GetItemAsync("/Nope", Ct)).ShouldBeNull();
        (await this.fs.GetItemAsync("/My Project/nope", Ct)).ShouldBeNull();
        (await this.fs.GetItemAsync("/My Project/app/nope", Ct)).ShouldBeNull();
        (await this.fs.GetItemAsync("/My Project/app/main/nope.txt", Ct)).ShouldBeNull();
        (await this.fs.GetItemAsync("/My Project", Ct))!.IsDirectory.ShouldBeTrue();
        (await this.fs.GetItemAsync("/My Project/app/feature∕login", Ct))!.Name.ShouldBe("feature∕login");
        (await this.fs.GetItemAsync("/My Project/app/main/src", Ct))!.IsDirectory.ShouldBeTrue();

        // the tree has no sizes - a single item's comes from its blob
        var readme = await this.fs.GetItemAsync("/My Project/app/main/README.md", Ct);
        readme!.Size.ShouldBe(5);
    }

    [Fact]
    public async Task ReadsFiles()
    {
        await using var stream = await this.fs.OpenReadAsync("/My Project/app/main/src/deep/b.cs", Ct);
        (await new StreamReader(stream).ReadToEndAsync(Ct)).ShouldBe("class B {}");
        await Should.ThrowAsync<FileNotFoundException>(() => this.fs.OpenReadAsync("/My Project/app/main/nope.cs", Ct));
        await Should.ThrowAsync<FileNotFoundException>(() => this.fs.OpenReadAsync("/My Project/app/main/src", Ct));
    }

    [Fact]
    public async Task WritingPushesOnce()
    {
        await this.fs.WriteAsync("/My Project/app/main/src/c.cs", Text("new text"), 8, null, Ct);
        await this.fs.WriteAsync("/My Project/app/main/README.md", Text("new text"), 8, null, Ct);

        this.ado.Read("My Project", "app", "main", "src/c.cs").ShouldBe("new text");
        this.ado.Read("My Project", "app", "main", "README.md").ShouldBe("new text");
        this.ado.Pushes.Count.ShouldBe(2);
        this.ado.CommitCount("My Project", "app", "main").ShouldBe(3);

        var add = this.Changes(0).ShouldHaveSingleItem()!;
        add["changeType"]!.GetValue<string>().ShouldBe("add");
        add["item"]!["path"]!.GetValue<string>().ShouldBe("/src/c.cs");
        add["newContent"]!["contentType"]!.GetValue<string>().ShouldBe("base64encoded");
        this.ado.Pushes[0]["commits"]![0]!["comment"]!.GetValue<string>().ShouldBe("Add src/c.cs (via Shiny Commander)");
        this.Changes(1).ShouldHaveSingleItem()!["changeType"]!.GetValue<string>().ShouldBe("edit");

        // the other branch is untouched, and the new file lists straight away
        this.ado.Read("My Project", "app", "feature/login", "src/c.cs").ShouldBeNull();
        (await this.Names("/My Project/app/main/src")).ShouldContain("c.cs");
    }

    [Fact]
    public async Task WritesToBranchesWithSlashes()
    {
        await this.fs.WriteAsync("/My Project/app/feature∕login/x.txt", Text("x"), 1, null, Ct);
        this.ado.Read("My Project", "app", "feature/login", "x.txt").ShouldBe("x");
        this.ado.Pushes[0]["refUpdates"]![0]!["name"]!.GetValue<string>().ShouldBe("refs/heads/feature/login");
    }

    [Fact]
    public async Task RetriesWhenTheBranchMovesUnderneath()
    {
        // someone else pushes between our head lookup and our push
        this.ado.BeforePush = () =>
        {
            var repo = this.ado.RepoNamed("My Project", "app");
            var head = repo.Refs["main"];
            var id = this.ado.NewId();
            this.ado.Commits[id] = new FakeAzureDevOps.Commit(this.ado.Commits[head].Files, head, "theirs", DateTime.UtcNow);
            repo.Refs["main"] = id;
        };

        await this.fs.WriteAsync("/My Project/app/main/mine.txt", Text("mine"), 4, null, Ct);

        this.ado.Read("My Project", "app", "main", "mine.txt").ShouldBe("mine");
        this.ado.Pushes.Count.ShouldBe(2);
        var head = this.ado.Commits[this.ado.RepoNamed("My Project", "app").Refs["main"]];
        this.ado.Commits[head.Parent!].Comment.ShouldBe("theirs");
    }

    [Fact]
    public async Task FolderRenamesAndDeletesAreOnePushEach()
    {
        await this.fs.RenameAsync("/My Project/app/main/src", "/My Project/app/main/lib", true, Ct);
        this.ado.Pushes.Count.ShouldBe(1);
        this.Changes(0).Select(x => (x!["changeType"]!.GetValue<string>(), x["sourceServerItem"]!.GetValue<string>(), x["item"]!["path"]!.GetValue<string>()))
            .OrderBy(x => x.Item2)
            .ShouldBe([("rename", "/src/a.cs", "/lib/a.cs"), ("rename", "/src/deep/b.cs", "/lib/deep/b.cs")]);
        this.ado.Read("My Project", "app", "main", "lib/deep/b.cs").ShouldBe("class B {}");
        this.ado.Read("My Project", "app", "main", "src/a.cs").ShouldBeNull();

        await this.fs.DeleteDirectoryAsync("/My Project/app/main/lib", Ct);
        this.ado.Pushes.Count.ShouldBe(2);
        this.Changes(1).Select(x => x!["changeType"]!.GetValue<string>()).ShouldBe(["delete", "delete"]);
        (await this.Names("/My Project/app/main")).ShouldBe(["README.md"]);

        await this.fs.RenameAsync("/My Project/app/main/README.md", "/My Project/app/main/READ.md", false, Ct);
        await this.fs.DeleteFileAsync("/My Project/app/main/READ.md", Ct);
        (await this.Names("/My Project/app/main")).ShouldBeEmpty();
        this.ado.CommitCount("My Project", "app", "main").ShouldBe(5);
    }

    [Fact]
    public async Task NewFolderKeepsAGitkeep()
    {
        await this.fs.CreateDirectoryAsync("/My Project/app/main/docs", Ct);
        this.ado.Read("My Project", "app", "main", "docs/.gitkeep").ShouldBe(String.Empty);
    }

    [Fact]
    public async Task BranchesAreMadeAndDeleted()
    {
        var repo = this.ado.RepoNamed("My Project", "app");
        await this.fs.CreateDirectoryAsync("/My Project/app/fix∕typo", Ct);
        repo.Refs["fix/typo"].ShouldBe(repo.Refs["main"]);
        this.ado.Sent.Last().Body![0]!["oldObjectId"]!.GetValue<string>().ShouldBe(FakeAzureDevOps.ZeroId);

        await Should.ThrowAsync<NotSupportedException>(() => this.fs.RenameAsync("/My Project/app/fix∕typo", "/My Project/app/fix∕spelling", true, Ct));

        await this.fs.DeleteDirectoryAsync("/My Project/app/fix∕typo", Ct);
        (await this.Names("/My Project/app")).ShouldNotContain("fix∕typo");
        this.ado.Sent.Last().Body![0]!["newObjectId"]!.GetValue<string>().ShouldBe(FakeAzureDevOps.ZeroId);

        await Should.ThrowAsync<IOException>(() => this.fs.DeleteDirectoryAsync("/My Project/app/main", Ct));
        repo.Refs.ShouldContainKey("main");
    }

    [Fact]
    public async Task RepositoriesAreMadeButNeverDeleted()
    {
        await this.fs.CreateDirectoryAsync("/Tools/notes", Ct);
        (await this.Names("/Tools")).ShouldBe(["lib", "notes"]);

        // a new repository comes with a first commit so it has a branch to open
        (await this.Names("/Tools/notes")).ShouldBe(["main"]);
        this.ado.Read("Tools", "notes", "main", "README.md").ShouldBe("# notes\n");

        await Should.ThrowAsync<NotSupportedException>(() => this.fs.DeleteDirectoryAsync("/Tools/notes", Ct));
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.DeleteDirectoryAsync("/Tools", Ct));
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.CreateDirectoryAsync("/New Project", Ct));
    }

    [Fact]
    public async Task RepositoriesRenameWithinAProject()
    {
        await this.fs.RenameAsync("/Tools/lib", "/Tools/library", true, Ct);
        (await this.Names("/Tools")).ShouldBe(["library"]);
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.RenameAsync("/Tools/library", "/My Project/library", true, Ct));
    }

    [Fact]
    public async Task FilesOnlyGoInsideBranches()
    {
        await Should.ThrowAsync<IOException>(() => this.fs.WriteAsync("/My Project/app/x.txt", new MemoryStream(), 0, null, Ct));
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.RenameAsync("/My Project/app/main/README.md", "/My Project/app/feature∕login/README.md", false, Ct));
    }
}

public class AzureDevOpsForgeTests : IAsyncLifetime
{
    readonly FakeAzureDevOps ado = new();
    IAsyncDisposable fs = null!;
    IForgeService forge = null!;
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        this.ado.AddRepo("My Project", "app", new Dictionary<string, string> { ["README.md"] = "hello" });
        this.ado.AddRepo("Tools", "lib", new Dictionary<string, string> { ["x.txt"] = "x" });

        this.ado.PullRequests.Add(Pull(1, "My Project", "app", "Fix the build", creator: FakeAzureDevOps.UserId, reviewer: "someone"));
        this.ado.PullRequests.Add(Pull(2, "My Project", "app", "Please review", creator: "someone", reviewer: FakeAzureDevOps.UserId, draft: true));
        this.ado.PullRequests.Add(Pull(3, "Tools", "lib", "Unrelated", creator: "someone", reviewer: "other"));
        this.ado.PullRequests.Add(Pull(4, "My Project", "app", "Old", creator: FakeAzureDevOps.UserId, reviewer: "other", status: "completed"));

        this.ado.Threads[2] =
        [
            new JsonObject
            {
                ["id"] = 1,
                ["comments"] = new JsonArray(Comment("Ann", "2026-03-01T10:00:00Z", "Looks good", "text"), Comment("Bob", "2026-03-01T11:00:00Z", "Thanks", "text"))
            },
            new JsonObject
            {
                ["id"] = 2,
                ["properties"] = new JsonObject { ["CodeReviewThreadType"] = new JsonObject { ["$value"] = "VoteUpdate" } },
                ["comments"] = new JsonArray(Comment("Ann", "2026-03-01T12:00:00Z", "Ann voted 10", "system"))
            }
        ];
        this.ado.IterationChanges[2] =
        [
            new JsonObject { ["changeType"] = "edit", ["item"] = new JsonObject { ["path"] = "/src/a.cs", ["gitObjectType"] = "blob" } },
            new JsonObject { ["changeType"] = "add", ["item"] = new JsonObject { ["path"] = "/src", ["isFolder"] = true } }
        ];
        this.ado.Statuses[2] =
        [
            new JsonObject { ["state"] = "pending", ["context"] = new JsonObject { ["name"] = "build", ["genre"] = "ci" } },
            new JsonObject { ["state"] = "succeeded", ["context"] = new JsonObject { ["name"] = "build", ["genre"] = "ci" }, ["targetUrl"] = "https://ci/1" }
        ];

        this.ado.WorkItems[10] = WorkItem("My Project", "Crash on start", "Active", "2026-03-02T00:00:00Z", assignedTo: FakeAzureDevOps.Account);
        this.ado.WorkItems[11] = WorkItem("My Project", "Newer thing", "New", "2026-03-05T00:00:00Z", assignedTo: FakeAzureDevOps.Account);
        this.ado.WorkItems[12] = WorkItem("Tools", "Finished", "Closed", "2026-03-06T00:00:00Z", assignedTo: FakeAzureDevOps.Account);
        this.ado.WorkItems[10]["System.Description"] = "<div>First line<br>Second &amp; last</div>";
        this.ado.WorkItemComments[10] = [new JsonObject { ["text"] = "<p>Seen it</p>", ["createdBy"] = new JsonObject { ["displayName"] = "Ann" }, ["createdDate"] = "2026-03-03T00:00:00Z" }];

        this.ado.Builds.Add(Build(100, "r-app", "completed", "succeeded"));
        this.ado.Builds.Add(Build(101, "r-app", "inProgress", null));
        this.ado.Builds.Add(Build(102, "r-app", "completed", "partiallySucceeded"));
        this.ado.Builds.Add(Build(103, "r-app", "notStarted", null));
        this.ado.Builds.Add(Build(104, "r-app", "completed", "canceled"));
        this.ado.Builds.Add(Build(200, "r-lib", "completed", "failed"));

        var connection = new RemoteConnection { Name = "ADO", Protocol = RemoteProtocol.AzureDevOps, UserName = FakeAzureDevOps.Account, Host = FakeAzureDevOps.Org };
        var session = await new AzureDevOpsProvider(this.ado).ConnectAsync(connection, FakeAzureDevOps.Token, Ct);
        this.fs = session;
        this.forge = ((IForgeSession)session).Forge;
    }

    public async ValueTask DisposeAsync() => await this.fs.DisposeAsync();

    [Fact]
    public async Task ListsEveryRepositoryAcrossProjects()
    {
        var repos = await this.forge.ListReposAsync(Ct);
        repos.Select(x => x.Repo).ShouldBe(["My Project/app", "Tools/lib"]);
        repos[0].Name.ShouldBe("app");
        this.forge.CloneUrl(repos[0].Repo).ShouldBe("https://dev.azure.com/contoso/My%20Project/_git/app");
    }

    static JsonObject Pull(int id, string project, string repo, string title, string creator, string reviewer, bool draft = false, string status = "active") => new()
    {
        ["pullRequestId"] = id,
        ["title"] = title,
        ["status"] = status,
        ["isDraft"] = draft,
        ["description"] = "Body of " + id,
        ["creationDate"] = $"2026-03-0{id}T00:00:00Z",
        ["createdBy"] = new JsonObject { ["id"] = creator, ["displayName"] = "Name " + creator },
        ["reviewers"] = new JsonArray(new JsonObject { ["id"] = reviewer }),
        ["repository"] = new JsonObject { ["id"] = "r-" + repo, ["name"] = repo, ["project"] = new JsonObject { ["id"] = "p", ["name"] = project } },
        ["sourceRefName"] = "refs/heads/feature/x",
        ["targetRefName"] = "refs/heads/main",
        ["lastMergeSourceCommit"] = new JsonObject { ["commitId"] = "abc123" }
    };

    static JsonObject Comment(string author, string date, string content, string type) => new()
    {
        ["author"] = new JsonObject { ["displayName"] = author },
        ["publishedDate"] = date,
        ["content"] = content,
        ["commentType"] = type
    };

    static JsonObject WorkItem(string project, string title, string state, string changed, string assignedTo) => new()
    {
        ["System.TeamProject"] = project,
        ["System.Title"] = title,
        ["System.State"] = state,
        ["System.ChangedDate"] = changed,
        ["System.CreatedDate"] = "2026-03-01T00:00:00Z",
        ["System.CreatedBy"] = "Creator",
        ["System.AssignedTo"] = assignedTo,
        ["System.CommentCount"] = 1
    };

    static JsonObject Build(int id, string repoId, string status, string? result) => new()
    {
        ["id"] = id,
        ["buildNumber"] = $"2026.{id}",
        ["status"] = status,
        ["result"] = result,
        ["definition"] = new JsonObject { ["id"] = 7, ["name"] = "CI" },
        ["sourceBranch"] = "refs/heads/main",
        ["reason"] = "individualCI",
        ["requestedFor"] = new JsonObject { ["displayName"] = "Ann" },
        ["queueTime"] = "2026-03-01T00:00:00Z",
        ["repository"] = new JsonObject { ["id"] = repoId, ["type"] = "TfsGit" },
        ["_links"] = new JsonObject { ["web"] = new JsonObject { ["href"] = $"https://dev.azure.com/contoso/My%20Project/_build/results?buildId={id}" } }
    };

    async Task<string[]> Numbers(ForgeQuery query) => (await this.forge.ListAsync(query, Ct)).Select(x => x.Number).ToArray();

    [Fact]
    public async Task ListsPullRequestsByFilter()
    {
        (await this.Numbers(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Review, null))).ShouldBe(["2"]);
        (await this.Numbers(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Mine, null))).ShouldBe(["1"]);
        (await this.Numbers(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Involved, null))).Order().ShouldBe(["1", "2"]);
        (await this.Numbers(new ForgeQuery(ForgeList.Pulls, ForgeFilters.All, "Tools/lib"))).ShouldBe(["3"]);
        (await this.Numbers(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Review, "Tools/lib"))).ShouldBeEmpty();
        this.ado.Log.ShouldContain(x => x.StartsWith("GET /contoso/_apis/git/pullrequests?searchCriteria.status=active") && x.Contains("searchCriteria.reviewerId=" + FakeAzureDevOps.UserId));

        var draft = (await this.forge.ListAsync(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Review, null), Ct)).Single();
        draft.Kind.ShouldBe("pull");
        draft.Repo.ShouldBe("My Project/app");
        draft.Title.ShouldBe("Please review");
        draft.State.ShouldBe("draft");
        draft.Author.ShouldBe("Name someone");
        draft.HtmlUrl.ShouldBe("https://dev.azure.com/contoso/My%20Project/_git/app/pullrequest/2");
    }

    [Fact]
    public async Task OpensAPullRequest()
    {
        var item = (await this.forge.ListAsync(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Review, null), Ct)).Single();
        var detail = await this.forge.GetDetailAsync(item, Ct);

        detail.IsPull.ShouldBeTrue();
        detail.IsDraft.ShouldBeTrue();
        detail.State.ShouldBe("open");
        detail.Body.ShouldBe("Body of 2");
        detail.SourceBranch.ShouldBe("feature/x");
        detail.TargetBranch.ShouldBe("main");
        detail.Comments.Select(x => $"{x.Author}: {x.Body}").ShouldBe(["Ann: Looks good", "Bob: Thanks"]);
        detail.Files.ShouldHaveSingleItem().ShouldBe(new ForgeFile("src/a.cs", 0, 0, null));
        detail.ChangedFiles.ShouldBe(1);
        detail.Checks.ShouldHaveSingleItem().ShouldBe(new ForgeCheck("ci/build", "completed", "success", "https://ci/1"));
    }

    [Fact]
    public async Task ReviewsMergesAndCloses()
    {
        var pull = new ForgeItem { Kind = "pull", Repo = "My Project/app", Number = "2", Title = "t" };

        await this.forge.ReviewAsync(pull, ForgeReview.RequestChanges, "Needs tests", Ct);
        this.ado.Sent[^2].Request.ShouldBe($"PUT My Project/_apis/git/repositories/app/pullRequests/2/reviewers/{FakeAzureDevOps.UserId}");
        this.ado.Sent[^2].Body!["vote"]!.GetValue<int>().ShouldBe(-5);
        this.ado.Sent[^1].Body!["comments"]![0]!["content"]!.GetValue<string>().ShouldBe("Needs tests");

        await this.forge.ReviewAsync(pull, ForgeReview.Approve, null, Ct);
        this.ado.Sent[^1].Body!["vote"]!.GetValue<int>().ShouldBe(10);

        await this.forge.CommentAsync(pull, "Hello", Ct);
        this.ado.Sent[^1].Request.ShouldEndWith("pullRequests/2/threads");
        this.ado.Sent[^1].Body!["comments"]![0]!["commentType"]!.GetValue<int>().ShouldBe(1);

        await this.forge.MergeAsync(pull, ForgeMerge.Squash, Ct);
        var merge = this.ado.Sent[^1].Body!;
        merge["status"]!.GetValue<string>().ShouldBe("completed");
        merge["lastMergeSourceCommit"]!["commitId"]!.GetValue<string>().ShouldBe("abc123");
        merge["completionOptions"]!["mergeStrategy"]!.GetValue<string>().ShouldBe("squash");

        await this.forge.SetOpenAsync(pull, false, Ct);
        this.ado.Sent[^1].Body!["status"]!.GetValue<string>().ShouldBe("abandoned");
        (await this.forge.GetDetailAsync(pull, Ct)).State.ShouldBe("closed");
    }

    [Fact]
    public async Task ListsAndOpensWorkItems()
    {
        var items = await this.forge.ListAsync(new ForgeQuery(ForgeList.Issues, ForgeFilters.Assigned, null), Ct);
        items.Select(x => x.Number).ShouldBe(["11", "10"]);
        this.ado.Wiql.Single().ShouldContain("[System.AssignedTo] = @Me");
        this.ado.Wiql.Single().ShouldContain("NOT IN ('Closed', 'Done', 'Removed', 'Resolved')");
        this.ado.Wiql.Single().ShouldEndWith("ORDER BY [System.ChangedDate] DESC");

        var crash = items[1];
        crash.Kind.ShouldBe("issue");
        crash.Repo.ShouldBe("My Project");
        crash.Title.ShouldBe("Crash on start");
        crash.Author.ShouldBe("Creator");
        crash.State.ShouldBe("open");
        crash.Comments.ShouldBe(1);
        crash.Updated.ShouldBe(new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc));
        crash.HtmlUrl.ShouldBe("https://dev.azure.com/contoso/My%20Project/_workitems/edit/10");

        var detail = await this.forge.GetDetailAsync(crash, Ct);
        detail.IsPull.ShouldBeFalse();
        detail.Body.ShouldBe("First line\nSecond & last");
        detail.Comments.ShouldHaveSingleItem().ShouldBe(new ForgeComment("Ann", new DateTime(2026, 3, 3, 0, 0, 0, DateTimeKind.Utc), "Seen it"));
        this.ado.Log.ShouldContain(x => x.Contains("/workItems/10/comments?api-version=7.1-preview.4"));

        await this.forge.SetOpenAsync(crash, false, Ct);
        this.ado.Sent[^1].MediaType.ShouldBe("application/json-patch+json");
        this.ado.WorkItems[10]["System.State"]!.GetValue<string>().ShouldBe("Closed");

        await this.forge.CommentAsync(crash, "On it", Ct);
        this.ado.Sent[^1].Request.ShouldBe("POST My Project/_apis/wit/workItems/10/comments");
        this.ado.Sent[^1].Body!["text"]!.GetValue<string>().ShouldBe("On it");
    }

    [Theory]
    [InlineData(ForgeFilters.Mine, null, "[System.CreatedBy] = @Me")]
    [InlineData(ForgeFilters.Mentioned, null, "@RecentMentions")]
    [InlineData(ForgeFilters.Involved, null, "([System.AssignedTo] = @Me OR [System.CreatedBy] = @Me)")]
    [InlineData(ForgeFilters.All, "O'Brien", "[System.TeamProject] = 'O''Brien'")]
    public void WorkItemQueries(string filter, string? project, string expected)
        => AzureDevOpsForge.WorkItemQuery(filter, project).ShouldContain(expected);

    [Fact]
    public async Task ProjectWorkItemsQueryTheProject()
    {
        await this.forge.ListAsync(new ForgeQuery(ForgeList.Issues, ForgeFilters.All, "My Project/app"), Ct);
        this.ado.Log.ShouldContain(x => x.StartsWith("POST /contoso/My%20Project/_apis/wit/wiql?$top=50"));
        this.ado.Wiql.Single().ShouldNotContain("@Me");
    }

    [Fact]
    public async Task ListsAndDrivesBuilds()
    {
        (await this.forge.ListAsync(new ForgeQuery(ForgeList.Runs, ForgeFilters.All, null), Ct)).ShouldBeEmpty();

        var runs = await this.forge.ListAsync(new ForgeQuery(ForgeList.Runs, ForgeFilters.All, "My Project/app"), Ct);
        runs.Select(x => x.State).ShouldBe(["success", "running", "failure", "queued", "cancelled"]);
        var first = runs[0];
        first.Kind.ShouldBe("run");
        first.Number.ShouldBe("100");
        first.Workflow.ShouldBe("CI");
        first.Title.ShouldBe("CI 2026.100");
        first.Branch.ShouldBe("main");
        first.Event.ShouldBe("individualCI");
        first.Author.ShouldBe("Ann");

        await this.forge.RerunAsync(first, Ct);
        this.ado.Sent[^1].Request.ShouldBe("POST My Project/_apis/build/builds");
        this.ado.Sent[^1].Body!["definition"]!["id"]!.GetValue<int>().ShouldBe(7);
        this.ado.Sent[^1].Body!["sourceBranch"]!.GetValue<string>().ShouldBe("refs/heads/main");

        await this.forge.CancelRunAsync(runs[1], Ct);
        this.ado.Sent[^1].Request.ShouldBe("PATCH My Project/_apis/build/builds/101");
        this.ado.Sent[^1].Body!["status"]!.GetValue<string>().ShouldBe("cancelling");

        this.forge.LogsExtension.ShouldBe(".zip");
        await using var logs = await this.forge.OpenRunLogsAsync(first, Ct);
        var bytes = new byte[2];
        await logs.ReadExactlyAsync(bytes, Ct);
        Encoding.ASCII.GetString(bytes).ShouldBe("PK");
    }

    [Fact]
    public async Task HasNoNotifications()
    {
        (await this.forge.ListAsync(new ForgeQuery(ForgeList.Notifications, ForgeFilters.All, null), Ct)).ShouldBeEmpty();
        var note = new ForgeItem { Kind = "notification", Repo = "x", Number = "1", Title = "t" };
        await Should.ThrowAsync<NotSupportedException>(() => this.forge.MarkReadAsync(note, Ct));
    }

    [Fact]
    public void BuildsWebAndCloneUrls()
    {
        this.forge.RepoHint.ShouldBe("project/repo");
        this.forge.CloneUrl("My Project/app").ShouldBe("https://dev.azure.com/contoso/My%20Project/_git/app");
        this.forge.WebUrl("My Project/app").AbsoluteUri.ShouldBe("https://dev.azure.com/contoso/My%20Project/_git/app");
        this.forge.WebUrl("My Project/app", "feature/x", "src/my file.cs").AbsoluteUri
            .ShouldBe("https://dev.azure.com/contoso/My%20Project/_git/app?version=GBfeature/x&path=/src/my%20file.cs");
    }

    [Fact]
    public void RunStates()
    {
        AzureDevOpsForge.RunState("postponed", null).ShouldBe("queued");
        AzureDevOpsForge.RunState("cancelling", null).ShouldBe("running");
        AzureDevOpsForge.RunState("completed", "failed").ShouldBe("failure");
    }
}

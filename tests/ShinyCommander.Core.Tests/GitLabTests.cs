using System.Text;
using System.Text.Json.Nodes;
using ShinyCommander.Core.Forges;
using ShinyCommander.Core.Forges.GitLab;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Tests;

public class GitLabProviderTests
{
    static readonly RemoteConnection GitLabDotCom = new() { Name = "GitLab", Protocol = RemoteProtocol.GitLab, UserName = FakeGitLab.Login };

    [Fact]
    public void LocatesProjects()
    {
        var provider = new GitLabProvider();
        provider.Locate("/").ShouldBeNull();
        provider.Locate("/acme∕tools").ShouldBeNull();
        provider.Locate("/acme∕tools/cli").ShouldBe(new ForgeLocation("acme/tools/cli", null, null));
        provider.Locate("/acme∕tools/cli/feature∕x/src/a.cs").ShouldBe(new ForgeLocation("acme/tools/cli", "feature/x", "src/a.cs"));
        provider.Locate("/alice/notes/main").ShouldBe(new ForgeLocation("alice/notes", "main", String.Empty));
    }

    [Fact]
    public void ReadsRemotesOnItsOwnServer()
    {
        var provider = new GitLabProvider();
        provider.RepoFromRemote(GitLabDotCom, "git@gitlab.com:acme/tools/cli.git").ShouldBe("acme/tools/cli");
        provider.RepoFromRemote(GitLabDotCom, "https://gitlab.com/alice/notes").ShouldBe("alice/notes");
        provider.RepoFromRemote(GitLabDotCom, "https://github.com/alice/notes.git").ShouldBeNull();

        var corp = new RemoteConnection { Name = "Corp", Protocol = RemoteProtocol.GitLab, UserName = "me", Host = "http://git.corp.com:8080" };
        provider.RepoFromRemote(corp, "ssh://git@git.corp.com:2222/team/app.git").ShouldBe("team/app");
        provider.RepoFromRemote(corp, "git@gitlab.com:team/app.git").ShouldBeNull();
    }

    [Fact]
    public void GitSignsInAsOauth2()
        => new GitLabProvider().GitAuthorization(GitLabDotCom, "tok").ShouldBe("basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("oauth2:tok")));

    [Fact]
    public void CountsDiffLines()
    {
        GitLabForge.CountLines("@@ -1,2 +1,3 @@\n a\n-b\n+c\n+d\n").ShouldBe((2, 1));
        GitLabForge.CountLines(null).ShouldBe((0, 0));
    }

    [Theory]
    [InlineData("created", "queued")]
    [InlineData("waiting_for_resource", "queued")]
    [InlineData("running", "running")]
    [InlineData("success", "success")]
    [InlineData("failed", "failure")]
    [InlineData("canceled", "cancelled")]
    [InlineData("manual", "skipped")]
    public void PipelineStates(string status, string state) => GitLabForge.RunState(status).ShouldBe(state);
}

public class GitLabFileSystemTests : IAsyncLifetime
{
    const string Cli = "acme/tools/cli";
    readonly FakeGitLab gitlab = new();
    IRemoteFileSystem fs = null!;

    static CancellationToken Ct => TestContext.Current.CancellationToken;

    static RemoteConnection Connection => new() { Name = "GitLab", Protocol = RemoteProtocol.GitLab, UserName = FakeGitLab.Login };

    public async ValueTask InitializeAsync()
    {
        GitLabFileSystem.SnapshotLifetime = TimeSpan.Zero;
        this.gitlab.AddProject(Cli, new Dictionary<string, string>
        {
            ["README.md"] = "hello",
            ["src/a.cs"] = "class A {}",
            ["src/deep/b.cs"] = "class B {}"
        });
        this.gitlab.Projects[Cli].Branches["feature/login"] = this.gitlab.Projects[Cli].Branches["main"];
        this.gitlab.AddProject("acme/web", new Dictionary<string, string> { ["index.html"] = "<html/>" });
        this.gitlab.AddProject("alice/notes", new Dictionary<string, string> { ["todo.md"] = "- x" });

        this.fs = await new GitLabProvider(this.gitlab).ConnectAsync(Connection, FakeGitLab.Token, Ct);
    }

    public async ValueTask DisposeAsync() => await this.fs.DisposeAsync();

    async Task<string[]> Names(string path) => (await this.fs.ListAsync(path, Ct)).Select(x => x.Name).Order(StringComparer.Ordinal).ToArray();

    static MemoryStream Text(string text) => new(Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task BadTokenAsksForANewOne()
    {
        await Should.ThrowAsync<RemoteAuthenticationException>(() => new GitLabProvider(this.gitlab).ConnectAsync(Connection, "nope", Ct));
        await Should.ThrowAsync<RemoteAuthenticationException>(() => new GitLabProvider(this.gitlab).ConnectAsync(Connection, null, Ct));
        await Should.ThrowAsync<RemoteAuthenticationException>(() => new GitLabProvider(this.gitlab).WhoAmIAsync(Connection, "nope", Ct));
    }

    [Fact]
    public async Task WhoAmI() => (await new GitLabProvider(this.gitlab).WhoAmIAsync(Connection, FakeGitLab.Token, Ct)).ShouldBe(FakeGitLab.Login);

    [Fact]
    public async Task ListsNamespacesProjectsBranchesAndFiles()
    {
        (await this.Names("/")).ShouldBe(["acme", "acme∕tools", "alice"]);
        (await this.Names("/acme")).ShouldBe(["web"]);
        (await this.Names("/acme∕tools")).ShouldBe(["cli"]);
        (await this.Names("/alice")).ShouldBe(["notes"]);
        (await this.Names("/acme∕tools/cli")).ShouldBe(["feature∕login", "main"]);
        (await this.Names("/acme∕tools/cli/main")).ShouldBe(["README.md", "src"]);
        (await this.Names("/acme∕tools/cli/feature∕login/src")).ShouldBe(["a.cs", "deep"]);
        (await this.Names("/acme∕tools/cli/main/src/deep")).ShouldBe(["b.cs"]);

        // the tree took several pages, pinned to the head commit
        this.gitlab.Log.Count(x => x.Contains("/repository/tree?", StringComparison.Ordinal)).ShouldBeGreaterThan(1);
        this.gitlab.Log.ShouldContain(x => x.Contains("projects/acme%2Ftools%2Fcli/repository/tree?ref=", StringComparison.Ordinal));

        var readme = (await this.fs.ListAsync("/acme∕tools/cli/main", Ct)).Single(x => x.Name == "README.md");
        readme.IsDirectory.ShouldBeFalse();
        readme.Modified.ShouldBe(FakeGitLab.InitDate.ToLocalTime());

        var item = await this.fs.GetItemAsync("/acme∕tools/cli/main/README.md", Ct);
        item!.Size.ShouldBe(5);
        item.Modified.ShouldBe(FakeGitLab.InitDate.ToLocalTime());
    }

    [Fact]
    public async Task MissingThingsAreNotFound()
    {
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/nobody", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/acme/nope", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/acme∕tools/cli/nope", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/acme∕tools/cli/main/nope", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/acme∕tools/cli/main/README.md", Ct));
        (await this.fs.GetItemAsync("/acme∕tools/cli/main/nope.txt", Ct)).ShouldBeNull();
        (await this.fs.GetItemAsync("/acme∕tools/cli/main/src", Ct))!.IsDirectory.ShouldBeTrue();
        (await this.fs.GetItemAsync("/acme∕tools/cli/nope", Ct)).ShouldBeNull();
        (await this.fs.GetItemAsync("/acme∕tools/nope", Ct)).ShouldBeNull();
        (await this.fs.GetItemAsync("/acme∕tools", Ct))!.Name.ShouldBe("acme∕tools");
        await Should.ThrowAsync<FileNotFoundException>(() => this.fs.OpenReadAsync("/acme∕tools/cli/main/nope.txt", Ct));
    }

    [Fact]
    public async Task ReadsFiles()
    {
        await using var stream = await this.fs.OpenReadAsync("/acme∕tools/cli/feature∕login/src/deep/b.cs", Ct);
        (await new StreamReader(stream).ReadToEndAsync(Ct)).ShouldBe("class B {}");
        this.gitlab.Log.ShouldContain("GET projects/acme%2Ftools%2Fcli/repository/files/src%2Fdeep%2Fb.cs/raw?ref=feature%2Flogin");
    }

    [Fact]
    public async Task WritingCommitsOnce()
    {
        await this.fs.WriteAsync("/acme∕tools/cli/main/src/c.cs", Text("new text"), 8, null, Ct);
        await this.fs.WriteAsync("/acme∕tools/cli/main/README.md", Text("changed"), 7, null, Ct);

        this.gitlab.Read(Cli, "main", "src/c.cs").ShouldBe("new text");
        this.gitlab.Read(Cli, "main", "README.md").ShouldBe("changed");
        this.gitlab.CommitCount(Cli, "main").ShouldBe(3);

        var commits = this.gitlab.CommitBodies;
        commits.Count.ShouldBe(2);
        commits[0]["branch"]!.GetValue<string>().ShouldBe("main");
        commits[0]["commit_message"]!.GetValue<string>().ShouldBe("Add src/c.cs (via Shiny Commander)");
        var create = commits[0]["actions"]!.AsArray().Single()!;
        create["action"]!.GetValue<string>().ShouldBe("create");
        create["file_path"]!.GetValue<string>().ShouldBe("src/c.cs");
        create["encoding"]!.GetValue<string>().ShouldBe("base64");
        commits[1]["actions"]![0]!["action"]!.GetValue<string>().ShouldBe("update");

        // the other branch is untouched, and the new file lists straight away
        this.gitlab.Read(Cli, "feature/login", "src/c.cs").ShouldBeNull();
        (await this.Names("/acme∕tools/cli/main/src")).ShouldContain("c.cs");
    }

    [Fact]
    public async Task WritesToBranchesWithSlashes()
    {
        await this.fs.WriteAsync("/acme∕tools/cli/feature∕login/x.txt", Text("x"), 1, null, Ct);
        this.gitlab.Read(Cli, "feature/login", "x.txt").ShouldBe("x");
        this.gitlab.Read(Cli, "main", "x.txt").ShouldBeNull();
    }

    [Fact]
    public async Task FolderRenameAndDeleteAreOneCommitEach()
    {
        await this.fs.RenameAsync("/acme∕tools/cli/main/src", "/acme∕tools/cli/main/lib", true, Ct);
        this.gitlab.Read(Cli, "main", "lib/deep/b.cs").ShouldBe("class B {}");
        this.gitlab.Read(Cli, "main", "src/a.cs").ShouldBeNull();
        this.gitlab.CommitCount(Cli, "main").ShouldBe(2);
        var moves = this.gitlab.CommitBodies[0]["actions"]!.AsArray();
        moves.Count.ShouldBe(2);
        moves.ShouldAllBe(x => x!["action"]!.GetValue<string>() == "move");
        moves.Select(x => x!["previous_path"]!.GetValue<string>()).Order().ShouldBe(["src/a.cs", "src/deep/b.cs"]);
        moves.ShouldAllBe(x => x!["content"] == null);

        await this.fs.DeleteDirectoryAsync("/acme∕tools/cli/main/lib", Ct);
        (await this.Names("/acme∕tools/cli/main")).ShouldBe(["README.md"]);
        this.gitlab.CommitBodies[1]["actions"]!.AsArray().Count.ShouldBe(2);

        await this.fs.RenameAsync("/acme∕tools/cli/main/README.md", "/acme∕tools/cli/main/READ.md", false, Ct);
        await this.fs.DeleteFileAsync("/acme∕tools/cli/main/READ.md", Ct);
        this.gitlab.Read(Cli, "main", "READ.md").ShouldBeNull();
        this.gitlab.CommitCount(Cli, "main").ShouldBe(5);
    }

    [Fact]
    public async Task NewFolderKeepsAGitkeep()
    {
        await this.fs.CreateDirectoryAsync("/acme∕tools/cli/main/docs", Ct);
        this.gitlab.Read(Cli, "main", "docs/.gitkeep").ShouldBe(String.Empty);
        (await this.Names("/acme∕tools/cli/main")).ShouldContain("docs");
    }

    [Fact]
    public async Task BranchesAreMadeAndDeleted()
    {
        await this.fs.CreateDirectoryAsync("/acme∕tools/cli/fix∕typo", Ct);
        this.gitlab.Projects[Cli].Branches["fix/typo"].ShouldBe(this.gitlab.Projects[Cli].Branches["main"]);
        (await this.Names("/acme∕tools/cli")).ShouldContain("fix∕typo");

        await Should.ThrowAsync<NotSupportedException>(() => this.fs.RenameAsync("/acme∕tools/cli/fix∕typo", "/acme∕tools/cli/fix∕spelling", true, Ct));

        await this.fs.DeleteDirectoryAsync("/acme∕tools/cli/fix∕typo", Ct);
        (await this.Names("/acme∕tools/cli")).ShouldNotContain("fix∕typo");

        await Should.ThrowAsync<IOException>(() => this.fs.DeleteDirectoryAsync("/acme∕tools/cli/main", Ct));
        this.gitlab.Projects[Cli].Branches.ShouldContainKey("main");
    }

    [Fact]
    public async Task ProjectsAreMadeButNeverDeleted()
    {
        await this.fs.CreateDirectoryAsync("/acme∕tools/notes", Ct);
        (await this.Names("/acme∕tools")).ShouldBe(["cli", "notes"]);
        var request = this.gitlab.Sent.Single(x => x.Request == "POST projects").Body!;
        request["visibility"]!.GetValue<string>().ShouldBe("private");
        request["initialize_with_readme"]!.GetValue<bool>().ShouldBeTrue();
        request["namespace_id"]!.GetValue<long>().ShouldBe(11);

        await Should.ThrowAsync<NotSupportedException>(() => this.fs.DeleteDirectoryAsync("/acme∕tools/notes", Ct));
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.DeleteDirectoryAsync("/acme", Ct));
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.CreateDirectoryAsync("/newgroup", Ct));
    }

    [Fact]
    public async Task FilesOnlyGoInsideBranches()
    {
        await Should.ThrowAsync<IOException>(() => this.fs.WriteAsync("/acme∕tools/cli/x.txt", new MemoryStream(), 0, null, Ct));
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.RenameAsync("/acme∕tools/cli/main/README.md", "/acme∕tools/cli/feature∕login/README.md", false, Ct));
    }
}

public class GitLabForgeTests : IAsyncLifetime
{
    const string Cli = "acme/tools/cli";
    readonly FakeGitLab gitlab = new();
    IRemoteFileSystem fs = null!;
    IForgeService forge = null!;

    static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var connection = new RemoteConnection { Name = "GitLab", Protocol = RemoteProtocol.GitLab, UserName = FakeGitLab.Login };
        this.fs = await new GitLabProvider(this.gitlab).ConnectAsync(connection, FakeGitLab.Token, Ct);
        this.forge = ((IForgeSession)this.fs).Forge;
    }

    public async ValueTask DisposeAsync() => await this.fs.DisposeAsync();

    [Fact]
    public async Task ListsEveryProjectToClone()
    {
        if (!this.gitlab.Projects.ContainsKey(Cli))
            this.gitlab.AddProject(Cli, new Dictionary<string, string> { ["a.txt"] = "a" });
        var repos = await this.forge.ListReposAsync(Ct);
        repos.ShouldContain(x => x.Repo == Cli && x.Name == "cli");
        this.gitlab.Log.ShouldContain(x => x.Contains("projects?membership=true", StringComparison.Ordinal));
    }

    static JsonObject User(string name) => new() { ["id"] = 1, ["username"] = name };

    static JsonObject MergeRequest(int iid, string title, bool draft = false, string state = "opened", string updated = "2026-03-01T10:00:00Z") => new()
    {
        ["id"] = 1000 + iid,
        ["iid"] = iid,
        ["title"] = title,
        ["state"] = state,
        ["draft"] = draft,
        ["author"] = User("bob"),
        ["created_at"] = "2026-02-01T10:00:00Z",
        ["updated_at"] = updated,
        ["web_url"] = $"https://gitlab.com/{Cli}/-/merge_requests/{iid}",
        ["source_branch"] = "feature/login",
        ["target_branch"] = "main",
        ["user_notes_count"] = 3,
        ["references"] = new JsonObject { ["full"] = $"{Cli}!{iid}" }
    };

    [Fact]
    public void Describes()
    {
        this.forge.Kind.ShouldBe(ForgeKind.GitLab);
        this.forge.Host.ShouldBe("gitlab.com");
        this.forge.Login.ShouldBe(FakeGitLab.Login);
        this.forge.Features.HasFlag(ForgeFeatures.Approve).ShouldBeTrue();
        this.forge.Features.HasFlag(ForgeFeatures.RequestChanges).ShouldBeFalse();
        this.forge.Features.HasFlag(ForgeFeatures.RebaseMerge).ShouldBeFalse();
        this.forge.LogsExtension.ShouldBe(".log");
        this.forge.WebUrl(Cli).ShouldBe(new Uri("https://gitlab.com/acme/tools/cli"));
        this.forge.WebUrl(Cli, "feature/x", "src/a b.cs").ShouldBe(new Uri("https://gitlab.com/acme/tools/cli/-/tree/feature/x/src/a%20b.cs"));
        this.forge.CloneUrl(Cli).ShouldBe("https://gitlab.com/acme/tools/cli.git");
    }

    [Fact]
    public async Task ListsMergeRequestsToReview()
    {
        this.gitlab.Canned["GET merge_requests"] = new JsonArray(MergeRequest(1, "Draft: login", draft: true), MergeRequest(2, "Fix typo"));

        var items = await this.forge.ListAsync(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Review, null), Ct);

        items.Count.ShouldBe(2);
        items.ShouldAllBe(x => x.Kind == "pull" && x.Repo == Cli && x.Author == "bob" && x.Comments == 3);
        items.Single(x => x.Number == "1").State.ShouldBe("draft");
        items.Single(x => x.Number == "2").State.ShouldBe("open");
        this.gitlab.Log.ShouldContain(x => x.StartsWith("GET merge_requests?state=opened&scope=all&reviewer_username=alice", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InvolvedMergesThreeSearchesWithoutDuplicates()
    {
        this.gitlab.Canned["GET merge_requests"] = new JsonArray(MergeRequest(1, "a", updated: "2026-03-01T10:00:00Z"), MergeRequest(2, "b", updated: "2026-03-02T10:00:00Z"));

        var items = await this.forge.ListAsync(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Involved, null), Ct);

        items.Select(x => x.Number).ShouldBe(["2", "1"]);
        this.gitlab.Log.Count(x => x.StartsWith("GET merge_requests?", StringComparison.Ordinal)).ShouldBe(3);
        this.gitlab.Log.ShouldContain(x => x.Contains("scope=assigned_to_me", StringComparison.Ordinal));
        this.gitlab.Log.ShouldContain(x => x.Contains("scope=created_by_me", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARepoNarrowsToThatProject()
    {
        this.gitlab.Canned[$"GET projects/{Cli}/merge_requests"] = new JsonArray(MergeRequest(5, "x"));

        var mine = await this.forge.ListAsync(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Mine, Cli), Ct);
        mine.Single().Repo.ShouldBe(Cli);
        this.gitlab.Log.ShouldContain(x => x.StartsWith("GET projects/acme%2Ftools%2Fcli/merge_requests?state=opened&scope=created_by_me", StringComparison.Ordinal));

        await this.forge.ListAsync(new ForgeQuery(ForgeList.Pulls, ForgeFilters.All, Cli), Ct);
        this.gitlab.Log.ShouldContain(x => x.StartsWith("GET projects/acme%2Ftools%2Fcli/merge_requests?state=opened&scope=all", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ListsIssues()
    {
        this.gitlab.Canned["GET issues"] = new JsonArray(new JsonObject
        {
            ["id"] = 9, ["iid"] = 4, ["title"] = "Crash", ["state"] = "opened", ["author"] = User("carol"),
            ["created_at"] = "2026-02-01T10:00:00Z", ["updated_at"] = "2026-02-02T10:00:00Z",
            ["web_url"] = $"https://gitlab.com/{Cli}/-/issues/4", ["user_notes_count"] = 1
        });

        var items = await this.forge.ListAsync(new ForgeQuery(ForgeList.Issues, ForgeFilters.Assigned, null), Ct);

        // no references here: the project comes from the web URL
        items.Single().ShouldBe(new ForgeItem
        {
            Kind = "issue", Repo = Cli, Number = "4", Title = "Crash", Author = "carol", State = "open", Comments = 1,
            Updated = items[0].Updated, HtmlUrl = $"https://gitlab.com/{Cli}/-/issues/4"
        });
        this.gitlab.Log.ShouldContain(x => x.StartsWith("GET issues?state=opened&scope=assigned_to_me", StringComparison.Ordinal));
    }

    static JsonObject Todo(long id, string state, string targetType, string action, long iid, string targetState = "opened") => new()
    {
        ["id"] = id,
        ["project"] = new JsonObject { ["path_with_namespace"] = Cli },
        ["author"] = User("bob"),
        ["action_name"] = action,
        ["target_type"] = targetType,
        ["target"] = new JsonObject { ["iid"] = iid, ["title"] = $"Target {iid}", ["state"] = targetState, ["author"] = User("bob"), ["web_url"] = "https://gitlab.com/x" },
        ["target_url"] = $"https://gitlab.com/{Cli}/-/issues/{iid}",
        ["state"] = state,
        ["created_at"] = "2026-03-01T10:00:00Z"
    };

    [Fact]
    public async Task ToDosAreNotifications()
    {
        this.gitlab.Canned["GET todos"] = new JsonArray(
            Todo(7, "pending", "MergeRequest", "review_requested", 12),
            Todo(8, "done", "Issue", "directly_addressed", 4));

        var items = await this.forge.ListAsync(new ForgeQuery(ForgeList.Notifications, ForgeFilters.All, null, IncludeRead: true), Ct);

        this.gitlab.Log.ShouldContain(x => x.StartsWith("GET todos?state=pending", StringComparison.Ordinal));
        this.gitlab.Log.ShouldContain(x => x.StartsWith("GET todos?state=done", StringComparison.Ordinal));
        var review = items.First(x => x.Number == "7");
        review.Kind.ShouldBe("notification");
        review.Repo.ShouldBe(Cli);
        review.Unread.ShouldBeTrue();
        review.Reason.ShouldBe("review requested");
        review.TargetKind.ShouldBe("pull");
        review.TargetNumber.ShouldBe("12");
        review.Target!.Number.ShouldBe("12");
        var issue = items.First(x => x.Number == "8");
        issue.Unread.ShouldBeFalse();
        issue.TargetKind.ShouldBe("issue");

        await this.forge.MarkReadAsync(review, Ct);
        this.gitlab.Sent.ShouldContain(x => x.Request == "POST todos/7/mark_as_done");
    }

    [Fact]
    public async Task MentionedIssuesComeFromToDos()
    {
        this.gitlab.Canned["GET todos"] = new JsonArray(
            Todo(1, "pending", "Issue", "mentioned", 4),
            Todo(2, "pending", "Issue", "assigned", 5),
            Todo(3, "done", "Issue", "mentioned", 6, targetState: "closed"));

        var items = await this.forge.ListAsync(new ForgeQuery(ForgeList.Issues, ForgeFilters.Mentioned, null), Ct);

        // one call per state answers the same here - still one row for #4
        items.Select(x => x.Number).ShouldBe(["4"]);
        items[0].Kind.ShouldBe("issue");
        items[0].Repo.ShouldBe(Cli);
    }

    [Fact]
    public async Task PipelinesAreRuns()
    {
        this.gitlab.Canned[$"GET projects/{Cli}/pipelines"] = new JsonArray(
            new JsonObject { ["id"] = 50, ["iid"] = 5, ["status"] = "failed", ["ref"] = "main", ["source"] = "push", ["web_url"] = "https://gitlab.com/p/50", ["updated_at"] = "2026-03-01T10:00:00Z" },
            new JsonObject { ["id"] = 51, ["iid"] = 6, ["status"] = "pending", ["ref"] = "feature/x", ["source"] = "merge_request_event" });

        var runs = await this.forge.ListAsync(new ForgeQuery(ForgeList.Runs, ForgeFilters.All, Cli), Ct);

        runs.Select(x => x.State).ShouldBe(["failure", "queued"]);
        runs[0].Kind.ShouldBe("run");
        runs[0].Number.ShouldBe("50");
        runs[0].Branch.ShouldBe("main");
        runs[0].Event.ShouldBe("push");
        runs[0].Workflow.ShouldBe("Pipeline #5");
        (await this.forge.ListAsync(new ForgeQuery(ForgeList.Runs, ForgeFilters.All, null), Ct)).ShouldBeEmpty();

        await this.forge.RerunAsync(runs[0], Ct);
        await this.forge.CancelRunAsync(runs[1], Ct);
        this.gitlab.Sent.ShouldContain(x => x.Request == $"POST projects/{Cli}/pipelines/50/retry");
        this.gitlab.Sent.ShouldContain(x => x.Request == $"POST projects/{Cli}/pipelines/51/cancel");
    }

    [Fact]
    public async Task RunLogsJoinEveryJob()
    {
        this.gitlab.Canned[$"GET projects/{Cli}/pipelines/50/jobs"] = new JsonArray(
            new JsonObject { ["id"] = 2, ["name"] = "test", ["status"] = "failed", ["stage"] = "test" },
            new JsonObject { ["id"] = 1, ["name"] = "build", ["status"] = "success", ["stage"] = "build" },
            new JsonObject { ["id"] = 3, ["name"] = "deploy", ["status"] = "created", ["stage"] = "deploy" });
        this.gitlab.Texts[$"GET projects/{Cli}/jobs/1/trace"] = "built\n";
        this.gitlab.Texts[$"GET projects/{Cli}/jobs/2/trace"] = "1 failed\n";
        var run = new ForgeItem { Kind = "run", Repo = Cli, Number = "50", Title = "x" };

        await using var stream = await this.forge.OpenRunLogsAsync(run, Ct);
        var text = await new StreamReader(stream).ReadToEndAsync(Ct);

        text.ShouldBe("===== build / build (success) =====\nbuilt\n\n===== test / test (failed) =====\n1 failed\n\n===== deploy / deploy (created) =====\n(no log)\n");
    }

    [Fact]
    public async Task MergeRequestDetail()
    {
        var mr = MergeRequest(3, "Login");
        mr["description"] = "Adds login";
        mr["head_pipeline"] = new JsonObject { ["id"] = 77, ["status"] = "running" };
        this.gitlab.Canned[$"GET projects/{Cli}/merge_requests/3"] = mr;
        this.gitlab.Canned[$"GET projects/{Cli}/merge_requests/3/notes"] = new JsonArray(
            new JsonObject { ["id"] = 1, ["body"] = "added 1 commit", ["author"] = User("bob"), ["created_at"] = "2026-02-01T10:00:00Z", ["system"] = true },
            new JsonObject { ["id"] = 2, ["body"] = "Looks good", ["author"] = User("carol"), ["created_at"] = "2026-02-02T10:00:00Z", ["system"] = false });
        // no /diffs on this server (before 15.7) - /changes answers instead
        this.gitlab.Canned[$"GET projects/{Cli}/merge_requests/3/changes"] = new JsonObject
        {
            ["changes"] = new JsonArray(
                new JsonObject { ["old_path"] = "a.cs", ["new_path"] = "a.cs", ["diff"] = "@@ -1,2 +1,2 @@\n-old\n+new\n+more\n" },
                new JsonObject { ["old_path"] = "gone.cs", ["new_path"] = "gone.cs", ["deleted_file"] = true, ["diff"] = "@@ -1 +0,0 @@\n-x\n" })
        };
        this.gitlab.Canned[$"GET projects/{Cli}/pipelines/77/jobs"] = new JsonArray(
            new JsonObject { ["id"] = 2, ["name"] = "test", ["status"] = "running" },
            new JsonObject { ["id"] = 1, ["name"] = "build", ["status"] = "success", ["web_url"] = "https://gitlab.com/j/1" });

        var detail = await this.forge.GetDetailAsync(new ForgeItem { Kind = "pull", Repo = Cli, Number = "3", Title = "Login" }, Ct);

        detail.IsPull.ShouldBeTrue();
        detail.State.ShouldBe("open");
        detail.Body.ShouldBe("Adds login");
        detail.SourceBranch.ShouldBe("feature/login");
        detail.TargetBranch.ShouldBe("main");
        detail.Comments.Select(x => x.Body).ShouldBe(["Looks good"]);
        detail.Files.Select(x => (x.Name, x.Additions, x.Deletions)).ShouldBe([("a.cs", 2, 1), ("gone.cs", 0, 1)]);
        (detail.Additions, detail.Deletions, detail.ChangedFiles).ShouldBe((2, 2, 2));
        detail.Checks.ShouldBe([new ForgeCheck("build", "completed", "success", "https://gitlab.com/j/1"), new ForgeCheck("test", "running", null, null)]);
        detail.CanMerge.ShouldBeTrue();
    }

    [Fact]
    public async Task IssueDetail()
    {
        this.gitlab.Canned[$"GET projects/{Cli}/issues/4"] = new JsonObject
        {
            ["id"] = 9, ["iid"] = 4, ["title"] = "Crash", ["state"] = "closed", ["author"] = User("carol"), ["description"] = "It crashes",
            ["created_at"] = "2026-02-01T10:00:00Z", ["updated_at"] = "2026-02-02T10:00:00Z", ["web_url"] = "https://gitlab.com/i/4"
        };
        this.gitlab.Canned[$"GET projects/{Cli}/issues/4/notes"] = new JsonArray();

        var detail = await this.forge.GetDetailAsync(new ForgeItem { Kind = "issue", Repo = Cli, Number = "4", Title = "Crash" }, Ct);

        detail.IsPull.ShouldBeFalse();
        detail.State.ShouldBe("closed");
        detail.Body.ShouldBe("It crashes");
        detail.Author.ShouldBe("carol");
    }

    [Fact]
    public async Task ActsOnMergeRequestsAndIssues()
    {
        var pull = new ForgeItem { Kind = "pull", Repo = Cli, Number = "3", Title = "x" };
        var issue = new ForgeItem { Kind = "issue", Repo = Cli, Number = "4", Title = "y" };

        await this.forge.ReviewAsync(pull, ForgeReview.Approve, "LGTM", Ct);
        await this.forge.MergeAsync(pull, ForgeMerge.Squash, Ct);
        await this.forge.CommentAsync(issue, "thanks", Ct);
        await this.forge.SetOpenAsync(issue, false, Ct);
        await this.forge.SetOpenAsync(pull, true, Ct);

        var sent = this.gitlab.Sent;
        sent.Select(x => x.Request).ShouldBe([
            $"POST projects/{Cli}/merge_requests/3/notes",
            $"POST projects/{Cli}/merge_requests/3/approve",
            $"PUT projects/{Cli}/merge_requests/3/merge",
            $"POST projects/{Cli}/issues/4/notes",
            $"PUT projects/{Cli}/issues/4",
            $"PUT projects/{Cli}/merge_requests/3"
        ]);
        sent[0].Body!["body"]!.GetValue<string>().ShouldBe("LGTM");
        sent[2].Body!["squash"]!.GetValue<bool>().ShouldBeTrue();
        sent[4].Body!["state_event"]!.GetValue<string>().ShouldBe("close");
        sent[5].Body!["state_event"]!.GetValue<string>().ShouldBe("reopen");

        await Should.ThrowAsync<NotSupportedException>(() => this.forge.ReviewAsync(pull, ForgeReview.RequestChanges, "no", Ct));
        await Should.ThrowAsync<NotSupportedException>(() => this.forge.MergeAsync(pull, ForgeMerge.Rebase, Ct));
    }
}

using System.Text;
using System.Text.Json.Nodes;
using ShinyCommander.Core.Forges;
using ShinyCommander.Core.Forges.Gitea;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Tests;

/// <summary>The Gitea file system tests change its static knobs (snapshot lifetime, tree pages) - one at a time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class GiteaCollection
{
    public const string Name = "Gitea";
}

static class GiteaSetup
{
    public static RemoteConnection Connection(string host = "https://git.example.com") => new()
    {
        Name = "Gitea",
        Protocol = RemoteProtocol.Gitea,
        UserName = FakeGitea.Login,
        Host = host
    };

    public static async Task<GiteaFileSystem> ConnectAsync(FakeGitea gitea)
        => (GiteaFileSystem)await new GiteaProvider(gitea).ConnectAsync(Connection(), FakeGitea.Token, TestContext.Current.CancellationToken);
}

public class GiteaProviderTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WhoAmIReadsTheLogin()
    {
        var provider = new GiteaProvider(new FakeGitea());
        (await provider.WhoAmIAsync(GiteaSetup.Connection(), FakeGitea.Token, Ct)).ShouldBe(FakeGitea.Login);
        await Should.ThrowAsync<RemoteAuthenticationException>(() => provider.WhoAmIAsync(GiteaSetup.Connection(), "nope", Ct));
    }

    [Fact]
    public async Task BadTokenAsksAgain()
    {
        var provider = new GiteaProvider(new FakeGitea());
        await Should.ThrowAsync<RemoteAuthenticationException>(() => provider.ConnectAsync(GiteaSetup.Connection(), "nope", Ct));
        await Should.ThrowAsync<RemoteAuthenticationException>(() => provider.ConnectAsync(GiteaSetup.Connection(), null, Ct));
    }

    [Fact]
    public void LocatesRepositories()
    {
        var provider = new GiteaProvider();
        provider.Locate("/").ShouldBeNull();
        provider.Locate("/gopher").ShouldBeNull();
        provider.Locate("/gopher/app").ShouldBe(new ForgeLocation("gopher/app", null, null));
        provider.Locate("/gopher/app/main").ShouldBe(new ForgeLocation("gopher/app", "main", String.Empty));
        provider.Locate("/gopher/app/feature∕x/src/a.cs").ShouldBe(new ForgeLocation("gopher/app", "feature/x", "src/a.cs"));
        provider.Locate("/gopher/app/@releases/v1").ShouldBe(new ForgeLocation("gopher/app", null, null));
    }

    [Theory]
    [InlineData("http://nas.local:3000", "http://nas.local:3000/gopher/app.git", "gopher/app")]
    [InlineData("http://nas.local:3000", "ssh://git@nas.local:2222/gopher/app.git", "gopher/app")]
    [InlineData("http://nas.local:3000", "git@nas.local:gopher/app.git", "gopher/app")]
    [InlineData("http://nas.local:3000", "https://github.com/gopher/app.git", null)]
    [InlineData("http://nas.local:3000", "http://nas.local:3000/a/b/c.git", null)]
    [InlineData("https://Git.Example.com/", "https://git.example.com/gopher/app", "gopher/app")]
    [InlineData("https://example.com/git", "https://example.com/git/gopher/app.git", "gopher/app")]
    [InlineData("https://example.com/git", "git@example.com:gopher/app.git", "gopher/app")]
    public void RepositoryFromRemote(string host, string remote, string? expected)
        => new GiteaProvider().RepoFromRemote(GiteaSetup.Connection(host), remote).ShouldBe(expected);

    [Fact]
    public void GitSignsInWithTheLogin()
        => new GiteaProvider().GitAuthorization(GiteaSetup.Connection(), "tok").ShouldBe(GitRemoteUrl.Basic(FakeGitea.Login, "tok"));

    [Fact]
    public void WebAndCloneUrlsKeepHttpAndPort()
    {
        using var client = new GiteaClient("tok", "http://nas.local:3000");
        var forge = new GiteaForge(client, FakeGitea.Login);
        forge.Host.ShouldBe("http://nas.local:3000");
        forge.WebUrl("gopher/app").AbsoluteUri.ShouldBe("http://nas.local:3000/gopher/app");
        forge.WebUrl("gopher/app", "feature/x", "my docs/a.md").AbsoluteUri.ShouldBe("http://nas.local:3000/gopher/app/src/branch/feature/x/my%20docs/a.md");
        forge.CloneUrl("gopher/app").ShouldBe("http://nas.local:3000/gopher/app.git");
    }

    [Fact]
    public void SplitsADiffPerFile()
    {
        const string diff = """
            diff --git a/src/a.cs b/src/a.cs
            index 111..222 100644
            --- a/src/a.cs
            +++ b/src/a.cs
            @@ -1,2 +1,3 @@
            -old
            +new
            +more
             same
            diff --git a/logo.png b/logo.png
            new file mode 100644
            Binary files /dev/null and b/logo.png differ
            diff --git a/gone.txt b/gone.txt
            deleted file mode 100644
            --- a/gone.txt
            +++ /dev/null
            @@ -1 +0,0 @@
            -bye
            """;
        var files = GiteaForge.SplitDiff(diff);
        files.Keys.Order().ShouldBe(["gone.txt", "logo.png", "src/a.cs"]);
        files["src/a.cs"].ShouldBe(("@@ -1,2 +1,3 @@\n-old\n+new\n+more\n same", 2, 1));
        files["logo.png"].Patch.ShouldBeNull();
        files["gone.txt"].Deletions.ShouldBe(1);
    }
}

[Collection(GiteaCollection.Name)]
public class GiteaFileSystemTests : IAsyncLifetime
{
    readonly FakeGitea gitea = new();
    GiteaFileSystem fs = null!;

    static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        GiteaFileSystem.SnapshotLifetime = TimeSpan.Zero;
        this.gitea.AddRepo("gopher/app", new Dictionary<string, string>
        {
            ["README.md"] = "hello",
            ["src/a.cs"] = "class A {}",
            ["src/deep/b.cs"] = "class B {}"
        });
        this.gitea.Branches["gopher/app"]["feature/login"] = this.gitea.Branches["gopher/app"]["main"];
        this.gitea.AddRepo("team/lib", new Dictionary<string, string> { ["x.txt"] = "x" });
        this.fs = await GiteaSetup.ConnectAsync(this.gitea);
    }

    public async ValueTask DisposeAsync() => await this.fs.DisposeAsync();

    async Task<string[]> Names(string path) => (await this.fs.ListAsync(path, Ct)).Select(x => x.Name).Order(StringComparer.Ordinal).ToArray();

    static MemoryStream Text(string text) => new(Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task ListsAccountsReposBranchesAndFiles()
    {
        (await this.Names("/")).ShouldBe(["gopher", "team"]);
        // user/repos lists team/lib too - it belongs in team's folder, not mine
        (await this.Names("/gopher")).ShouldBe(["app"]);
        (await this.Names("/team")).ShouldBe(["lib"]);
        (await this.Names("/gopher/app")).ShouldBe(["@releases", "feature∕login", "main"]);
        (await this.Names("/gopher/app/main")).ShouldBe(["README.md", "src"]);
        (await this.Names("/gopher/app/feature∕login/src")).ShouldBe(["a.cs", "deep"]);

        var readme = (await this.fs.ListAsync("/gopher/app/main", Ct)).Single(x => x.Name == "README.md");
        readme.IsDirectory.ShouldBeFalse();
        readme.Size.ShouldBe(5);
        readme.Modified.ShouldBe(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).ToLocalTime());
        this.gitea.Requests.ShouldContain(x => x.Line == "GET repos/gopher/app/branches/main");
    }

    [Fact]
    public async Task MissingThingsAreNotFound()
    {
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/gopher/nope", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/gopher/app/nope", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/gopher/app/main/nope", Ct));
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/gopher/app/main/README.md", Ct));
        (await this.fs.GetItemAsync("/gopher/app/main/nope.txt", Ct)).ShouldBeNull();
        (await this.fs.GetItemAsync("/gopher/app/main/src", Ct))!.IsDirectory.ShouldBeTrue();
        (await this.fs.GetItemAsync("/gopher/app/feature∕login", Ct))!.Name.ShouldBe("feature∕login");
        (await this.fs.GetItemAsync("/gopher/app/nope", Ct)).ShouldBeNull();
        (await this.fs.GetItemAsync("/gopher/nope", Ct)).ShouldBeNull();
        (await this.fs.GetItemAsync("/team", Ct))!.IsDirectory.ShouldBeTrue();
    }

    [Fact]
    public async Task ReadsThroughTheMediaEndpoint()
    {
        await using var stream = await this.fs.OpenReadAsync("/gopher/app/feature∕login/src/deep/b.cs", Ct);
        (await new StreamReader(stream).ReadToEndAsync(Ct)).ShouldBe("class B {}");
        this.gitea.Requests.ShouldContain(x => x.Line == "GET repos/gopher/app/media/src/deep/b.cs");
        await Should.ThrowAsync<FileNotFoundException>(() => this.fs.OpenReadAsync("/gopher/app/main/src", Ct));
    }

    [Fact]
    public async Task PagesThroughABigTree()
    {
        // two entries a page: "truncated" on every page, the total count says when it's all there
        this.gitea.TreePageCap = 2;
        (await this.Names("/gopher/app/main/src/deep")).ShouldBe(["b.cs"]);
        this.gitea.Requests.Count(x => x.Line.StartsWith("GET repos/gopher/app/git/trees/", StringComparison.Ordinal)).ShouldBe(3);
    }

    [Fact]
    public async Task FallsBackToTheContentsApi()
    {
        this.gitea.TreePageCap = 1;
        var pages = GiteaFileSystem.MaxTreePages;
        GiteaFileSystem.MaxTreePages = 1;
        try
        {
            (await this.Names("/gopher/app/main/src")).ShouldBe(["a.cs", "deep"]);
            (await this.fs.GetItemAsync("/gopher/app/main/src/deep/b.cs", Ct))!.Size.ShouldBe(10);
            this.gitea.Requests.ShouldContain(x => x.Line == "GET repos/gopher/app/contents/src");

            await this.fs.DeleteDirectoryAsync("/gopher/app/main/src", Ct);
            this.gitea.Read("gopher/app", "main", "src/deep/b.cs").ShouldBeNull();
            this.gitea.Changes.Single()["files"]!.AsArray().Count.ShouldBe(2);
        }
        finally
        {
            GiteaFileSystem.MaxTreePages = pages;
        }
    }

    [Fact]
    public async Task EachWriteIsOneChangeFilesCommit()
    {
        var readmeSha = this.gitea.BlobSha("gopher/app", "main", "README.md");
        await this.fs.WriteAsync("/gopher/app/main/src/c.cs", Text("new text"), 8, null, Ct);
        await this.fs.WriteAsync("/gopher/app/main/README.md", Text("new text"), 8, null, Ct);

        this.gitea.Read("gopher/app", "main", "src/c.cs").ShouldBe("new text");
        this.gitea.Read("gopher/app", "main", "README.md").ShouldBe("new text");
        this.gitea.CommitCount("gopher/app", "main").ShouldBe(3);

        var changes = this.gitea.Changes;
        changes.Count.ShouldBe(2);
        var add = changes[0]["files"]![0]!;
        add["operation"]!.GetValue<string>().ShouldBe("create");
        add["path"]!.GetValue<string>().ShouldBe("src/c.cs");
        add["sha"].ShouldBeNull();
        changes[0]["branch"]!.GetValue<string>().ShouldBe("main");
        changes[0]["message"]!.GetValue<string>().ShouldBe("Add src/c.cs (via Shiny Commander)");

        var update = changes[1]["files"]![0]!;
        update["operation"]!.GetValue<string>().ShouldBe("update");
        update["sha"]!.GetValue<string>().ShouldBe(readmeSha);
        this.gitea.HeadMessage("gopher/app", "main").ShouldBe("Update README.md (via Shiny Commander)");

        // the other branch is untouched, and the new file lists straight away
        this.gitea.Read("gopher/app", "feature/login", "src/c.cs").ShouldBeNull();
        (await this.Names("/gopher/app/main/src")).ShouldContain("c.cs");
    }

    [Fact]
    public async Task WritesToBranchesWithSlashes()
    {
        await this.fs.WriteAsync("/gopher/app/feature∕login/x.txt", Text("x"), 1, null, Ct);
        this.gitea.Read("gopher/app", "feature/login", "x.txt").ShouldBe("x");
        this.gitea.Changes.Single()["branch"]!.GetValue<string>().ShouldBe("feature/login");
    }

    [Fact]
    public async Task RetriesWhenAShaWentStale()
    {
        // someone else changes the README between our reading the tree and our commit
        this.gitea.BeforeChange = () =>
        {
            this.gitea.BeforeChange = null;
            var head = this.gitea.Branches["gopher/app"]["main"];
            var files = new Dictionary<string, FakeGitea.Blob>(this.gitea.Commits[head].Files)
            {
                ["README.md"] = new("f".PadLeft(40, 'f'), Encoding.UTF8.GetBytes("theirs"))
            };
            var sha = "e".PadLeft(40, 'e');
            this.gitea.Commits[sha] = new FakeGitea.Commit(files, head, "theirs", DateTime.UtcNow);
            this.gitea.Branches["gopher/app"]["main"] = sha;
        };

        await this.fs.WriteAsync("/gopher/app/main/README.md", Text("mine"), 4, null, Ct);

        this.gitea.Read("gopher/app", "main", "README.md").ShouldBe("mine");
        this.gitea.Changes.Count.ShouldBe(2);
        var head = this.gitea.Commits[this.gitea.Branches["gopher/app"]["main"]];
        this.gitea.Commits[head.Parent!].Message.ShouldBe("theirs");
    }

    [Fact]
    public async Task FolderRenameAndDeleteAreOneCommitEach()
    {
        var aSha = this.gitea.BlobSha("gopher/app", "main", "src/a.cs");
        await this.fs.RenameAsync("/gopher/app/main/src", "/gopher/app/main/lib", true, Ct);
        this.gitea.Read("gopher/app", "main", "lib/deep/b.cs").ShouldBe("class B {}");
        this.gitea.Read("gopher/app", "main", "lib/a.cs").ShouldBe("class A {}");
        this.gitea.Read("gopher/app", "main", "src/a.cs").ShouldBeNull();
        this.gitea.CommitCount("gopher/app", "main").ShouldBe(2);

        var moves = this.gitea.Changes.Single()["files"]!.AsArray();
        moves.Count.ShouldBe(2);
        moves.ShouldAllBe(x => x!["operation"]!.GetValue<string>() == "update");
        var moveA = moves.Single(x => x!["from_path"]!.GetValue<string>() == "src/a.cs")!;
        moveA["path"]!.GetValue<string>().ShouldBe("lib/a.cs");
        moveA["sha"]!.GetValue<string>().ShouldBe(aSha);

        await this.fs.DeleteDirectoryAsync("/gopher/app/main/lib", Ct);
        (await this.Names("/gopher/app/main")).ShouldBe(["README.md"]);
        var deletes = this.gitea.Changes[1]["files"]!.AsArray();
        deletes.Select(x => x!["path"]!.GetValue<string>()).Order().ShouldBe(["lib/a.cs", "lib/deep/b.cs"]);
        deletes.ShouldAllBe(x => x!["operation"]!.GetValue<string>() == "delete" && x["sha"] != null);

        await this.fs.DeleteFileAsync("/gopher/app/main/README.md", Ct);
        this.gitea.Read("gopher/app", "main", "README.md").ShouldBeNull();
        this.gitea.CommitCount("gopher/app", "main").ShouldBe(4);
    }

    [Fact]
    public async Task RenamesAFile()
    {
        await this.fs.RenameAsync("/gopher/app/main/README.md", "/gopher/app/main/README.txt", false, Ct);
        this.gitea.Read("gopher/app", "main", "README.txt").ShouldBe("hello");
        this.gitea.Read("gopher/app", "main", "README.md").ShouldBeNull();
        this.gitea.HeadMessage("gopher/app", "main").ShouldBe("Rename README.md to README.txt (via Shiny Commander)");
    }

    [Fact]
    public async Task NewFolderKeepsAGitkeep()
    {
        await this.fs.CreateDirectoryAsync("/gopher/app/main/docs", Ct);
        this.gitea.Read("gopher/app", "main", "docs/.gitkeep").ShouldBe(String.Empty);
        this.gitea.Changes.Single()["files"]![0]!["operation"]!.GetValue<string>().ShouldBe("create");
    }

    [Fact]
    public async Task BranchesAreMadeRenamedAndDeleted()
    {
        await this.fs.CreateDirectoryAsync("/gopher/app/fix∕typo", Ct);
        this.gitea.Branches["gopher/app"]["fix/typo"].ShouldBe(this.gitea.Branches["gopher/app"]["main"]);
        var made = this.gitea.Requests.Single(x => x.Line == "POST repos/gopher/app/branches").Body!;
        made["old_branch_name"]!.GetValue<string>().ShouldBe("main");

        await this.fs.RenameAsync("/gopher/app/fix∕typo", "/gopher/app/fix∕spelling", true, Ct);
        (await this.Names("/gopher/app")).ShouldContain("fix∕spelling");

        this.gitea.CanRenameBranches = false;
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.RenameAsync("/gopher/app/fix∕spelling", "/gopher/app/other", true, Ct));

        await this.fs.DeleteDirectoryAsync("/gopher/app/fix∕spelling", Ct);
        (await this.Names("/gopher/app")).ShouldNotContain("fix∕spelling");

        await Should.ThrowAsync<IOException>(() => this.fs.DeleteDirectoryAsync("/gopher/app/main", Ct));
        this.gitea.Branches["gopher/app"].ShouldContainKey("main");
    }

    [Fact]
    public async Task RepositoriesAreMadeButNeverDeleted()
    {
        await this.fs.CreateDirectoryAsync("/gopher/notes", Ct);
        await this.fs.CreateDirectoryAsync("/team/tool", Ct);
        (await this.Names("/gopher")).ShouldContain("notes");
        (await this.Names("/team")).ShouldContain("tool");
        this.gitea.Requests.Single(x => x.Line == "POST user/repos").Body!["private"]!.GetValue<bool>().ShouldBeTrue();
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.DeleteDirectoryAsync("/gopher/notes", Ct));
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.DeleteDirectoryAsync("/gopher", Ct));
    }

    [Fact]
    public async Task FilesOnlyGoInsideBranches()
    {
        await Should.ThrowAsync<IOException>(() => this.fs.WriteAsync("/gopher/app/x.txt", new MemoryStream(), 0, null, Ct));
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.RenameAsync("/gopher/app/main/README.md", "/gopher/app/feature∕login/README.md", false, Ct));
    }

    [Fact]
    public void OffersItsForge()
    {
        IRemoteFileSystem remote = this.fs;
        var forge = remote.ShouldBeAssignableTo<IForgeSession>()!.Forge;
        forge.Kind.ShouldBe(ForgeKind.Gitea);
        forge.Host.ShouldBe(FakeGitea.Host);
        forge.Login.ShouldBe(FakeGitea.Login);
    }
}

[Collection(GiteaCollection.Name)]
public class GiteaReleaseTests : IAsyncLifetime
{
    readonly FakeGitea gitea = new();
    GiteaFileSystem fs = null!;
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        this.gitea.AddRepo("gopher/app", new Dictionary<string, string> { ["README.md"] = "hi" });
        this.gitea.Releases["gopher/app"] = [new FakeGitea.Release { Id = 1, Tag = "v1.0", Assets = { ["app.zip"] = (11, Encoding.UTF8.GetBytes("zip bytes")) } }];
        this.fs = await GiteaSetup.ConnectAsync(this.gitea);
    }

    public async ValueTask DisposeAsync() => await this.fs.DisposeAsync();

    [Fact]
    public async Task ReleasesAreFoldersOfAttachments()
    {
        (await this.fs.ListAsync("/gopher/app/@releases", Ct)).Select(x => x.Name).ShouldBe(["v1.0"]);
        var assets = await this.fs.ListAsync("/gopher/app/@releases/v1.0", Ct);
        assets.Single().Name.ShouldBe("app.zip");
        assets.Single().Size.ShouldBe(9);

        // browser_download_url names a stale ROOT_URL (localhost:3000) - the download goes to the server we know
        await using var stream = await this.fs.OpenReadAsync("/gopher/app/@releases/v1.0/app.zip", Ct);
        (await new StreamReader(stream).ReadToEndAsync(Ct)).ShouldBe("zip bytes");
        this.gitea.Requests.ShouldContain(x => x.Line == "GET gopher/app/releases/download/v1.0/app.zip");

        (await this.fs.GetItemAsync("/gopher/app/@releases/v1.0/nope.zip", Ct)).ShouldBeNull();
        (await this.fs.GetItemAsync("/gopher/app/@releases/v1.0", Ct))!.IsDirectory.ShouldBeTrue();
        await Should.ThrowAsync<DirectoryNotFoundException>(() => this.fs.ListAsync("/gopher/app/@releases/v9", Ct));
    }

    [Fact]
    public async Task UploadsReplaceRenameAndDelete()
    {
        var bytes = Encoding.UTF8.GetBytes("new");
        await this.fs.WriteAsync("/gopher/app/@releases/v1.0/notes.txt", new MemoryStream(bytes), bytes.Length, null, Ct);
        await this.fs.WriteAsync("/gopher/app/@releases/v1.0/app.zip", new MemoryStream(bytes), bytes.Length, null, Ct);
        var release = this.gitea.Releases["gopher/app"][0];
        release.Assets.Keys.Order().ShouldBe(["app.zip", "notes.txt"]);
        Encoding.UTF8.GetString(release.Assets["app.zip"].Bytes).ShouldBe("new");

        // the old app.zip went first
        var lines = this.gitea.Requests.Select(x => x.Line).ToList();
        lines.IndexOf("DELETE repos/gopher/app/releases/1/assets/11").ShouldBeLessThan(lines.LastIndexOf("POST repos/gopher/app/releases/1/assets"));

        await this.fs.RenameAsync("/gopher/app/@releases/v1.0/notes.txt", "/gopher/app/@releases/v1.0/NOTES.md", false, Ct);
        release.Assets.Keys.ShouldContain("NOTES.md");

        await this.fs.DeleteFileAsync("/gopher/app/@releases/v1.0/NOTES.md", Ct);
        release.Assets.Keys.ShouldBe(["app.zip"]);
    }

    [Fact]
    public async Task NewFolderDraftsARelease()
    {
        await this.fs.CreateDirectoryAsync("/gopher/app/@releases/v2.0", Ct);
        var draft = this.gitea.Releases["gopher/app"].Single(x => x.Tag == "v2.0");
        draft.Draft.ShouldBeTrue();
        draft.Target.ShouldBe("main");

        await this.fs.DeleteDirectoryAsync("/gopher/app/@releases/v2.0", Ct);
        this.gitea.Releases["gopher/app"].ShouldNotContain(x => x.Tag == "v2.0");
        await Should.ThrowAsync<NotSupportedException>(() => this.fs.DeleteDirectoryAsync("/gopher/app/@releases", Ct));
    }
}

public class GiteaForgeTests : IAsyncLifetime
{
    readonly FakeGitea gitea = new();
    GiteaFileSystem fs = null!;
    IForgeService forge = null!;
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        this.gitea.AddRepo("gopher/app", new Dictionary<string, string> { ["README.md"] = "hi" });
        this.gitea.AddRepo("team/lib", new Dictionary<string, string> { ["x.txt"] = "x" });
        this.gitea.Issues.AddRange(
        [
            new FakeGitea.Issue { Repo = "gopher/app", Number = 3, Title = "Fix login", IsPull = true, Created = true, Assigned = true, Updated = new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc), Comments = ["looks good"] },
            new FakeGitea.Issue { Repo = "team/lib", Number = 7, Title = "WIP: new parser", IsPull = true, ReviewRequested = true, Updated = new DateTime(2026, 3, 6, 0, 0, 0, DateTimeKind.Utc) },
            new FakeGitea.Issue { Repo = "gopher/app", Number = 4, Title = "Crash on start", Mentioned = true },
            new FakeGitea.Issue { Repo = "gopher/app", Number = 5, Title = "Someone else's", IsPull = true }
        ]);
        this.gitea.Notifications.Add(Note(21, true, "Pull", "Fix login", "https://git.example.com/api/v1/repos/gopher/app/pulls/3"));
        this.gitea.Notifications.Add(Note(22, false, "Issue", "Crash on start", "https://git.example.com/api/v1/repos/gopher/app/issues/4"));
        this.gitea.Diff = "diff --git a/src/a.cs b/src/a.cs\n--- a/src/a.cs\n+++ b/src/a.cs\n@@ -1 +1,2 @@\n-a\n+b\n+c\n";
        this.fs = await GiteaSetup.ConnectAsync(this.gitea);
        this.forge = this.fs.Forge;
    }

    public async ValueTask DisposeAsync() => await this.fs.DisposeAsync();

    [Fact]
    public async Task ListsEveryRepositoryToClone()
    {
        var repos = await this.forge.ListReposAsync(Ct);
        repos.Select(x => x.Repo).ShouldBe(["gopher/app", "team/lib"], ignoreOrder: true);
        repos.Single(x => x.Repo == "team/lib").Name.ShouldBe("lib");
    }

    static JsonObject Note(long id, bool unread, string type, string title, string url) => new()
    {
        ["id"] = id,
        ["unread"] = unread,
        ["pinned"] = false,
        ["updated_at"] = "2026-03-04T00:00:00Z",
        ["subject"] = new JsonObject { ["title"] = title, ["url"] = url, ["html_url"] = url.Replace("/api/v1/repos", ""), ["type"] = type, ["state"] = "open" },
        ["repository"] = new JsonObject { ["full_name"] = "gopher/app" }
    };

    [Fact]
    public async Task InvolvedPullsAreOneListWithoutDuplicates()
    {
        var pulls = await this.forge.ListAsync(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Involved, null), Ct);
        pulls.Select(x => $"{x.Repo}#{x.Number}").ShouldBe(["team/lib#7", "gopher/app#3"]);
        pulls[0].State.ShouldBe("draft");
        pulls[0].Kind.ShouldBe("pull");
        pulls[1].State.ShouldBe("open");
        pulls[1].Comments.ShouldBe(1);
        pulls[1].HtmlUrl.ShouldBe("https://git.example.com/gopher/app/pulls/3");

        var searches = this.gitea.Requests.Where(x => x.Line == "GET repos/issues/search").ToList();
        searches.Count.ShouldBe(4);
    }

    [Fact]
    public async Task FiltersAndRepositories()
    {
        (await this.forge.ListAsync(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Review, null), Ct)).Single().Number.ShouldBe("7");
        (await this.forge.ListAsync(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Review, "gopher/app"), Ct)).ShouldBeEmpty();
        (await this.forge.ListAsync(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Mine, "gopher/app"), Ct)).Single().Number.ShouldBe("3");

        var all = await this.forge.ListAsync(new ForgeQuery(ForgeList.Pulls, ForgeFilters.All, "gopher/app"), Ct);
        all.Select(x => x.Number).Order().ShouldBe(["3", "5"]);
        this.gitea.Requests.ShouldContain(x => x.Line == "GET repos/gopher/app/issues");

        var issues = await this.forge.ListAsync(new ForgeQuery(ForgeList.Issues, ForgeFilters.Mentioned, null), Ct);
        issues.Single().Kind.ShouldBe("issue");
        issues.Single().Title.ShouldBe("Crash on start");
    }

    [Fact]
    public async Task NotificationsAndMarkingRead()
    {
        var unread = await this.forge.ListAsync(new ForgeQuery(ForgeList.Notifications, String.Empty, null), Ct);
        var note = unread.Single();
        note.Kind.ShouldBe("notification");
        note.Number.ShouldBe("21");
        note.Unread.ShouldBeTrue();
        note.TargetKind.ShouldBe("pull");
        note.TargetNumber.ShouldBe("3");
        note.Target!.Number.ShouldBe("3");

        var everything = await this.forge.ListAsync(new ForgeQuery(ForgeList.Notifications, String.Empty, null, IncludeRead: true), Ct);
        everything.Count.ShouldBe(2);
        everything.Single(x => x.Number == "22").TargetKind.ShouldBe("issue");

        await this.forge.MarkReadAsync(note, Ct);
        this.gitea.Notifications.Single(x => x["id"]!.GetValue<long>() == 21)["unread"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public async Task RunsAreEmptyWithoutTheRunsApi()
    {
        (await this.forge.ListAsync(new ForgeQuery(ForgeList.Runs, String.Empty, "gopher/app"), Ct)).ShouldBeEmpty();

        this.gitea.Runs = JsonNode.Parse("""
            [{"id":9,"display_title":"Fix login","path":".gitea/workflows/ci.yml@refs/heads/main","event":"push","run_number":12,
              "status":"completed","conclusion":"failure","head_branch":"main","run_started_at":"2026-03-04T00:00:00Z","html_url":"https://git.example.com/gopher/app/actions/runs/12",
              "actor":{"login":"gopher"}}]
            """)!.AsArray();
        var run = (await this.forge.ListAsync(new ForgeQuery(ForgeList.Runs, String.Empty, "gopher/app"), Ct)).Single();
        run.Kind.ShouldBe("run");
        run.State.ShouldBe("failure");
        run.Workflow.ShouldBe("ci.yml #12");
        run.Branch.ShouldBe("main");

        this.forge.Features.HasFlag(ForgeFeatures.Rerun).ShouldBeFalse();
        await Should.ThrowAsync<NotSupportedException>(() => this.forge.RerunAsync(run, Ct));
    }

    [Fact]
    public async Task PullDetailHasBranchesFilesAndChecks()
    {
        var pull = (await this.forge.ListAsync(new ForgeQuery(ForgeList.Pulls, ForgeFilters.Mine, null), Ct)).Single();
        var detail = await this.forge.GetDetailAsync(pull, Ct);
        detail.IsPull.ShouldBeTrue();
        detail.State.ShouldBe("open");
        detail.Body.ShouldBe("the description");
        detail.SourceBranch.ShouldBe("feature/x");
        detail.TargetBranch.ShouldBe("main");
        detail.Comments.Single().Body.ShouldBe("looks good");
        detail.CanMerge.ShouldBeTrue();

        detail.Files.Select(x => x.Name).ShouldBe(["src/a.cs", "logo.png"]);
        detail.Files[0].Patch.ShouldBe("@@ -1 +1,2 @@\n-a\n+b\n+c");
        detail.Files[1].Patch.ShouldBeNull();
        detail.Additions.ShouldBe(2);
        detail.ChangedFiles.ShouldBe(2);

        detail.Checks.ShouldBe(
        [
            new ForgeCheck("ci/build", "completed", "success", "https://ci/1"),
            new ForgeCheck("ci/test", "running", null, null),
            new ForgeCheck("lint", "completed", "neutral", null)
        ]);
    }

    [Fact]
    public async Task IssueDetailAndANotificationsTarget()
    {
        var note = (await this.forge.ListAsync(new ForgeQuery(ForgeList.Notifications, String.Empty, null, IncludeRead: true), Ct)).Single(x => x.Number == "22");
        var detail = await this.forge.GetDetailAsync(note, Ct);
        detail.IsPull.ShouldBeFalse();
        detail.Title.ShouldBe("Crash on start");
        detail.Number.ShouldBe("4");
    }

    [Fact]
    public async Task CommentsReviewsMergesAndCloses()
    {
        var pull = new ForgeItem { Kind = "pull", Repo = "gopher/app", Number = "3", Title = "Fix login" };

        await this.forge.CommentAsync(pull, "ship it", Ct);
        this.gitea.Issues.Single(x => x.Number == 3).Comments.ShouldContain("ship it");

        await this.forge.ReviewAsync(pull, ForgeReview.Approve, null, Ct);
        await this.forge.ReviewAsync(pull, ForgeReview.RequestChanges, "needs tests", Ct);
        var reviews = this.gitea.Requests.Where(x => x.Line == "POST repos/gopher/app/pulls/3/reviews").Select(x => x.Body!).ToList();
        reviews[0]["event"]!.GetValue<string>().ShouldBe("APPROVED");
        reviews[1]["event"]!.GetValue<string>().ShouldBe("REQUEST_CHANGES");
        reviews[1]["body"]!.GetValue<string>().ShouldBe("needs tests");

        await this.forge.MergeAsync(pull, ForgeMerge.Squash, Ct);
        this.gitea.Requests.Single(x => x.Line == "POST repos/gopher/app/pulls/3/merge").Body!["Do"]!.GetValue<string>().ShouldBe("squash");
        (await this.forge.GetDetailAsync(pull, Ct)).State.ShouldBe("merged");

        var issue = new ForgeItem { Kind = "issue", Repo = "gopher/app", Number = "4", Title = "Crash on start" };
        await this.forge.SetOpenAsync(issue, false, Ct);
        this.gitea.Issues.Single(x => x.Number == 4).State.ShouldBe("closed");
    }
}

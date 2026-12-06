using ShinyCommander.Core.Git;

namespace ShinyCommander.Core.Tests;

public class GitStatusParseTests
{
    const string Root = "/repo";

    // captured from git 2.54: a branch 1 ahead / 2 behind, a staged edit, a worktree edit, a rename, a conflict, new files
    static readonly string Output = String.Join('\0',
        "# branch.oid 1234567890abcdef1234567890abcdef12345678",
        "# branch.head main",
        "# branch.upstream origin/main",
        "# branch.ab +1 -2",
        "1 M. N... 100644 100644 100644 aaaa bbbb src/staged.cs",
        "1 .M N... 100644 100644 100644 aaaa aaaa src/deep/edited file.cs",
        "1 A. N... 000000 100644 100644 0000 cccc added.txt",
        "1 .D N... 100644 100644 000000 aaaa aaaa gone.txt",
        "2 R. N... 100644 100644 100644 aaaa aaaa R100 docs/new.md",
        "docs/old.md",
        "u UU N... 100644 100644 100644 100644 a b c conflict.txt",
        "? notes.txt",
        "? newdir/",
        "");

    [Fact]
    public void ReadsTheBranch()
    {
        var s = GitStatus.Parse(Root, Output);
        s.Branch.ShouldBe("main");
        s.Upstream.ShouldBe("origin/main");
        s.Ahead.ShouldBe(1);
        s.Behind.ShouldBe(2);
        s.IsDetached.ShouldBeFalse();
    }

    [Fact]
    public void ReadsEachChange()
    {
        var s = GitStatus.Parse(Root, Output);
        s.Changes["src/staged.cs"].ShouldBe(GitFileState.Modified);
        s.Changes["src/deep/edited file.cs"].ShouldBe(GitFileState.Modified);
        s.Changes["added.txt"].ShouldBe(GitFileState.Added);
        s.Changes["gone.txt"].ShouldBe(GitFileState.Deleted);
        s.Changes["docs/new.md"].ShouldBe(GitFileState.Renamed);
        s.Changes.ShouldNotContainKey("docs/old.md");
        s.Changes["conflict.txt"].ShouldBe(GitFileState.Conflicted);
        s.Changes["notes.txt"].ShouldBe(GitFileState.Untracked);
        s.Staged.ShouldBe(["src/staged.cs", "added.txt", "docs/new.md"], ignoreOrder: true);
    }

    [Fact]
    public void FoldersSumUpWhatsBelow()
    {
        var s = GitStatus.Parse(Root, Output);
        s.StateOf("/repo/src", true).ShouldBe(GitFileState.Modified);
        s.StateOf("/repo/src/deep", true).ShouldBe(GitFileState.Modified);
        s.StateOf("/repo", true).ShouldBe(GitFileState.Conflicted);
        s.StateOf("/repo/newdir", true).ShouldBe(GitFileState.Untracked);
        s.StateOf("/repo/newdir/inside.txt", false).ShouldBe(GitFileState.Untracked);
        s.StateOf("/repo/clean.txt", false).ShouldBe(GitFileState.None);
        s.StateOf("/elsewhere/x", false).ShouldBe(GitFileState.None);
    }

    [Fact]
    public void Detached() => GitStatus.Parse(Root, "# branch.oid abc\0# branch.head (detached)\0").IsDetached.ShouldBeTrue();

    [Fact]
    public void Branches()
    {
        var list = GitRepository.ParseBranches("*\trefs/heads/main\n \trefs/heads/feature/x\n \trefs/remotes/origin/HEAD\n \trefs/remotes/origin/main\n");
        list.ShouldBe([new GitBranch("main", false, true), new GitBranch("feature/x", false, false), new GitBranch("origin/main", true, false)]);
    }

    [Theory]
    [InlineData("https://github.com/shinyorg/commander.git", "github.com", "shinyorg", "commander")]
    [InlineData("https://github.com/shinyorg/commander", "github.com", "shinyorg", "commander")]
    [InlineData("git@github.com:shinyorg/commander.git", "github.com", "shinyorg", "commander")]
    [InlineData("ssh://git@git.corp.com:2222/team/app.git", "git.corp.com", "team", "app")]
    [InlineData("https://user@GitHub.com/a/b/", "github.com", "a", "b")]
    public void GitHubRemotes(string url, string host, string owner, string repo)
        => GitRepository.ParseGitHubRemote(url).ShouldBe(new GitHubRemote(host, owner, repo));

    [Theory]
    [InlineData(null)]
    [InlineData("/local/path/repo")]
    [InlineData("https://gitlab.com/group/sub/repo.git")]
    public void NotGitHubShaped(string? url) => GitRepository.ParseGitHubRemote(url).ShouldBeNull();

    [Theory]
    [InlineData("https://github.com/a/commander.git", "commander")]
    [InlineData("git@github.com:a/b", "b")]
    public void CloneFolders(string url, string name) => GitRepository.CloneFolderName(url).ShouldBe(name);

    [Theory]
    [InlineData("Receiving objects:  45% (450/1000), 1.2 MiB | 3 MiB/s", 0.45)]
    [InlineData("Resolving deltas: 100% (3/3), done.", 1.0)]
    [InlineData("Cloning into 'x'...", null)]
    public void Progress(string line, double? fraction) => GitCli.ProgressFraction(line).ShouldBe(fraction);
}

/// <summary>Real git in a temp folder - skipped where git isn't installed.</summary>
public class GitRepositoryTests : IDisposable
{
    readonly TempDir dir = new();
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => this.dir.Dispose();

    async Task<string> NewRepo()
    {
        var root = this.dir.Dir("repo");
        await GitCli.RunCheckedAsync(root, ["init", "-q", "-b", "main"], Ct);
        await GitCli.RunCheckedAsync(root, ["config", "user.email", "test@example.com"], Ct);
        await GitCli.RunCheckedAsync(root, ["config", "user.name", "Test"], Ct);
        await GitCli.RunCheckedAsync(root, ["config", "commit.gpgsign", "false"], Ct);
        this.dir.File("repo/a.txt", "one");
        this.dir.File("repo/src/b.txt", "two");
        await GitRepository.CommitAsync(root, "first", [], Ct);
        return root;
    }

    [Fact]
    public async Task FindsTheRootFromInside()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        GitRepository.FindRoot(Path.Combine(root, "src")).ShouldBe(root);
        GitRepository.FindRoot(this.dir.Path).ShouldBeNull();
    }

    [Fact]
    public async Task StatusCommitAndBranches()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        (await GitRepository.GetStatusAsync(root, Ct)).IsClean.ShouldBeTrue();

        this.dir.File("repo/a.txt", "changed");
        this.dir.File("repo/src/new.txt", "new");
        var status = await GitRepository.GetStatusAsync(root, Ct);
        status.Branch.ShouldBe("main");
        status.StateOf(Path.Combine(root, "a.txt"), false).ShouldBe(GitFileState.Modified);
        status.StateOf(Path.Combine(root, "src", "new.txt"), false).ShouldBe(GitFileState.Untracked);

        // committing one file leaves the other alone
        await GitRepository.CommitAsync(root, "only a", ["a.txt"], Ct);
        status = await GitRepository.GetStatusAsync(root, Ct);
        status.Changes.Keys.ShouldBe(["src/new.txt"]);

        (await GitRepository.DiffAsync(root, "src/new.txt", untracked: true, Ct)).ShouldContain("+new");

        await GitRepository.CreateBranchAsync(root, "feature/x", Ct);
        var branches = await GitRepository.GetBranchesAsync(root, Ct);
        branches.Single(x => x.IsCurrent).Name.ShouldBe("feature/x");
        await GitRepository.SwitchAsync(root, branches.Single(x => x.Name == "main"), Ct);
        (await GitRepository.GetStatusAsync(root, Ct)).Branch.ShouldBe("main");
    }

    [Fact]
    public async Task ClonesALocalRepo()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        var lines = new List<string>();
        await GitRepository.CloneAsync(this.dir.Path, root, "copy", null, lines.Add, Ct);
        File.ReadAllText(Path.Combine(this.dir.Path, "copy", "a.txt")).ShouldBe("one");
        lines.ShouldContain(x => x.StartsWith("Cloning into", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailuresCarryGitsMessage()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var ex = await Should.ThrowAsync<GitException>(() => GitRepository.GetStatusAsync(this.dir.Path, Ct));
        ex.Message.ShouldContain("not a git repository");
    }
}

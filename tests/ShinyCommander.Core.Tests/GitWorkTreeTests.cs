using ShinyCommander.Core.FileSystem;
using ShinyCommander.Core.Models;
using ShinyCommander.Core.Compare;
using ShinyCommander.Core.Git;
using ShinyCommander.Core.Search;

namespace ShinyCommander.Core.Tests;

public class GitWorkTreeParseTests
{
    [Fact]
    public void Status_splits_what_is_staged_from_what_is_not()
    {
        var output = String.Join('\0',
            "# branch.oid abc",
            "# branch.head main",
            "1 M. N... 100644 100644 100644 a a a.txt",
            "1 .M N... 100644 100644 100644 a a b.txt",
            "1 MM N... 100644 100644 100644 a a both.txt",
            "2 R. N... 100644 100644 100644 a a R100 new name.txt",
            "old name.txt",
            "u UU N... 100644 100644 100644 100644 a a a clash.txt",
            "? fresh.txt",
            "");
        var (branch, changes) = GitWorkTree.ParseStatus(output);
        branch.ShouldBe("main");
        changes.Single(x => x.Path == "a.txt").IsStaged.ShouldBeTrue();
        changes.Single(x => x.Path == "a.txt").IsUnstaged.ShouldBeFalse();
        changes.Single(x => x.Path == "b.txt").IsUnstaged.ShouldBeTrue();
        changes.Single(x => x.Path == "both.txt").IsStaged.ShouldBeTrue();
        changes.Single(x => x.Path == "both.txt").IsUnstaged.ShouldBeTrue();
        var renamed = changes.Single(x => x.Path == "new name.txt");
        renamed.Index.ShouldBe(GitFileState.Renamed);
        renamed.OldPath.ShouldBe("old name.txt");
        changes.Single(x => x.Path == "clash.txt").IsConflicted.ShouldBeTrue();
        changes.Single(x => x.Path == "clash.txt").IsStaged.ShouldBeFalse();
        changes.Single(x => x.Path == "fresh.txt").IsUntracked.ShouldBeTrue();
    }

    [Fact]
    public void A_hunk_patch_keeps_the_header_and_only_that_hunk()
    {
        var patch = "diff --git a/f b/f\nindex 1..2 100644\n--- a/f\n+++ b/f\n@@ -1,2 +1,2 @@\n-a\n+A\n b\n@@ -10,2 +10,2 @@\n x\n-y\n+Y\n";
        GitWorkTree.CountHunks(patch).ShouldBe(2);
        GitWorkTree.HunkPatch(patch, 1).ShouldBe("diff --git a/f b/f\nindex 1..2 100644\n--- a/f\n+++ b/f\n@@ -10,2 +10,2 @@\n x\n-y\n+Y\n");
        Should.Throw<GitException>(() => GitWorkTree.HunkPatch(patch, 2));
    }

    [Fact]
    public void Stashes_parse_with_their_place_in_the_list()
    {
        var stashes = GitWorkTree.ParseStashes("stash@{0}\x1f" + "abc\x1f" + "100\x1fOn main: wip\x1e\nstash@{1}\x1f" + "def\x1f" + "50\x1fWIP on main: 123 old\x1e");
        stashes.Select(x => x.Index).ShouldBe([0, 1]);
        stashes[0].Message.ShouldBe("On main: wip");
        stashes[1].Name.ShouldBe("stash@{1}");
    }

    [Fact]
    public void Worktrees_and_submodules_parse()
    {
        var worktrees = GitManage.ParseWorktrees("worktree /src/app\nHEAD abc\nbranch refs/heads/main\n\nworktree /src/app-fix\nHEAD def\ndetached\nlocked\n\n");
        worktrees.Count.ShouldBe(2);
        worktrees[0].IsMain.ShouldBeTrue();
        worktrees[0].Branch.ShouldBe("main");
        worktrees[1].Branch.ShouldBeNull();
        worktrees[1].IsLocked.ShouldBeTrue();

        var subs = GitManage.ParseSubmodules(" " + new string('a', 40) + " libs/one (v1.0)\n-" + new string('b', 40) + " libs/two\n+" + new string('c', 40) + " libs/three (heads/main)\n");
        subs.Select(x => x.Path).ShouldBe(["libs/one", "libs/two", "libs/three"]);
        subs[1].IsInitialized.ShouldBeFalse();
        subs[2].IsModified.ShouldBeTrue();
    }

    [Fact]
    public void Blame_porcelain_reuses_a_commits_details_for_its_later_lines()
    {
        var sha = new string('1', 40);
        var output = $"{sha} 1 1 2\nauthor Ann\nauthor-time 100\nsummary first\nfilename f\n\tline one\n{sha} 2 2\n\tline two\n";
        var lines = GitHistory.ParseBlame(output);
        lines.Count.ShouldBe(2);
        lines[1].Author.ShouldBe("Ann");
        lines[1].Summary.ShouldBe("first");
        lines[1].Number.ShouldBe(2);
        lines[1].Text.ShouldBe("line two");
    }

    [Fact]
    public void Ignore_patterns_and_web_links()
    {
        GitManage.IgnorePatterns("logs/app.log", false).ShouldBe(["/logs/app.log", "*.log", "app.log"]);
        GitManage.IgnorePatterns("build", true).ShouldBe(["/build/", "build/"]);

        GitManage.CommitWebUrl("git@github.com:me/app.git", "abc")!.ToString().ShouldBe("https://github.com/me/app/commit/abc");
        GitManage.CommitWebUrl("https://gitlab.com/group/sub/app.git", "abc")!.ToString().ShouldBe("https://gitlab.com/group/sub/app/commit/abc");
        GitManage.CommitWebUrl("git@ssh.dev.azure.com:v3/org/proj/repo", "abc")!.ToString().ShouldBe("https://dev.azure.com/org/proj/_git/repo/commit/abc");
        GitManage.CommitWebUrl(null, "abc").ShouldBeNull();
    }
}

public class GitWorkTreeTests : IDisposable
{
    readonly TempDir dir = new();
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => this.dir.Dispose();

    Task<string> Git(string root, params string[] args) => GitCli.RunCheckedAsync(root, args, Ct);

    async Task<string> NewRepo(string name = "repo")
    {
        var root = this.dir.Dir(name);
        await this.Git(root, "init", "-q", "-b", "main");
        await this.Git(root, "config", "user.email", "test@example.com");
        await this.Git(root, "config", "user.name", "Test");
        await this.Git(root, "config", "commit.gpgsign", "false");
        this.dir.File($"{name}/a.txt", "one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nnine\nten\n");
        await GitRepository.CommitAsync(root, "first", [], Ct);
        return root;
    }

    string Read(string root, string file) => File.ReadAllText(Path.Combine(root, file));

    [Fact]
    public async Task Files_stage_unstage_and_commit_on_their_own()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        this.dir.File("repo/a.txt", "ONE\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nnine\nten\n");
        this.dir.File("repo/b.txt", "new\n");

        var state = await GitWorkTree.GetStateAsync(root, Ct);
        state.Unstaged.Select(x => x.Path).ShouldBe(["a.txt", "b.txt"]);
        state.Staged.ShouldBeEmpty();

        await GitWorkTree.StageAsync(root, ["b.txt"], Ct);
        state = await GitWorkTree.GetStateAsync(root, Ct);
        state.Staged.Select(x => x.Path).ShouldBe(["b.txt"]);

        await GitWorkTree.UnstageAsync(root, ["b.txt"], Ct);
        (await GitWorkTree.GetStateAsync(root, Ct)).Staged.ShouldBeEmpty();

        await GitWorkTree.StageAsync(root, ["a.txt"], Ct);
        await GitWorkTree.CommitAsync(root, "only a", amend: false, sign: false, Ct);
        state = await GitWorkTree.GetStateAsync(root, Ct);
        state.Changes.Select(x => x.Path).ShouldBe(["b.txt"]);
        (await GitWorkTree.GetLastMessageAsync(root, Ct)).ShouldBe("only a");

        // amend: the same commit, a better message - and what's staged now joins it
        await GitWorkTree.StageAsync(root, ["b.txt"], Ct);
        await GitWorkTree.CommitAsync(root, "a and b", amend: true, sign: false, Ct);
        (await this.Git(root, "rev-list", "--count", "HEAD")).Trim().ShouldBe("2");
        (await GitWorkTree.GetLastMessageAsync(root, Ct)).ShouldBe("a and b");

        // undo it: the changes come back, staged
        await GitWorkTree.UndoLastCommitAsync(root, Ct);
        (await this.Git(root, "rev-list", "--count", "HEAD")).Trim().ShouldBe("1");
        (await GitWorkTree.GetStateAsync(root, Ct)).Staged.Select(x => x.Path).ShouldBe(["a.txt", "b.txt"]);
    }

    [Fact]
    public async Task One_hunk_stages_unstages_and_discards_by_itself()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        // two changes far enough apart to be two hunks
        this.dir.File("repo/a.txt", "ONE\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nnine\nTEN\n");
        var change = (await GitWorkTree.GetStateAsync(root, Ct)).Changes.Single();

        var patch = await GitWorkTree.GetDiffAsync(root, change, staged: false, ct: Ct);
        GitWorkTree.CountHunks(patch).ShouldBe(2);

        await GitWorkTree.StageHunkAsync(root, patch, 0, reverse: false, Ct);
        var staged = await GitWorkTree.GetDiffAsync(root, change, staged: true, ct: Ct);
        staged.ShouldContain("+ONE");
        staged.ShouldNotContain("+TEN");
        (await GitWorkTree.GetDiffAsync(root, change, staged: false, ct: Ct)).ShouldContain("+TEN");

        await GitWorkTree.StageHunkAsync(root, staged, 0, reverse: true, Ct);
        (await GitWorkTree.GetDiffAsync(root, change, staged: true, ct: Ct)).Trim().ShouldBeEmpty();

        // throw the second one away: the first stays in the file
        patch = await GitWorkTree.GetDiffAsync(root, change, staged: false, ct: Ct);
        await GitWorkTree.DiscardHunkAsync(root, patch, 1, Ct);
        this.Read(root, "a.txt").ShouldStartWith("ONE\n");
        this.Read(root, "a.txt").ShouldEndWith("\nten\n");
    }

    [Fact]
    public async Task Discarding_puts_files_back_and_deletes_new_ones()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        this.dir.File("repo/a.txt", "changed\n");
        this.dir.File("repo/new.txt", "new\n");
        this.dir.File("repo/added.txt", "added\n");
        await GitWorkTree.StageAsync(root, ["added.txt"], Ct);

        var state = await GitWorkTree.GetStateAsync(root, Ct);
        await GitWorkTree.DiscardAsync(root, state.Changes, Ct);

        (await GitWorkTree.GetStateAsync(root, Ct)).Changes.ShouldBeEmpty();
        this.Read(root, "a.txt").ShouldStartWith("one\n");
        File.Exists(Path.Combine(root, "new.txt")).ShouldBeFalse();
        File.Exists(Path.Combine(root, "added.txt")).ShouldBeFalse();
    }

    [Fact]
    public async Task Stash_puts_changes_aside_and_brings_them_back()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        this.dir.File("repo/a.txt", "changed\n");
        this.dir.File("repo/new.txt", "new\n");

        await GitWorkTree.StashAsync(root, "wip", null, Ct);
        (await GitWorkTree.GetStateAsync(root, Ct)).Changes.ShouldBeEmpty();

        var stashes = await GitWorkTree.GetStashesAsync(root, Ct);
        stashes.ShouldHaveSingleItem().Message.ShouldContain("wip");
        var files = await GitWorkTree.GetStashChangesAsync(root, stashes[0], Ct);
        files.Select(x => x.Path).ShouldBe(["a.txt", "new.txt"], ignoreOrder: true);
        (await GitWorkTree.GetStashPatchAsync(root, stashes[0], files.Single(x => x.Path == "a.txt"), Ct)).ShouldContain("+changed");

        await GitWorkTree.ApplyStashAsync(root, stashes[0], drop: true, Ct);
        this.Read(root, "a.txt").ShouldBe("changed\n");
        File.Exists(Path.Combine(root, "new.txt")).ShouldBeTrue();
        (await GitWorkTree.GetStashesAsync(root, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_merge_conflict_is_seen_resolved_and_continued_or_aborted()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        await this.Git(root, "switch", "-q", "-c", "feature");
        this.dir.File("repo/a.txt", "theirs\n");
        await GitRepository.CommitAsync(root, "feature change", [], Ct);
        await this.Git(root, "switch", "-q", "main");
        this.dir.File("repo/a.txt", "mine\n");
        await GitRepository.CommitAsync(root, "main change", [], Ct);

        await Should.ThrowAsync<GitException>(() => GitWorkTree.MergeAsync(root, "feature", ct: Ct));
        var state = await GitWorkTree.GetStateAsync(root, Ct);
        state.Operation.ShouldBe(GitOperation.Merge);
        state.Conflicts.Single().Path.ShouldBe("a.txt");

        var sides = await GitWorkTree.SaveConflictSidesAsync(root, "a.txt", this.dir.Dir("sides"), Ct);
        File.ReadAllText(sides.Ours!).ShouldBe("mine\n");
        File.ReadAllText(sides.Theirs!).ShouldBe("theirs\n");

        // give up: back where it was
        await GitWorkTree.AbortAsync(root, GitOperation.Merge, Ct);
        (await GitWorkTree.GetStateAsync(root, Ct)).Operation.ShouldBe(GitOperation.None);
        this.Read(root, "a.txt").ShouldBe("mine\n");

        // again, keeping theirs this time, and finish
        await Should.ThrowAsync<GitException>(() => GitWorkTree.MergeAsync(root, "feature", ct: Ct));
        await GitWorkTree.ResolveWithAsync(root, "a.txt", ours: false, Ct);
        await GitWorkTree.ContinueAsync(root, GitOperation.Merge, Ct);
        (await GitWorkTree.GetStateAsync(root, Ct)).Operation.ShouldBe(GitOperation.None);
        this.Read(root, "a.txt").ShouldBe("theirs\n");
        (await GitHistory.GetLogAsync(root, ["HEAD"], 1, ct: Ct))[0].IsMerge.ShouldBeTrue();
    }

    [Fact]
    public async Task Cherry_pick_revert_reset_branches_and_tags()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        await GitManage.CreateBranchAsync(root, "feature", "HEAD", checkout: true, Ct);
        this.dir.File("repo/f.txt", "feature\n");
        await GitRepository.CommitAsync(root, "feature file", [], Ct);
        var picked = (await this.Git(root, "rev-parse", "HEAD")).Trim();
        await this.Git(root, "switch", "-q", "main");

        await GitWorkTree.CherryPickAsync(root, picked, Ct);
        File.Exists(Path.Combine(root, "f.txt")).ShouldBeTrue();

        var head = (await this.Git(root, "rev-parse", "HEAD")).Trim();
        await GitWorkTree.RevertAsync(root, head, isMerge: false, Ct);
        File.Exists(Path.Combine(root, "f.txt")).ShouldBeFalse();
        (await GitWorkTree.GetLastMessageAsync(root, Ct))!.ShouldStartWith("Revert");

        await GitWorkTree.ResetAsync(root, "HEAD~2", GitResetMode.Hard, Ct);
        (await this.Git(root, "rev-list", "--count", "HEAD")).Trim().ShouldBe("1");

        await GitManage.CreateTagAsync(root, "v1", "HEAD", "release one", Ct);
        await GitManage.CreateTagAsync(root, "light", "HEAD", null, Ct);
        (await this.Git(root, "cat-file", "-t", "v1")).Trim().ShouldBe("tag");
        await GitManage.DeleteTagAsync(root, "light", Ct);
        (await this.Git(root, "tag")).Trim().ShouldBe("v1");

        await GitManage.RenameBranchAsync(root, "feature", "topic", Ct);
        await Should.ThrowAsync<GitException>(() => GitManage.DeleteBranchAsync(root, "topic", force: false, Ct));
        await GitManage.DeleteBranchAsync(root, "topic", force: true, Ct);
        (await this.Git(root, "branch", "--format=%(refname:short)")).Trim().ShouldBe("main");
    }

    [Fact]
    public async Task A_files_history_follows_it_and_the_log_searches()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        this.dir.File("repo/b.txt", "needle here\n");
        await GitRepository.CommitAsync(root, "Add the needle", [], Ct);
        await this.Git(root, "mv", "b.txt", "c.txt");
        await GitRepository.CommitAsync(root, "rename it", [], Ct);
        this.dir.File("repo/a.txt", "changed\n");
        await GitRepository.CommitAsync(root, "other file", [], Ct);

        var history = await GitHistory.GetLogAsync(root, ["HEAD"], new GitLogFilter { Path = "c.txt", PathIsFile = true }, 50, 0, Ct);
        history.Select(x => x.Subject).ShouldBe(["rename it", "Add the needle"]);

        (await GitHistory.GetLogAsync(root, ["HEAD"], new GitLogFilter { Message = "NEEDLE" }, 50, 0, Ct)).Single().Subject.ShouldBe("Add the needle");
        (await GitHistory.GetLogAsync(root, ["HEAD"], new GitLogFilter { Content = "needle here" }, 50, 0, Ct)).Single().Subject.ShouldBe("Add the needle");
        (await GitHistory.GetLogAsync(root, ["HEAD"], new GitLogFilter { Author = "nobody" }, 50, 0, Ct)).ShouldBeEmpty();

        var blame = await GitHistory.BlameAsync(root, "a.txt", null, Ct);
        blame.Single().Summary.ShouldBe("other file");
        this.dir.File("repo/a.txt", "changed\nmore\n");
        (await GitHistory.BlameAsync(root, "a.txt", null, Ct))[1].IsUncommitted.ShouldBeTrue();
    }

    [Fact]
    public async Task A_commit_opens_as_a_read_only_folder_that_compares_with_another()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        this.dir.File("repo/src/app.cs", "class A {}\n");
        await GitRepository.CommitAsync(root, "app", [], Ct);
        await this.Git(root, "tag", "v1");
        this.dir.File("repo/src/app.cs", "class B {}\n");
        this.dir.File("repo/src/new.cs", "class N {}\n");
        await GitRepository.CommitAsync(root, "change", [], Ct);

        var vfs = new VirtualFileSystem();
        var then = await GitRevisions.OpenAsync(vfs.Remote, root, "v1", "v1", ct: Ct);
        var now = await GitRevisions.OpenAsync(vfs.Remote, root, "HEAD", "HEAD", ct: Ct);
        then.ShouldStartWith("gitrev://repo-");

        var top = await vfs.ListAsync(then, false, Ct);
        top.Where(x => !x.IsParentLink).Select(x => x.Name).ShouldBe(["a.txt", "src"], ignoreOrder: true);
        var src = await vfs.ListAsync(VirtualFileSystem.Combine(then, "src"), false, Ct);
        src.Where(x => !x.IsParentLink).Select(x => x.Name).ShouldBe(["app.cs"]);

        await using (var read = await vfs.OpenReadAsync(VirtualFileSystem.Combine(then, "src/app.cs"), Ct))
            new StreamReader(read).ReadToEnd().ShouldBe("class A {}\n");

        await Should.ThrowAsync<IOException>(() => vfs.Remote.Get(then).Fs.DeleteFileAsync("/a.txt", Ct));
        GitRevisions.Find(vfs.Remote, then)!.Value.Root.ShouldBe(root);

        var items = await DirectoryComparer.CompareAsync(then, now, new CompareOptions { CompareContent = true, IgnoreDate = true }, vfs, Ct);
        items.Single(x => x.RelativePath == Path.Combine("src", "app.cs")).State.ShouldBe(CompareState.Different);
        items.Single(x => x.RelativePath == Path.Combine("src", "new.cs")).State.ShouldBe(CompareState.RightOnly);
        items.Single(x => x.RelativePath == "a.txt").State.ShouldBe(CompareState.Equal);

        // and a folder on disk against a commit
        var local = await DirectoryComparer.CompareAsync(root, then, new CompareOptions { CompareContent = true, IgnoreDate = true, IncludeHidden = false }, vfs, Ct);
        local.Single(x => x.RelativePath == Path.Combine("src", "app.cs")).State.ShouldBe(CompareState.Different);
    }

    [Fact]
    public async Task Search_results_list_the_real_files_that_are_still_there()
    {
        var a = this.dir.File("x/a.txt", "a");
        var b = this.dir.File("y/b.txt", "b");
        var vfs = new VirtualFileSystem();
        var path = SearchResultsFileSystem.Open(vfs.Remote, "Find *.txt", [FileEntry.FromInfo(new FileInfo(a)), FileEntry.FromInfo(new FileInfo(b))]);
        path.ShouldStartWith("found://find-txt-");

        var listed = await vfs.ListAsync(path, false, Ct);
        listed.Select(x => x.FullPath).ShouldBe([a, b]);

        File.Delete(b);
        (await vfs.ListAsync(path, false, Ct)).Select(x => x.FullPath).ShouldBe([a]);
    }

    [Fact]
    public async Task Ignoring_adds_a_line_once_and_can_untrack()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        await GitManage.IgnoreAsync(root, "*.log", null, Ct);
        await GitManage.IgnoreAsync(root, "*.log", null, Ct);
        File.ReadAllLines(Path.Combine(root, ".gitignore")).ShouldBe(["*.log"]);

        (await GitManage.IsTrackedAsync(root, "a.txt", Ct)).ShouldBeTrue();
        await GitManage.IgnoreAsync(root, "/a.txt", "a.txt", Ct);
        (await GitManage.IsTrackedAsync(root, "a.txt", Ct)).ShouldBeFalse();
        File.Exists(Path.Combine(root, "a.txt")).ShouldBeTrue();
    }

    [Fact]
    public async Task Worktrees_are_listed_and_added()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        var extra = Path.Combine(this.dir.Path, "repo-fix");
        await GitManage.AddWorktreeAsync(root, extra, "fix", create: true, Ct);
        var list = await GitManage.GetWorktreesAsync(root, Ct);
        list.Count.ShouldBe(2);
        list[1].Branch.ShouldBe("fix");
        File.Exists(Path.Combine(extra, "a.txt")).ShouldBeTrue();
    }
}

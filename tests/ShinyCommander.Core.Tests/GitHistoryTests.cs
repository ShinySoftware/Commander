using ShinyCommander.Core.Git;

namespace ShinyCommander.Core.Tests;

public class GitGraphTests
{
    static GitCommit C(string sha, params string[] parents) => new(sha, parents, "a", "a@x", DateTimeOffset.UnixEpoch, sha, []);

    [Fact]
    public void A_straight_history_stays_in_one_lane_and_colour()
    {
        var rows = GitGraph.Layout([C("c", "b"), C("b", "a"), C("a")]);
        rows.Select(x => x.Lane).ShouldBe([0, 0, 0]);
        rows.Select(x => x.Color).Distinct().ShouldHaveSingleItem();
        rows.ShouldAllBe(x => x.Width == 1);
        // the tip has nothing above it, the root nothing below
        rows[0].Edges.ShouldBe([new GraphEdge(0, 0, GraphPart.Lower, 0)]);
        rows[2].Edges.ShouldBe([new GraphEdge(0, 0, GraphPart.Upper, 0)]);
    }

    [Fact]
    public void A_merge_opens_a_lane_for_the_branch_and_it_comes_back_where_it_forked()
    {
        //   m        merge of feature (f) into main (b)
        //   | \
        //   b  f
        //   | /
        //   a
        var rows = GitGraph.Layout([C("m", "b", "f"), C("f", "a"), C("b", "a"), C("a")]);

        rows[0].IsMerge.ShouldBeTrue();
        rows[0].Lane.ShouldBe(0);
        rows[0].Edges.ShouldContain(new GraphEdge(0, 0, GraphPart.Lower, rows[0].Color));
        var toFeature = rows[0].Edges.Single(x => x.Part == GraphPart.Lower && x.To == 1);
        toFeature.Color.ShouldNotBe(rows[0].Color);

        rows[1].Lane.ShouldBe(1);
        rows[1].Color.ShouldBe(toFeature.Color);
        // main passes by the feature commit
        rows[1].Edges.ShouldContain(new GraphEdge(0, 0, GraphPart.Upper, rows[0].Color));
        rows[1].Edges.ShouldContain(new GraphEdge(0, 0, GraphPart.Lower, rows[0].Color));
        // the feature carries on down its lane to where it forked
        rows[1].Edges.ShouldContain(new GraphEdge(1, 1, GraphPart.Lower, toFeature.Color));

        // a: both lines arrive, and the second lane closes
        rows[3].Lane.ShouldBe(0);
        rows[3].Edges.Where(x => x.Part == GraphPart.Upper).Select(x => x.From).ShouldBe([0, 1], ignoreOrder: true);
        rows[3].Width.ShouldBe(2);
    }

    [Fact]
    public void Two_branch_tips_side_by_side_take_two_lanes()
    {
        var rows = GitGraph.Layout([C("x", "a"), C("y", "a"), C("a")]);
        rows[0].Lane.ShouldBe(0);
        rows[1].Lane.ShouldBe(1);
        rows[1].Color.ShouldNotBe(rows[0].Color);
        // y keeps its own line down to a, where the two meet on the left
        rows[1].Edges.ShouldContain(new GraphEdge(1, 1, GraphPart.Lower, rows[1].Color));
        rows[2].Lane.ShouldBe(0);
        rows[2].Edges.ShouldBe([new GraphEdge(0, 0, GraphPart.Upper, rows[0].Color), new GraphEdge(1, 0, GraphPart.Upper, rows[1].Color)]);
    }

    [Fact]
    public void A_freed_lane_is_taken_again_on_the_left()
    {
        var rows = GitGraph.Layout([C("m", "b", "f"), C("f", "a"), C("b", "a"), C("a", "r"), C("t", "r"), C("r")]);
        // after the feature closed at a, the next tip (t) takes lane 1 again rather than a third
        rows[4].Lane.ShouldBe(1);
    }
}

public class GitHistoryParseTests
{
    [Fact]
    public void Decorations_split_HEAD_from_its_branch_and_drop_remote_HEADs()
        => GitHistory.ParseDecorations("HEAD -> main, origin/main, origin/HEAD, tag: v1.0")
            .ShouldBe(["HEAD", "main", "origin/main", "tag: v1.0"]);

    [Fact]
    public void Tracking_reads_ahead_behind_and_gone()
    {
        GitHistory.ParseTrack("ahead 2, behind 1").ShouldBe((2, 1, false));
        GitHistory.ParseTrack("behind 3").ShouldBe((0, 3, false));
        GitHistory.ParseTrack("gone").ShouldBe((0, 0, true));
        GitHistory.ParseTrack("").ShouldBe((0, 0, false));
    }

    [Fact]
    public void Name_status_reads_renames_with_both_paths()
    {
        var changes = GitHistory.ParseNameStatus("M\0a.txt\0R087\0old name.md\0docs/new name.md\0A\0b.txt\0D\0gone.txt\0");
        changes.ShouldBe([
            new GitChange(GitFileState.Modified, "a.txt"),
            new GitChange(GitFileState.Renamed, "docs/new name.md", "old name.md"),
            new GitChange(GitFileState.Added, "b.txt"),
            new GitChange(GitFileState.Deleted, "gone.txt")
        ]);
    }
}

public class GitHistoryTests : IDisposable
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
        this.dir.File($"{name}/a.txt", "one\n");
        await GitRepository.CommitAsync(root, "first", [], Ct);
        return root;
    }

    async Task Commit(string root, string file, string content, string message)
    {
        await File.WriteAllTextAsync(Path.Combine(root, file), content, Ct);
        await GitRepository.CommitAsync(root, message, [], Ct);
    }

    [Fact]
    public async Task The_log_lists_a_merge_with_its_branch_and_refs()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        await this.Git(root, "switch", "-q", "-c", "feature");
        await this.Commit(root, "f.txt", "feature\n", "feature work");
        await this.Git(root, "switch", "-q", "main");
        await this.Commit(root, "a.txt", "two\n", "main work");
        await this.Git(root, "merge", "-q", "--no-ff", "-m", "Merge feature", "feature");
        await this.Git(root, "tag", "v1");

        var log = await GitHistory.GetLogAsync(root, GitHistory.AllRefs, 100, ct: Ct);
        log.Count.ShouldBe(4);
        log[0].Subject.ShouldBe("Merge feature");
        log[0].IsMerge.ShouldBeTrue();
        log[0].Refs.ShouldBe(["HEAD", "main", "tag: v1"]);
        log[^1].Subject.ShouldBe("first");
        log.Single(x => x.Subject == "feature work").Refs.ShouldBe(["feature"]);

        var rows = GitGraph.Layout(log);
        rows.Max(x => x.Width).ShouldBe(2);

        // paging
        (await GitHistory.GetLogAsync(root, ["main"], 2, skip: 2, ct: Ct)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_commit_has_its_message_files_and_diffs()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        await this.Git(root, "mv", "a.txt", "renamed.txt");
        this.dir.File("repo/new.txt", "fresh\n");
        await GitRepository.CommitAsync(root, "Rename and add\n\nThe body explains.", [], Ct);

        var head = (await GitHistory.GetLogAsync(root, ["HEAD"], 1, ct: Ct))[0];
        var detail = await GitHistory.GetCommitAsync(root, head.Sha, Ct);
        detail.Message.ShouldBe("Rename and add\n\nThe body explains.");
        detail.Committer.ShouldBe("Test");

        var changes = await GitHistory.GetChangesAsync(root, head, Ct);
        changes.ShouldContain(new GitChange(GitFileState.Renamed, "renamed.txt", "a.txt"));
        changes.ShouldContain(new GitChange(GitFileState.Added, "new.txt"));
        (await GitHistory.GetPatchAsync(root, head, changes.Single(x => x.Path == "new.txt"), Ct)).ShouldContain("+fresh");

        // the first commit has no parent: everything in it is new
        var first = (await GitHistory.GetLogAsync(root, ["HEAD"], 10, ct: Ct))[^1];
        var firstChanges = await GitHistory.GetChangesAsync(root, first, Ct);
        firstChanges.ShouldBe([new GitChange(GitFileState.Added, "a.txt")]);
        (await GitHistory.GetPatchAsync(root, first, firstChanges[0], Ct)).ShouldContain("+one");
    }

    [Fact]
    public async Task Incoming_and_outgoing_against_the_upstream()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var origin = await this.NewRepo("origin");
        var clone = this.dir.Dir("clone");
        await this.Git(this.dir.Path, "clone", "-q", origin, clone);
        await this.Git(clone, "config", "user.email", "test@example.com");
        await this.Git(clone, "config", "user.name", "Test");
        await this.Git(clone, "config", "commit.gpgsign", "false");

        await this.Commit(origin, "theirs.txt", "theirs\n", "on the server");
        await this.Commit(clone, "mine.txt", "mine\n", "not pushed");
        await this.Commit(clone, "mine.txt", "mine 2\n", "not pushed either");
        await this.Git(clone, "fetch", "-q");

        var refs = await GitHistory.GetRefsAsync(clone, Ct);
        var main = refs[0];
        main.Name.ShouldBe("main");
        main.IsCurrent.ShouldBeTrue();
        main.Upstream.ShouldBe("origin/main");
        (main.Ahead, main.Behind).ShouldBe((2, 1));
        refs.ShouldContain(x => x.Kind == GitRefKind.Remote && x.Name == "origin/main");

        (await GitHistory.GetAheadBehindAsync(clone, "origin/main", "HEAD", Ct)).ShouldBe(new GitAheadBehind(2, 1));
        var incoming = await GitHistory.GetLogAsync(clone, ["HEAD..origin/main"], 50, ct: Ct);
        incoming.Select(x => x.Subject).ShouldBe(["on the server"]);
        var outgoing = await GitHistory.GetLogAsync(clone, ["origin/main..HEAD"], 50, ct: Ct);
        outgoing.Select(x => x.Subject).ShouldBe(["not pushed either", "not pushed"]);

        // what the branch changed since it left the server's: only its own file
        var changes = await GitHistory.GetRangeChangesAsync(clone, "origin/main", "HEAD", Ct);
        changes.ShouldBe([new GitChange(GitFileState.Added, "mine.txt")]);
        (await GitHistory.GetRangePatchAsync(clone, "origin/main", "HEAD", changes[0], Ct)).ShouldContain("+mine 2");
    }

    [Fact]
    public async Task A_file_saves_byte_for_byte_as_it_was()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = await this.NewRepo();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0xFF, 0x10];
        await File.WriteAllBytesAsync(Path.Combine(root, "pic.png"), png, Ct);
        await GitRepository.CommitAsync(root, "picture", [], Ct);
        var then = (await GitHistory.GetLogAsync(root, ["HEAD"], 1, ct: Ct))[0].Sha;
        await this.Commit(root, "a.txt", "changed\n", "later");

        var target = Path.Combine(this.dir.Path, "out.png");
        await GitHistory.SaveFileAtAsync(root, then, "pic.png", target, Ct);
        (await File.ReadAllBytesAsync(target, Ct)).ShouldBe(png);

        var old = Path.Combine(this.dir.Path, "old.txt");
        await GitHistory.SaveFileAtAsync(root, then, "a.txt", old, Ct);
        (await File.ReadAllTextAsync(old, Ct)).ShouldBe("one\n");

        await Should.ThrowAsync<GitException>(() => GitHistory.SaveFileAtAsync(root, then, "nope.txt", Path.Combine(this.dir.Path, "nope.txt"), Ct));
        File.Exists(Path.Combine(this.dir.Path, "nope.txt")).ShouldBeFalse();
    }

    [Fact]
    public async Task A_repository_without_commits_has_an_empty_history()
    {
        Assert.SkipUnless(GitCli.IsAvailable, "git isn't installed");
        var root = this.dir.Dir("empty");
        await this.Git(root, "init", "-q", "-b", "main");
        (await GitHistory.GetLogAsync(root, ["HEAD"], 10, ct: Ct)).ShouldBeEmpty();
    }
}

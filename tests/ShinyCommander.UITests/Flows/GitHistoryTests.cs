using System.Diagnostics;
using Microsoft.Maui.DevFlow.Driver;
using ShinyCommander.UITests.Driver;

namespace ShinyCommander.UITests.Flows;

/// <summary>
/// A repository's history in a panel: the commits with their branch graph, a commit's files and diff (F5 saves a file
/// as it was into the other panel), incoming and outgoing against the upstream, branches, and comparing two refs.
/// Screenshots in <c>artifacts/screens/history-*.png</c>.
/// </summary>
public class GitHistoryTests(AppFixture fixture) : UiTest(fixture)
{
    static void Git(string dir, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        using var p = Process.Start(info)!;
        p.WaitForExit();
        p.ExitCode.ShouldBe(0, $"git {String.Join(' ', args)}: {p.StandardError.ReadToEnd()}");
    }

    static void Identify(string repo)
    {
        Git(repo, "config", "user.email", "ui@example.com");
        Git(repo, "config", "user.name", "UI Test");
        Git(repo, "config", "commit.gpgsign", "false");
    }

    void Commit(string repo, string file, string content, string message)
    {
        File.WriteAllText(Path.Combine(repo, file), content);
        Git(repo, "add", "-A");
        Git(repo, "commit", "-q", "-m", message);
    }

    async Task Until(Func<IReadOnlyList<ElementInfo>, bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition(await this.Ui.All()))
        {
            if (DateTime.UtcNow > deadline)
                throw new ShouldAssertException($"timed out waiting for {what}");
            await Task.Delay(200);
        }
    }

    async Task Shot(string name)
    {
        await Task.Delay(800);
        var png = await this.Fixture.Client.ScreenshotAsync();
        var dir = Path.Combine(TestConfig.ArtifactDir, "screens");
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, $"history-{name}.png"), png!);
    }

    // a "server" with a merged feature branch and a tag, cloned into the left panel; then one commit on each side
    string MakeRepos()
    {
        var server = this.LeftTree["server"];
        Directory.CreateDirectory(server);
        Git(server, "init", "-q", "-b", "main");
        Identify(server);
        this.Commit(server, "readme.md", "# hi\n", "first");
        Git(server, "switch", "-q", "-c", "feature");
        this.Commit(server, "feature.txt", "feature\n", "feature work");
        Git(server, "switch", "-q", "main");
        this.Commit(server, "readme.md", "# hi\nmore\n", "main work");
        Git(server, "merge", "-q", "--no-ff", "-m", "Merge feature", "feature");
        Git(server, "tag", "v1");

        var repo = this.LeftTree["repo"];
        Git(this.LeftTree.Path, "clone", "-q", server, repo);
        Identify(repo);

        this.Commit(server, "theirs.txt", "theirs\n", "on the server");
        this.Commit(repo, "mine.txt", "mine\n", "not pushed");
        Git(repo, "fetch", "-q");
        return repo;
    }

    [Fact]
    public async Task History_shows_the_graph_a_commits_files_and_saves_a_version_to_the_other_panel()
    {
        await this.Start(l => { }, r => { });
        var repo = this.MakeRepos();
        await this.App.Navigate(repo, "left");
        await this.Ui.ById("GitBadge");

        await this.App.Command("GitHistory");
        await this.App.WaitFor(x => x.ModeShown("GitHistory"), "the history in the left panel");
        await this.Ui.ShouldBeVisible(await this.Ui.ById("Commit-Merge feature"), "the merge");
        await this.Ui.ById("Commit-feature work");
        await this.Ui.ById("Commit-on the server");
        (await this.Ui.ById("HistoryHead")).Text.ShouldBe("main → origin/main");
        await this.Shot("graph");

        await this.Ui.Tap("Commit-not pushed");
        await this.Until(all => all.Any(x => x.AutomationId == "HistoryDetailTitle" && x.Text == "not pushed"), "the commit's detail");
        await this.Ui.ById("HistoryFile-mine.txt");
        await this.Until(all => all.Any(x => x.Text == "+mine"), "the file's diff");
        await this.Shot("commit");

        // F5: the file as it was in that commit, into the other panel
        File.WriteAllText(Path.Combine(repo, "mine.txt"), "changed since\n");
        await this.App.Key("F5");
        await this.App.WaitFor(_ => File.Exists(this.RightTree["mine.txt"]), "the saved version");
        this.RightTree.Read("mine.txt").ShouldBe("mine\n");
        (await this.App.State()).Right.CursorName.ShouldBe("mine.txt");

        await this.App.Key("Escape");
        (await this.App.State()).Left.Mode.ShouldBeNull();
    }

    [Fact]
    public async Task Incoming_outgoing_branches_and_compare()
    {
        await this.Start(l => { }, r => { });
        var repo = this.MakeRepos();
        await this.App.Navigate(repo, "left");
        await this.Ui.ById("GitBadge");

        await this.App.Command("GitIncoming");
        await this.App.WaitFor(x => x.ModeShown("GitHistory"), "the history in the left panel");
        await this.Ui.ById("Commit-on the server");
        (await this.Ui.All()).ShouldNotContain(x => x.AutomationId == "Commit-not pushed");
        await this.Ui.Tap("HistoryAllChanges");
        await this.Ui.ById("HistoryFile-theirs.txt");
        await this.Shot("incoming");

        await this.App.Command("GitOutgoing");
        await this.Ui.ById("Commit-not pushed");
        (await this.Ui.All()).ShouldNotContain(x => x.AutomationId == "Commit-on the server");

        await this.App.Command("GitBranches");
        await this.Ui.ById("Ref-main");
        await this.Ui.ById("Ref-v1");
        await this.Ui.Tap("Ref-origin/feature");
        await this.Ui.ShouldBeVisible(await this.Ui.ById("HistoryRefSwitch"), "switch to the branch");
        await this.Shot("branches");

        // compared with the checked-out branch: the feature was merged, so it has nothing main lacks
        await this.Ui.Tap("HistoryRefCompare");
        await this.Until(all => all.Any(x => x.AutomationId == "HistoryCompareSummary" && x.Text?.StartsWith("origin/feature is 0 commit(s) ahead of and 3 behind HEAD") == true), "the comparison");
        await this.Ui.ById("HistoryMessage");
        await this.Shot("compare");

        // the command of the view that's shown goes back to the files
        await this.App.Command("GitCompare");
        (await this.App.State()).Left.Mode.ShouldBeNull();
    }

    static string GitOut(string dir, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        using var p = Process.Start(info)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output.Trim();
    }

    [Fact]
    public async Task Changes_stage_a_file_commit_it_stash_the_rest_and_undo_the_commit()
    {
        await this.Start(l => { }, r => { });
        var repo = this.MakeRepos();
        File.WriteAllText(Path.Combine(repo, "readme.md"), "# hi\nmore\nagain\n");
        File.WriteAllText(Path.Combine(repo, "new.txt"), "new\n");
        await this.App.Navigate(repo, "left");
        await this.Ui.ById("GitBadge");

        await this.App.Command("GitChanges");
        await this.App.WaitFor(x => x.ModeShown("GitChanges"), "the changes in the left panel");
        await this.Ui.ById("Change-unstaged-new.txt");
        await this.Ui.Tap("Change-unstaged-readme.md");
        await this.Until(all => all.Any(x => x.Text == "+again"), "the file's diff");
        await this.Shot("changes");

        // + stages it: it moves up to Staged, and Commit commits only that
        await this.Ui.Tap("Change-unstaged-readme.md-Button");
        await this.Ui.ById("Change-staged-readme.md");
        await this.Ui.Fill(await this.Ui.ById("ChangesMessageBox"), "Readme again");
        await this.Ui.Tap("ChangesCommit");
        await this.Until(all => !all.Any(x => x.AutomationId == "Change-staged-readme.md"), "the commit");
        GitOut(repo, "log", "-1", "--format=%s").ShouldBe("Readme again");
        GitOut(repo, "status", "--porcelain").ShouldBe("?? new.txt");

        // the new file put aside, and back
        await this.App.Answer("parked");
        await this.Ui.Tap("ChangesStash");
        await this.Ui.ById("Stash-0");
        File.Exists(Path.Combine(repo, "new.txt")).ShouldBeFalse();
        await this.Ui.Tap("Stash-0");
        await this.Ui.ById("StashFile-new.txt");
        await this.Shot("stash");
        await this.Ui.Tap("ChangesPopStash");
        await this.App.WaitFor(_ => File.Exists(Path.Combine(repo, "new.txt")), "the stash restored");
        GitOut(repo, "stash", "list").ShouldBeEmpty();

        // the commit undone: its change comes back staged
        await this.App.Answer("yes");
        await this.Ui.Tap("ChangesUndoCommit");
        await this.Ui.ById("Change-staged-readme.md");
        GitOut(repo, "log", "-1", "--format=%s").ShouldBe("not pushed");

        await this.App.Key("Escape");
        (await this.App.State()).Left.Mode.ShouldBeNull();
    }

    [Fact]
    public async Task A_merge_conflict_is_resolved_in_the_changes_and_continued()
    {
        await this.Start(l => { }, r => { });
        var repo = this.MakeRepos();
        Git(repo, "switch", "-q", "-c", "other");
        this.Commit(repo, "mine.txt", "theirs\n", "other side");
        Git(repo, "switch", "-q", "main");
        this.Commit(repo, "mine.txt", "ours\n", "this side");
        GitOut(repo, "merge", "other");
        File.Exists(Path.Combine(repo, ".git", "MERGE_HEAD")).ShouldBeTrue();

        await this.App.Navigate(repo, "left");
        await this.Ui.ById("GitBadge");
        await this.App.Command("GitChanges");
        await this.App.WaitFor(x => x.ModeShown("GitChanges"), "the changes in the left panel");
        await this.Ui.ShouldBeVisible(await this.Ui.ById("ChangesOperation"), "the merge banner");
        await this.Ui.Tap("Change-conflicts-mine.txt");
        await this.Ui.ShouldBeVisible(await this.Ui.ById("ChangesKeepMine"), "keep mine");
        await this.Shot("conflict");

        await this.Ui.Tap("ChangesKeepMine");
        await this.Until(all => !all.Any(x => x.AutomationId == "Change-conflicts-mine.txt"), "the conflict resolved");
        await this.Ui.Tap("ChangesContinue");
        await this.App.WaitFor(_ => !File.Exists(Path.Combine(repo, ".git", "MERGE_HEAD")), "the merge committed");
        File.ReadAllText(Path.Combine(repo, "mine.txt")).ShouldBe("ours\n");
        GitOut(repo, "rev-list", "--parents", "-n", "1", "HEAD").Split(' ').Length.ShouldBe(3);
    }

    [Fact]
    public async Task A_commit_opens_as_a_folder_history_is_searched_and_a_file_blamed()
    {
        await this.Start(l => { }, r => { });
        var repo = this.MakeRepos();
        await this.App.Navigate(repo, "left");
        await this.Ui.ById("GitBadge");

        // the first commit's files, as a folder in the other panel
        await this.App.Command("GitHistory");
        await this.App.WaitFor(x => x.ModeShown("GitHistory"), "the history in the left panel");
        await this.Ui.Tap("Commit-first");
        await this.Until(all => all.Any(x => x.AutomationId == "HistoryDetailTitle" && x.Text == "first"), "the commit's detail");
        await this.Ui.Tap("HistoryBrowseFiles");
        var state = await this.App.WaitFor(x => x.Right.Path.StartsWith("gitrev://") && x.Right.Names.Contains("readme.md"), "the commit in the right panel");
        state.Right.Names.ShouldNotContain("mine.txt");
        await this.Shot("browse");

        // searching the messages: only the commits that mention the feature
        await this.Ui.Fill(await this.Ui.ById("HistorySearch"), "feature");
        await this.Ui.Press(await this.Ui.ById("HistorySearch"), "Enter");
        await this.Until(all => all.Any(x => x.AutomationId == "Commit-feature work") && !all.Any(x => x.AutomationId == "Commit-not pushed"), "the search");
        await this.Shot("search");
        await this.App.Key("Escape");
        await this.App.WaitFor(x => x.Left.Mode == null, "back to the files");

        // who wrote each line of the readme
        await this.App.Cursor("readme.md", "left");
        await this.App.Command("GitBlame");
        await this.App.WaitFor(x => x.ModeShown("GitHistory"), "the blame");
        await this.Ui.ShouldBeVisible(await this.Ui.ById("Blame-2"), "the readme's second line");
        await this.Ui.ById("HistoryPath");
        await this.Shot("blame");
    }
}

using System.Diagnostics;
using ShinyCommander.UITests.Driver;

namespace ShinyCommander.UITests.Flows;

/// <summary>
/// Git in the panels: a work tree's branch pill and row badges, committing from the Git tab, and the GitHub page -
/// screenshots in <c>artifacts/screens/git-*.png</c>.
/// </summary>
public class GitTests(AppFixture fixture) : UiTest(fixture)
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

    async Task Shot(string name)
    {
        await Task.Delay(600);
        var current = (await this.App.StateNow()).Page;
        var page = (await this.Ui.All()).LastOrDefault(x => x.Type == current && x.Bounds is { Width: > 0 });
        page.ShouldNotBeNull();
        var png = await this.Fixture.Client.ScreenshotAsync(elementId: page!.Id);
        var dir = Path.Combine(TestConfig.ArtifactDir, "screens");
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, $"git-{name}.png"), png!);
    }

    async Task WaitForBadges(Func<List<string>, bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        List<string> badges = [];
        while (DateTime.UtcNow < deadline)
        {
            badges = (await this.Ui.All()).Where(x => x.Type == "Label" && x.IsVisible && x.Text is "M" or "U" or "A" or "D" or "\u25CF").Select(x => x.Text!).ToList();
            if (condition(badges))
                return;
            await Task.Delay(200);
        }
        throw new ShouldAssertException($"timed out waiting for {what} - badges: {String.Join(",", badges)}");
    }

    string MakeRepo()
    {
        var repo = this.LeftTree["repo"];
        Git(repo, "init", "-q", "-b", "main");
        Git(repo, "config", "user.email", "ui@example.com");
        Git(repo, "config", "user.name", "UI Test");
        Git(repo, "config", "commit.gpgsign", "false");
        Git(repo, "add", "-A");
        Git(repo, "commit", "-q", "-m", "first");
        return repo;
    }

    [Fact]
    public async Task A_work_tree_shows_its_branch_and_changes_and_commits()
    {
        await this.Start(l => l.File("repo/readme.md", "# hi").File("repo/src/app.cs", "class A {}").File("repo/src/keep.cs", "class K {}"), r => { });
        var repo = this.MakeRepo();
        this.LeftTree.File("repo/readme.md", "# changed");
        this.LeftTree.File("repo/new.txt", "new");

        await this.App.Navigate(repo, "left");
        await this.Ui.ById("GitBadge");

        // git answers in the background: the rows get M (changed) and U (new) badges
        await this.WaitForBadges(x => x.Contains("M") && x.Contains("U"), "M and U badges");

        await this.Ui.Tap("ribbon-tab-git");
        await this.Shot("panel");

        // commit everything from the Git tab: the message comes from the queued answer, and the badges go
        await this.App.Answer("Update the readme");
        await this.App.Command("GitCommit");
        await this.WaitForBadges(x => x.Count == 0, "no badges after the commit");
        Git(repo, "log", "-1", "--format=%s");
        await this.Ui.Tap("ribbon-tab-files");
    }

    [Fact]
    public async Task Hosting_page_without_an_account_offers_to_add_one()
    {
        await this.Start(l => { }, r => { });
        await this.App.Command("Hosting");
        await this.App.WaitFor(x => x.Page == "ForgePage", "the code hosting page");
        await this.Ui.ShouldBeVisible(await this.Ui.ById("ForgeAddAccount"), "the sign-in button");
        await this.Shot("github-page");
        await this.Ui.Tap("PageBack");
    }

    [Fact]
    public async Task Hosting_page_lists_and_shows_a_pull_request()
    {
        await this.Start(l => { }, r => { });
        await this.App.Command("Hosting");
        await this.App.WaitFor(x => x.Page == "ForgePage", "the code hosting page");
        await this.App.GitHubSample();
        (await this.Ui.ById("ForgeDetailTitle")).Text.ShouldContain("#142");
        await this.Ui.ShouldBeVisible(await this.Ui.ById("ForgeMerge"), "the merge button");
        await this.Shot("github-pull");
        await this.App.GitHubSample(1);
        await this.Ui.ShouldBeVisible(await this.Ui.ById("ForgePatch"), "the diff");
        await this.Shot("github-files");
        await this.App.GitHubSample(2);
        await this.Shot("github-checks");
        await this.Ui.Tap("PageBack");
    }

    [Fact]
    public async Task Clone_page_without_an_account_offers_to_add_one()
    {
        await this.Start(l => { }, r => { });
        await this.App.Command("GitClone");
        await this.App.WaitFor(x => x.Page == "ClonePage", "the clone page");
        await this.Ui.ShouldBeVisible(await this.Ui.ById("CloneAddFirstAccount"), "the add account button");
        await this.Shot("clone-no-account");
        await this.Ui.Tap("PageBack");
    }

    [Fact]
    public async Task Clone_page_lists_and_filters_an_accounts_repositories()
    {
        await this.Start(l => { }, r => { });
        await this.App.Command("GitClone");
        await this.App.WaitFor(x => x.Page == "ClonePage", "the clone page");
        await this.App.CloneSample();
        await this.Ui.ShouldBeVisible(await this.Ui.ById("CloneRepo-shinyorg/commander"), "the first repository");
        await this.Ui.ShouldBeVisible(await this.Ui.ById("CloneAccount-Work GitLab"), "the second account");
        await this.Shot("clone-repos");

        await this.Ui.Fill(await this.Ui.ById("CloneSearch"), "dotfiles");
        await this.Ui.ShouldBeVisible(await this.Ui.ById("CloneRepo-octo/dotfiles"), "the matching repository");
        (await this.Ui.All()).ShouldNotContain(x => x.AutomationId == "CloneRepo-shinyorg/commander");
        await this.Shot("clone-filtered");
        await this.Ui.Tap("PageBack");
    }
}

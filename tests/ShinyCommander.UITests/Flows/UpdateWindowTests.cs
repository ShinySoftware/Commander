using ShinyCommander.UITests.Driver;

namespace ShinyCommander.UITests.Flows;

/// <summary>
/// The update window for a made-up release, with one release's notes and with several missed ones. Screenshots go to
/// <c>artifacts/update/</c>.
/// </summary>
public class UpdateWindowTests(AppFixture fixture) : UiTest(fixture)
{
    async Task Shot(string name)
    {
        await Task.Delay(700); // the window opening and the markdown laying out
        var png = await this.App.UpdatePng();
        png.ShouldNotBeNull("the update window isn't open");
        var dir = Path.Combine(TestConfig.ArtifactDir, "update");
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, name + ".png"), png!);
    }

    [Fact]
    public async Task Shows_the_missed_releases_notes()
    {
        await this.Start(t => t.File("a.txt", "a"));
        try
        {
            await this.App.UpdateWindow(missed: true);
            await this.Shot("missed");

            var labels = (await this.Ui.All()).Where(x => x.Text is { Length: > 0 }).Select(x => x.Text!).ToList();
            labels.ShouldContain("ShinyCommander 9.1");
            labels.ShouldContain("Faster folders");
            labels.ShouldContain("9.0.1");
        }
        finally
        {
            await this.App.UpdateWindow(close: true);
        }
    }

    [Fact]
    public async Task Shows_one_release()
    {
        await this.Start(t => t.File("a.txt", "a"));
        try
        {
            await this.App.UpdateWindow(missed: false);
            await this.Shot("single");

            await this.App.Theme("dark");
            await this.Shot("single-dark");
        }
        finally
        {
            await this.App.Theme("unspecified");
            await this.App.UpdateWindow(close: true);
        }
    }

    [Fact]
    public async Task Check_for_Updates_is_on_the_Tools_tab()
    {
        await this.Start(t => t.File("a.txt", "a"));
        await this.Ui.Tap("ribbon-tab-tools");
        await Task.Delay(600); // motion icons settle

        // not clicked: it would go to GitHub
        var button = (await this.Ui.All()).FirstOrDefault(x => x.AutomationId == "ribbon-CheckForUpdates" && x.IsVisible);
        button.ShouldNotBeNull("no Check for Updates button on the Tools tab");

        var current = (await this.App.StateNow()).Page;
        var page = (await this.Ui.All()).LastOrDefault(x => x.Type == current && x.Bounds is { Width: > 0 });
        var png = await this.Fixture.Client.ScreenshotAsync(elementId: page!.Id);
        png.ShouldNotBeNull();
        var dir = Path.Combine(TestConfig.ArtifactDir, "update");
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, "ribbon-tools.png"), png!);

        await this.Ui.Tap("ribbon-tab-files");
    }
}

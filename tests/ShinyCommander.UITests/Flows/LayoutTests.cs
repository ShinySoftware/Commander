using Microsoft.Maui.DevFlow.Driver;
using ShinyCommander.UITests.Driver;

namespace ShinyCommander.UITests.Flows;

/// <summary>
/// Things that are "there" in the state but not on screen: zero-size or scrolled-away content, squeezed columns.
/// Each looks at real element geometry from the visual tree.
/// </summary>
public class LayoutTests(AppFixture fixture) : UiTest(fixture)
{
    static void ShouldBeOnScreen(ElementInfo e, string what)
    {
        e.Bounds.ShouldNotBeNull($"{what} has no bounds");
        e.Bounds!.Width.ShouldBeGreaterThan(4, $"{what} has no width");
        e.Bounds.Height.ShouldBeGreaterThan(4, $"{what} has no height");
    }

    static bool Overlaps(BoundsInfo a, BoundsInfo b)
        => a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    async Task Pan(string direction, double distance)
        => (await this.Fixture.Client.GestureDetailedAsync("pan", (await this.Ui.ById("PanelSplitter")).Id, direction, distance)).Success.ShouldBeTrue();

    [Fact]
    public async Task The_splitter_resizes_the_panels_within_limits_and_a_double_click_evens_them()
    {
        await this.Start();
        (await this.App.State()).PanelSplit.ShouldBe(0.5);
        var leftBefore = (await this.Ui.ById("LeftPanel")).Bounds!.Width;

        // dragged right, the left panel grows and the right one shrinks
        await this.Pan("right", 200);
        var s = await this.App.State();
        s.PanelSplit.ShouldBeGreaterThan(0.6);
        (await this.Ui.ById("LeftPanel")).Bounds!.Width.ShouldBeGreaterThan(leftBefore + 120);
        await Task.Delay(500);
        var dir = Path.Combine(TestConfig.ArtifactDir, "screens");
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, "panel-split.png"), (await this.Fixture.Client.ScreenshotAsync())!);

        // however far it goes, the other panel keeps its minimum
        await this.Pan("right", 3000);
        (await this.App.State()).PanelSplit.ShouldBeLessThanOrEqualTo(0.8 + 1e-9);
        (await this.Ui.ById("RightPanel")).Bounds!.Width.ShouldBeGreaterThanOrEqualTo(270);
        await this.Pan("left", 6000);
        (await this.App.State()).PanelSplit.ShouldBeGreaterThanOrEqualTo(0.2 - 1e-9);
        (await this.Ui.ById("LeftPanel")).Bounds!.Width.ShouldBeGreaterThanOrEqualTo(270);

        // a double-click: half each again
        (await this.Fixture.Client.GestureDetailedAsync("doubletap", (await this.Ui.ById("PanelSplitter")).Id)).Success.ShouldBeTrue();
        await this.App.WaitFor(x => Math.Abs(x.PanelSplit - 0.5) < 1e-9, "even panels");

        // stacked, it drags up and down
        await this.App.Key("Primary+Shift+L");
        await this.Pan("down", 120);
        (await this.App.State()).PanelSplit.ShouldBeGreaterThan(0.55);
        await this.App.Key("Primary+Shift+L");
    }

    [Fact]
    public async Task Console_output_is_visible_in_the_console_pane()
    {
        await this.Start(l => l.File("hello.txt", "console-marker-text"));
        await this.App.Type("cat hello.txt");
        await this.App.Key("Enter");
        await this.App.WaitFor(x => x.CommandOutput.Contains("console-marker-text"), "the shell output");
        await Task.Delay(500);

        var all = await this.Ui.All();
        var label = all.FirstOrDefault(x => x.Text != null && x.Text.Contains("console-marker-text") && x.IsVisible);
        label.ShouldNotBeNull("no visible element shows the console output");
        await this.Ui.ShouldBeVisible(label!, "the console text");
    }

    [Fact]
    public async Task Choice_dialogs_show_their_options()
    {
        await this.Start(l => l.File("a.txt", "new"), r => r.File("a.txt", "old"));
        await this.App.Cursor("a.txt");
        await this.App.RealDialogs();

        await this.App.Key("F5");
        var prompt = await this.Ui.ByText("Copy", within: "type:DialogView", type: "Button");
        await this.Ui.ClickInDialog("Copy");

        foreach (var option in new[] { "Overwrite", "Skip", "Keep both" })
        {
            var b = await this.Ui.ByText(option, within: "type:DialogView");
            await this.Ui.ShouldBeVisible(b, $"the '{option}' option");
        }
        await this.App.Reset(this.LeftTree.Path, this.RightTree.Path);
        _ = prompt;
    }

    [Fact]
    public async Task The_hotlist_shows_its_add_option()
    {
        await this.Start();
        await this.App.RealDialogs();

        await this.App.Key("Primary+D");
        try
        {
            var all = await this.Ui.All();
            var dialogTexts = all.Where(x => x.IsVisible && x.Text != null).Select(x => $"{x.Type}:{x.Text}").ToList();
            var add = all.FirstOrDefault(x => x.IsVisible && x.Text != null && x.Text.Contains("Add current folder"));
            add.ShouldNotBeNull("no 'Add current folder' option; visible texts: " + String.Join(" | ", dialogTexts.TakeLast(15)));
            await this.Ui.ShouldBeVisible(add!, "the add option");
        }
        finally
        {
            await this.App.Reset(this.LeftTree.Path, this.RightTree.Path);
        }
    }

    [Fact]
    public async Task With_its_tree_open_a_panel_still_shows_readable_names()
    {
        await this.Start(l => l.File("quarterly-report.txt").File("b.txt"));
        await this.App.Key("Primary+F8");
        await Task.Delay(300);

        var name = await this.Ui.ByText("quarterly-report", within: "LeftPanel");
        await this.Ui.ShouldBeVisible(name, "the file name");
        name.Bounds!.Width.ShouldBeGreaterThan(110, "the Name column is squeezed when the tree is open");

        var header = (await this.Ui.All()).First(x => x.Text is { } t && t.StartsWith("Name") && x.Type == "Label" && x.IsVisible);
        header.Bounds!.Height.ShouldBeLessThan(22, "the Name header wraps onto two lines");
    }

    [Fact]
    public async Task The_path_box_shows_the_end_of_a_long_path()
    {
        await this.Start(l => l.Dir("a-rather-long-folder-name/another-long-folder-name/the-folder-you-are-in"));
        var deep = this.LeftTree["a-rather-long-folder-name/another-long-folder-name/the-folder-you-are-in"];
        await this.App.Navigate(deep);

        // the folder you are in must be what's readable: the end of the breadcrumb trail, scrolled into view
        var crumb = await this.Ui.ByText("the-folder-you-are-in", within: "LeftPathCrumbs");
        await this.Ui.ShouldBeVisible(crumb, "the current folder's crumb");
    }
}

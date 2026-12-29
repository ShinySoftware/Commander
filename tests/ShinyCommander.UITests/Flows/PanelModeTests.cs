using ShinyCommander.UITests.Driver;

namespace ShinyCommander.UITests.Flows;

/// <summary>
/// Code hosting, Clone and Connections shown in a panel in place of its files, with the other panel beside them -
/// and files crossing between panels that aren't both on disk: copied from a zip with Primary+C, dragged out of one.
/// Screenshots in <c>artifacts/screens/mode-*.png</c>.
/// </summary>
public class PanelModeTests(AppFixture fixture) : UiTest(fixture)
{
    async Task Shot(string name)
    {
        await Task.Delay(800);
        var png = await this.Fixture.Client.ScreenshotAsync();
        var dir = Path.Combine(TestConfig.ArtifactDir, "screens");
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, $"mode-{name}.png"), png!);
    }

    async Task<(double X, double Y)> Row(string name, string panel)
    {
        var r = (await this.Ui.ByText(name, within: panel)).WindowBounds!;
        return (r.X + r.Width / 2, r.Y + r.Height / 2);
    }

    [Fact]
    public async Task Hosting_opens_in_the_active_panel_and_Escape_takes_it_back_to_its_files()
    {
        await this.Start(l => l.File("kiwi.txt"), r => r.File("faraway.txt"));
        await this.App.Command("Hosting");

        var s = await this.App.WaitFor(x => x.ModeShown("Forge"), "code hosting in the left panel");
        s.Left.Path.ShouldBe(this.LeftTree.Path);
        s.Right.Mode.ShouldBeNull();
        s.Right.Names.ShouldContain("faraway.txt");
        await this.Ui.ShouldBeVisible(await this.Ui.ById("ForgeAddAccount"), "the sign-in button");
        var files = (await this.Ui.All()).First(x => x.AutomationId == "LeftFiles");
        (await this.Ui.WhyHidden(files)).ShouldNotBeNull("the files make way for code hosting");
        await this.Shot("hosting");

        s = await this.App.Key("Escape");
        s.Left.Mode.ShouldBeNull();
        s.Left.Path.ShouldBe(this.LeftTree.Path);
        await this.Ui.ByText("kiwi", within: "LeftPanel");
    }

    [Fact]
    public async Task Clone_opens_beside_the_folder_it_clones_into_and_its_command_closes_it_again()
    {
        await this.Start(l => { }, r => r.File("faraway.txt"));
        await this.App.Command("SwitchPanel");
        await this.App.Command("GitClone");

        var s = await this.App.WaitFor(x => x.ModeShown("Clone"), "Clone in the right panel");
        s.Left.Mode.ShouldBeNull();
        await this.App.CloneSample();
        await this.Ui.ShouldBeVisible(await this.Ui.ById("CloneRepo-shinyorg/commander"), "the first repository");
        await this.Shot("clone");

        s = await this.App.Command("GitClone");
        s.Right.Mode.ShouldBeNull();
        s.Right.Names.ShouldContain("faraway.txt");
    }

    [Fact]
    public async Task Connections_open_in_the_panel_and_the_close_button_leaves()
    {
        await this.Start(l => l.File("kiwi.txt"));
        await this.App.Command("Connections");

        await this.App.WaitFor(x => x.ModeShown("Connections"), "Connections in the left panel");
        await this.Ui.ById("SavedConnections");
        await this.Shot("connections");

        await this.Ui.Tap("ModeClose");
        await this.App.WaitFor(x => x.Left.Mode == null, "the files back");
    }

    [Fact]
    public async Task Primary_C_inside_a_zip_pastes_into_the_other_panel()
    {
        await this.Start(l => l.Zip("pack.zip", ("readme.md", "# hi")), r => r.File("faraway.txt"));
        await this.App.Cursor("pack.zip");
        await this.App.Key("Enter");
        await this.App.Cursor("readme.md");

        // a file in an archive copies like any other - for the panels, since Finder can't take it
        var copied = await this.App.Key("Primary+C");
        copied.Dialogs.ShouldHaveSingleItem().Title.ShouldBe("Success");
        copied.Dialogs[0].Message.ShouldBe("Copied 'readme.md' - paste them into a panel here: other apps get their paths");
        await this.App.Command("SwitchPanel");
        await this.App.Key("Primary+V");

        await this.App.WaitFor(x => x.Right.Names.Contains("readme.md"), "the paste into the right panel");
        this.RightTree.Read("readme.md").ShouldBe("# hi");
    }

    [Fact]
    public async Task Dragging_out_of_a_zip_carries_its_path_and_drops_as_a_copy()
    {
        await this.Start(l => l.Zip("pack.zip", ("readme.md", "# hi")), r => r.File("faraway.txt"));
        await this.App.Cursor("pack.zip");
        var s = await this.App.Key("Enter");

        var (x, y) = await this.Row("readme", "LeftPanel");
        var paths = await this.App.DragFrom(x, y);
        paths.ShouldBe([s.Left.Path.TrimEnd('/') + "/readme.md"]);

        (x, y) = await this.Row("faraway", "RightPanel");
        // out of an archive is never a move: the zip keeps it
        (await this.App.DropAt(x, y, paths)).ShouldBe("copy");
        await this.App.WaitFor(_ => File.Exists(this.RightTree["readme.md"]), "the copy out of the zip");
        this.RightTree.Read("readme.md").ShouldBe("# hi");
    }
}

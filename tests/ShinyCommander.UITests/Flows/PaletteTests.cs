using ShinyCommander.UITests.Driver;
using Microsoft.Maui.DevFlow.Driver;

namespace ShinyCommander.UITests.Flows;

/// <summary>The command palette: Primary+P or the search box at the top right, every command by name, and a file search.</summary>
public class PaletteTests(AppFixture fixture) : UiTest(fixture)
{
    async Task<ElementInfo> OpenPalette()
    {
        await this.App.Key("Primary+P");
        return await this.Ui.ById("PaletteEntry");
    }

    [Fact]
    public async Task The_search_box_opens_it_and_Escape_closes_it()
    {
        await this.Start(l => l.File("a.txt"));

        await this.Ui.Tap("PaletteBox");
        await this.Ui.ById("PaletteEntry");
        await this.App.Key("Escape");
        (await this.Ui.Exists(x => x.AutomationId == "PaletteEntry" && x.IsVisible)).ShouldBeFalse("the palette closed");

        // the panel has its keys back
        (await this.App.Key("Down")).Left.CursorName.ShouldBe("a.txt");
    }

    [Fact]
    public async Task Typing_a_command_name_and_Enter_runs_it()
    {
        await this.Start(l => l.File("a.txt"));

        await this.Ui.Fill(await this.OpenPalette(), "settings");
        await this.Ui.ByText("Settings", within: "Palette");
        await this.App.Key("Enter");
        await this.App.WaitFor(x => x.Page == "SettingsPage", "the settings page");
        await this.App.Key("Escape");
        await this.App.WaitFor(x => x.Page == "MainPage", "back on the panels");
    }

    [Fact]
    public async Task Down_moves_through_the_commands_without_moving_the_panel_cursor()
    {
        await this.Start(l => l.File("a.txt").File("b.txt"));

        await this.OpenPalette();
        var s = await this.App.Keys("Down", "Down");
        s.Left.CursorName.ShouldBe("..", "the panel keeps its cursor while the palette has the keys");
        await this.App.Key("Escape");
    }

    [Fact]
    public async Task Text_no_command_matches_searches_for_files()
    {
        await this.Start(l => l.File("needle.txt").File("hay.txt"));

        await this.Ui.Fill(await this.OpenPalette(), "needle");
        await this.Ui.ByText("Find files named “needle”", within: "Palette");
        await this.App.Key("Enter");
        await this.App.WaitFor(x => x.Page == "SearchPage", "the find page");
        await this.Ui.ByText("needle.txt", timeout: TimeSpan.FromSeconds(10));
        await this.App.Key("Escape");
        await this.App.WaitFor(x => x.Page == "MainPage", "back on the panels");
    }
}

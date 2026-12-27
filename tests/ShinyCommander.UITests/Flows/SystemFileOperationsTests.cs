using ShinyCommander.UITests.Driver;

namespace ShinyCommander.UITests.Flows;

/// <summary>
/// Settings > "Copy and move with Finder". The copies themselves aren't driven here: Finder asks for Automation
/// permission the first time, and that prompt would land on the developer's screen.
/// </summary>
public class SystemFileOperationsTests(AppFixture fixture) : UiTest(fixture)
{
    [Fact]
    public async Task Settings_offers_copying_with_Finder()
    {
        await this.Start();
        await this.App.Command("Settings");
        await this.App.WaitFor(x => x.Page == "SettingsPage", "the settings page");
        await this.Ui.Tap("SettingsNav_operations");

        var cell = await this.Ui.ById("SettingsSystemFileOps");
        cell.ShouldNotBeNull();

        var dir = Path.Combine(TestConfig.ArtifactDir, "screens");
        Directory.CreateDirectory(dir);
        if (await this.Fixture.Client.ScreenshotAsync(elementId: cell.Id) is { } png)
            await File.WriteAllBytesAsync(Path.Combine(dir, "settings-system-file-ops.png"), png);
        await this.App.Key("Escape");
    }
}

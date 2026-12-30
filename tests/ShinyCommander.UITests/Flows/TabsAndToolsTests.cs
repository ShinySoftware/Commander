using Microsoft.Maui.DevFlow.Driver;
using ShinyCommander.UITests.Driver;

namespace ShinyCommander.UITests.Flows;

/// <summary>Folder tabs, the lister/help/find pages and the directory hotlist.</summary>
public class TabsAndToolsTests(AppFixture fixture) : UiTest(fixture)
{
    [Fact]
    public async Task Primary_T_opens_a_tab_on_the_folder_under_the_cursor_and_Primary_W_closes_it()
    {
        await this.Start(l => l.Dir("sub"));
        await this.App.Cursor("sub");

        var s = await this.App.Key("Primary+T");
        s.Left.Tabs.Count.ShouldBe(2);
        s.Left.ActiveTab.ShouldBe(1);
        s.Left.Path.ShouldBe(this.LeftTree["sub"]);

        s = await this.App.Key("Primary+W");
        s.Left.Tabs.Count.ShouldBe(1);
        s.Left.Path.ShouldBe(this.LeftTree.Path);
    }

    [Fact]
    public async Task Ctrl_Tab_cycles_tabs()
    {
        await this.Start(l => l.Dir("sub"));
        await this.App.Cursor("sub");
        await this.App.Key("Primary+T");

        (await this.App.Key("Ctrl+Tab")).Left.ActiveTab.ShouldBe(0);
        (await this.App.Key("Ctrl+Tab")).Left.ActiveTab.ShouldBe(1);
        (await this.App.Key("Ctrl+Shift+Tab")).Left.ActiveTab.ShouldBe(0);
    }

    [Fact]
    public async Task The_last_tab_cannot_be_closed()
    {
        await this.Start();
        (await this.App.Key("Primary+W")).Left.Tabs.Count.ShouldBe(1);
    }

    [Fact]
    public async Task F3_opens_the_lister_and_Escape_closes_it()
    {
        await this.Start(l => l.File("a.txt", "lister text"));
        await this.App.Cursor("a.txt");

        (await this.App.Key("F3")).Page.ShouldBe("ViewerPage");
        (await this.App.Key("Escape")).Page.ShouldBe("MainPage");
    }

    [Fact]
    public async Task F3_on_a_file_inside_an_archive_opens_the_lister()
    {
        await this.Start(l => l.TarGz("t.tar.gz", ("inner.txt", "from the archive")));
        await this.App.Navigate(this.LeftTree["t.tar.gz"]);
        await this.App.Cursor("inner.txt");

        (await this.App.Key("F3")).Page.ShouldBe("ViewerPage");
    }

    [Fact]
    public async Task F1_opens_the_keyboard_reference()
    {
        await this.Start();
        (await this.App.Key("F1")).Page.ShouldBe("HelpPage");
    }

    [Fact]
    public async Task Alt_F7_opens_find_files()
    {
        await this.Start();
        (await this.App.Key("Alt+F7")).Page.ShouldBe("SearchPage");
    }

    [Fact]
    public async Task Primary_M_opens_multi_rename_for_the_marked_files()
    {
        await this.Start(l => l.File("a.txt").File("b.txt"));
        await this.App.Mark("a.txt", "b.txt");

        (await this.App.Key("Primary+M")).Page.ShouldBe("MultiRenamePage");
    }

    [Fact]
    public async Task Find_results_open_in_the_panel_to_copy_and_a_search_is_kept_by_name()
    {
        await this.Start(l => l.File("a/one.txt", "1").File("b/two.txt", "2").File("c.md", "3"));
        (await this.App.Key("Alt+F7")).Page.ShouldBe("SearchPage");
        var mask = await this.Ui.ById("SearchMask");
        await this.Ui.Fill(mask, "*.txt");

        // kept by name, then brought back over another mask (it runs straight away)
        await this.App.Answer("Text files");
        await this.Ui.Tap("SearchSave");
        await this.Ui.Fill(mask, "*.md");
        await this.App.Answer("Text files");
        await this.Ui.Tap("SearchSaved");
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!(await this.Ui.All()).Any(x => x.Text == "two.txt") && DateTime.UtcNow < deadline)
            await Task.Delay(200);
        (await this.Ui.ById("SearchMask")).Text.ShouldBe("*.txt");

        // the files found, as a folder in the panel - F5 copies them all
        await this.Ui.Tap("SearchShowInPanel");
        var state = await this.App.WaitFor(x => x.Page == "MainPage" && x.Left.Path.StartsWith("found://") && x.Left.Names.Count == 2, "the results in the left panel");
        state.Left.Names.ShouldBe(["one.txt", "two.txt"], ignoreOrder: true);
        await this.App.Mark("one.txt", "two.txt");
        await this.App.Answer("<default>");
        await this.App.Key("F5");
        await this.App.WaitFor(_ => this.RightTree.Exists("one.txt") && this.RightTree.Exists("two.txt"), "the copies");
        this.RightTree.Read("two.txt").ShouldBe("2");
    }

    [Fact]
    public async Task Multi_rename_settings_are_kept_as_a_preset()
    {
        await this.Start(l => l.File("a.txt").File("b.txt"));
        await this.App.Mark("a.txt", "b.txt");
        (await this.App.Key("Primary+M")).Page.ShouldBe("MultiRenamePage");
        var mask = await this.Ui.ById("RenameMask");
        await this.Ui.Fill(mask, "photo-[C]");

        await this.App.Answer("Save these settings…", "Photos");
        await this.Ui.Tap("RenamePresets");
        await this.Ui.Fill(mask, "[N]");
        await this.App.Answer("Photos");
        await this.Ui.Tap("RenamePresets");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((await this.Ui.ById("RenameMask")).Text != "photo-[C]" && DateTime.UtcNow < deadline)
            await Task.Delay(200);
        (await this.Ui.ById("RenameMask")).Text.ShouldBe("photo-[C]");
    }

    [Fact]
    public async Task Primary_Shift_S_opens_synchronize()
    {
        await this.Start();
        (await this.App.Key("Primary+Shift+S")).Page.ShouldBe("ComparePage");
    }

    [Fact]
    public async Task Hotlist_adds_the_current_folder_and_jumps_back_to_it()
    {
        await this.Start(l => l.Dir("fav"));
        await this.App.Navigate(this.LeftTree["fav"]);
        await this.App.Answer("Add current folder");
        var s = await this.App.Key("Primary+D");
        s.Dialogs.ShouldContain(d => d.Kind == "toast" && d.Message!.Contains("Added"));

        await this.App.Navigate(this.LeftTree.Path);
        await this.App.Answer(this.LeftTree["fav"]);
        s = await this.App.Key("Primary+D");
        s.Left.Path.ShouldBe(this.LeftTree["fav"]);
    }

    [Fact]
    public async Task A_locked_tab_stays_put_and_opens_folders_in_a_new_tab()
    {
        await this.Start(l => l.Dir("other").Dir("sub").File("sub/inside.txt"));
        await this.OpenSecondTab("other");

        // right-click the tab, "Lock tab"
        await this.TabMenu("other", "Lock tab");
        await this.App.WaitFor(x => x.Left.LockedTabs.SequenceEqual([false, true]), "the tab to lock");

        await this.App.Navigate(this.LeftTree["sub"]);
        var s = await this.App.WaitFor(x => x.Left.Tabs.Count == 3, "a new tab for the folder");
        s.Left.Tabs.ShouldBe([this.LeftTree.Path, this.LeftTree["other"], this.LeftTree["sub"]]);
        s.Left.LockedTabs.ShouldBe([false, true, false]);
        s.Left.ActiveTab.ShouldBe(2);
        s.Left.Names.ShouldBe(["inside.txt"]);
    }

    [Fact]
    public async Task A_locked_tab_cannot_be_closed_until_unlocked()
    {
        await this.Start(l => l.Dir("sub"));
        await this.OpenSecondTab("sub");

        await this.TabMenu("sub", "Lock tab");
        await this.App.WaitFor(x => x.Left.LockedTabs.SequenceEqual([false, true]), "the second tab to lock");
        (await this.Ui.Exists(x => x.AutomationId == "TabClose:" + this.LeftTree["sub"] && x.IsVisible)).ShouldBeFalse("no ✕ on a locked tab");

        var s = await this.App.Key("Primary+W");
        s.Left.Tabs.Count.ShouldBe(2);
        s.Dialogs.ShouldContain(d => d.Kind == "toast" && d.Message!.Contains("locked"));

        await this.Ui.Tap("TabLock:" + this.LeftTree["sub"]); // the padlock unlocks
        await this.App.WaitFor(x => x.Left.LockedTabs.SequenceEqual([false, false]), "the tab to unlock");
        (await this.App.Key("Primary+W")).Left.Tabs.Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_first_tab_cannot_be_closed_or_locked_but_goes_anywhere()
    {
        await this.Start(l => l.Dir("sub"));

        // no ✕, and nothing to lock in its menu
        (await this.Ui.Exists(x => x.AutomationId == "TabClose:" + this.LeftTree.Path && x.IsVisible)).ShouldBeFalse("no ✕ on the first tab");
        await this.OpenTabMenu("left");
        (await this.Ui.Exists(x => x.Text is "Lock tab" or "Unlock tab" && x.IsVisible)).ShouldBeFalse("no lock in the first tab's menu");
        await this.Ui.Tap("LeftTabMenuBackdrop");

        var s = await this.App.Key("Primary+W");
        s.Left.Tabs.Count.ShouldBe(1);
        s.Dialogs.ShouldContain(d => d.Kind == "toast" && d.Message!.Contains("first tab"));

        // not locked: it moves rather than opening a new tab
        s = await this.App.Navigate(this.LeftTree["sub"]);
        s.Left.Tabs.ShouldBe([this.LeftTree["sub"]]);
        s.Left.LockedTabs.ShouldBe([false]);
    }

    [Fact]
    public async Task Every_unlocked_tab_shows_its_close_button_selected_or_not()
    {
        await this.Start(l => l.Dir("sub"));
        await this.OpenSecondTab("sub");
        await this.App.Key("Ctrl+Shift+Tab"); // back to the first - the second isn't the one you're on now

        var close = await this.Ui.ById("TabClose:" + this.LeftTree["sub"]);
        await this.Ui.ShouldBeVisible(close, "the ✕ on a tab that isn't selected");
        await this.Ui.Tap(close);
        await this.App.WaitFor(x => x.Left.Tabs.Count == 1, "the ✕ to close it");
    }

    [Fact]
    public async Task A_tab_can_be_renamed_coloured_and_given_an_icon_from_its_menu()
    {
        await this.Start();

        await this.TabMenu("left", "Rename tab…");
        await this.Ui.InlineName();
        await this.App.InlineName("Work");
        await this.App.WaitFor(x => x.Left.TabTitles.SequenceEqual(["Work"]), "the tab to take its new name");

        // colours and icons apply as they're picked, and the menu stays open for more
        await this.OpenTabMenu("Work");
        await this.Ui.Tap("TabColor:Blue");
        await this.App.WaitFor(x => x.Left.TabColors.SequenceEqual(["Blue"]), "the tab to take its colour");
        await this.Ui.Tap("TabIcon:star");
        await this.App.WaitFor(x => x.Left.TabIcons.SequenceEqual(["star"]), "the tab to take its icon");
        await this.Ui.Tap("LeftTabMenuBackdrop"); // a click off the menu closes it
        (await this.Ui.Exists(x => x.AutomationId == "LeftTabMenu")).ShouldBeFalse();

        // an empty name goes back to the folder's, None / Automatic take the colour and icon off
        await this.TabMenu("Work", "Rename tab…");
        await this.Ui.InlineName();
        await this.App.InlineName("");
        await this.App.WaitFor(x => x.Left.TabTitles.SequenceEqual(["left"]), "the folder's name back");
        await this.OpenTabMenu("left");
        await this.Ui.Tap("TabColor:None");
        await this.Ui.Tap("TabIcon:Auto");
        await this.App.WaitFor(x => x.Left.TabColors.SequenceEqual(new string?[] { null }) && x.Left.TabIcons.SequenceEqual(new string?[] { null }), "no colour or icon");
        await this.Ui.Tap("LeftTabMenuBackdrop");
    }

    [Fact]
    public async Task With_tabs_turned_off_a_locked_tab_navigates_and_goes_home_when_they_come_back()
    {
        await this.Start(l => l.Dir("sub").Dir("other"));
        await this.OpenSecondTab("sub");
        await this.TabMenu("sub", "Lock tab");
        await this.App.WaitFor(x => x.Left.LockedTabs.SequenceEqual([false, true]), "the tab to lock");

        var s = await this.App.ShowTabs(false);
        s.Left.ShowTabs.ShouldBeFalse();
        var strip = (await this.Ui.All()).First(x => x.AutomationId == "LeftTabs");
        (await this.Ui.WhyHidden(strip)).ShouldNotBeNull("the tab row is turned off");

        s = await this.App.Navigate(this.LeftTree["other"]);
        s.Left.Tabs.ShouldBe([this.LeftTree.Path, this.LeftTree["other"]]); // the lock doesn't apply - no new tab
        (await this.App.Key("Primary+T")).Left.Tabs.Count.ShouldBe(2);

        // back on: the locked tab goes home, and where it had got to opens next to it
        s = await this.App.ShowTabs(true);
        s.Left.Tabs.ShouldBe([this.LeftTree.Path, this.LeftTree["sub"], this.LeftTree["other"]]);
        s.Left.LockedTabs.ShouldBe([false, true, false]);
        s.Left.ActiveTab.ShouldBe(2);
        await this.Ui.ShouldBeVisible(await this.Ui.ById("LeftTabs"), "the tab row");
    }

    [Fact]
    public async Task Tabs_that_overflow_the_row_fade_out_at_the_edge_instead_of_showing_a_scroll_bar()
    {
        await this.Start();
        (await this.Showing("LeftTabFadeEnd")).ShouldBeFalse("one tab fits - nothing to fade");

        for (var i = 0; i < 12; i++)
            await this.App.Key("Primary+T");
        await this.App.WaitFor(x => x.Left.Tabs.Count == 13, "a dozen more tabs");

        await this.Ui.ShouldBeVisible(await this.Ui.ById("LeftTabFadeEnd"), "the fade over the cut-off tab");
        (await this.Showing("LeftTabFadeStart")).ShouldBeFalse("the row starts at its first tab - nothing hidden that way");
        var panel = (await this.Fixture.Client.QueryAsync(automationId: "LeftPanel")).First();
        if (await this.Fixture.Client.ScreenshotAsync(elementId: panel.Id) is { } png)
        {
            Directory.CreateDirectory(TestConfig.ArtifactDir);
            await File.WriteAllBytesAsync(Path.Combine(TestConfig.ArtifactDir, "tabs-overflow.png"), png);
        }

        for (var i = 0; i < 12; i++)
            await this.App.Key("Primary+W");
        await this.App.WaitFor(x => x.Left.Tabs.Count == 1, "the tabs to close");
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (await this.Showing("LeftTabFadeEnd") && DateTime.UtcNow < deadline)
            await Task.Delay(150);
        (await this.Showing("LeftTabFadeEnd")).ShouldBeFalse("all the tabs fit again");
    }

    // a hidden element may not be in the tree at all
    async Task<bool> Showing(string automationId)
    {
        var element = (await this.Ui.All()).FirstOrDefault(x => x.AutomationId == automationId);
        return element != null && await this.Ui.WhyHidden(element) is null;
    }

    // the + opens a tab on the same folder - then it goes to its own, so the tabs can be told apart
    async Task OpenSecondTab(string folder)
    {
        await this.Ui.Tap("LeftNewTab");
        await this.App.WaitFor(x => x.Left.Tabs.Count == 2, "the + button to open a tab");
        await this.App.Navigate(this.LeftTree[folder]);
        await this.App.WaitFor(x => x.Left.Tabs.SequenceEqual([this.LeftTree.Path, this.LeftTree[folder]]), "the new tab to move");
    }

    // right-click a tab (by what it shows) for its menu
    async Task OpenTabMenu(string tab)
    {
        await this.RightClick(await this.Ui.ByText(tab, within: "LeftTabs"));
        await this.Ui.ById("LeftTabMenu");
    }

    async Task TabMenu(string tab, string item)
    {
        await this.OpenTabMenu(tab);
        await this.Ui.Click(item, within: "LeftTabMenu");
    }

    async Task RightClick(ElementInfo element)
    {
        var (x, y) = await this.Ui.Center(element);
        await this.App.ClickAt(x, y, secondary: true);
    }
}

using Shiny.Maui.Controls.Cells;

namespace ShinyCommander.Views;

public partial class SettingsPage : ContentPage
{
    // the sidebar's sections, each the table groups it shows (desktop only - a phone lists every group)
    readonly Dictionary<string, Shiny.Maui.Controls.Sections.TableSection[]> categories;
    string category = "panels";

    public SettingsPage()
    {
        this.InitializeComponent();

        // phones and tablets are updated by their stores - there is nothing to check with
        if (IPlatformApplication.Current?.Services.GetService<UpdateService>() is not { IsSupported: true })
            this.AboutSection.Cells.Remove(this.UpdateCell);

        // a build without the Glint key (any local one) sends nothing, so there's nothing to switch
        if (!AppTelemetry.IsConfigured)
        {
            this.AboutSection.Cells.Remove(this.CrashReportsCell);
            this.AboutSection.Cells.Remove(this.UsageCell);
        }

        // copy and move by Finder / Explorer - only where the head can hand them over
        if (IPlatformApplication.Current?.Services.GetService<ISystemFileOperations>() == null)
            this.OperationsSection.Cells.Remove(this.SystemFileOpsCell);

        // "even on battery" means nothing on a machine without one
        if (IPlatformApplication.Current?.Services.GetService<KeepAwakeService>() is { HasBattery: false })
            this.KeepAwakeSection.Cells.Remove(this.KeepAwakeAlwaysCell);

#if MOBILE
        // a phone has no preview dock (it's a sheet), no path-row toolbar, no detail columns and no external editor
        this.Root.Sections.Remove(this.PreviewSection);
        this.Root.Sections.Remove(this.ColumnsSection);
        this.Root.Sections.Remove(this.ColumnSetsSection);
        this.PanelsSection.Cells.Remove(this.CustomizeToolbarCell);
        this.OperationsSection.Cells.Remove(this.ExternalEditorCell);
        // and no git
        this.Root.Sections.Remove(this.GitPullSection);
        this.Root.Sections.Remove(this.GitFetchSection);
#endif

        this.categories = new()
        {
            ["panels"] = [this.PanelsSection, this.PreviewSection],
            ["columns"] = [this.ColumnsSection, this.ColumnSetsSection, this.FolderSetupsSection],
            ["previewers"] = [this.PreviewersSection],
            ["operations"] = [this.OperationsSection, this.KeepAwakeSection],
            ["git"] = [this.GitPullSection, this.GitFetchSection],
            ["appearance"] = [this.ThemeSection, this.FontSection, this.LanguageSection],
            ["about"] = [this.AboutSection]
        };
#if MOBILE
        this.Nav.IsVisible = false;
        this.NavRule.IsVisible = false;
        this.NavTitle.IsVisible = false;
#else
        this.ShowCategory(this.category);
#endif
    }

    // the sidebar item (the Border, or its Label) names its section in ClassId
    void OnNavTapped(object? sender, TappedEventArgs e)
    {
        for (var element = sender as Element; element != null; element = element.Parent)
        {
            if (element is Border { ClassId: { } key } && this.categories.ContainsKey(key))
            {
                this.ShowCategory(key);
                return;
            }
        }
    }

    /// <summary>Shows one sidebar section's groups and marks it in the sidebar.</summary>
    void ShowCategory(string key)
    {
        if (!this.categories.TryGetValue(key, out var sections))
            return;

        // hidden rather than taken out: a group whose rows come from ItemsSource doesn't build them again when it's added back
        this.category = key;
        foreach (var section in this.categories.Values.SelectMany(x => x))
            section.IsVisible = sections.Contains(section);

        foreach (var item in this.NavList.Children.OfType<Border>())
        {
            var selected = item.ClassId == key;
            item.BackgroundColor = selected ? ThemeColors.Get("TabSelected") : Colors.Transparent;
            foreach (var label in (item.Content as Grid)?.Children.OfType<Label>() ?? [])
            {
                label.TextColor = ThemeColors.Get(selected ? "TabSelectedText" : "Text");
                label.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
                if (selected)
                    this.NavTitle.Text = label.Text;
            }
        }
        this.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(50), this.ReapplyRadioSelections);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();

        this.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(50), this.ReapplyRadioSelections);
    }

    // RadioCell applies a section's SelectedValue only to cells that already exist; the binding lands before the
    // cells are built (and a section the sidebar brings back builds them again), so re-apply it once the table is up.
    void ReapplyRadioSelections()
    {
        foreach (var section in new BindableObject[] { this.PreviewSection, this.KeepAwakeSection, this.GitPullSection, this.GitFetchSection, this.LanguageSection, this.ThemeSection, this.FontSection })
        {
            var value = RadioCell.GetSelectedValue(section);
            RadioCell.SetSelectedValue(section, null);
            RadioCell.SetSelectedValue(section, value);
        }
    }
}

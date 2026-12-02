using Shiny.Maui.Controls.Cells;

namespace ShinyCommander.Views;

public partial class SettingsPage : ContentPage
{
    public SettingsPage()
    {
        this.InitializeComponent();

        // only macOS installs its own updates - elsewhere there is nothing to check with
        if (IPlatformApplication.Current?.Services.GetService<UpdateService>() is not { IsSupported: true })
            this.AboutSection.Cells.Remove(this.UpdateCell);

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
#endif
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();

        // RadioCell applies a section's SelectedValue only to cells that already exist; the binding lands
        // before the cells are built, so re-apply it once the table is up.
        this.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(50), () =>
        {
            foreach (var section in new BindableObject[] { this.PreviewSection, this.KeepAwakeSection, this.LanguageSection, this.ThemeSection, this.FontSection })
            {
                var value = RadioCell.GetSelectedValue(section);
                RadioCell.SetSelectedValue(section, null);
                RadioCell.SetSelectedValue(section, value);
            }
        });
    }
}

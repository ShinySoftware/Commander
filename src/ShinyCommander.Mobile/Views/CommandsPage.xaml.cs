namespace ShinyCommander.Views;

/// <summary>A ribbon tab's commands, for the More sheet.</summary>
public sealed class CommandGroup(string name, IEnumerable<AppCommand> commands) : List<AppCommand>(commands)
{
    public string Name { get; } = name;
}

/// <summary>
/// More: every command in the catalog that means something on a phone, run on the active pane - the desktop's ribbon
/// in a list. The ones tied to a keyboard, a terminal, the command line or two fixed panels are left out.
/// </summary>
public partial class CommandsPage : ContentPage
{
    static readonly HashSet<string> DesktopOnly =
    [
        "OpenTerminal", "RevealInFileManager", "CopyNameToCommandLine", "DriveMenuLeft", "DriveMenuRight",
        "TogglePanelLayout", "ToggleTree", "QuickView", "ChooseColumns", "DetailsView", "ThumbnailView", "NextTab",
        // the keyboard reference - a phone has no keys (an iPad with a keyboard gets it with the keyboard support)
        "Help"
    ];

    readonly MainViewModel main;

    public CommandsPage(MainViewModel main)
    {
        this.main = main;
        this.InitializeComponent();
        this.List.ItemsSource = CommandCatalog.All
            .Where(x => !DesktopOnly.Contains(x.Key))
            .GroupBy(x => x.Tab)
            .Select(x => new CommandGroup(x.First().Group, x))
            .ToList();
    }

    async void OnCloseTapped(object? sender, TappedEventArgs e) => await this.Navigation.PopModalAsync();

    async void OnCommandTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not AppCommand command)
            return;

        await this.Navigation.PopModalAsync();
        this.main.RunToolbarCommand(this.main.ActivePanel, command.Key);
    }
}

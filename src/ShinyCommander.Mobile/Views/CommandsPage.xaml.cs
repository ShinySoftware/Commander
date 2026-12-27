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
    readonly List<AppCommand> commands;
    readonly bool focusSearch;

    public CommandsPage(MainViewModel main, bool search = false)
    {
        this.main = main;
        this.focusSearch = search;
        this.InitializeComponent();
        this.commands = CommandCatalog.All.Where(x => !DesktopOnly.Contains(x.Key)).ToList();
        this.Filter(String.Empty);
        this.Loaded += this.OnPageLoaded;
        this.Unloaded += this.OnPageUnloaded;
    }

    void OnPageLoaded(object? sender, EventArgs e)
    {
        if (this.focusSearch)
            this.Dispatcher.Dispatch(this.FocusSearch);
    }

    void OnPageUnloaded(object? sender, EventArgs e) => this.Loaded -= this.OnPageLoaded;

    void FocusSearch() => this.SearchEntry.Focus();

    void OnSearchChanged(object? sender, TextChangedEventArgs e) => this.Filter(e.NewTextValue ?? String.Empty);

    // the commands whose name (or ribbon tab) holds what's typed, in their groups
    void Filter(string text)
    {
        var query = text.Trim();
        this.List.ItemsSource = this.commands
            .Where(x => query.Length == 0
                || x.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || x.Group.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .GroupBy(x => x.Tab)
            .Select(x => new CommandGroup(x.First().Group, x))
            .ToList();
        this.FindRow.IsVisible = query.Length > 0;
        this.FindLabel.Text = L.Palette_FindFilesFormat(query);
    }

    async void OnCloseTapped(object? sender, TappedEventArgs e) => await this.Navigation.PopModalAsync();

    void OnCommandTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is AppCommand command)
            this.Run(command);
    }

    async void Run(AppCommand command)
    {
        await this.Navigation.PopModalAsync();
        this.main.RunToolbarCommand(this.main.ActivePanel, command.Key);
    }

    void OnFindTapped(object? sender, TappedEventArgs e) => this.FindFiles();

    // Return: the only command left, or else the file search
    void OnSearchCompleted(object? sender, EventArgs e)
    {
        var groups = (List<CommandGroup>)this.List.ItemsSource;
        var left = groups.SelectMany(x => x).ToList();
        if (left.Count == 1)
            this.Run(left[0]);
        else if (this.FindRow.IsVisible)
            this.FindFiles();
    }

    async void FindFiles()
    {
        var text = this.SearchEntry.Text?.Trim();
        if (String.IsNullOrEmpty(text))
            return;

        await this.Navigation.PopModalAsync();
        await this.main.RunPaletteItemCommand.ExecuteAsync(new PaletteItem { Title = text, Group = String.Empty, Icon = "search", FindText = text });
    }
}

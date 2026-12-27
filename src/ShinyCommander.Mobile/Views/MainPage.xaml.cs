using System.ComponentModel;
using ShinyCommander.Core.Util;

namespace ShinyCommander.Views;

/// <summary>
/// The mobile main page over the desktop's MainViewModel: one pane (the active one), or both side by side once the
/// window is wide enough; a toolbar in place of the ribbon (More holds every command); selection mode while anything
/// is marked; files open in the preview sheet; copy and move pick their destination from the tabs and places.
/// </summary>
public partial class MainPage : ContentPage
{
    MainViewModel? main;
    PanelTabViewModel? trackedTab;

    public MainPage()
    {
        this.InitializeComponent();
        this.Loaded += this.OnPageLoaded;
        this.Unloaded += this.OnPageUnloaded;
    }

    // iOS unloads the page under a modal sheet (preview, destination, More) and loads it again after - everything is
    // hooked while loaded and unhooked while not, so a sheet coming and going leaves it wired as before
    bool loaded;

    void OnPageLoaded(object? sender, EventArgs e)
    {
        this.loaded = true;
        this.LeftPanel.FileOpened += this.OnFileOpened;
        this.RightPanel.FileOpened += this.OnFileOpened;
        MobileState.Instance.PropertyChanged += this.OnMobileStateChanged;
        if (this.main != null)
            this.Hook(this.main);
        this.ApplySelectionUi();
    }

    void OnPageUnloaded(object? sender, EventArgs e)
    {
        this.loaded = false;
        this.LeftPanel.FileOpened -= this.OnFileOpened;
        this.RightPanel.FileOpened -= this.OnFileOpened;
        MobileState.Instance.PropertyChanged -= this.OnMobileStateChanged;
        if (this.main != null)
            this.Unhook(this.main);
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (this.main != null && this.loaded)
            this.Unhook(this.main);

        this.main = this.BindingContext as MainViewModel;
        if (this.main is not { } vm)
            return;

        this.LeftPanel.Main = vm;
        this.RightPanel.Main = vm;
        if (this.loaded)
            this.Hook(vm);
    }

    void Hook(MainViewModel vm)
    {
        vm.TargetPicker = this.PickTarget;
        vm.PropertyChanged += this.OnMainPropertyChanged;
        vm.Left.PropertyChanged += this.OnPanelPropertyChanged;
        vm.Right.PropertyChanged += this.OnPanelPropertyChanged;
        this.TrackActiveTab();
        this.ArrangePanes();
    }

    void Unhook(MainViewModel vm)
    {
        // a destination sheet is a page of its own - Copy / Move keep using it while it's up
        vm.PropertyChanged -= this.OnMainPropertyChanged;
        vm.Left.PropertyChanged -= this.OnPanelPropertyChanged;
        vm.Right.PropertyChanged -= this.OnPanelPropertyChanged;
        this.TrackTab(null);
    }

    // --- which pane shows, and selection mode ---------------------------------------------------

    void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActivePanel))
        {
            this.TrackActiveTab();
            this.ArrangePanes();
        }
        // Jobs from the More sheet (the desktop's Primary+J pane toggle) opens the jobs sheet
        else if (e.PropertyName == nameof(MainViewModel.ShowJobs) && this.main is { ShowJobs: true } vm)
        {
            vm.ShowJobs = false;
            this.Dispatcher.Dispatch(this.OpenJobs);
        }
    }

    async void OpenJobs()
    {
        if (this.main is { } vm)
            await this.Navigation.PushModalAsync(new JobsPage(vm));
    }

    void OnPanelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PanelViewModel.ActiveTab) && sender == this.main?.ActivePanel)
            this.TrackActiveTab();
    }

    void TrackActiveTab() => this.TrackTab(this.main?.ActivePanel?.ActiveTab);

    void TrackTab(PanelTabViewModel? tab)
    {
        if (this.trackedTab != null)
            this.trackedTab.PropertyChanged -= this.OnTabPropertyChanged;
        this.trackedTab = tab;
        if (tab != null)
            tab.PropertyChanged += this.OnTabPropertyChanged;
        this.UpdateSelection();
    }

    void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PanelTabViewModel.MarkedCount))
            this.UpdateSelection();
    }

    // marking anything (long-press) starts selection mode; the last mark going (or a finished copy) ends it
    void UpdateSelection()
    {
        var count = this.trackedTab?.MarkedCount ?? 0;
        if (count > 0)
            MobileState.Instance.IsSelecting = true;
        else if (!this.explicitSelect)
            MobileState.Instance.IsSelecting = false;

        this.SelectedLabel.Text = L.Mobile_SelectedFormat(count);
    }

    // Select with nothing marked yet - stays on until cancelled or something is marked and then unmarked
    bool explicitSelect;

    void OnMobileStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MobileState.IsSelecting))
            return;

        if (!MobileState.Instance.IsSelecting)
        {
            this.explicitSelect = false;
            this.trackedTab?.MarkAll(false);
        }
        this.ApplySelectionUi();
    }

    void ApplySelectionUi()
    {
        var selecting = MobileState.Instance.IsSelecting;
        this.SelectionBar.IsVisible = selecting;
        this.SelectionTools.IsVisible = selecting;
        this.BrowseTools.IsVisible = !selecting;
    }

    void OnSelectTapped(object? sender, TappedEventArgs e)
    {
        this.explicitSelect = true;
        MobileState.Instance.IsSelecting = true;
    }

    void OnCancelSelectionTapped(object? sender, TappedEventArgs e) => MobileState.Instance.IsSelecting = false;

    void OnPanelsSizeChanged(object? sender, EventArgs e)
    {
        MobileState.Instance.IsWide = this.PanelsGrid.Width >= MobileState.TwoPaneWidth;
        this.ArrangePanes();
    }

    // wide: both panes; narrow: the active one alone - the other is still there as "Other pane" for copy and move
    void ArrangePanes()
    {
        if (this.main is not { } vm)
            return;

        var wide = MobileState.Instance.IsWide;
        var leftShown = wide || vm.ActivePanel == vm.Left;
        var rightShown = wide || vm.ActivePanel == vm.Right;
        this.PanelsGrid.ColumnDefinitions[0].Width = leftShown ? GridLength.Star : new GridLength(0);
        this.PanelsGrid.ColumnDefinitions[1].Width = rightShown ? GridLength.Star : new GridLength(0);
        this.LeftPanel.IsVisible = leftShown;
        this.RightPanel.IsVisible = rightShown;
    }

    // --- toolbar ----------------------------------------------------------------------------------

    void OnMenuTapped(object? sender, TappedEventArgs e) => Shell.Current.FlyoutIsPresented = true;

    // the search field opens the More sheet with its search box focused: commands by name, and a file search
    async void OnSearchTapped(object? sender, TappedEventArgs e)
    {
        if (this.main is { } vm)
            await this.Navigation.PushModalAsync(new CommandsPage(vm, search: true));
    }

    /// <summary>A toolbar button whose ClassId is a command key (CommandCatalog) - run on the active pane.</summary>
    void OnCommandTapped(object? sender, TappedEventArgs e)
    {
        if (this.main is { } vm && sender is VisualElement { ClassId: { Length: > 0 } key })
            vm.RunToolbarCommand(vm.ActivePanel, key);
    }

    async void OnSortTapped(object? sender, TappedEventArgs e)
    {
        if (this.main?.ActivePanel is not { } panel || IPlatformApplication.Current?.Services.GetService<IAppDialogs>() is not { } dialogs)
            return;

        var columns = new (string Text, SortColumn Column)[]
        {
            (L.Column_Name, SortColumn.Name),
            (L.Column_Extension, SortColumn.Extension),
            (L.Column_Size, SortColumn.Size),
            (L.Column_DateModified, SortColumn.Modified)
        };
        var choice = await dialogs.Choose(L.Mobile_Sort, columns.Select(x => x.Text).ToList());
        var picked = columns.FirstOrDefault(x => x.Text == choice);
        if (picked.Text != null)
            panel.SortCommand.Execute(picked.Column.ToString());
    }

    void OnViewTapped(object? sender, TappedEventArgs e) => this.main?.ActivePanel.ToggleViewModeCommand.Execute(null);

    async void OnMoreTapped(object? sender, TappedEventArgs e)
    {
        if (this.main is { } vm)
            await this.Navigation.PushModalAsync(new CommandsPage(vm));
    }

    void OnJobsTapped(object? sender, TappedEventArgs e) => this.OpenJobs();

    async void OnFileOpened(object? sender, FileItemViewModel item)
    {
        if (this.main is { } vm)
            await this.Navigation.PushModalAsync(new PreviewSheetPage(vm, item));
    }

    // --- copy / move destination ------------------------------------------------------------------

    /// <summary>The destination sheet: browse to the folder, starting in the other pane's. Null when cancelled.</summary>
    async Task<string?> PickTarget(string title, string suggested, string verb)
    {
        if (this.main is not { } vm || IPlatformApplication.Current?.Services is not { } services)
            return null;

        var page = new DestinationPage(vm, title, verb, services);
        await this.Navigation.PushModalAsync(page);
        return await page.Result;
    }
}

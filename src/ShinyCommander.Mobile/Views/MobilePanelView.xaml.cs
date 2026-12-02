using ShinyCommander.Core.Util;

namespace ShinyCommander.Views;

/// <summary>
/// One file pane: tap opens (a folder goes in, a file opens in the preview sheet), long-press starts selection mode
/// with that row marked, and in selection mode a tap marks or unmarks. Swipe a row for Share, Rename and Delete.
/// The commands are MainViewModel's - the same ones the desktop's keys and ribbon run.
/// </summary>
public partial class MobilePanelView : ContentView
{
    public MobilePanelView()
    {
        this.InitializeComponent();
        this.Loaded += this.OnViewLoaded;
        this.Unloaded += this.OnViewUnloaded;
    }

    // hooked to the panel only while on screen - iOS unloads the page under a modal sheet and loads it again after
    PanelViewModel? hooked;

    void OnViewLoaded(object? sender, EventArgs e) => this.HookPanel(this.Panel);

    void OnViewUnloaded(object? sender, EventArgs e) => this.HookPanel(null);

    void HookPanel(PanelViewModel? panel)
    {
        if (this.hooked != null)
            this.hooked.PropertyChanged -= this.OnPanelPropertyChanged;
        this.hooked = panel;
        if (panel != null)
            panel.PropertyChanged += this.OnPanelPropertyChanged;
    }

    /// <summary>Set by the page - the commands, dialogs and the active panel live there.</summary>
    public MainViewModel? Main { get; set; }

    /// <summary>A file was tapped outside selection mode - the page opens it in the preview sheet.</summary>
    public event EventHandler<FileItemViewModel>? FileOpened;

    PanelViewModel? Panel => this.BindingContext as PanelViewModel;

    void OnRowTapped(object? sender, TappedEventArgs e)
    {
        if (this.Panel is not { ActiveTab: { } tab } panel || this.Main is not { } main || (sender as BindableObject)?.BindingContext is not FileItemViewModel item)
            return;

        main.Activate(panel);
        tab.SetCursor(item);
        if (MobileState.Instance.IsSelecting)
        {
            if (!item.Entry.IsParentLink)
                tab.ToggleMark(item);
            return;
        }

        if (MainViewModel.OpensAsFolder(item))
            _ = main.OpenItem(item);
        else
            this.FileOpened?.Invoke(this, item);
    }

    void OnRowLongPressed(object? sender, LongPressedEventArgs e)
    {
        if (this.Panel is not { ActiveTab: { } tab } panel || this.Main is not { } main || (sender as BindableObject)?.BindingContext is not FileItemViewModel item || item.Entry.IsParentLink)
            return;

        main.Activate(panel);
        tab.SetCursor(item);
        if (!item.IsMarked)
            tab.ToggleMark(item);
        MobileState.Instance.IsSelecting = true;
        HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);
    }

    // swipe actions work on the swiped row alone, whatever is marked
    void OnSwipeShare(object? sender, EventArgs e) => this.RunOnRow(sender, "Share");

    void OnSwipeRename(object? sender, EventArgs e) => this.RunOnRow(sender, "Rename");

    void OnSwipeDelete(object? sender, EventArgs e) => this.RunOnRow(sender, "Delete");

    void RunOnRow(object? sender, string command)
    {
        if (this.Panel is not { ActiveTab: { } tab } panel || this.Main is not { } main || (sender as BindableObject)?.BindingContext is not FileItemViewModel item || item.Entry.IsParentLink)
            return;

        tab.MarkAll(false);
        tab.SetCursor(item);
        main.RunToolbarCommand(panel, command);
    }

    void OnTabTapped(object? sender, TappedEventArgs e)
    {
        if (this.Panel is { } panel && (sender as BindableObject)?.BindingContext is PanelTabViewModel tab)
        {
            panel.ActiveTab = tab;
            this.Main?.Activate(panel);
        }
    }

    void OnTabCloseTapped(object? sender, TappedEventArgs e)
    {
        if (this.Panel is { } panel && (sender as BindableObject)?.BindingContext is PanelTabViewModel tab)
            panel.CloseTab(tab);
    }

    async void OnTabLongPressed(object? sender, LongPressedEventArgs e)
    {
        if (this.Panel is not { } panel || this.Main is not { } main || (sender as BindableObject)?.BindingContext is not PanelTabViewModel tab)
            return;

        var dialogs = IPlatformApplication.Current?.Services.GetService<IAppDialogs>();
        if (dialogs == null)
            return;

        var lockText = tab.IsLocked ? L.Tab_Unlock : L.Tab_Lock;
        var options = new List<string> { lockText, L.Tab_Rename };
        if (tab.CanClose)
            options.Add(L.Tab_Close);

        var choice = await dialogs.Choose(tab.Title, options);
        if (choice == lockText)
            panel.SetTabLocked(tab, !tab.IsLocked);
        else if (choice == L.Tab_Rename)
            await main.RenameTab(panel, tab);
        else if (choice == L.Tab_Close)
            panel.CloseTab(tab);
    }

    async void OnNewTabTapped(object? sender, TappedEventArgs e)
    {
        if (this.Panel is { } panel)
            await panel.AddTabAsync(panel.Path);
    }

    void OnCrumbTapped(object? sender, TappedEventArgs e)
    {
        if (this.Panel is { } panel && (sender as BindableObject)?.BindingContext is PathCrumb crumb)
        {
            this.Main?.Activate(panel);
            _ = panel.NavigateAsync(crumb.Path);
        }
    }

    // about 110pt a tile, whatever the width
    void OnThumbListSizeChanged(object? sender, EventArgs e)
    {
        if (this.ThumbList.Width > 0)
            this.ThumbLayout.Span = Math.Max(2, (int)(this.ThumbList.Width / 110));
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (this.IsLoaded)
            this.HookPanel(this.Panel);
    }

    // the breadcrumbs end at the current folder - keep it in view
    void OnPanelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PanelViewModel.PathCrumbs))
            this.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(50), this.ScrollCrumbsToEnd);
    }

    void ScrollCrumbsToEnd()
    {
        if (this.CrumbScroll.ContentSize.Width > this.CrumbScroll.Width)
            _ = this.CrumbScroll.ScrollToAsync(this.CrumbScroll.ContentSize.Width - this.CrumbScroll.Width, 0, false);
    }
}

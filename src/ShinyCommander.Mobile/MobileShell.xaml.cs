using System.ComponentModel;
using ShinyCommander.Core.Models;

namespace ShinyCommander;

/// <summary>
/// The mobile shell: the main page, and a flyout with the locations (the phone's places, folders added with Add
/// Folder, saved servers) and the active pane's folder tree. Opening the flyout refreshes both.
/// </summary>
public partial class MobileShell
{
    public MobileShell()
    {
        this.InitializeComponent();
        this.AddFolderRow.IsVisible = FolderBookmarks.IsSupported;
        this.PropertyChanged += this.OnShellPropertyChanged;
        this.Loaded += this.OnShellLoaded;
    }

    Window? window;

    void OnShellLoaded(object? sender, EventArgs e)
    {
        this.Loaded -= this.OnShellLoaded;
        IncomingFiles.Arrived += this.OnFilesArrived;
        this.window = this.Window;
        if (this.window != null)
        {
            this.window.Resumed += this.OnWindowResumed;
            this.window.Destroying += this.OnWindowDestroying;
        }
    }

    async void AskForStorageLater() => await this.AskForStorageAccess();

    // Android: shared storage needs All files access - asked once the main page is up (a dialog needs a page to sit on)
    bool askedForStorage;

    async Task AskForStorageAccess()
    {
#if ANDROID
        if (this.askedForStorage || StorageAccess.IsGranted || this.Dialogs is not { } dialogs)
            return;

        this.askedForStorage = true;
        if (await dialogs.Confirm(L.Mobile_AllFilesTitle, L.Mobile_AllFilesMessage, L.Common_OK))
            StorageAccess.OpenSettings();
#else
        await Task.CompletedTask;
#endif
    }

    // iOS can't watch folders, and Android's All files access may have just been turned on - reread what's showing
    void OnWindowResumed(object? sender, EventArgs e)
    {
        if (this.Main is not { } main)
            return;

        _ = main.Left.ActiveTab?.RefreshAsync();
        _ = main.Right.ActiveTab?.RefreshAsync();
    }

    // files from another app landed in the Received folder - open it in the active pane
    async void OnFilesArrived(object? sender, string folder)
    {
        if (this.Main is not { } main)
            return;

        await main.ActivePanel.NavigateAsync(folder);
        if (this.Dialogs is { } dialogs)
            await dialogs.Toast(L.Mobile_ReceivedFormat(VirtualFileSystem.GetName(folder)), ToastKind.Success);
    }

    void OnWindowDestroying(object? sender, EventArgs e)
    {
        IncomingFiles.Arrived -= this.OnFilesArrived;
        if (this.window == null)
            return;

        this.window.Resumed -= this.OnWindowResumed;
        this.window.Destroying -= this.OnWindowDestroying;
        this.window = null;
    }

    MainViewModel? Main => this.CurrentPage?.BindingContext as MainViewModel;

    /// <summary>
    /// The desktop's pages (Settings, Find, Servers, the editors...) bring their own header with Back - the shell's bar
    /// would be a second one - and they're kept clear of the notch and the home indicator.
    /// </summary>
    protected override void OnNavigated(ShellNavigatedEventArgs args)
    {
        base.OnNavigated(args);
        if (this.CurrentPage is ShinyCommander.Views.MainPage)
        {
            this.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(500), this.AskForStorageLater);
            IncomingFiles.Flush();
        }
        if (this.CurrentPage is not ContentPage page)
            return;

        Shell.SetNavBarIsVisible(page, false);
        page.SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container);
    }

    IAppDialogs? Dialogs => IPlatformApplication.Current?.Services.GetService<IAppDialogs>();

    void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(this.FlyoutIsPresented) && this.FlyoutIsPresented)
            this.RefreshFlyout();
    }

    void RefreshFlyout()
    {
        if (this.Main?.ActivePanel is not { } panel)
            return;

        panel.RefreshDrives();
        BindableLayout.SetItemsSource(this.LocationList, panel.Drives);

        panel.Tree.EnsureRoots();
        this.FolderTree.ItemsSource = panel.Tree.Rows;
        _ = this.RevealInTree(panel);
    }

    async Task RevealInTree(PanelViewModel panel)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var row = await panel.Tree.RevealAsync(panel.Path, cts.Token);
            // RevealAsync replaces the row list as it expands the way down
            this.FolderTree.ItemsSource = panel.Tree.Rows;
            if (row != null)
                this.FolderTree.ScrollTo(row, position: ScrollToPosition.Center, animate: false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    // a place that's already open in a tab switches to it; otherwise the active tab goes there
    async void OnLocationTapped(object? sender, TappedEventArgs e)
    {
        if (this.Main is not { } main || (sender as BindableObject)?.BindingContext is not DriveEntry drive)
            return;

        this.FlyoutIsPresented = false;
        var panel = main.ActivePanel;
        var open = panel.Tabs.FirstOrDefault(x => x.Path == drive.Target || x.LockedPath == drive.Target);
        if (open != null)
            panel.ActiveTab = open;
        else
            await panel.NavigateAsync(drive.Target);
    }

    // a folder added with Add Folder can be taken off the list again
    async void OnLocationLongPressed(object? sender, LongPressedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not DriveEntry drive || !FolderBookmarks.Contains(drive.RootPath) || this.Dialogs is not { } dialogs)
            return;

        if (await dialogs.Confirm(L.Common_Remove, L.Mobile_RemoveFolderFormat(drive.Name), L.Common_Remove))
        {
            FolderBookmarks.Remove(drive.RootPath);
            this.ResetTree();
            this.RefreshFlyout();
        }
    }

    async void OnAddFolderTapped(object? sender, TappedEventArgs e)
    {
        if (this.Main is not { } main)
            return;

        var path = await FolderBookmarks.PickAsync();
        if (path == null)
            return;

        this.FlyoutIsPresented = false;
        this.ResetTree();
        main.ActivePanel.RefreshDrives();
        await main.ActivePanel.AddTabAsync(path, locked: true);
    }

    // the tree's top level is the places - rebuilt when one is added or removed
    void ResetTree()
    {
        if (this.Main is { } main)
        {
            main.Left.Tree.Rows = [];
            main.Right.Tree.Rows = [];
        }
    }

    void OnCommandTapped(object? sender, TappedEventArgs e)
    {
        if (this.Main is not { } main || sender is not VisualElement { ClassId: { Length: > 0 } key })
            return;

        this.FlyoutIsPresented = false;
        main.RunToolbarCommand(main.ActivePanel, key);
    }

    void OnTreeRowTapped(object? sender, TappedEventArgs e)
    {
        if (this.Main?.ActivePanel is not { } panel || (sender as BindableObject)?.BindingContext is not FolderRow row)
            return;

        panel.Tree.Selected = row;
        this.FlyoutIsPresented = false;
        _ = panel.NavigateAsync(row.Path);
    }

    async void OnTreeChevronTapped(object? sender, TappedEventArgs e)
    {
        if (this.Main?.ActivePanel is not { } panel || (sender as BindableObject)?.BindingContext is not FolderRow row)
            return;

        await panel.Tree.ToggleAsync(row);
        this.FolderTree.ItemsSource = panel.Tree.Rows;
    }
}

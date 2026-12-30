using System.Collections.ObjectModel;
using System.Text;
using ShinyCommander.Core.Git;
using ShinyCommander.Core.Platform;
using Shiny.Mediator;

namespace ShinyCommander.ViewModels;

[ShellMap<MainPage>(registerRoute: false)]
public partial class MainViewModel : ObservableObject,
    IPageLifecycleAware,
    IEventHandler<FileSystemChangedEvent>,
    IEventHandler<GoToPathEvent>,
    IEventHandler<CloneRepoEvent>
{
    readonly VirtualFileSystem vfs;
    readonly FileOperationService ops;
    readonly AppSettings settings;
    readonly IAppDialogs dialogs;
    readonly INavigator navigator;
    readonly IMediator mediator;
    readonly Shiny.Maui.Controls.IKeyboardShortcutService shortcuts;
    readonly ColumnSet columns;
    readonly QuitGuard quitGuard;
    readonly RemoteConnections connections;
    readonly FileEditors editors;
    // one conflict question at a time, whichever job asks
    readonly SemaphoreSlim conflictGate = new(1, 1);
    // files opened out of archives, saved back into them
    readonly ArchiveWriteBack writeBack = new();
    readonly FileColumns fileColumns;
    readonly FolderSetups folderSetups;
    readonly PanelClipboard clipboard;
    readonly IServiceProvider services;
    readonly ISystemFileOperations? systemOps;
    readonly IKeyModifiers? keyModifiers;
    readonly UpdateService updates;
    readonly ForgeAccounts forges;
    CancellationTokenSource? commandCts;
    bool initialized;

    public MainViewModel(
        VirtualFileSystem vfs,
        FileOperationService ops,
        AppSettings settings,
        IAppDialogs dialogs,
        INavigator navigator,
        IMediator mediator,
        Shiny.Maui.Controls.IKeyboardShortcutService shortcuts,
        ColumnSet columns,
        PaneToolbar toolbar,
        JobQueue jobs,
        QuitGuard quitGuard,
        RemoteConnections connections,
        FileEditors editors,
        PreviewPaneViewModel preview,
        FileColumns fileColumns,
        FolderSetups folderSetups,
        SharingService sharing,
        UpdateService updates,
        ForgeAccounts forges,
        PanelClipboard clipboard,
        IServiceProvider services,
        IKeyModifiers? keyModifiers = null,
        ISystemFileOperations? systemOps = null
    )
    {
        this.systemOps = systemOps;
        this.keyModifiers = keyModifiers;
        this.Sharing = sharing;
        this.updates = updates;
        this.forges = forges;
        this.clipboard = clipboard;
        this.services = services;
        this.fileColumns = fileColumns;
        this.folderSetups = folderSetups;
        this.connections = connections;
        this.editors = editors;
        this.shortcuts = shortcuts;
        this.columns = columns;
        this.Jobs = jobs;
        this.quitGuard = quitGuard;
        jobs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(JobQueue.IsBusy))
                this.OnPropertyChanged(nameof(this.IsOperationRunning));
        };
        jobs.Started += this.OnJobStarted;
#if DEBUG
        Current = this; // UI test hooks (Testing/UiTestHooks.cs) drive the live instance
#endif
        dialogs.DialogClosed += (_, _) => this.RequestCommandLineFocus();
        this.vfs = vfs;
        this.ops = ops;
        this.settings = settings;
        this.dialogs = dialogs;
        this.navigator = navigator;
        this.mediator = mediator;
        this.writeBack.Saved += (_, e) => MainThread.BeginInvokeOnMainThread(async () =>
        {
            // a server's folder (uploads), or an archive file (and the folder it's in)
            await this.dialogs.Toast(L.Main_ArchiveSavedFormat(Path.GetFileName(e.Key), VirtualFileSystem.GetName(e.ArchiveFile)), ToastKind.Success);
            await this.Changed(RemotePath.IsRemote(e.ArchiveFile) ? e.ArchiveFile : Path.GetDirectoryName(e.ArchiveFile));
        });
        this.writeBack.Failed += (_, e) => MainThread.BeginInvokeOnMainThread(async () =>
            await this.dialogs.Toast(L.Main_ArchiveSaveFailedFormat(Path.GetFileName(e.Key), VirtualFileSystem.GetName(e.ArchiveFile), e.Error?.Message ?? String.Empty), ToastKind.Error));

        // the ribbon's tab colours come from converters, which only run when RibbonTab changes - a theme switch while
        // running would leave light colours on a dark ribbon
        if (Application.Current is { } app)
            app.RequestedThemeChanged += (_, _) =>
            {
                this.OnPropertyChanged(nameof(this.RibbonTab));
                foreach (var tab in this.Left.Tabs.Concat(this.Right.Tabs))
                    tab.RefreshTheme();
            };

        this.Left = new PanelViewModel(PanelSide.Left, vfs, settings, columns, fileColumns, folderSetups, toolbar);
        this.Right = new PanelViewModel(PanelSide.Right, vfs, settings, columns, fileColumns, folderSetups, toolbar);
        foreach (var panel in new[] { this.Left, this.Right })
        {
            panel.FolderSetupRequested += async (_, _) =>
            {
                this.Activate(panel);
                await this.FolderSetupMenu(panel);
            };
            panel.GitBranchRequested += this.OnGitBranchRequested;
        }
        this.Left.PropertyChanged += this.OnPanelPropertyChanged;
        this.Right.PropertyChanged += this.OnPanelPropertyChanged;
        this.Left.TabsChanged += (_, _) => this.SaveState();
        this.Right.TabsChanged += (_, _) => this.SaveState();
        this.Left.ScrollRequested += this.OnPanelCursorMoved;
        this.Right.ScrollRequested += this.OnPanelCursorMoved;
        this.Preview = preview;
        this.Preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PreviewPaneViewModel.IsOpen))
                this.UpdatePreview();
        };
        this.StackPanels = settings.StackPanels;
        this.PanelSplit = settings.PanelSplit > 0 ? ClampSplit(settings.PanelSplit / 1000.0) : 0.5;
        this.RibbonTab = settings.RibbonTab is { Length: > 0 } ribbonTab ? ribbonTab : "files";

        // a connection added, removed, opened or closed - the drive bars show them
        connections.Changed += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
        {
            this.Left.RefreshDrives();
            this.Right.RefreshDrives();
        });

        // row colours come from converters - rebuild rows so they pick up the new palette
        if (Application.Current != null)
            Application.Current.RequestedThemeChanged += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
            {
                _ = this.Left.ActiveTab?.RefreshAsync();
                _ = this.Right.ActiveTab?.RefreshAsync();
            });
    }

#if DEBUG
    public static MainViewModel? Current { get; private set; }
#endif

    public PanelViewModel Left { get; }
    public PanelViewModel Right { get; }

    /// <summary>The preview panel (Ctrl+Q) - follows the active panel's cursor.</summary>
    public PreviewPaneViewModel Preview { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InactivePanel))]
    public partial PanelViewModel ActivePanel { get; set; } = null!;

    public PanelViewModel InactivePanel => this.ActivePanel == this.Left ? this.Right : this.Left;
    // the active tab while it shows files: the file commands (cursor, F-keys, marks) do nothing to a tab in a mode
    PanelTabViewModel? Tab => this.ActivePanel?.ActiveTab is { IsFilesMode: true } tab ? tab : null;

    // the active tab whatever it shows - its folder is still underneath a mode (tab commands, git)
    PanelTabViewModel? FolderTab => this.ActivePanel?.ActiveTab;

    /// <summary>The panel beside <paramref name="panel"/>.</summary>
    public PanelViewModel OtherPanel(PanelViewModel panel) => panel == this.Left ? this.Right : this.Left;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BackspaceCommand), nameof(SpaceCommand), nameof(HomeCommand), nameof(EndCommand), nameof(CursorLeftCommand), nameof(CursorRightCommand), nameof(DeleteKeyCommand), nameof(DeletePermanentlyKeyCommand))]
    public partial string CommandText { get; set; } = String.Empty;

    [ObservableProperty]
    public partial string CommandPrompt { get; set; } = String.Empty;

    /// <summary>True while the path box has focus - navigation keys then belong to it.</summary>
    [ObservableProperty]
    public partial bool IsPathEditing { get; set; }

    [ObservableProperty]
    public partial bool IsFilterEditing { get; set; }

    /// <summary>A text box in a panel mode (a comment, a search) has the keyboard - the panel keys leave it alone.</summary>
    [ObservableProperty]
    public partial bool IsModeEditing { get; set; }

    partial void OnIsModeEditingChanged(bool value) => this.RefreshKeyStates();

    /// <summary>A name being edited in place (F2, "Rename tab…") - Enter, Escape and the arrows belong to its editor.</summary>
    [ObservableProperty]
    public partial bool IsInlineEditing { get; set; }

    InlineEdit? inlineEdit;

    public void CancelInlineEdit() => this.inlineEdit?.Cancel();

    public void CommitInlineEdit(string text) => this.inlineEdit?.Commit(text);

    // edits the name in place when the panel can show an editor for it: the new name, null when cancelled or when
    // there's no editor (shown false - the caller asks with a prompt instead)
    async Task<(bool Shown, string? Text)> EditInline(PanelViewModel panel, InlineEdit edit)
    {
        this.inlineEdit?.Cancel();
        // a listing that was just reread may not have bound its rows to the new items yet - give it a moment
        for (var i = 0; i < 5 && !panel.BeginInlineEdit(edit); i++)
            await Task.Delay(60);
        if (!edit.IsShown)
            return (false, null);

        this.inlineEdit = edit;
        this.IsInlineEditing = true;
        var text = await edit.Result;
        if (this.inlineEdit == edit)
        {
            this.inlineEdit = null;
            this.IsInlineEditing = false;
            this.FocusCommandLineRequested?.Invoke(this, EventArgs.Empty);
        }
        return (true, text);
    }

    // --- background jobs ----------------------------------------------------------------------
    /// <summary>Copy/move/delete/pack/unpack run here - the panels stay usable meanwhile.</summary>
    public JobQueue Jobs { get; }

    /// <summary>Folders served over HTTP / WebDAV - the status bar chip and the Sharing window.</summary>
    public SharingService Sharing { get; }

    /// <summary>True until every job (and its refresh/toast) has finished.</summary>
    public bool IsOperationRunning => this.Jobs.IsBusy;

    /// <summary>The jobs pane above the command line (Primary+J).</summary>
    [ObservableProperty]
    public partial bool ShowJobs { get; set; }

    // --- command output -----------------------------------------------------------------------
    [ObservableProperty]
    public partial bool ShowOutput { get; set; }

    [ObservableProperty]
    public partial string CommandOutput { get; set; } = String.Empty;

    [ObservableProperty]
    public partial bool IsCommandRunning { get; set; }

    /// <summary>Selected tab of the AppKit ribbon bar (the Shiny Ribbon tracks its own).</summary>
    [ObservableProperty]
    public partial string RibbonTab { get; set; } = "files";

    [RelayCommand]
    void SelectRibbonTab(string key) => this.RibbonTab = key;

    partial void OnRibbonTabChanged(string value) => this.settings.RibbonTab = value;

    // --- ribbon toggles -------------------------------------------------------------------------
    // What the ribbon draws pressed, for the active panel. The Shiny ribbon's toggle buttons bind these two-way, so
    // each setter does what its command (keys, pane toolbar) does; the AppKit ribbon only reads them.

    public bool ShowTree
    {
        get => this.ActivePanel?.ShowTree == true;
        set => this.ActivePanel.ShowTree = value;
    }

    public bool ShowHidden
    {
        get => this.settings.ShowHidden;
        set
        {
            if (value != this.settings.ShowHidden)
                this.ToggleHiddenCommand.Execute(null);
        }
    }

    public bool IsBranchView
    {
        get => this.Tab?.IsBranchView == true;
        set
        {
            if (value != this.IsBranchView)
                this.BranchViewCommand.Execute(null);
        }
    }

    public bool ShowQuickFilter
    {
        get => this.ActivePanel?.ShowQuickFilter == true;
        set
        {
            if (value == this.ShowQuickFilter)
                return;

            if (value)
                this.QuickFilter();
            else
                this.CloseQuickFilter();
        }
    }

    public bool IsThumbnails
    {
        get => this.ActivePanel?.IsThumbnails == true;
        set
        {
            if (value != this.IsThumbnails)
                this.ThumbnailView();
        }
    }

    /// <summary>One of the two views rather than an on/off - pressing it while it's on leaves it on.</summary>
    public bool IsDetails
    {
        get => this.ActivePanel?.IsDetails == true;
        set
        {
            if (value)
                this.DetailsView();
            else
                MainThread.BeginInvokeOnMainThread(() => this.OnPropertyChanged(nameof(this.IsDetails)));
        }
    }

    partial void OnActivePanelChanged(PanelViewModel value)
    {
        this.OnRibbonStatesChanged();
        this.OnGitStateChanged();
    }

    /// <summary>
    /// The active panel is in a git work tree: the Git tab lights up and offers its commands. Outside one it offers
    /// only Clone and New Repository.
    /// </summary>
    public bool InGitRepo => this.ActivePanel?.HasGit == true;

    public bool NotInGitRepo => !this.InGitRepo;

    void OnGitStateChanged()
    {
        this.OnPropertyChanged(nameof(this.InGitRepo));
        this.OnPropertyChanged(nameof(this.NotInGitRepo));
    }

    void OnRibbonStatesChanged()
    {
        foreach (var name in new[] { nameof(this.ShowTree), nameof(this.IsBranchView), nameof(this.ShowQuickFilter), nameof(this.IsThumbnails), nameof(this.IsDetails) })
            this.OnPropertyChanged(name);
    }

    public int PanelFontSize => Math.Max(10, this.settings.PanelFontSize);

    /// <summary>The page hooks this to move keyboard focus into the command line.</summary>
    public event EventHandler? FocusCommandLineRequested;

    public void RequestCommandLineFocus() => this.FocusCommandLineRequested?.Invoke(this, EventArgs.Empty);

    partial void OnIsPathEditingChanged(bool value) => this.RefreshKeyStates();
    partial void OnIsFilterEditingChanged(bool value) => this.RefreshKeyStates();
    partial void OnIsInlineEditingChanged(bool value)
    {
        this.RefreshKeyStates();
        this.SelectAllCommand.NotifyCanExecuteChanged();
    }

    void RefreshKeyStates()
    {
        foreach (var cmd in new IRelayCommand[] { this.CursorLeftCommand, this.CursorRightCommand, this.CursorUpCommand, this.CursorDownCommand, this.MarkUpCommand, this.MarkDownCommand, this.PageUpCommand, this.PageDownCommand, this.HomeCommand, this.EndCommand, this.InsertCommand, this.SpaceCommand, this.BackspaceCommand, this.SwitchPanelCommand, this.EnterCommand, this.DeleteKeyCommand, this.DeletePermanentlyKeyCommand })
            cmd.NotifyCanExecuteChanged();
    }

    // ===========================================================================================
    // lifecycle
    // ===========================================================================================

    public async void OnAppearing()
    {
        if (this.initialized)
        {
            // back from the connection editor (say) - the modes in the panels see it as their page coming back
            foreach (var mode in this.OpenModes)
                mode.OnAppearing();

            // coming back from viewer/editor/search etc. Folders on disk are kept current by their watchers (and by
            // FileSystemChangedEvent from our own operations), so only archive listings - which nothing watches - are
            // reread. Rereading everything rebuilt both lists on every return and made "back" take seconds.
            var listingChanged = this.listingSettings != (this.settings.ShowHidden, this.settings.FriendlySizes, this.settings.MotionFileIcons);
            foreach (var tab in new[] { this.Left.ActiveTab, this.Right.ActiveTab })
            {
                if (listingChanged || tab is { IsArchive: true } || tab?.IsBranchView == true)
                    _ = tab?.RefreshAsync();
            }
            this.OnPropertyChanged(nameof(this.ShowHidden));
            // Settings may have turned tabs on or off
            await this.Left.RefreshShowTabsAsync();
            await this.Right.RefreshShowTabsAsync();
            this.FocusCommandLineRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        this.initialized = true;
        this.settings.EnsureDefaults();

        var home = DriveService.HomeFolder;
        await this.RestoreTabs(this.Left, AppSettings.SplitLines(this.settings.LeftTabs), this.settings.LeftActiveTab, home);
        await this.RestoreTabs(this.Right, AppSettings.SplitLines(this.settings.RightTabs), this.settings.RightActiveTab, DefaultRightPath(home));
        if (!this.settings.PlaceTabsSeeded)
        {
            await SeedPlaceTabs(this.Left);
            await SeedPlaceTabs(this.Right);
            this.settings.PlaceTabsSeeded = true;
        }
        this.Activate(this.settings.RightPanelActive ? this.Right : this.Left);
        this.SaveState();
        this.StartAutoFetch();
    }

    // settings that change what a listing shows (Settings page) - compared when coming back
    (bool, bool, bool) listingSettings;

    public void OnDisappearing()
    {
        this.listingSettings = (this.settings.ShowHidden, this.settings.FriendlySizes, this.settings.MotionFileIcons);
        foreach (var mode in this.OpenModes)
            mode.OnDisappearing();
    }

    IEnumerable<IPanelMode> OpenModes => this.Left.Tabs.Concat(this.Right.Tabs).Select(x => x.Mode).OfType<IPanelMode>().ToList();

    static bool IsMobile => OperatingSystem.IsIOS() || OperatingSystem.IsAndroid();

    static string DefaultRightPath(string home)
    {
        if (IsMobile)
            return home;

        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Directory.Exists(docs) && docs != home ? docs : home;
    }

    async Task RestoreTabs(PanelViewModel panel, IReadOnlyList<string> lines, int active, string fallback)
    {
        // iOS moves the app's container on every install and update, so a saved folder inside it is gone - and a
        // folder added with Add Folder may have been removed. Desktop keeps them (a volume may come back).
        if (IsMobile)
            lines = lines.Where(x => this.StillThere(TabState.Parse(x).Path)).ToList();
        if (lines.Count == 0)
            lines = [fallback];

        foreach (var state in lines.Select(TabState.Parse))
        {
            var tab = await panel.AddTabAsync(state.Path, activate: false, locked: state.Locked, loadInBackground: RemotePath.IsRemote(state.Path));
            tab.Alias = state.Alias;
            tab.ColorKey = state.Color;
            tab.IconKey = state.Icon;
            tab.RestoreSort(state.Sort, state.SortKey, state.Descending);
        }

        panel.ActiveTab = panel.Tabs[Math.Clamp(active, 0, panel.Tabs.Count - 1)];
    }

    // a server is checked when the tab opens; a folder in an archive is there while the archive is
    bool StillThere(string path)
    {
        try
        {
            // Resolve throws when there's neither a folder nor an archive on the way
            return this.vfs.Resolve(path).Kind != VfsKind.Local || Directory.Exists(path);
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    // the places used to be drive bar buttons: they come back as locked tabs, after whatever was open already
    static async Task SeedPlaceTabs(PanelViewModel panel)
    {
        var open = panel.Tabs.Select(x => x.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var place in DriveService.GetPlaces().Where(x => !open.Contains(VirtualFileSystem.Normalize(x.RootPath))))
            await panel.AddTabAsync(place.RootPath, activate: false, locked: true);
    }

    // a locked tab is saved at its own folder, even if it wandered while tabs were off
    string TabLine(PanelTabViewModel tab)
        => new TabState(this.SavedPath(tab.LockedPath ?? tab.Path), tab.IsLocked, tab.Alias, tab.ColorKey, tab.IconKey, tab.OwnSort.Sort, tab.OwnSort.Descending, tab.OwnSort.Key).Format();

    // a commit opened as a folder, and a search's results, last only while the app runs: the tab comes back at the
    // repository's folder, or home
    string SavedPath(string path)
    {
        if (GitRevisions.IsRevisionPath(path))
            return GitRevisions.Find(this.vfs.Remote, path)?.Root ?? DriveService.HomeFolder;
        if (path.StartsWith("found://", StringComparison.OrdinalIgnoreCase))
            return DriveService.HomeFolder;
        return path;
    }

    void OnPanelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PanelViewModel.Path) or nameof(PanelViewModel.ActiveTab))
        {
            this.UpdatePrompt();
            this.SaveState();
        }
        // a new folder or tab drops branch view; the rest are the panel's own toggles
        if (sender == this.ActivePanel && e.PropertyName is nameof(PanelViewModel.Path) or nameof(PanelViewModel.ActiveTab) or nameof(PanelViewModel.ShowTree) or nameof(PanelViewModel.ShowQuickFilter) or nameof(PanelViewModel.ViewMode))
            this.OnRibbonStatesChanged();
        if (sender == this.ActivePanel && e.PropertyName == nameof(PanelViewModel.HasGit))
            this.OnGitStateChanged();
    }

    void UpdatePrompt() => this.CommandPrompt = (this.ActivePanel?.Path ?? String.Empty) + (OperatingSystem.IsWindows() ? ">" : " $");

    public void SaveState()
    {
        if (!this.initialized || this.ActivePanel == null)
            return;

        this.settings.LeftTabs = AppSettings.JoinLines(this.Left.Tabs.Select(TabLine));
        this.settings.RightTabs = AppSettings.JoinLines(this.Right.Tabs.Select(TabLine));
        this.settings.LeftActiveTab = this.Left.ActiveTab == null ? 0 : this.Left.Tabs.IndexOf(this.Left.ActiveTab);
        this.settings.RightActiveTab = this.Right.ActiveTab == null ? 0 : this.Right.Tabs.IndexOf(this.Right.ActiveTab);
        this.settings.RightPanelActive = this.ActivePanel == this.Right;
    }

    public void Activate(PanelViewModel panel)
    {
        if (this.ActivePanel == panel)
            return;

        if (this.ActivePanel != null)
            this.ActivePanel.IsActive = false;

        this.ActivePanel = panel;
        panel.IsActive = true;

        this.UpdatePreview();

        this.UpdatePrompt();
        this.SaveState();
    }

    void OnPanelCursorMoved(object? sender, int index)
    {
        if (sender == this.ActivePanel)
            this.UpdatePreview();
    }

    void UpdatePreview()
    {
        if (this.Preview.IsOpen && this.ActivePanel is { } active)
            _ = this.Preview.ShowAsync(active.ActiveTab?.CursorItem?.Entry);
    }

    // Mediator events --------------------------------------------------------------------------

    public Task Handle(FileSystemChangedEvent @event, IMediatorContext context, CancellationToken ct)
        => MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var dirs = @event.Directories.Select(VirtualFileSystem.Normalize).ToHashSet();
            foreach (var tab in this.Left.Tabs.Concat(this.Right.Tabs))
            {
                if (dirs.Contains(tab.Path) || dirs.Any(d => tab.Path.StartsWith(d + (RemotePath.IsRemote(d) ? '/' : Path.DirectorySeparatorChar))) || tab.IsArchive)
                    await tab.RefreshAsync();
            }
            this.Left.RefreshDrives();
            this.Right.RefreshDrives();
        });

    public Task Handle(GoToPathEvent @event, IMediatorContext context, CancellationToken ct)
        => MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var panel = @event.OtherPanel ? this.InactivePanel : this.ActivePanel;
            await panel.NavigateAsync(@event.Directory, @event.FocusName);
        });

    Task Changed(params string?[] dirs)
        => this.mediator.Publish(new FileSystemChangedEvent(dirs.Where(x => !String.IsNullOrEmpty(x)).Select(x => x!).Distinct().ToList()));

    // ===========================================================================================
    // keyboard navigation (CanExecute == false hands the key back to the focused text box)
    // ===========================================================================================

    bool CanNavigate() => !this.IsPathEditing && !this.IsInlineEditing && !this.IsModeEditing && !this.ShowPalette;
    bool CommandLineEmpty() => !this.IsPathEditing && !this.IsFilterEditing && !this.IsInlineEditing && !this.IsModeEditing && !this.ShowPalette && String.IsNullOrEmpty(this.CommandText);
    // Up / Down / Enter: the palette's while it's open
    bool CanNavigateOrPalette() => this.ShowPalette || this.CanNavigate();

    // thumbnail view is a grid: Up/Down step a whole row, Left/Right one tile
    int RowStep => this.ActivePanel is { IsThumbnails: true } p ? Math.Max(1, p.ThumbnailSpan) : 1;

    [RelayCommand(CanExecute = nameof(CanNavigateOrPalette))]
    void CursorUp()
    {
        if (this.ShowPalette)
            this.MovePalette(-1);
        else
            this.Tab?.MoveCursor(-this.RowStep);
    }

    [RelayCommand(CanExecute = nameof(CanNavigateOrPalette))]
    void CursorDown()
    {
        if (this.ShowPalette)
            this.MovePalette(1);
        else
            this.Tab?.MoveCursor(this.RowStep);
    }

    // only claimed in thumbnail view with an empty command line - otherwise the caret keeps them
    bool CanMoveSideways() => this.CommandLineEmpty() && this.ActivePanel is { IsThumbnails: true };

    [RelayCommand(CanExecute = nameof(CanMoveSideways))]
    void CursorLeft() => this.Tab?.MoveCursor(-1);

    [RelayCommand(CanExecute = nameof(CanMoveSideways))]
    void CursorRight() => this.Tab?.MoveCursor(1);

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    void MarkUp() => this.Tab?.MoveCursor(-1, mark: true);

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    void MarkDown() => this.Tab?.MoveCursor(1, mark: true);

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    void PageUp() => this.Tab?.MoveCursor(-20);

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    void PageDown() => this.Tab?.MoveCursor(20);

    [RelayCommand(CanExecute = nameof(CommandLineEmpty))]
    void Home() => this.Tab?.SetCursor(0);

    [RelayCommand(CanExecute = nameof(CommandLineEmpty))]
    void End() => this.Tab?.SetCursor(Int32.MaxValue);

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    void Insert() => this.Tab?.MoveCursor(1, mark: true);

    [RelayCommand(CanExecute = nameof(CommandLineEmpty))]
    async Task Space()
    {
        var tab = this.Tab;
        if (tab?.CursorItem is not { } item || item.Entry.IsParentLink)
            return;

        tab.ToggleMark(item);
        if (item is { IsDirectory: true, IsMarked: true, CalculatedSize: null })
        {
            item.CalculatedSize = await this.FolderSize(item.Entry);
            tab.UpdateStatus();
        }
    }

    /// <summary>
    /// The marked folders' sizes, or the folder under the cursor, or (on a file or "..") every folder in the list - TC's
    /// Alt+Shift+Enter. Unlike Space, the marks stay as they are.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanNavigate))]
    async Task CalculateFolderSizes()
    {
        var tab = this.Tab;
        if (tab == null)
            return;

        var folders = tab.MarkedItems.Where(x => x.IsDirectory).ToList();
        if (folders.Count == 0 && tab.CursorItem is { IsDirectory: true, Entry.IsParentLink: false } cursor)
            folders = [cursor];
        if (folders.Count == 0)
            folders = tab.Items.Where(x => x.IsDirectory && !x.Entry.IsParentLink).ToList();

        foreach (var folder in folders)
        {
            folder.CalculatedSize = await this.FolderSize(folder.Entry);
            tab.UpdateStatus();
        }
    }

    Task<long> FolderSize(FileEntry entry) => entry.IsRemote
        ? this.vfs.CalculateRemoteFolderSizeAsync(entry.FullPath)
        : entry.IsInArchive
            ? this.vfs.CalculateArchiveFolderSizeAsync(entry.FullPath)
            : FileOperationService.CalculateSizeAsync(entry.FullPath);

    [RelayCommand(CanExecute = nameof(CommandLineEmpty))]
    Task Backspace() => this.FolderTab?.GoUpAsync() ?? Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    void SwitchPanel()
    {
        this.Activate(this.InactivePanel);
        this.FocusCommandLineRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    void Escape()
    {
        if (this.ShowPalette)
        {
            this.ShowPalette = false;
        }
        else if (this.inlineEdit is { } edit)
        {
            edit.Cancel();
        }
        else if (this.ActivePanel.ShowQuickFilter)
        {
            this.CloseQuickFilter();
        }
        else if (!String.IsNullOrEmpty(this.CommandText))
        {
            this.CommandText = String.Empty;
        }
        else if (this.FolderTab?.LeaveMode() == true)
        {
            // Esc leaves a mode for the folder under it
            this.RequestCommandLineFocus();
        }
        else if (this.ShowOutput)
        {
            this.ShowOutput = false;
        }
        else if (this.ShowJobs)
        {
            // jobs keep running - Esc only hides the pane; each job has its own Stop
            this.ShowJobs = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanNavigateOrPalette))]
    async Task Enter()
    {
        if (this.ShowPalette)
        {
            await this.RunPaletteItem(null);
            return;
        }
        if (!String.IsNullOrWhiteSpace(this.CommandText))
        {
            await this.RunCommandLine();
            return;
        }
        if (this.IsFilterEditing)
            this.CloseQuickFilter(keepFilter: true);

        await this.OpenItem(this.Tab?.CursorItem);
    }

    public async Task OpenItem(FileItemViewModel? item)
    {
        var tab = this.Tab;
        if (item == null || tab == null)
            return;

        try
        {
            if (item.Entry.IsParentLink)
            {
                await tab.GoUpAsync();
            }
            // an archive on a server opens like any other file (downloaded) - browsing into it needs it on disk; a .docx
            // or .xlsx is a zip but opens in its app (Primary+PageDown goes inside)
            else if (item.IsDirectory || CanBrowse(item.Entry) && !ArchiveFormats.IsDocument(item.Entry.Name))
            {
                await tab.NavigateAsync(item.Entry.FullPath);
            }
            else
            {
                var path = await this.LocalCopy(item.Entry);
                if (!await ShellLauncher.TryOpenWithDefaultAppAsync(path))
                    await this.OpenWithChosenApp(path);
            }
        }
        catch (Exception ex)
        {
            await this.dialogs.Alert(L.Main_CannotOpen, ex.Message);
        }
    }

    static bool CanBrowse(FileEntry entry) => entry.IsArchive && !entry.IsInArchive && !entry.IsRemote;

    /// <summary>Whether opening the item goes into it (a folder, the parent link, an archive) rather than opening a file.</summary>
    public static bool OpensAsFolder(FileItemViewModel item)
        => item.Entry.IsParentLink || item.IsDirectory || CanBrowse(item.Entry) && !ArchiveFormats.IsDocument(item.Entry.Name);

    /// <summary>
    /// Where Copy / Move go: (title, suggested target, verb) to the target typed or picked, null to cancel. Unset, a
    /// prompt asks for the path (the desktop's F5 / F6); the mobile head picks from its tabs and places instead.
    /// </summary>
    public Func<string, string, string, Task<string?>>? TargetPicker { get; set; }

    /// <summary>Primary+PageDown (TC's Ctrl+PgDn): into the archive under the cursor - for a .docx or .xlsx, which Enter opens in its app.</summary>
    [RelayCommand]
    async Task OpenAsArchive()
    {
        if (this.Tab is { CursorItem.Entry: { } entry } tab && CanBrowse(entry))
            await tab.NavigateAsync(entry.FullPath);
    }

    // nothing is registered for the file's type - ask which app to use
    async Task OpenWithChosenApp(string path)
    {
        var app = await AppChooser.ChooseAsync(this.dialogs, Path.GetFileName(path));
        if (app != null)
            ShellLauncher.OpenWith(app, path);
    }

    public void ClickItem(PanelViewModel panel, FileItemViewModel item, bool doubleTap)
    {
        this.Activate(panel);
        var tab = panel.ActiveTab;
        if (tab == null)
            return;

        if (doubleTap)
        {
            tab.SetCursor(item);
            _ = this.OpenItem(item);
        }
        else
        {
            // Finder / Explorer: a click selects that row alone, Shift+click a range from the last click, Primary+click
            // (⌘ / Ctrl) adds or removes one row
            var modifiers = this.keyModifiers?.Current ?? ModifierKeys.None;
            if (modifiers.HasFlag(ModifierKeys.Shift))
                tab.SelectRange(item, modifiers.HasFlag(ModifierKeys.Primary));
            else if (modifiers.HasFlag(ModifierKeys.Primary))
                tab.ToggleSelect(item);
            else
                tab.SelectOnly(item);
        }
        this.RequestCommandLineFocus();
    }

    public void RightClickItem(PanelViewModel panel, FileItemViewModel item)
    {
        // TC's "right button selects" mode - the most useful on desktops without Insert keys (Mac)
        this.Activate(panel);
        panel.ActiveTab?.SetCursor(item);
        panel.ActiveTab?.ToggleMark(item);
    }

    // ===========================================================================================
    // tabs, panels & navigation
    // ===========================================================================================

    [RelayCommand]
    async Task NewTab()
    {
        if (this.settings.HideTabs)
            return;

        var item = this.Tab?.CursorItem;
        var path = item is { IsDirectory: true, Entry.IsParentLink: false } ? item.Entry.FullPath : this.ActivePanel.Path;
        await this.ActivePanel.AddTabAsync(path);
    }

    [RelayCommand]
    async Task CloseTab()
    {
        if (this.settings.HideTabs)
            return;

        if (this.FolderTab is { IsFirst: true })
            await this.dialogs.Toast(L.Tab_FirstCantClose);
        else if (this.FolderTab is { IsLocked: true })
            await this.dialogs.Toast(L.Tab_UnlockToClose);
        else
            this.ActivePanel.CloseTab(null);
    }

    /// <summary>"Rename tab…" in a tab's menu: empty goes back to the folder's own name, cancel leaves it be.</summary>
    public async Task RenameTab(PanelViewModel panel, PanelTabViewModel tab)
    {
        // in place on the tab where it can be; left as it was, nothing changes
        var (shown, alias) = await this.EditInline(panel, new InlineEdit(tab, tab.Title, tab.Title.Length));
        if (shown && alias?.Trim() == tab.Title)
            return;

        if (!shown)
            alias = await this.dialogs.Prompt(L.Tab_Rename, L.Tab_RenameMessage, tab.Alias, placeholder: tab.Path);
        if (alias != null)
            panel.EditTab(tab, x => x.Alias = String.IsNullOrWhiteSpace(alias) ? null : alias.Trim());
    }

    [RelayCommand]
    void NextTab()
    {
        if (!this.settings.HideTabs)
            this.ActivePanel.NextTab(1);
    }

    [RelayCommand]
    void PreviousTab()
    {
        if (!this.settings.HideTabs)
            this.ActivePanel.NextTab(-1);
    }

    [RelayCommand]
    async Task SwapPanels()
    {
        var left = this.Left.Path;
        var right = this.Right.Path;
        await this.Left.NavigateAsync(right);
        await this.Right.NavigateAsync(left);
    }

    [RelayCommand]
    Task TargetEqualsSource() => this.InactivePanel.NavigateAsync(this.ActivePanel.Path);

    [RelayCommand]
    Task OpenInOtherPanel()
    {
        var item = this.Tab?.CursorItem;
        var path = item is { IsDirectory: true } ? item.Entry.FullPath : this.ActivePanel.Path;
        return this.InactivePanel.NavigateAsync(path);
    }

    [RelayCommand]
    Task Refresh()
    {
        this.Left.RefreshDrives();
        this.Right.RefreshDrives();
        if (this.FolderTab?.Mode is { } mode)
            return mode.ReloadAsync();
        return this.Tab?.RefreshAsync() ?? Task.CompletedTask;
    }

    [RelayCommand]
    async Task ToggleHidden()
    {
        this.settings.ShowHidden = !this.settings.ShowHidden;
        this.OnPropertyChanged(nameof(this.ShowHidden));
        await (this.Left.ActiveTab?.RefreshAsync() ?? Task.CompletedTask);
        await (this.Right.ActiveTab?.RefreshAsync() ?? Task.CompletedTask);
        await this.dialogs.Toast(this.settings.ShowHidden ? L.Main_ShowingHidden : L.Main_HidingHidden);
    }

    [RelayCommand]
    async Task BranchView()
    {
        if (this.Tab is not { } tab)
            return;

        if (tab.IsRemote && !tab.IsBranchView)
        {
            // the ribbon's toggle already shows it pressed - put it back up
            MainThread.BeginInvokeOnMainThread(() => this.OnPropertyChanged(nameof(this.IsBranchView)));
            await this.dialogs.Toast(L.Remote_NoBranchView, ToastKind.Warning);
            return;
        }

        tab.IsBranchView = !tab.IsBranchView;
        this.OnPropertyChanged(nameof(this.IsBranchView));
        await tab.RefreshAsync();
    }

    /// <summary>Each panel has its own folder tree; Primary+F8 toggles the active one's.</summary>
    [RelayCommand]
    void ToggleTree() => this.ActivePanel.ShowTree = !this.ActivePanel.ShowTree;

    /// <summary>Panels top/bottom instead of left/right - the page re-arranges its grid when this flips.</summary>
    [ObservableProperty]
    public partial bool StackPanels { get; set; }

    partial void OnStackPanelsChanged(bool value) => this.settings.StackPanels = value;

    [RelayCommand]
    void TogglePanelLayout() => this.StackPanels = !this.StackPanels;

    /// <summary>Neither panel gets less than this share of the two, however far the splitter is dragged.</summary>
    public const double MinPanelShare = 0.2;
    public const double MaxPanelShare = 1 - MinPanelShare;

    /// <summary>...nor fewer pixels than this, while the window has room for it.</summary>
    public const double MinPanelSize = 280;

    public static double ClampSplit(double share) => Math.Clamp(share, MinPanelShare, MaxPanelShare);

    /// <summary>
    /// The left (or top, when stacked) panel's share of the two - dragged with the splitter between them, half each
    /// again with a double-click on it. Saved when a drag ends (<see cref="SavePanelSplit"/>), not on every step.
    /// </summary>
    [ObservableProperty]
    public partial double PanelSplit { get; set; }

    public void SavePanelSplit() => this.settings.PanelSplit = (int)Math.Round(this.PanelSplit * 1000);

    [RelayCommand]
    void EqualPanels()
    {
        this.PanelSplit = 0.5;
        this.SavePanelSplit();
    }

    [RelayCommand]
    void ThumbnailView()
    {
        this.ActivePanel.ViewMode = this.ActivePanel.IsThumbnails ? PanelViewMode.Details : PanelViewMode.Thumbnails;
        this.CursorLeftCommand.NotifyCanExecuteChanged();
        this.CursorRightCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    void DetailsView()
    {
        this.ActivePanel.ViewMode = PanelViewMode.Details;
        this.CursorLeftCommand.NotifyCanExecuteChanged();
        this.CursorRightCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Ctrl+Q - opens or closes the preview panel.</summary>
    [RelayCommand]
    void QuickView() => this.Preview.IsOpen = !this.Preview.IsOpen;

    /// <summary>The Columns screen: which detail columns show and in what order - every folder's, or this folder's setup.</summary>
    [RelayCommand]
    Task ChooseColumns() => this.navigator.NavigateTo<ColumnsViewModel>(vm => vm.Setup = this.Tab?.Setup);

    /// <summary>
    /// Primary+Shift+V, or the badge on a panel's path row: remember this folder's columns, sort and view mode - for
    /// it alone or with its subfolders - or forget them, back to the global settings.
    /// </summary>
    [RelayCommand]
    Task SetUpFolder() => this.FolderSetupMenu(this.ActivePanel);

    async Task FolderSetupMenu(PanelViewModel panel)
    {
        if (panel.ActiveTab is not { } tab)
            return;

        var setup = tab.Setup;
        var name = VirtualFileSystem.GetName(tab.Path);
        var own = setup != null && FolderSetup.SameFolder(setup.Path, tab.Path);
        var options = setup == null
            ? new List<string> { L.FolderSetup_RememberHere, L.FolderSetup_RememberWithSubfolders }
            : own
                ? [setup.IncludeSubfolders ? L.FolderSetup_ThisFolderOnly : L.FolderSetup_AlsoSubfolders, L.FolderSetup_Forget]
                : [L.FolderSetup_RememberHere, L.FolderSetup_ForgetInheritedFormat(VirtualFileSystem.GetName(setup.Path))];
        var title = setup == null
            ? L.FolderSetup_TitleFormat(name)
            : own ? L.FolderSetup_TitleOwnFormat(name) : L.FolderSetup_TitleInheritedFormat(VirtualFileSystem.GetName(setup.Path));

        var choice = await this.dialogs.Choose(title, options, L.Common_Cancel);
        var index = choice == null ? -1 : options.IndexOf(choice);
        this.RequestCommandLineFocus();
        if (index < 0)
            return;

        if (setup == null)
            this.folderSetups.Save(Capture(panel, tab, index == 1));
        else if (own && index == 0)
            this.folderSetups.Save(setup with { IncludeSubfolders = !setup.IncludeSubfolders });
        else if (own || index == 1)
            this.folderSetups.Remove(setup);
        else
            // a subfolder of a setup gets its own, starting from what it shows now
            this.folderSetups.Save(setup with { Path = tab.Path, IncludeSubfolders = false });
    }

    // what the folder shows now - the global columns, the tab's sort, the panel's view mode
    static FolderSetup Capture(PanelViewModel panel, PanelTabViewModel tab, bool subfolders) => new()
    {
        Path = tab.Path,
        IncludeSubfolders = subfolders,
        Columns = Enum.GetValues<PanelColumn>().Where(panel.Columns.IsOn).Select(x => x.ToString()).ToList(),
        Sort = tab.SortColumn,
        SortKey = tab.SortKey,
        Descending = tab.SortDescending,
        ViewMode = panel.ViewMode.ToString()
    };

    [RelayCommand]
    void QuickFilter()
    {
        this.ActivePanel.ShowQuickFilter = true;
        this.IsFilterEditing = true;
    }

    public void CloseQuickFilter(bool keepFilter = false)
    {
        this.ActivePanel.ShowQuickFilter = keepFilter && !String.IsNullOrEmpty(this.Tab?.QuickFilter);
        this.IsFilterEditing = false;
        if (!keepFilter && this.Tab != null)
            this.Tab.QuickFilter = String.Empty;
        this.FocusCommandLineRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    Task DriveMenuLeft() => this.DriveMenu(this.Left);

    [RelayCommand]
    Task DriveMenuRight() => this.DriveMenu(this.Right);

    async Task DriveMenu(PanelViewModel panel)
    {
        panel.RefreshDrives();
        var options = panel.Drives.Select(d => d.Kind == DriveKind.Remote
            ? $"{d.Name}   {d.Label}"
            : $"{d.Name}   {d.Label}   ({L.Main_DriveFreeFormat(SizeFormatter.Friendly(d.FreeSpace))})").ToList();
        var choice = await this.dialogs.Choose(panel.Side == PanelSide.Left ? L.Main_DriveMenuLeft : L.Main_DriveMenuRight, options);
        var index = choice == null ? -1 : options.IndexOf(choice);
        if (index >= 0)
        {
            this.Activate(panel);
            await panel.NavigateAsync(panel.Drives[index].Target);
        }
    }

    [RelayCommand]
    async Task Hotlist()
    {
        var add = "➕ " + L.Main_HotlistAdd;
        var remove = "➖ " + L.Main_HotlistRemove;
        var list = AppSettings.SplitLines(this.settings.Hotlist).ToList();
        var options = list.Concat([add]).Concat(list.Count > 0 ? [remove] : Array.Empty<string>()).ToList();

        var choice = await this.dialogs.Choose(L.Main_Hotlist, options);
        if (choice == null)
            return;

        if (choice == add)
        {
            if (!list.Contains(this.ActivePanel.Path))
                list.Add(this.ActivePanel.Path);
            this.settings.Hotlist = AppSettings.JoinLines(list);
            await this.dialogs.Toast(L.Main_HotlistAddedFormat(this.ActivePanel.Path), ToastKind.Success);
        }
        else if (choice == remove)
        {
            var doomed = await this.dialogs.Choose(L.Main_HotlistRemoveTitle, list, destructive: null);
            if (doomed != null)
            {
                list.Remove(doomed);
                this.settings.Hotlist = AppSettings.JoinLines(list);
            }
        }
        else
        {
            await this.ActivePanel.NavigateAsync(choice);
        }
    }

    [RelayCommand]
    Task GoBack() => this.FolderTab?.GoBackAsync() ?? Task.CompletedTask;

    [RelayCommand]
    Task GoForward() => this.Tab?.GoForwardAsync() ?? Task.CompletedTask;

    [RelayCommand]
    Task GoRoot() => this.Tab?.GoRootAsync() ?? Task.CompletedTask;

    [RelayCommand]
    Task GoParent() => this.FolderTab?.GoUpAsync() ?? Task.CompletedTask;

    [RelayCommand]
    Task GoHome() => this.ActivePanel.NavigateAsync(DriveService.HomeFolder);

    // ===========================================================================================
    // marking
    // ===========================================================================================

    // while a name is edited in place, Primary+A selects its text
    [RelayCommand(CanExecute = nameof(NotInlineEditing))]
    void SelectAll() => this.Tab?.MarkAll(true);

    bool NotInlineEditing() => !this.IsInlineEditing;

    [RelayCommand]
    void DeselectAll() => this.Tab?.MarkAll(false);

    [RelayCommand]
    void InvertSelection() => this.Tab?.InvertMarks();

    [RelayCommand]
    void SelectSameExtension() => this.Tab?.MarkSameExtension();

    [RelayCommand]
    async Task SelectGroup()
    {
        var mask = await this.dialogs.Prompt(L.Main_SelectFiles, L.Main_SelectMask, "*.*");
        if (!String.IsNullOrWhiteSpace(mask))
            this.Tab?.MarkByMask(mask, true);
    }

    [RelayCommand]
    async Task DeselectGroup()
    {
        var mask = await this.dialogs.Prompt(L.Main_UnselectFiles, L.Main_UnselectMask, "*.*");
        if (!String.IsNullOrWhiteSpace(mask))
            this.Tab?.MarkByMask(mask, false);
    }

    // ===========================================================================================
    // command line
    // ===========================================================================================

    [RelayCommand]
    void CopyNameToCommandLine()
    {
        if (this.Tab?.CursorItem is { Entry.IsParentLink: false } item)
            this.AppendToCommandLine(Quote(item.Entry.Name));
    }

    [RelayCommand]
    void CopyPathToCommandLine()
    {
        if (this.Tab?.CursorItem is { Entry.IsParentLink: false } item)
            this.AppendToCommandLine(Quote(item.Entry.FullPath));
    }

    void AppendToCommandLine(string text)
    {
        this.CommandText = String.IsNullOrEmpty(this.CommandText) ? text : this.CommandText.TrimEnd() + " " + text;
        this.FocusCommandLineRequested?.Invoke(this, EventArgs.Empty);
    }

    static string Quote(string value) => value.Contains(' ') ? $"\"{value}\"" : value;

    [RelayCommand]
    async Task CopyPathsToClipboard()
    {
        var paths = this.Tab?.SelectedEntries.Select(x => x.FullPath).ToList() ?? [];
        if (paths.Count == 0)
            return;

        await Clipboard.Default.SetTextAsync(String.Join(Environment.NewLine, paths));
        await this.dialogs.Toast(L.Main_CopiedPathsFormat(paths.Count), ToastKind.Success);
    }

    async Task RunCommandLine()
    {
        var text = this.CommandText.Trim();
        this.CommandText = String.Empty;
        var tab = this.Tab;
        if (tab == null)
            return;

        // "cd" is handled by us, like TC
        if (text == "cd" || text.StartsWith("cd ", StringComparison.Ordinal))
        {
            var arg = text.Length > 2 ? text[3..].Trim().Trim('"') : "~";
            var target = arg switch
            {
                "~" or "" => DriveService.HomeFolder,
                "-" => tab.CanGoBack ? null : tab.Path,
                _ => Path.IsPathRooted(arg) || arg.StartsWith('~') ? arg : Path.Combine(tab.Path, arg)
            };
            if (target == null)
                await tab.GoBackAsync();
            else
                await tab.NavigateAsync(target);
            return;
        }

        if (tab.IsArchive)
        {
            await this.dialogs.Toast(L.Main_NoCommandsInArchive, ToastKind.Warning);
            return;
        }

        this.commandCts?.Cancel();
        var cts = this.commandCts = new CancellationTokenSource();
        var output = new StringBuilder();
        output.AppendLine($"{this.CommandPrompt} {text}");
        this.CommandOutput = output.ToString();
        this.ShowOutput = true;
        this.IsCommandRunning = true;

        var lastFlush = Environment.TickCount64;
        try
        {
            var result = await ShellLauncher.RunAsync(text, tab.Path, line =>
            {
                lock (output)
                    output.AppendLine(line);

                if (Environment.TickCount64 - lastFlush > 150)
                {
                    lastFlush = Environment.TickCount64;
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        lock (output)
                            this.CommandOutput = output.ToString();
                    });
                }
            }, cts.Token);

            lock (output)
                output.AppendLine($"[exit {result.ExitCode} in {result.Duration.TotalSeconds:0.00}s]");
        }
        catch (OperationCanceledException)
        {
            output.AppendLine(L.Main_ConsoleCancelled);
        }
        catch (Exception ex)
        {
            output.AppendLine($"[error] {ex.Message}");
        }
        finally
        {
            this.IsCommandRunning = false;
            lock (output)
                this.CommandOutput = output.ToString();
            await tab.RefreshAsync();
        }
    }

    [RelayCommand]
    void CancelCommand() => this.commandCts?.Cancel();

    [RelayCommand]
    void CloseOutput() => this.ShowOutput = false;

    [RelayCommand]
    void OpenTerminal() => ShellLauncher.OpenTerminal(this.vfs.Resolve(this.ActivePanel.Path) is { IsArchive: false, IsRemote: false } l ? l.Path : DriveService.HomeFolder);

    [RelayCommand]
    void RevealInFileManager()
    {
        if (this.Tab?.CursorItem is not { Entry.IsParentLink: false } item)
            return;

        if (item.Entry.IsRemote)
        {
            _ = this.dialogs.Toast(L.Remote_NoFileManager, ToastKind.Warning);
            return;
        }

        // inside an archive, the archive itself is what the file manager can show
        var path = item.Entry.IsInArchive ? this.vfs.Resolve(Path.GetDirectoryName(item.Entry.FullPath)!).ArchiveFile! : item.Entry.FullPath;
        ShellLauncher.RevealInFileManager(path);
    }

    // ===========================================================================================
    // F-key operations
    // ===========================================================================================

    [RelayCommand]
    async Task View()
    {
        if (this.Tab?.CursorItem is not { } item || item.Entry.IsParentLink)
            return;

        if (item.IsDirectory)
        {
            // TC: F3 on a folder shows its size
            item.CalculatedSize = await this.FolderSize(item.Entry);
            this.Tab.UpdateStatus();
            return;
        }
        await this.navigator.NavigateTo<ViewerViewModel>(vm => vm.FilePath = item.Entry.FullPath);
    }

    [RelayCommand]
    async Task Edit()
    {
        if (this.Tab?.CursorItem is not { IsDirectory: false } item || item.Entry.IsParentLink)
            return;

        await this.EditFile(item.Entry);
    }

    async Task EditFile(FileEntry entry)
    {
        try
        {
            if (entry.IsInArchive && !ArchiveFormats.IsWritable(this.vfs.Resolve(Path.GetDirectoryName(entry.FullPath)!).ArchiveFile!))
            {
                await this.dialogs.Alert(L.Main_ReadOnly, L.Main_ReadOnlyArchive);
                return;
            }

            // inside an archive this edits a copy, and each save goes back in
            var path = await this.LocalCopy(entry);
            // the editor for the file's type (Services/Editors) - the text editor when there's none
            await this.editors.Open(path);
        }
        catch (Exception ex)
        {
            await this.dialogs.Alert(L.Cmd_Edit, ex.Message);
        }
    }

    /// <summary>
    /// A path another program (or the editor) can open: the file itself on disk; from an archive a temporary copy,
    /// whose saves are written back into a writable archive.
    /// </summary>
    async Task<string> LocalCopy(FileEntry entry)
    {
        var path = await this.vfs.MaterializeAsync(entry.FullPath);
        if (entry.IsRemote)
        {
            // a download - each save goes back up to the server
            var remotePath = entry.FullPath;
            this.writeBack.Watch(path, VirtualFileSystem.GetDirectory(remotePath)!, entry.Name, copy =>
            {
                var (fs, inner) = this.vfs.Remote.Get(remotePath);
                using var stream = File.OpenRead(copy);
                fs.WriteAsync(inner, stream, stream.Length, File.GetLastWriteTime(copy)).GetAwaiter().GetResult();
            });
        }
        else if (entry.IsInArchive)
        {
            var loc = this.vfs.Resolve(Path.GetDirectoryName(entry.FullPath)!);
            var key = loc.InnerPath.Length == 0 ? entry.Name : loc.InnerPath + "/" + entry.Name;
            this.writeBack.Watch(path, loc.ArchiveFile!, key, entry.UnixMode);
        }
        return path;
    }

    [RelayCommand]
    async Task NewFile()
    {
        var tab = this.Tab;
        if (tab == null)
            return;

        var name = await this.dialogs.Prompt(L.Main_NewFile, L.Main_NewFileMessage, "new.txt");
        if (String.IsNullOrWhiteSpace(name))
            return;

        await this.Try(L.Main_NewFile, async () =>
        {
            await this.ops.CreateFileAsync(tab.Path, name);
            await tab.LoadAsync(name);
            if (tab.CursorItem is { } item)
                await this.EditFile(item.Entry);
        });
    }

    [RelayCommand]
    async Task MakeDirectory()
    {
        var tab = this.Tab;
        if (tab == null)
            return;

        var suggestion = tab.CursorItem is { IsDirectory: true, Entry.IsParentLink: false } c ? c.Entry.Name : String.Empty;
        var name = await this.dialogs.Prompt(L.Main_NewFolder, L.Main_NewFolderMessage, suggestion);
        if (String.IsNullOrWhiteSpace(name))
            return;

        await this.Try(L.Main_NewFolder, async () =>
        {
            await this.ops.CreateDirectoryAsync(tab.Path, name);
            await tab.LoadAsync(name.Replace('\\', '/').Split('/')[0]);
            await this.Changed(tab.Path);
        });
    }

    [RelayCommand]
    async Task Rename()
    {
        var tab = this.Tab;
        if (tab?.CursorItem is not { Entry.IsParentLink: false } item || this.IsInlineEditing)
            return;

        // in place on the row or tile, the name selected without its extension (a folder's whole name), like Finder
        var current = item.Entry.Name;
        var stem = item.IsDirectory || Path.GetFileNameWithoutExtension(current) is not { Length: > 0 } s ? current.Length : s.Length;
        var (shown, name) = await this.EditInline(this.ActivePanel, new InlineEdit(item, current, stem));
        if (!shown)
            name = await this.dialogs.Prompt(L.Cmd_Rename, L.Main_RenameMessageFormat(current), current);
        if (String.IsNullOrWhiteSpace(name) || name == current)
            return;

        await this.Try(L.Cmd_Rename, async () =>
        {
            await this.ops.RenameAsync(item.Entry, name);
            await tab.LoadAsync(name);
            await this.Changed(tab.Path);
        });
    }

    // F5 in a mode whose picks become files when saved (a file as it was in a commit): saved into the other panel
    [RelayCommand]
    async Task Copy()
    {
        if (this.FolderTab?.Mode is IPanelModeExport export && await export.ExportAsync())
            return;
        await this.Transfer(false);
    }

    [RelayCommand]
    Task Move() => this.Transfer(true);

    async Task Transfer(bool move)
    {
        var tab = this.FolderTab;
        var sources = await this.SelectedSourcesAsync();
        if (tab == null || sources.Count == 0)
            return;

        var verb = move ? L.Cmd_Move : L.Cmd_Copy;
        var what = What(sources);
        var title = move ? L.Op_MoveTitleFormat(what) : L.Op_CopyTitleFormat(what);
        var defaultTarget = this.InactivePanel.Path + Path.DirectorySeparatorChar;
        if (sources.Count == 1 && move && this.InactivePanel.Path == tab.Path)
            defaultTarget = sources[0].Name; // F6 with both panels on the same folder == rename

        var input = this.TargetPicker != null
            ? await this.TargetPicker(title, defaultTarget, verb)
            : await this.dialogs.Prompt(title, move ? L.Op_MoveTo : L.Op_CopyTo, defaultTarget, verb);
        if (String.IsNullOrWhiteSpace(input))
            return;

        OperationTarget target;
        try
        {
            target = this.ops.ResolveTarget(input, tab.Path, sources.Count);
        }
        catch (Exception ex)
        {
            await this.dialogs.Alert(verb, ex.Message);
            return;
        }

        this.StartTransfer(title, move, sources, target, [tab.Path, .. Folders(sources), target.Directory]);
        tab.MarkAll(false);
    }

    /// <summary>
    /// What F5, F6 and Primary+C act on: the active tab's marked files (or the one under the cursor) - or, in a mode,
    /// what's picked there (a pull request's changed file), looked up as the files they are.
    /// </summary>
    async Task<IReadOnlyList<FileEntry>> SelectedSourcesAsync()
    {
        if (this.FolderTab?.Mode is not { } mode)
            return this.Tab?.SelectedEntries ?? [];

        var paths = mode.SelectedPaths;
        if (paths.Count == 0)
            return [];
        try
        {
            return await this.vfs.GetEntriesAsync(paths);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or RemoteAuthenticationException)
        {
            await this.dialogs.Alert(L.Cmd_Copy, ex.Message);
            return [];
        }
    }

    // the folders a set of files is in - to refresh once they've moved
    static IEnumerable<string?> Folders(IReadOnlyList<FileEntry> entries) => entries.Select(x => VirtualFileSystem.GetDirectory(x.FullPath)).Distinct();

    /// <summary>
    /// Copy / move as a job here, or handed to Finder / Explorer when Settings says so and the system can do it: files on
    /// this machine going into an existing folder under their own names. <paramref name="changed"/> are the folders to
    /// refresh once it's over.
    /// </summary>
    void StartTransfer(string title, bool move, IReadOnlyList<FileEntry> sources, OperationTarget target, string?[] changed)
    {
        if (this.CanHandToSystem(sources, target))
        {
            _ = this.SystemTransfer(title, move, sources, target.Directory, changed);
            return;
        }

        var destination = new JobDestination(target.Directory, sources.Count == 1 ? target.RenameTo ?? sources[0].Name : null);
        this.RunOperation(title, move ? FileOperationKind.Move : FileOperationKind.Copy, destination, async (progress, ct) =>
        {
            var result = move
                ? await this.ops.MoveAsync(sources, target, this.ResolveConflict, progress, ct)
                : await this.ops.CopyAsync(sources, target, this.ResolveConflict, progress, ct);
            await this.Changed(changed);
            return result;
        });
    }

    bool CanHandToSystem(IReadOnlyList<FileEntry> sources, OperationTarget target)
    {
        if (this.systemOps == null || !this.settings.SystemFileOperations)
            return false;

        // a new name (F6 rename, copy as) and a target folder still to be made are ours - the system copies into a folder
        // as things are. An archive (a .zip, or a folder in one) isn't a directory on disk, so it stays here too.
        var renamed = target.RenameTo != null && (sources.Count != 1 || target.RenameTo != sources[0].Name);
        return !renamed
            && !RemotePath.IsRemote(target.Directory)
            && Directory.Exists(target.Directory)
            && sources.All(x => !x.IsParentLink && !x.IsInArchive && !x.IsRemote);
    }

    // not a job: the system shows its own progress, and quitting doesn't stop it - so nothing for the quit guard to hold
    async Task SystemTransfer(string title, bool move, IReadOnlyList<FileEntry> sources, string targetDir, string?[] changed)
    {
        string message;
        var kind = ToastKind.Success;
        try
        {
            var result = await this.systemOps!.TransferAsync(sources.Select(x => x.FullPath).ToList(), targetDir, move, this.ResolveConflict);
            if (result.HasErrors)
            {
                message = L.Job_FailedFormat(title, result.Errors[0]);
                kind = ToastKind.Error;
            }
            else
            {
                message = result.Skipped > 0 ? L.Job_DoneSkippedFormat(title, result.Processed, result.Skipped) : L.Job_DoneFormat(title, result.Processed);
            }
        }
        catch (OperationCanceledException)
        {
            message = L.Job_StoppedFormat(title);
            kind = ToastKind.Warning;
        }
        catch (Exception ex)
        {
            message = L.Job_FailedFormat(title, ex.Message);
            kind = ToastKind.Error;
        }

        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            await this.Changed(changed);
            await this.RefreshPanels();
            await this.dialogs.Toast(message, kind);
        });
    }

    /// <summary>Both panels' folders read again - under any mode a tab shows.</summary>
    public Task RefreshFoldersAsync() => this.RefreshPanels();

    async Task RefreshPanels()
    {
        await (this.Left.ActiveTab?.RefreshAsync() ?? Task.CompletedTask);
        await (this.Right.ActiveTab?.RefreshAsync() ?? Task.CompletedTask);
    }

    // Primary+C puts the marked files (or the one under the cursor) on the clipboard - wherever they are: on disk they
    // go on the system clipboard for Finder, Explorer or the desktop too, anywhere else (an archive, a server, a
    // repository) the paths are kept here and pasted into any panel. With text in the command line the key stays
    // with it (copying selected text).
    bool CanCopyFilesToClipboard() => this.CommandLineEmpty();

    [RelayCommand(CanExecute = nameof(CanCopyFilesToClipboard))]
    Task CopyFilesToClipboard() => this.PutFilesOnClipboard(false);

    // Primary+X: the same, cut - pasting into a panel here moves them (Explorer and Linux file managers move them too;
    // Finder has no cut, so it pastes a copy)
    bool CanCutFilesToClipboard() => this.CommandLineEmpty();

    [RelayCommand(CanExecute = nameof(CanCutFilesToClipboard))]
    Task CutFilesToClipboard() => this.PutFilesOnClipboard(true);

    async Task PutFilesOnClipboard(bool cut)
    {
        var entries = await this.SelectedSourcesAsync();
        if (entries.Count == 0)
            return;

        await this.Try(cut ? L.Cmd_Move : L.Cmd_Copy, async () =>
        {
            await this.clipboard.SetAsync(entries.Select(x => x.FullPath).ToList(), cut);
            // only files on disk reach Finder and Explorer; the rest paste into the panels
            var onDisk = entries.All(x => !x.IsRemote && !x.IsInArchive);
            var message = (cut, onDisk) switch
            {
                (true, true) => L.Main_CutFilesFormat(What(entries)),
                (false, true) => L.Main_CopiedFilesFormat(What(entries)),
                (true, false) => L.Main_CutForPanelsFormat(What(entries)),
                _ => L.Main_CopiedForPanelsFormat(What(entries))
            };
            await this.dialogs.Toast(message, ToastKind.Success);
        });
    }

    // Primary+V with files on the clipboard - copied here (from any panel) or in Finder or Explorer - copies them into
    // the active panel; with text there instead, or the command line in use, the key stays with the command line
    bool CanPasteFiles() => this.CommandLineEmpty() && this.clipboard.HasFiles;

    [RelayCommand(CanExecute = nameof(CanPasteFiles))]
    async Task PasteFiles()
    {
        var tab = this.Tab;
        if (tab == null)
            return;

        var clip = await this.clipboard.GetAsync();
        if (clip.Paths.Count == 0)
        {
            // what was copied here has since been replaced by text from another app: that's what's pasted
            if (await this.clipboard.GetTextAsync() is { Length: > 0 } text)
            {
                this.AppendToCommandLine(text);
                this.RequestCommandLineFocus();
            }
            return;
        }

        IReadOnlyList<FileEntry> sources;
        try
        {
            sources = await this.vfs.GetEntriesAsync(clip.Paths);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or RemoteAuthenticationException or OperationCanceledException)
        {
            await this.dialogs.Alert(L.Key_PasteFiles, ex.Message);
            return;
        }
        if (sources.Count == 0)
        {
            await this.dialogs.Toast(L.Main_PasteNothing, ToastKind.Warning);
            return;
        }

        if (!clip.Cut)
        {
            this.StartTransfer(L.Op_CopyTitleFormat(What(sources)), false, sources, new OperationTarget(tab.Path), [tab.Path]);
            return;
        }

        // cut files move, and leave the clipboard - pasting them again would find nothing where they were
        this.StartTransfer(L.Op_MoveTitleFormat(What(sources)), true, sources, new OperationTarget(tab.Path), [.. Folders(sources), tab.Path]);
        this.clipboard.Clear();
    }

    /// <summary>
    /// Files dropped on a folder - dragged from a panel (from anywhere it can be: a server, an archive) or from another
    /// app - copied or moved there as a job, the same as F5 / F6 without the prompt.
    /// </summary>
    public bool DropFiles(IReadOnlyList<string> paths, string targetDir, bool move)
    {
        if (paths.Count == 0)
            return false;

        _ = this.DropFilesAsync(paths, targetDir, move);
        return true;
    }

    async Task DropFilesAsync(IReadOnlyList<string> paths, string targetDir, bool move)
    {
        IReadOnlyList<FileEntry> sources;
        try
        {
            sources = await this.vfs.GetEntriesAsync(paths);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or RemoteAuthenticationException or OperationCanceledException)
        {
            await this.dialogs.Alert(move ? L.Cmd_Move : L.Cmd_Copy, ex.Message);
            return;
        }
        if (sources.Count == 0)
            return;

        var what = What(sources);
        var title = move ? L.Op_MoveTitleFormat(what) : L.Op_CopyTitleFormat(what);
        this.StartTransfer(title, move, sources, new OperationTarget(targetDir), [.. Folders(sources), targetDir]);
    }

    /// <summary>
    /// A file or folder dragged out of a panel that isn't on disk (on a server, in an archive) was dropped in Finder:
    /// it's written to <paramref name="targetPath"/> - a job, so it shows in the jobs pane - and this finishes when
    /// it's there. Called off the UI thread.
    /// </summary>
    public async Task ExportAsync(string path, string targetPath)
    {
        var entry = await this.vfs.GetEntryAsync(path) ?? throw new FileNotFoundException(path);
        var dir = Path.GetDirectoryName(targetPath) ?? throw new IOException($"'{targetPath}' has no folder");
        var name = Path.GetFileName(targetPath);
        var done = new TaskCompletionSource<OperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var title = L.Op_CopyTitleFormat(What([entry]));
        await MainThread.InvokeOnMainThreadAsync(() =>
            this.RunOperation(title, FileOperationKind.Copy, new JobDestination(dir, name), async (progress, ct) =>
            {
                try
                {
                    // Finder chose the name (and made it unique) - whatever's there is ours to replace
                    var result = await this.ops.CopyAsync([entry], new OperationTarget(dir, name), static (_, _) => Task.FromResult(ConflictAction.OverwriteAll), progress, ct);
                    done.TrySetResult(result);
                    return result;
                }
                catch (Exception ex)
                {
                    done.TrySetException(ex);
                    throw;
                }
            }, () => done.TrySetCanceled()));

        var outcome = await done.Task;
        if (outcome.Errors.Count > 0)
            throw new IOException(outcome.Errors[0]);
    }

    /// <summary>Files we dragged out were dropped elsewhere (Finder moves them itself) - the folders they came from changed.</summary>
    public void DraggedOut(IReadOnlyList<string> paths) => _ = this.Changed(paths.Select(Path.GetDirectoryName).ToArray());

    /// <summary>"'a.txt'" for one item, "3 items" for more - what a title or question is about.</summary>
    static string What(IReadOnlyList<FileEntry> items) => items.Count == 1 ? L.Op_QuotedFormat(items[0].Name) : L.Op_ItemsFormat(items.Count);

    async Task<ConflictAction> ResolveConflict(FileConflict conflict, CancellationToken ct)
    {
        string[] options = [L.Conflict_Overwrite, L.Conflict_OverwriteAll, L.Conflict_OverwriteAllOlder, L.Conflict_Skip, L.Conflict_SkipAll, L.Conflict_KeepBoth];
        var msg = L.Conflict_MessageFormat(
            Path.GetFileName(conflict.TargetPath),
            SizeFormatter.Exact(conflict.SourceSize), conflict.SourceModified.ToString("g"),
            SizeFormatter.Exact(conflict.TargetSize), conflict.TargetModified.ToString("g"));

        // jobs run side by side - their questions take turns
        await this.conflictGate.WaitAsync(ct);
        string? choice;
        try
        {
            choice = await MainThread.InvokeOnMainThreadAsync(() => this.dialogs.Choose(msg, options, L.Common_Cancel));
        }
        finally
        {
            this.conflictGate.Release();
        }
        return Array.IndexOf(options, choice) switch
        {
            0 => ConflictAction.Overwrite,
            1 => ConflictAction.OverwriteAll,
            2 => ConflictAction.OverwriteAllOlder,
            3 => ConflictAction.Skip,
            4 => ConflictAction.SkipAll,
            5 => ConflictAction.KeepBoth,
            _ => ConflictAction.Cancel
        };
    }

    [RelayCommand]
    Task Delete() => this.DeleteItems(this.settings.UseTrash);

    [RelayCommand]
    Task DeletePermanently() => this.DeleteItems(false);

    // ⌘⌫ / ⌥⌘⌫ like Finder: a Mac keyboard has no F8 without fn and its ⌫ is Backspace (parent folder). While the
    // command line has text the keys stay with it (Ctrl+Backspace deletes a word on Windows/Linux).
    [RelayCommand(CanExecute = nameof(CommandLineEmpty))]
    Task DeleteKey() => this.Delete();

    [RelayCommand(CanExecute = nameof(CommandLineEmpty))]
    Task DeletePermanentlyKey() => this.DeletePermanently();

    async Task DeleteItems(bool trash)
    {
        var tab = this.Tab;
        var items = tab?.SelectedEntries ?? [];
        if (tab == null || items.Count == 0)
            return;

        // servers, archives and a platform without one (Android) have no trash - asked as a permanent delete
        trash = trash && !tab.IsArchive && !tab.IsRemote && this.ops.CanTrash;
        var what = What(items);
        if (this.settings.ConfirmDelete || !trash)
        {
            var ok = await this.dialogs.Confirm(
                trash ? L.Delete_TrashTitle : L.Delete_PermanentTitle,
                trash ? L.Delete_TrashMessageFormat(what) : L.Delete_PermanentMessageFormat(what),
                trash ? L.Delete_TrashButton : L.Common_Delete);
            if (!ok)
                return;
        }

        var index = tab.CursorIndex;
        var path = tab.Path;
        this.RunOperation(L.Op_DeleteTitleFormat(what), FileOperationKind.Delete, null, async (progress, ct) =>
        {
            var result = await this.ops.DeleteAsync(items, trash, progress, ct);
            await this.Changed(path);
            return result;
        }, () =>
        {
            // the cursor stays at the same row - unless you've gone elsewhere meanwhile
            if (tab.Path == path)
                tab.SetCursor(index);
        });
        tab.MarkAll(false);
    }

    [RelayCommand]
    async Task Pack()
    {
        var tab = this.Tab;
        var sources = tab?.SelectedEntries ?? [];
        if (tab == null || sources.Count == 0)
            return;

        var name = sources.Count == 1 ? sources[0].NameWithoutExtension : new DirectoryInfo(tab.Path).Name;
        var input = await this.dialogs.Prompt(L.Pack_Title, L.Pack_MessageFormat(sources.Count, String.Join(", ", ArchiveFormats.PackExtensions)), Path.Combine(this.InactivePanel.Path, name + ".zip"), L.Cmd_Pack);
        if (String.IsNullOrWhiteSpace(input))
            return;

        var archive = VirtualFileSystem.Normalize(input);
        var what = What(sources);
        var destination = new JobDestination(Path.GetDirectoryName(archive) ?? archive, Path.GetFileName(archive));
        this.RunOperation(L.Op_PackTitleFormat(what, Path.GetFileName(archive)), FileOperationKind.Pack, destination, async (progress, ct) =>
        {
            var result = await this.ops.PackAsync(sources, input, this.ResolveConflict, progress, ct);
            await this.Changed(Path.GetDirectoryName(archive));
            return result;
        });
        tab.MarkAll(false);
    }

    [RelayCommand]
    async Task Unpack()
    {
        var tab = this.Tab;
        var archives = tab?.SelectedEntries.Where(x => x.IsArchive).ToList() ?? [];
        if (tab == null)
            return;

        if (archives.Count == 0)
        {
            await this.dialogs.Toast(L.Unpack_SelectArchives, ToastKind.Warning);
            return;
        }

        var target = await this.dialogs.Prompt(L.Cmd_Unpack, L.Unpack_MessageFormat(archives.Count), this.InactivePanel.Path, L.Cmd_Unpack);
        if (String.IsNullOrWhiteSpace(target))
            return;

        var what = archives.Count == 1 ? L.Op_QuotedFormat(archives[0].Name) : L.Op_ArchivesFormat(archives.Count);
        this.RunOperation(L.Op_UnpackTitleFormat(what), FileOperationKind.Extract, new JobDestination(VirtualFileSystem.Normalize(target)), async (progress, ct) =>
        {
            var result = await this.ops.ExtractAsync(archives, VirtualFileSystem.Normalize(target), this.settings.ExtractToFolderPerArchive, this.ResolveConflict, progress, ct);
            await this.Changed(target);
            return result;
        });
        tab.MarkAll(false);
    }

    // ===========================================================================================
    // sharing: the OS share sheet, serving a folder, the Sharing window
    // ===========================================================================================

    /// <summary>
    /// The marked files (or the one under the cursor) to the operating system's share sheet. Files on this machine go as
    /// they are; a folder is zipped first and a file in an archive or on a server copied out first, as a background job.
    /// </summary>
    [RelayCommand]
    async Task Share()
    {
        var tab = this.Tab;
        var sources = tab?.SelectedEntries ?? [];
        if (tab == null || sources.Count == 0)
            return;

        if (!FileShareSheet.IsSupported)
        {
            await this.dialogs.Toast(L.Share_NotSupported, ToastKind.Warning);
            return;
        }

        var title = sources.Count == 1 ? sources[0].Name : L.Op_ItemsFormat(sources.Count);
        if (sources.All(FileShareSheet.IsPlainFile))
        {
            await this.ShareSheet(sources.Select(x => x.FullPath).ToList(), title);
            return;
        }

        this.RunOperation(L.Share_PreparingFormat(What(sources)), FileOperationKind.Pack, null, async (progress, ct) =>
        {
            var temp = FileShareSheet.NewTempFolder();
            var files = new List<string>();
            var result = OperationResult.Empty;
            foreach (var entry in sources)
            {
                ct.ThrowIfCancellationRequested();
                if (FileShareSheet.IsPlainFile(entry))
                {
                    files.Add(entry.FullPath);
                }
                else if (entry.IsDirectory)
                {
                    var zip = Path.Combine(temp, entry.Name + ".zip");
                    result = await this.ops.PackAsync([entry], zip, null, progress, ct);
                    files.Add(zip);
                }
                else
                {
                    result = await this.ops.CopyAsync([entry], new OperationTarget(temp), null, progress, ct);
                    files.Add(Path.Combine(temp, entry.Name));
                }
            }

            var ready = files.Where(File.Exists).ToList();
            if (ready.Count > 0)
                await this.ShareSheet(ready, title);
            return result;
        });
    }

    async Task ShareSheet(IReadOnlyList<string> files, string title)
    {
        try
        {
            await FileShareSheet.ShareAsync(files, title);
        }
        catch (Exception ex)
        {
            await MainThread.InvokeOnMainThreadAsync(() => this.dialogs.Toast(L.Share_FailedFormat(ex.Message), ToastKind.Error));
        }
    }

    /// <summary>
    /// Serves the folder under the cursor (or the panel's folder) over HTTP and WebDAV: the Sharing window opens with the
    /// Serve Folder form filled in.
    /// </summary>
    [RelayCommand]
    async Task ServeFolder()
    {
        var item = this.Tab?.CursorItem;
        var path = item is { IsDirectory: true, Entry.IsParentLink: false } ? item.Entry.FullPath : this.ActivePanel.Path;
        var location = this.vfs.Resolve(path);
        if (location is not { IsArchive: false, IsRemote: false } || !Directory.Exists(location.Path))
        {
            await this.dialogs.Toast(L.Sharing_OnlyLocal, ToastKind.Warning);
            return;
        }
        (Application.Current as App)?.ShowSharing(location.Path);
    }

    /// <summary>The Sharing window - what is shared, who is connected, what is moving.</summary>
    [RelayCommand]
    void ToggleSharing() => (Application.Current as App)?.ShowSharing(null);

    /// <summary>Hands the work to the background job queue and returns straight away.</summary>
    void RunOperation(
        string title,
        FileOperationKind kind,
        JobDestination? destination,
        Func<IProgress<OperationProgress>, CancellationToken, Task<OperationResult>> work,
        Action? finished = null
    )
        => this.Jobs.Start(title, kind, destination, work, async job =>
        {
            finished?.Invoke();
            await this.RefreshPanels();

            switch (job.State)
            {
                case JobState.Completed:
                    var done = job.Result is { Skipped: > 0 } r
                        ? L.Job_DoneSkippedFormat(title, r.Processed, r.Skipped)
                        : L.Job_DoneFormat(title, job.Result?.Processed ?? 0);
                    await this.dialogs.Toast(done, ToastKind.Success);
                    break;

                case JobState.CompletedWithErrors:
                    this.ShowJobs = true;
                    await this.dialogs.Toast(L.Job_FinishedWithErrorsFormat(title, job.Errors.Count), ToastKind.Warning);
                    break;

                case JobState.Failed:
                    this.ShowJobs = true;
                    await this.dialogs.Toast(L.Job_FailedFormat(title, job.Errors.FirstOrDefault() ?? String.Empty), ToastKind.Error);
                    break;

                case JobState.Cancelled:
                    await this.dialogs.Toast(L.Job_StoppedFormat(title), ToastKind.Warning);
                    break;
            }
        });

    // bumped whenever the pane shows/hides - the auto-open never overrides you having shown or hidden it meanwhile
    int jobsPaneToggles;

    partial void OnShowJobsChanged(bool value) => this.jobsPaneToggles++;

    // a quick job is over before the pane would be any use - only one still going after a moment opens it
    async void OnJobStarted(object? sender, JobViewModel job)
    {
        var toggles = this.jobsPaneToggles;
        await Task.Delay(700);
        if (job.IsRunning && toggles == this.jobsPaneToggles)
            this.ShowJobs = true;
    }

    [RelayCommand]
    void ToggleJobs() => this.ShowJobs = !this.ShowJobs;

    [RelayCommand]
    void StopJob(JobViewModel? job) => job?.Stop();

    [RelayCommand]
    void DismissJob(JobViewModel? job)
    {
        if (job != null)
            this.Jobs.Remove(job);
    }

    [RelayCommand]
    void ClearCompletedJobs() => this.Jobs.ClearFinished();

    [RelayCommand]
    Task ShowJobErrors(JobViewModel? job)
    {
        if (job is not { HasErrors: true })
            return Task.CompletedTask;

        var errors = String.Join("\n", job.Errors.Take(15));
        if (job.Errors.Count > 15)
            errors += "\n" + L.Job_AndMoreFormat(job.Errors.Count - 15);
        return this.dialogs.Alert(job.State == JobState.Failed ? L.Job_FailedTitleFormat(job.Title) : L.Job_ErrorsTitleFormat(job.Title), errors);
    }

    /// <summary>
    /// Shows where a finished job put things, cursor on the item. A panel already showing that folder takes it;
    /// otherwise the other panel goes there, so the folder you copied from stays open beside it.
    /// </summary>
    [RelayCommand]
    async Task GoToJob(JobViewModel? job)
    {
        if (job is not { CanGoTo: true, Destination: { } dest })
            return;

        var dir = VirtualFileSystem.Normalize(dest.Directory);
        var panel = this.ActivePanel.Path == dir ? this.ActivePanel : this.InactivePanel;
        this.Activate(panel);
        await panel.NavigateAsync(dir, dest.FocusName);
        this.RequestCommandLineFocus();
    }

    async Task Try(string title, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            await this.dialogs.Alert(title, ex.Message);
        }
    }

    // ===========================================================================================
    // tools
    // ===========================================================================================

    [RelayCommand]
    Task Find() => this.navigator.NavigateTo<SearchViewModel>(vm => vm.StartPath = this.vfs.Resolve(this.ActivePanel.Path) is { IsArchive: false, IsRemote: false } l ? l.Path : DriveService.HomeFolder);

    [RelayCommand]
    async Task MultiRename()
    {
        var items = this.Tab?.SelectedEntries.ToList() ?? [];
        if (items.Count == 0)
        {
            await this.dialogs.Toast(L.Main_SelectToRename, ToastKind.Warning);
            return;
        }
        await this.navigator.NavigateTo<MultiRenameViewModel>(vm => vm.Items = items);
    }

    [RelayCommand]
    Task Synchronize() => this.navigator.NavigateTo<CompareViewModel>(vm =>
    {
        vm.LeftPath = this.Left.Path;
        vm.RightPath = this.Right.Path;
    });

    [RelayCommand]
    async Task CompareFiles()
    {
        // two marked files in one panel, or the cursor file in each panel
        var marked = this.Tab?.MarkedItems.Where(x => !x.IsDirectory).ToList() ?? [];
        FileEntry? a, b;
        if (marked.Count == 2)
        {
            (a, b) = (marked[0].Entry, marked[1].Entry);
        }
        else
        {
            a = this.Left.ActiveTab?.CursorItem?.Entry;
            b = this.Right.ActiveTab?.CursorItem?.Entry;
        }

        if (a is not { IsDirectory: false } || b is not { IsDirectory: false })
        {
            await this.dialogs.Toast(L.Main_CompareNeedsTwo, ToastKind.Warning);
            return;
        }

        var la = await this.vfs.MaterializeAsync(a.FullPath);
        var lb = await this.vfs.MaterializeAsync(b.FullPath);
        var equal = await ShinyCommander.Core.Compare.DirectoryComparer.ContentEqualAsync(la, lb, CancellationToken.None);
        await this.dialogs.Alert(L.Main_CompareByContent, equal
            ? L.Compare_IdenticalFormat(a.Name, b.Name)
            : L.Compare_DifferentFormat(a.Name, SizeFormatter.Exact(a.Size), b.Name, SizeFormatter.Exact(b.Size)));
    }

    [RelayCommand]
    Task Settings() => this.navigator.NavigateTo<SettingsViewModel>();

    /// <summary>
    /// Asks GitHub now: a newer release opens its window, otherwise a toast says it's up to date or couldn't be
    /// reached. Off where there's nothing to check with (phones and tablets, which their stores update).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    async Task CheckForUpdates()
    {
        var result = await this.updates.CheckByHandAsync();
        if (result == UpdateCheck.UpToDate)
            await this.dialogs.Toast(L.Settings_UpToDate, ToastKind.Success);
        else if (result == UpdateCheck.Unreachable)
            await this.dialogs.Toast(L.Settings_UpdateUnreachable, ToastKind.Warning);
    }

    bool CanCheckForUpdates() => this.updates.IsSupported;

    /// <summary>⌘K / Ctrl+K - saved servers and storage accounts, and the file servers on the network.</summary>
    [RelayCommand]
    Task Connections()
    {
        if (this.LeftMode<ConnectionsViewModel>())
            return Task.CompletedTask;
#if MOBILE
        return this.navigator.NavigateTo<ConnectionsViewModel>();
#else
        this.ShowMode<ConnectionsViewModel>(static _ => { });
        return Task.CompletedTask;
#endif
    }

    [RelayCommand]
    Task CustomizeToolbar() => this.navigator.NavigateTo<CustomizeToolbarViewModel>();

    /// <summary>A pane toolbar button: the pane it sits in becomes the active one, then the command runs there.</summary>
    public void RunToolbarCommand(PanelViewModel panel, string key)
    {
        this.Activate(panel);
        if (CommandCatalog.Resolve(this, key) is { } command && command.CanExecute(null))
            command.Execute(null);
    }

    /// <summary>
    /// The help table spells out keys the Mac glyphs make cryptic (⇞ ⇟ ↖ ↘ have no glyph in the mono font and render
    /// as specks) - modifier glyphs stay, as they read well and match the menus.
    /// </summary>
    static string ReadableKeys(string formatted)
    {
        var sb = new StringBuilder();
        foreach (var ch in formatted)
        {
            var word = ch switch
            {
                '⇞' => "PgUp",
                '⇟' => "PgDn",
                '↖' => "Home",
                '↘' => "End",
                '↩' => "Return",
                '⌫' => "Delete",
                '⌦' => "Fwd Delete",
                '⇥' => "Tab",
                '⎋' => "Esc",
                '␣' => "Space",
                _ => null
            };
            if (word == null)
            {
                sb.Append(ch);
                continue;
            }
            if (sb.Length > 0 && sb[^1] != ' ')
                sb.Append(' ');
            sb.Append(word);
        }
        return sb.ToString();
    }

    [RelayCommand]
    Task Help()
    {
        // snapshot what is live on this page *before* navigating - the help page silences these
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine(L.Help_Intro);
        sb.AppendLine();

        var active = this.shortcuts.GetActiveShortcuts()
            .Where(x => !x.IsShadowed && !String.IsNullOrEmpty(x.Binding.Description))
            .GroupBy(x => x.Binding.Category ?? L.Help_General);

        foreach (var group in active)
        {
            sb.AppendLine($"## **{group.Key}**");
            sb.AppendLine();
            sb.AppendLine($"| {L.Help_Keys} | {L.Help_Action} |");
            sb.AppendLine("|---|---|");
            foreach (var s in group)
                sb.AppendLine($"| `{ReadableKeys(this.shortcuts.Format(s.Binding.Gesture))}` | {s.Binding.Description} |");
            sb.AppendLine();
        }

        sb.AppendLine($"## **{L.Help_CommandLine}**");
        sb.AppendLine();
        sb.AppendLine("* " + L.Help_Cd);
        sb.AppendLine("* " + L.Help_Shell);
        sb.AppendLine();
        sb.AppendLine($"## **{L.Help_Archives}**");
        sb.AppendLine();
        sb.AppendLine(L.Help_ArchivesText);

        var markdown = sb.ToString();
        return this.navigator.NavigateTo<HelpViewModel>(vm => vm.Markdown = markdown);
    }

    [RelayCommand]
    async Task Exit()
    {
        if (await this.quitGuard.ConfirmAsync())
            Application.Current?.Quit();
    }

    // ===========================================================================================
    // Git and code hosting: commit, pull, push, fetch, switch branch and see changes for the work tree the active panel
    // is in; clone into a panel; and the way to the forge (GitHub, GitLab, Gitea, Azure DevOps) - its review page, or
    // the website for what's under the cursor.
    // (Kept in this file: Shiny.Maui.Shell generates routes once per partial declaration of a [ShellMap] class.)
    // ===========================================================================================

    /// <summary>The active panel's work tree, or null (told to the user) when it isn't in one or there's no git.</summary>
    async Task<string?> RequireRepo()
    {
        if (!GitCli.IsAvailable)
        {
            await this.dialogs.Toast(L.Git_NotInstalled, ToastKind.Warning);
            return null;
        }

        var root = this.FolderTab?.Git?.Root ?? (this.FolderTab is { IsRemote: false, IsArchive: false } tab ? GitRepository.FindRoot(tab.Path) : null);
        if (root == null)
            await this.dialogs.Toast(L.Git_NotARepo, ToastKind.Warning);
        return root;
    }

    /// <summary>Makes the active panel's folder a new git repository (git init) - a local folder not already in one.</summary>
    [RelayCommand]
    async Task GitInit()
    {
        if (!GitCli.IsAvailable)
        {
            await this.dialogs.Toast(L.Git_NotInstalled, ToastKind.Warning);
            return;
        }
        if (this.FolderTab is not { IsRemote: false, IsArchive: false } tab || !Directory.Exists(tab.Path))
        {
            await this.dialogs.Toast(L.Git_InitLocalOnly, ToastKind.Warning);
            return;
        }
        if (GitRepository.FindRoot(tab.Path) != null)
        {
            await this.dialogs.Toast(L.Git_AlreadyARepo, ToastKind.Warning);
            return;
        }

        var folder = tab.Path;
        var done = await this.TryGit(async () => { await GitRepository.InitAsync(folder); return true; });
        if (!done)
            return;

        await this.RefreshPanels();
        await this.dialogs.Toast(L.Git_InitDoneFormat(System.IO.Path.GetFileName(folder.TrimEnd(System.IO.Path.DirectorySeparatorChar))), ToastKind.Success);
    }

    /// <summary>A long git command in the jobs pane: its progress lines feed the job, the panels reread afterwards.</summary>
    /// <remarks><paramref name="failed"/> looks at a job that failed first - true when it dealt with it (conflicts to resolve).</remarks>
    void RunGit(string title, JobDestination? destination, Func<Action<string>, CancellationToken, Task> work, Func<Task>? done = null, Func<Task<bool>>? failed = null)
        => this.Jobs.Start(title, FileOperationKind.Git, destination, async (progress, ct) =>
        {
            void Report(string line)
            {
                var fraction = GitCli.ProgressFraction(line) ?? 0;
                progress.Report(new OperationProgress(FileOperationKind.Git, line, 0, 0, (int)(fraction * 100), 100));
            }

            await work(Report, ct);
            return new OperationResult(1, 0, []);
        }, job => this.GitFinished(title, job, done, failed));

    async Task GitFinished(string title, JobViewModel job, Func<Task>? done, Func<Task<bool>>? failed)
    {
        await this.RefreshPanels();
        if (job.State == JobState.Completed)
        {
            await this.dialogs.Toast(L.Git_DoneFormat(title), ToastKind.Success);
            if (done != null)
                await done();
        }
        else if (job.State == JobState.Failed && (failed == null || !await failed()))
        {
            this.ShowJobs = true;
            await this.dialogs.Toast(L.Job_FailedFormat(title, job.Errors.FirstOrDefault() ?? String.Empty), ToastKind.Error);
        }
    }

    /// <summary>
    /// Commits the marked files (and folders) - or, with nothing marked, every change in the work tree - with a
    /// message asked for first.
    /// </summary>
    [RelayCommand]
    async Task GitCommit()
    {
        if (await this.RequireRepo() is not { } root)
            return;

        var status = await this.TryGit(() => GitRepository.GetStatusAsync(root));
        if (status == null)
            return;
        if (status.IsClean)
        {
            await this.dialogs.Toast(L.Git_NothingToCommit);
            return;
        }

        var marked = this.Tab?.MarkedItems.Select(x => GitRepository.Relative(root, x.Entry.FullPath)).OfType<string>().ToList() ?? [];
        var what = marked.Count == 0 ? L.Git_CommitAllFormat(status.Changes.Count) : L.Git_CommitMarkedFormat(marked.Count);
        var message = await this.dialogs.Prompt(L.Git_CommitTitleFormat(status.Branch ?? L.Git_Detached), what, null, L.Git_Commit, L.Git_CommitPlaceholder);
        if (String.IsNullOrWhiteSpace(message))
            return;

        var ok = await this.TryGit(async () =>
        {
            await GitRepository.CommitAsync(root, message.Trim(), marked);
            return true;
        });
        if (!ok)
            return;

        foreach (var item in this.Tab?.MarkedItems ?? [])
            item.IsMarked = false;
        await this.RefreshPanels();
        await this.dialogs.Toast(L.Git_CommittedFormat(message.Trim().Split('\n')[0]), ToastKind.Success);
    }

    [RelayCommand]
    async Task GitPull()
    {
        if (await this.RequireRepo() is not { } root)
            return;
        var mode = Enum.TryParse<GitPullMode>(this.settings.GitPullMode, out var m) ? m : GitPullMode.Merge;
        this.RunGit(L.Git_PullTitleFormat(System.IO.Path.GetFileName(root)), null, (report, ct) => GitManage.PullAsync(root, mode, report, ct), failed: () => this.OfferConflicts(root));
    }

    [RelayCommand]
    async Task GitPush()
    {
        if (await this.RequireRepo() is not { } root)
            return;

        var status = await this.TryGit(() => GitRepository.GetStatusAsync(root));
        if (status == null)
            return;
        if (status.IsDetached)
        {
            await this.dialogs.Alert(L.Cmd_GitPush, L.Git_PushDetached);
            return;
        }
        this.RunGit(L.Git_PushTitleFormat(status.Branch!), null, (report, ct) => GitRepository.PushAsync(root, status.Upstream != null, report, ct));
    }

    [RelayCommand]
    async Task GitFetch()
    {
        if (await this.RequireRepo() is { } root)
            this.RunGit(L.Git_FetchTitleFormat(System.IO.Path.GetFileName(root)), null, (report, ct) => GitRepository.FetchAsync(root, report, ct));
    }

    /// <summary>Picks a branch to switch to - local ones, remote ones without a local copy, or a new one.</summary>
    [RelayCommand]
    async Task GitSwitchBranch()
    {
        if (await this.RequireRepo() is not { } root)
            return;

        var branches = await this.TryGit(() => GitRepository.GetBranchesAsync(root));
        if (branches == null)
            return;

        var locals = branches.Where(x => !x.IsRemote).Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        var choices = branches
            .Where(x => !x.IsRemote || !locals.Contains(x.Name[(x.Name.IndexOf('/') + 1)..]))
            .ToList();
        var labels = choices.Select(x => x.IsCurrent ? L.Git_CurrentBranchFormat(x.Name) : x.Name).ToList();
        labels.Add(L.Git_NewBranch);

        var picked = await this.dialogs.Choose(L.Git_SwitchTitle, labels);
        if (picked == null)
            return;

        if (picked == L.Git_NewBranch)
        {
            var name = await this.dialogs.Prompt(L.Git_NewBranchTitle, L.Git_NewBranchMessage, null, L.Common_Add, "feature/my-change");
            if (!String.IsNullOrWhiteSpace(name))
                await this.TryGit(async () => { await GitRepository.CreateBranchAsync(root, name.Trim()); return true; });
        }
        else
        {
            var branch = choices[labels.IndexOf(picked)];
            if (!branch.IsCurrent)
                await this.TryGit(async () => { await GitRepository.SwitchAsync(root, branch); return true; });
        }
        await this.RefreshPanels();
    }

    void OnGitBranchRequested(object? sender, EventArgs e)
    {
        if (sender is PanelViewModel panel)
        {
            this.Activate(panel);
            this.GitSwitchBranchCommand.Execute(null);
        }
    }

    /// <summary>What changed in the file under the cursor (or the whole work tree, on a folder) against the last commit.</summary>
    [RelayCommand]
    async Task GitDiff()
    {
        if (await this.RequireRepo() is not { } root)
            return;

        var item = this.Tab?.CursorItem is { Entry.IsParentLink: false, Entry.IsDirectory: false } c ? c : null;
        var relative = item == null ? null : GitRepository.Relative(root, item.Entry.FullPath);
        var untracked = item?.GitState == GitFileState.Untracked;
        var diff = await this.TryGit(() => GitRepository.DiffAsync(root, relative, untracked));
        if (diff == null)
            return;
        if (diff.Trim().Length == 0)
        {
            await this.dialogs.Toast(L.Git_NoChanges);
            return;
        }

        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ShinyCommander", "diff");
        Directory.CreateDirectory(dir);
        var name = (item?.Entry.Name ?? System.IO.Path.GetFileName(root)) + ".diff";
        var file = System.IO.Path.Combine(dir, name);
        await File.WriteAllTextAsync(file, diff);
        await this.navigator.NavigateTo<ViewerViewModel>(vm => vm.FilePath = file);
    }

    /// <summary>Runs a git call, showing git's complaint instead of throwing. Null (or false) when it failed.</summary>
    async Task<T?> TryGit<T>(Func<Task<T>> call)
    {
        try
        {
            return await Task.Run(call);
        }
        catch (Exception ex) when (ex is GitException or IOException or System.ComponentModel.Win32Exception)
        {
            await this.dialogs.Alert(L.Git_FailedTitle, ex.Message);
            return default;
        }
    }

    // ---- history: commits and their graph, branches, incoming / outgoing, compare ------------------

    [RelayCommand]
    Task GitHistory() => this.ShowHistory(0);

    [RelayCommand]
    Task GitBranches() => this.ShowHistory(1);

    [RelayCommand]
    Task GitIncoming() => this.ShowHistory(2);

    [RelayCommand]
    Task GitOutgoing() => this.ShowHistory(3);

    [RelayCommand]
    Task GitCompare() => this.ShowHistory(4);

    /// <summary>
    /// The repository's history in the active panel, on <paramref name="view"/> - the other panel stays beside it, where
    /// F5 saves a file as it was. While it's shown another view switches to that view, and the same one goes back to the files.
    /// </summary>
    async Task ShowHistory(int view)
    {
        if (this.FolderTab is { Mode: GitHistoryViewModel open })
        {
            if (open.ViewIndex == view)
                this.LeftMode<GitHistoryViewModel>();
            else
                open.Show(view);
            return;
        }

        if (await this.RequireRepo() is not { } root)
            return;
        this.ShowMode<GitHistoryViewModel>(vm => vm.Start(root, view));
    }

    // ---- the work tree: changes, stash, undo, sync options, merging, folders, ignoring ---------------

    /// <summary>What's staged and what isn't, stashes and conflicts - in the active panel; again, back to the files.</summary>
    [RelayCommand]
    async Task GitChanges()
    {
        if (this.LeftMode<GitChangesViewModel>())
            return;
        if (await this.RequireRepo() is { } root)
            this.ShowMode<GitChangesViewModel>(vm => vm.Start(root));
    }

    /// <summary>A pull (or a merge) that stopped on conflicts: the changes open where they can be resolved.</summary>
    async Task<bool> OfferConflicts(string root)
    {
        var operation = await Task.Run(() => GitWorkTree.GetOperationAsync(root));
        if (operation == GitOperation.None)
            return false;
        await this.dialogs.Toast(L.Changes_StoppedOnConflicts, ToastKind.Warning);
        this.ShowMode<GitChangesViewModel>(vm => vm.Start(root));
        return true;
    }

    /// <summary>The work tree's changes put aside (new files too), with a name for them.</summary>
    [RelayCommand]
    async Task GitStash()
    {
        if (await this.RequireRepo() is not { } root)
            return;
        var status = await this.TryGit(() => GitRepository.GetStatusAsync(root));
        if (status == null)
            return;
        if (status.IsClean)
        {
            await this.dialogs.Toast(L.Changes_NothingToStash);
            return;
        }
        var message = await this.dialogs.Prompt(L.Changes_Stash, L.Changes_StashMessage, null, L.Changes_Stash, L.Changes_StashPlaceholder);
        if (message == null)
            return;
        if (await this.TryGit(async () => { await GitWorkTree.StashAsync(root, message.Trim()); return true; }))
        {
            await this.RefreshPanels();
            await this.dialogs.Toast(L.Changes_StashedFormat(status.Changes.Count), ToastKind.Success);
        }
    }

    /// <summary>The last commit undone; its changes come back staged.</summary>
    [RelayCommand]
    async Task GitUndoCommit()
    {
        if (await this.RequireRepo() is not { } root)
            return;
        var last = await Task.Run(() => GitWorkTree.GetLastMessageAsync(root));
        if (last == null)
        {
            await this.dialogs.Toast(L.Changes_NoCommitYet);
            return;
        }
        if (!await this.dialogs.Confirm(L.Changes_UndoCommit, L.Changes_UndoCommitConfirmFormat(last.Split('\n')[0]), L.Changes_UndoCommit))
            return;
        if (await this.TryGit(async () => { await GitWorkTree.UndoLastCommitAsync(root); return true; }))
        {
            await this.RefreshPanels();
            await this.dialogs.Toast(L.Changes_UndoneFormat(last.Split('\n')[0]), ToastKind.Success);
        }
    }

    /// <summary>The other ways to sync: pull by rebasing or only fast-forward, force push (safely), tags, submodules, LFS.</summary>
    [RelayCommand]
    async Task GitSyncMore()
    {
        if (await this.RequireRepo() is not { } root)
            return;
        var name = System.IO.Path.GetFileName(root);
        var actions = new List<(string Label, Action Run)>
        {
            (L.Git_PullRebase, () => this.RunGit(L.Git_PullTitleFormat(name), null, (r, ct) => GitManage.PullAsync(root, GitPullMode.Rebase, r, ct), failed: () => this.OfferConflicts(root))),
            (L.Git_PullFastForward, () => this.RunGit(L.Git_PullTitleFormat(name), null, (r, ct) => GitManage.PullAsync(root, GitPullMode.FastForwardOnly, r, ct))),
            (L.Git_ForcePush, () => _ = this.ForcePush(root)),
            (L.Git_PushTags, () => this.RunGit(L.Git_PushTagsTitleFormat(name), null, (r, ct) => GitManage.PushTagsAsync(root, null, r, "origin", ct))),
            (L.Git_UpdateSubmodules, () => this.RunGit(L.Git_SubmodulesTitleFormat(name), null, (r, ct) => GitManage.UpdateSubmodulesAsync(root, r, ct)))
        };
        if (await GitManage.HasLfsAsync())
            actions.Add((L.Git_LfsPull, () => this.RunGit(L.Git_LfsTitleFormat(name), null, (r, ct) => GitManage.LfsPullAsync(root, r, ct))));
        var picked = await this.dialogs.Choose(L.Cmd_GitSyncMore, actions.Select(x => x.Label).ToList());
        actions.FirstOrDefault(x => x.Label == picked).Run?.Invoke();
    }

    async Task ForcePush(string root)
    {
        var status = await this.TryGit(() => GitRepository.GetStatusAsync(root));
        if (status is not { Branch: { } branch })
        {
            await this.dialogs.Alert(L.Cmd_GitPush, L.Git_PushDetached);
            return;
        }
        if (await this.dialogs.Confirm(L.Git_ForcePush, L.Git_ForcePushConfirmFormat(branch), L.Git_ForcePushOk))
            this.RunGit(L.Git_PushTitleFormat(branch), null, (r, ct) => GitManage.ForcePushAsync(root, r, ct));
    }

    /// <summary>The file or folder under the cursor, relative to its repository - and whether it's a file.</summary>
    async Task<(string Root, string Path, bool IsFile)?> CursorInRepo(bool fileOnly)
    {
        if (await this.RequireRepo() is not { } root)
            return null;
        if (this.Tab?.CursorItem is not { Entry.IsParentLink: false } item || GitRepository.Relative(root, item.Entry.FullPath) is not { Length: > 0 } relative)
        {
            await this.dialogs.Toast(fileOnly ? L.Git_PickAFile : L.Git_PickAFileOrFolder, ToastKind.Warning);
            return null;
        }
        if (fileOnly && item.Entry.IsDirectory)
        {
            await this.dialogs.Toast(L.Git_PickAFile, ToastKind.Warning);
            return null;
        }
        return (root, relative, !item.Entry.IsDirectory);
    }

    /// <summary>The history of the file or folder under the cursor - following a file through its renames.</summary>
    [RelayCommand]
    async Task GitFileHistory()
    {
        if (await this.CursorInRepo(fileOnly: false) is { } at)
            this.ShowMode<GitHistoryViewModel>(vm => vm.Start(at.Root, 0, at.Path, at.IsFile));
    }

    /// <summary>Who last changed each line of the file under the cursor, and in which commit.</summary>
    [RelayCommand]
    async Task GitBlame()
    {
        if (await this.CursorInRepo(fileOnly: true) is { } at)
            this.ShowMode<GitHistoryViewModel>(vm => vm.Start(at.Root, 0, at.Path, true, blame: true));
    }

    /// <summary>Another branch merged into this one - or this one rebased onto it.</summary>
    [RelayCommand]
    async Task GitMerge()
    {
        if (await this.RequireRepo() is not { } root)
            return;
        var branches = await this.TryGit(() => GitRepository.GetBranchesAsync(root));
        if (branches == null)
            return;
        var current = branches.FirstOrDefault(x => x.IsCurrent)?.Name;
        if (current == null)
        {
            await this.dialogs.Alert(L.Cmd_GitMerge, L.Git_MergeDetached);
            return;
        }
        var names = branches.Where(x => !x.IsCurrent && !x.Name.EndsWith("/HEAD", StringComparison.Ordinal)).Select(x => x.Name).ToList();
        if (names.Count == 0)
        {
            await this.dialogs.Toast(L.Git_NoOtherBranches);
            return;
        }
        var picked = await this.dialogs.Choose(L.Git_MergeIntoFormat(current), names);
        if (picked == null)
            return;
        var merge = L.History_MergeIntoFormat(picked, current);
        var rebase = L.History_RebaseOntoFormat(current, picked);
        var how = await this.dialogs.Choose(picked, [merge, rebase]);
        if (how == null)
            return;
        // a conflict fails the job: the changes open to resolve it
        this.RunGit(how, null, (r, ct) => how == merge ? GitWorkTree.MergeAsync(root, picked, ct: ct) : GitWorkTree.RebaseAsync(root, picked, ct), failed: () => this.OfferConflicts(root));
    }

    /// <summary>
    /// Two branches (or tags, or commits) as folders - one in each panel - and Sync Dirs between them: what differs,
    /// file by file.
    /// </summary>
    [RelayCommand]
    async Task GitCompareFolders()
    {
        if (await this.RequireRepo() is not { } root)
            return;
        var refs = await this.TryGit(() => ShinyCommander.Core.Git.GitHistory.GetRefsAsync(root));
        if (refs == null)
            return;
        var names = refs.Where(x => x.Kind is GitRefKind.Local or GitRefKind.Remote or GitRefKind.Tag).Select(x => x.Name).ToList();
        var current = refs.FirstOrDefault(x => x.IsCurrent)?.Name ?? "HEAD";
        var left = await this.dialogs.Choose(L.Git_CompareLeft, [L.Git_WorkTreeNow, .. names]);
        if (left == null)
            return;
        var right = await this.dialogs.Choose(L.Git_CompareRightFormat(left), names.Where(x => x != left).Prepend(current).Distinct().ToList());
        if (right == null)
            return;

        var leftPath = left == L.Git_WorkTreeNow ? root : await this.TryGit(() => GitRevisions.OpenAsync(this.vfs.Remote, root, left, left));
        var rightPath = await this.TryGit(() => GitRevisions.OpenAsync(this.vfs.Remote, root, right, right));
        if (leftPath == null || rightPath == null)
            return;
        await this.Left.NavigateAsync(leftPath);
        await this.Right.NavigateAsync(rightPath);
        await this.navigator.NavigateTo<CompareViewModel>(vm =>
        {
            vm.LeftPath = leftPath;
            vm.RightPath = rightPath;
            vm.StartOnAppearing = true;
        });
    }

    /// <summary>The file or folder under the cursor into .gitignore - itself, its kind, or its name anywhere.</summary>
    [RelayCommand]
    async Task GitIgnore()
    {
        if (await this.CursorInRepo(fileOnly: false) is not { } at)
            return;
        var patterns = GitManage.IgnorePatterns(at.Path, !at.IsFile);
        var picked = await this.dialogs.Choose(L.Changes_IgnoreTitle, patterns);
        if (picked == null)
            return;
        var tracked = await Task.Run(() => GitManage.IsTrackedAsync(at.Root, at.Path));
        // git keeps tracking what it already has: take it out of the repository (not off the disk) when asked
        var untrack = tracked && await this.dialogs.Confirm(L.Changes_IgnoreTitle, L.Git_UntrackFormat(at.Path), L.Git_Untrack, L.Git_KeepTracking);
        if (await this.TryGit(async () => { await GitManage.IgnoreAsync(at.Root, picked, untrack ? at.Path : null); return true; }))
        {
            await this.RefreshPanels();
            await this.dialogs.Toast(L.Changes_IgnoredFormat(picked), ToastKind.Success);
        }
    }

    // ---- quiet fetches -------------------------------------------------------------------------------

    IDispatcherTimer? fetchTimer;
    readonly Dictionary<string, DateTime> lastFetch = new(StringComparer.Ordinal);
    bool fetching;

    void StartAutoFetch()
    {
        if (!GitCli.IsAvailable || Application.Current?.Dispatcher is not { } dispatcher)
            return;
        this.fetchTimer = dispatcher.CreateTimer();
        this.fetchTimer.Interval = TimeSpan.FromMinutes(1);
        this.fetchTimer.Tick += this.OnFetchTick;
        this.fetchTimer.Start();
    }

    /// <summary>
    /// Every so often (Settings: Git) the repositories the panels show ask their remotes what's new - so the branch
    /// pill's ↓ and Incoming are current without a Fetch. Quiet: nothing is said unless something came in.
    /// </summary>
    async void OnFetchTick(object? sender, EventArgs e)
    {
        var minutes = this.settings.GitAutoFetchMinutes;
        if (minutes <= 0 || this.fetching)
            return;
        var due = new[] { this.Left.ActiveTab?.Git?.Root, this.Right.ActiveTab?.Git?.Root }
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Where(x => DateTime.UtcNow - this.lastFetch.GetValueOrDefault(x) >= TimeSpan.FromMinutes(minutes))
            .ToList();
        if (due.Count == 0)
            return;

        this.fetching = true;
        try
        {
            foreach (var root in due)
            {
                this.lastFetch[root] = DateTime.UtcNow;
                try
                {
                    await Task.Run(() => GitRepository.FetchAsync(root, null));
                }
                catch (Exception ex) when (ex is GitException or IOException or System.ComponentModel.Win32Exception)
                {
                    // offline, or no access: try again next time
                }
            }
            await this.RefreshPanels();
        }
        finally
        {
            this.fetching = false;
        }
    }

    // ---- code hosting -------------------------------------------------------------------------------

    /// <summary>The path the hosting commands act on: the item under the cursor, or the folder the panel shows.</summary>
    string HostingSubject => this.Tab?.CursorItem is { Entry.IsParentLink: false } c ? c.Entry.FullPath : this.ActivePanel.Path;

    /// <summary>Pull requests, issues, notifications and CI runs - for the repository the panel is in, if any.</summary>
    [RelayCommand]
    async Task Hosting()
    {
        if (this.LeftMode<ForgeViewModel>())
            return;

        var target = await this.forges.ResolveAsync(this.ActivePanel.Path);
#if MOBILE
        await this.navigator.NavigateTo<ForgeViewModel>(vm => vm.Start(target));
#else
        this.ShowMode<ForgeViewModel>(vm => vm.Start(target));
#endif
    }

    /// <summary>The website for whatever is under the cursor: its file or folder on the branch, or the repository.</summary>
    [RelayCommand]
    async Task OpenOnWeb()
    {
        Uri? url = null;
        try
        {
            var target = await this.forges.ResolveAsync(this.HostingSubject);
            url = target == null ? null : await this.forges.WebUrlAsync(target);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or RemoteAuthenticationException)
        {
            await this.dialogs.Alert(L.Cmd_OpenOnWeb, ex.Message);
            return;
        }

        if (url == null)
            await this.dialogs.Toast(L.Forge_NotOnForge, ToastKind.Warning);
        else
            await Links.OpenAsync(url);
    }

    /// <summary>
    /// Clones a repository into a local folder. In a forge panel it's that repository (with that account's token, so
    /// private ones work); anywhere else the Clone page opens to pick one from your accounts, or type a URL. It lands
    /// in the other panel's folder when that's local, else this one's.
    /// </summary>
    [RelayCommand]
    async Task GitClone()
    {
        if (!GitCli.IsAvailable)
        {
            await this.dialogs.Toast(L.Git_NotInstalled, ToastKind.Warning);
            return;
        }

        if (RemotePath.IsRemote(this.ActivePanel.Path) && await this.forges.ResolveAsync(this.ActivePanel.Path) is { Connection: { } connection, Repo: { } repo })
        {
            string url;
            try
            {
                url = (await this.forges.OpenAsync(connection)).CloneUrl(repo);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await this.StartClone(new CloneRepoEvent(url, GitRepository.CloneFolderName(url), this.CloneDestination(), connection));
            return;
        }

        if (this.LeftMode<CloneViewModel>())
            return;

        var destination = this.CloneDestination();
#if MOBILE
        await this.navigator.NavigateTo<CloneViewModel>(vm => vm.Start(destination));
#else
        this.ShowMode<CloneViewModel>(vm => vm.Start(destination));
#endif
    }

    /// <summary>
    /// The active tab shows <typeparamref name="T"/> in place of its files: the other panel stays a file panel, so
    /// what the mode points at (a pull request's files, a server) and where things go (a clone) are right beside it.
    /// </summary>
    void ShowMode<T>(Action<T> setup) where T : class, IPanelMode
    {
        var panel = this.ActivePanel;
        if (panel.ActiveTab is { } tab)
            this.ShowModeIn(panel, tab, setup);
    }

    /// <summary>A mode in a given tab - one mode handing its panel over to another (history to the changes).</summary>
    internal void ShowModeIn<T>(PanelViewModel panel, PanelTabViewModel tab, Action<T> setup) where T : class, IPanelMode
    {
        var mode = Microsoft.Extensions.DependencyInjection.ActivatorUtilities.GetServiceOrCreateInstance<T>(this.services);
        setup(mode);
        tab.EnterMode(mode, new PanelModeHost(this, panel, tab));
        // a mode is a screen of its own for usage: GitChanges, Forge, Connections...
        CommanderTelemetry.Screen(typeof(T).Name.Replace("ViewModel", String.Empty));
    }

    // the command again, while the tab shows it, goes back to the files
    bool LeftMode<T>() where T : class, IPanelMode
    {
        if (this.FolderTab is not { Mode: T } tab)
            return false;

        tab.LeaveMode();
        this.RequestCommandLineFocus();
        return true;
    }

    public Task Handle(CloneRepoEvent @event, IMediatorContext context, CancellationToken ct)
        => MainThread.InvokeOnMainThreadAsync(() => this.StartClone(@event));

    async Task StartClone(CloneRepoEvent clone)
    {
        var into = System.IO.Path.Combine(clone.Parent, clone.Folder);
        if (Directory.Exists(into) || File.Exists(into))
        {
            await this.dialogs.Alert(L.Git_CloneTitle, L.Git_CloneExistsFormat(into));
            return;
        }

        var authorization = clone.Account == null ? null : this.forges.GitAuthorization(clone.Account);
        var panel = this.vfs.Resolve(this.InactivePanel.Path) is { IsArchive: false, IsRemote: false } ? this.InactivePanel : this.ActivePanel;
        this.RunGit(
            L.Git_CloneJobFormat(clone.Folder),
            new JobDestination(clone.Parent, clone.Folder),
            (report, ct) => GitRepository.CloneAsync(clone.Parent, clone.Url, clone.Folder, authorization, report, ct),
            () => panel.NavigateAsync(into));
    }

    string CloneDestination()
    {
        foreach (var panel in new[] { this.InactivePanel, this.ActivePanel })
        {
            if (this.vfs.Resolve(panel.Path) is { IsArchive: false, IsRemote: false } local && Directory.Exists(local.Path))
                return local.Path;
        }
        return DriveService.HomeFolder;
    }

    // ===========================================================================================
    // the command palette (Primary+P, or the search box at the top right): every ribbon command by name, and a file
    // search for what's typed. Up / Down / Enter / Escape go to it while it's open.
    // ===========================================================================================

    [ObservableProperty]
    public partial bool ShowPalette { get; set; }

    [ObservableProperty]
    public partial string PaletteQuery { get; set; } = String.Empty;

    public ObservableCollection<PaletteItem> PaletteItems { get; } = [];

    public bool PaletteIsEmpty => this.PaletteItems.Count == 0;

    int paletteIndex;

    partial void OnShowPaletteChanged(bool value)
    {
        if (value)
        {
            this.PaletteQuery = String.Empty;
            this.FilterPalette();
        }
        this.RefreshKeyStates();
    }

    partial void OnPaletteQueryChanged(string value) => this.FilterPalette();

    [RelayCommand]
    void OpenPalette() => this.ShowPalette = true;

    [RelayCommand]
    void ClosePalette() => this.ShowPalette = false;

    void FilterPalette()
    {
        var query = this.PaletteQuery.Trim();
        var commands = CommandCatalog.All
            .Where(c => CommandCatalog.Resolve(this, c.Key) != null)
            .Where(c => query.Length == 0
                || c.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || c.Group.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            // names that start with it first, then the ribbon's order
            .OrderBy(c => query.Length > 0 && !c.Text.StartsWith(query, StringComparison.CurrentCultureIgnoreCase))
            .Select(c => new PaletteItem
            {
                Title = c.Text.TrimEnd('…'),
                Group = c.Group,
                Icon = c.Icon,
                Shortcut = c.Shortcut.Replace("Primary", OperatingSystem.IsMacOS() ? "⌘" : "Ctrl"),
                CommandKey = c.Key
            });

        // the commands first (Enter runs the best match); the file search last - alone, and so chosen, when nothing matches
        var items = commands.ToList();
        if (query.Length > 0)
        {
            items.Add(new PaletteItem
            {
                Title = L.Palette_FindFilesFormat(query),
                Group = L.Cat_Tools,
                Icon = "search",
                Shortcut = "Alt+F7",
                FindText = query
            });
        }

        this.PaletteItems.Clear();
        foreach (var item in items)
            this.PaletteItems.Add(item);
        this.paletteIndex = 0;
        this.SelectPaletteItem();
        this.OnPropertyChanged(nameof(this.PaletteIsEmpty));
    }

    void MovePalette(int step)
    {
        if (this.PaletteItems.Count == 0)
            return;

        this.paletteIndex = Math.Clamp(this.paletteIndex + step, 0, this.PaletteItems.Count - 1);
        this.SelectPaletteItem();
    }

    void SelectPaletteItem()
    {
        for (var i = 0; i < this.PaletteItems.Count; i++)
            this.PaletteItems[i].IsSelected = i == this.paletteIndex;
        this.OnPropertyChanged(nameof(this.SelectedPaletteItem));
    }

    /// <summary>The selected row moved, for the page to scroll it into view.</summary>
    public PaletteItem? SelectedPaletteItem => this.paletteIndex < this.PaletteItems.Count ? this.PaletteItems[this.paletteIndex] : null;

    [RelayCommand]
    async Task RunPaletteItem(PaletteItem? item)
    {
        item ??= this.SelectedPaletteItem;
        this.ShowPalette = false;
        if (item == null)
            return;

        if (item.FindText is { } text)
        {
            var mask = text.Contains('*') || text.Contains('?') ? text : $"*{text}*";
            var start = this.vfs.Resolve(this.ActivePanel.Path) is { IsArchive: false, IsRemote: false } local ? local.Path : DriveService.HomeFolder;
            await this.navigator.NavigateTo<SearchViewModel>(vm =>
            {
                vm.StartPath = start;
                vm.NameMask = mask;
                vm.StartOnAppearing = true;
            });
            return;
        }

        if (CommandCatalog.Resolve(this, item.CommandKey!) is { } command && command.CanExecute(null))
            command.Execute(null);
    }
}

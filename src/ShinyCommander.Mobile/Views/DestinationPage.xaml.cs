using ShinyCommander.Core.Util;

namespace ShinyCommander.Views;

/// <summary>A place to start browsing from in the destination sheet.</summary>
public sealed record DestinationStart(string Text, string Path, string Icon);

/// <summary>
/// Where Copy / Move go: a folder browser over the VFS (folders on the phone, inside archives, on servers), starting
/// in the other pane's folder. "Copy here" answers with the folder; Cancel with null.
/// </summary>
public partial class DestinationPage : ContentPage
{
    readonly VirtualFileSystem vfs;
    readonly FileOperationService ops;
    readonly AppSettings settings;
    readonly IAppDialogs dialogs;
    readonly TaskCompletionSource<string?> result = new();
    string path;

    public DestinationPage(MainViewModel main, string title, string verb, IServiceProvider services)
    {
        this.vfs = services.GetRequiredService<VirtualFileSystem>();
        this.ops = services.GetRequiredService<FileOperationService>();
        this.settings = services.GetRequiredService<AppSettings>();
        this.dialogs = services.GetRequiredService<IAppDialogs>();
        this.InitializeComponent();

        this.TitleLabel.Text = title;
        this.HereButton.Text = L.Mobile_HereFormat(verb);
        this.path = main.InactivePanel.Path is { Length: > 0 } other ? other : main.ActivePanel.Path;

        var starts = new List<DestinationStart>();
        void Add(string text, string target, string icon)
        {
            if (!String.IsNullOrEmpty(target) && starts.All(x => x.Path != target))
                starts.Add(new DestinationStart(text, target, icon));
        }
        Add(L.Mobile_OtherPane, main.InactivePanel.Path, "repeat");
        foreach (var tab in main.Left.Tabs.Concat(main.Right.Tabs))
            Add(tab.Title, tab.Path, tab.Icon);
        foreach (var drive in main.ActivePanel.Drives)
            Add(drive.Name, drive.Target, DriveIconConverter.For(drive));
        BindableLayout.SetItemsSource(this.StartList, starts);
    }

    /// <summary>The folder picked, or null when cancelled.</summary>
    public Task<string?> Result => this.result.Task;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _ = this.LoadAsync(this.path);
    }

    // a back swipe / dismiss is a cancel
    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        this.result.TrySetResult(null);
    }

    async Task LoadAsync(string folder)
    {
        try
        {
            var entries = await this.vfs.ListAsync(folder, this.settings.ShowHidden);
            this.path = folder;
            this.FolderList.ItemsSource = entries.Where(x => x.IsDirectory && !x.IsParentLink).OrderBy(x => x.Name, NaturalStringComparer.Instance).ToList();
            this.EmptyLabel.Text = L.Mobile_NoFolders;
            BindableLayout.SetItemsSource(this.CrumbList, PanelViewModel.PlaceCrumbs(folder));
            this.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(50), this.ScrollCrumbsToEnd);
        }
        catch (Exception ex)
        {
            await this.dialogs.Alert(this.TitleLabel.Text ?? String.Empty, ex.Message);
        }
    }

    void ScrollCrumbsToEnd()
    {
        if (this.CrumbScroll.ContentSize.Width > this.CrumbScroll.Width)
            _ = this.CrumbScroll.ScrollToAsync(this.CrumbScroll.ContentSize.Width - this.CrumbScroll.Width, 0, false);
    }

    void OnStartTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is DestinationStart start)
            _ = this.LoadAsync(start.Path);
    }

    void OnCrumbTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is PathCrumb crumb)
            _ = this.LoadAsync(crumb.Path);
    }

    void OnFolderTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is FileEntry entry)
            _ = this.LoadAsync(entry.FullPath);
    }

    async void OnNewFolderTapped(object? sender, TappedEventArgs e)
    {
        var name = await this.dialogs.Prompt(L.Main_NewFolder, L.Main_NewFolderMessage);
        if (String.IsNullOrWhiteSpace(name))
            return;

        try
        {
            await this.ops.CreateDirectoryAsync(this.path, name);
            await this.LoadAsync(VirtualFileSystem.Combine(this.path, name.Trim()));
        }
        catch (Exception ex)
        {
            await this.dialogs.Alert(L.Main_NewFolder, ex.Message);
        }
    }

    async void OnHereClicked(object? sender, EventArgs e)
    {
        var target = this.path;
        this.result.TrySetResult(target.EndsWith('/') ? target : target + "/");
        await this.Navigation.PopModalAsync();
    }

    async void OnCancelTapped(object? sender, TappedEventArgs e)
    {
        this.result.TrySetResult(null);
        await this.Navigation.PopModalAsync();
    }
}

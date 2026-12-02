namespace ShinyCommander.Views;

/// <summary>
/// A file opened from a pane: the preview panel's content full screen. Share hands it to another app (the system's
/// "Open In"), the pencil opens it in the editor F4 would pick, and a swipe walks the folder's files.
/// </summary>
public partial class PreviewSheetPage : ContentPage
{
    readonly MainViewModel main;
    FileItemViewModel item;

    public PreviewSheetPage(MainViewModel main, FileItemViewModel item)
    {
        this.main = main;
        this.item = item;
        this.InitializeComponent();
        this.BindingContext = main.Preview;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _ = this.main.Preview.ShowAsync(this.item.Entry);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        // stops audio / video and lets the next file start fresh
        this.main.Preview.Clear();
    }

    async void OnCloseTapped(object? sender, TappedEventArgs e) => await this.Navigation.PopModalAsync();

    async void OnOpenInTapped(object? sender, TappedEventArgs e)
    {
        await this.Navigation.PopModalAsync();
        this.RunOnItem("Share");
    }

    async void OnEditTapped(object? sender, TappedEventArgs e)
    {
        await this.Navigation.PopModalAsync();
        this.RunOnItem("Edit");
    }

    // the command acts on the file shown, whatever was marked
    void RunOnItem(string command)
    {
        if (this.main.ActivePanel.ActiveTab is not { } tab)
            return;

        tab.MarkAll(false);
        tab.SetCursor(this.item);
        this.main.RunToolbarCommand(this.main.ActivePanel, command);
    }

    void OnSwipedLeft(object? sender, SwipedEventArgs e) => this.Step(1);

    void OnSwipedRight(object? sender, SwipedEventArgs e) => this.Step(-1);

    // the next file (folders skipped) in the pane's order
    void Step(int delta)
    {
        if (this.main.ActivePanel.ActiveTab is not { } tab)
            return;

        var files = tab.Items.Where(x => !x.IsDirectory && !x.Entry.IsParentLink).ToList();
        var index = files.IndexOf(this.item) + delta;
        if (index < 0 || index >= files.Count)
            return;

        this.item = files[index];
        tab.SetCursor(this.item);
        _ = this.main.Preview.ShowAsync(this.item.Entry);
    }
}

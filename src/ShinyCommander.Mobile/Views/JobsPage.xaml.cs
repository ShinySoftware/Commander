namespace ShinyCommander.Views;

/// <summary>The jobs list - the desktop's jobs pane (Primary+J) as a sheet.</summary>
public partial class JobsPage : ContentPage
{
    public JobsPage(MainViewModel main)
    {
        this.InitializeComponent();
        this.BindingContext = main;
    }

    async void OnCloseTapped(object? sender, TappedEventArgs e) => await this.Navigation.PopModalAsync();

    void OnStopClicked(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is JobViewModel job)
            job.Stop();
    }
}

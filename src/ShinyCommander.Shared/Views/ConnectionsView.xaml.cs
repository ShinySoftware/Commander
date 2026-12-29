namespace ShinyCommander.Views;

public partial class ConnectionsView : PanelModeView
{
    public ConnectionsView()
    {
        this.InitializeComponent();
        this.Split(this.Body, this.SavedCard, this.NearbyCard, new GridLength(3, GridUnitType.Star), new GridLength(2, GridUnitType.Star), 760);
    }
}

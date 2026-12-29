namespace ShinyCommander.Views;

public partial class CloneView : PanelModeView
{
    public CloneView()
    {
        this.InitializeComponent();
        this.Split(this.Body, this.AccountsCard, this.ReposCard, new GridLength(1, GridUnitType.Star), new GridLength(2, GridUnitType.Star), 760);
    }
}

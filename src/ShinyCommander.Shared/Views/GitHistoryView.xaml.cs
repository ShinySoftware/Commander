namespace ShinyCommander.Views;

public partial class GitHistoryView : PanelModeView
{
    public GitHistoryView()
    {
        this.InitializeComponent();
        // one above the other: half the history, half the picked commit's files and diff
        this.Split(this.Body, this.ListCard, this.DetailCard, new GridLength(2, GridUnitType.Star), new GridLength(3, GridUnitType.Star), 900,
            new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star));
    }
}

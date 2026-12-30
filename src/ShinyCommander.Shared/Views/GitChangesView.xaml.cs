namespace ShinyCommander.Views;

public partial class GitChangesView : PanelModeView
{
    public GitChangesView()
    {
        this.InitializeComponent();
        // one above the other: the files and the commit box, then the picked file's diff
        this.Split(this.Body, this.ListCard, this.DetailCard, new GridLength(2, GridUnitType.Star), new GridLength(3, GridUnitType.Star), 900,
            new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star));
    }
}

namespace ShinyCommander.Views;

public partial class ForgeView : PanelModeView
{
    public ForgeView()
    {
        this.InitializeComponent();
        // one above the other the selected one needs the room: its title, actions, tabs and reply all come first
        this.Split(this.Body, this.ListCard, this.DetailCard, new GridLength(2, GridUnitType.Star), new GridLength(3, GridUnitType.Star), 820,
            new GridLength(1, GridUnitType.Star), new GridLength(2, GridUnitType.Star));
    }
}

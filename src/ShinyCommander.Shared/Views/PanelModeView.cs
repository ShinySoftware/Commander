namespace ShinyCommander.Views;

/// <summary>
/// The base of the views a panel shows in a mode (<see cref="IPanelMode"/>) - and a phone shows as a page: the text
/// boxes in them tell the panel when they have the keyboard, so typing a comment doesn't move the file cursor, and the
/// two-part body goes side by side when there's room and one above the other when there isn't (a panel is half a
/// window).
/// </summary>
public abstract class PanelModeView : ContentView
{
    Grid? split;
    View? first;
    View? second;
    GridLength firstSize;
    GridLength secondSize;
    GridLength firstStacked;
    GridLength secondStacked;
    double minWide;
    bool? sideBySide;

    IPanelModeHost? Host => (this.BindingContext as IPanelMode)?.Host;

    // wired from XAML on every Entry and Editor in the view
    protected void OnTextFocused(object? sender, FocusEventArgs e) => this.Host?.SetEditing(true);

    protected void OnTextUnfocused(object? sender, FocusEventArgs e) => this.Host?.SetEditing(false);

    /// <summary>
    /// Lays <paramref name="a"/> and <paramref name="b"/> (children of <paramref name="grid"/>) out side by side once
    /// the grid is <paramref name="wideFrom"/> wide, stacked below that, sized <paramref name="aSize"/> : <paramref name="bSize"/>
    /// (and <paramref name="aStacked"/> : <paramref name="bStacked"/> stacked, when they're given).
    /// </summary>
    protected void Split(Grid grid, View a, View b, GridLength aSize, GridLength bSize, double wideFrom, GridLength? aStacked = null, GridLength? bStacked = null)
    {
        this.firstStacked = aStacked ?? aSize;
        this.secondStacked = bStacked ?? bSize;
        this.split = grid;
        this.first = a;
        this.second = b;
        this.firstSize = aSize;
        this.secondSize = bSize;
        this.minWide = wideFrom;
        grid.SizeChanged += this.OnSplitSizeChanged;
        this.Arrange(true);
    }

    void OnSplitSizeChanged(object? sender, EventArgs e)
    {
        if (this.split is { Width: > 0 } grid)
            this.Arrange(grid.Width >= this.minWide);
    }

    void Arrange(bool wide)
    {
        if (this.split is not { } grid || this.first == null || this.second == null || this.sideBySide == wide)
            return;

        this.sideBySide = wide;
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();
        if (wide)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(this.firstSize));
            grid.ColumnDefinitions.Add(new ColumnDefinition(this.secondSize));
        }
        else
        {
            grid.RowDefinitions.Add(new RowDefinition(this.firstStacked));
            grid.RowDefinitions.Add(new RowDefinition(this.secondStacked));
        }
        Grid.SetColumn(this.first, 0);
        Grid.SetRow(this.first, 0);
        Grid.SetColumn(this.second, wide ? 1 : 0);
        Grid.SetRow(this.second, wide ? 0 : 1);
    }

    /// <summary>The view is going (its mode was left): stop listening, and let go of the keyboard if a box had it.</summary>
    public void Detach()
    {
        if (this.split != null)
            this.split.SizeChanged -= this.OnSplitSizeChanged;
        this.split = null;
        this.Host?.SetEditing(false);
    }
}

namespace ShinyCommander;

/// <summary>
/// What the mobile layout is doing right now, for the row templates to bind to: selection mode (long-press a row, or
/// Select) and whether the window is wide enough for two panes side by side (an unfolded foldable, a tablet, an iPad).
/// </summary>
public partial class MobileState : ObservableObject
{
    /// <summary>Two panes from this width up - half of an unfolded iPhone Duo or Galaxy Fold is a phone-sized pane.</summary>
    public const double TwoPaneWidth = 700;

    public static MobileState Instance { get; } = new();

    [ObservableProperty]
    public partial bool IsSelecting { get; set; }

    [ObservableProperty]
    public partial bool IsWide { get; set; }
}

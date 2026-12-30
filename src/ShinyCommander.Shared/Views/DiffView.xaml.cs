namespace ShinyCommander.Views;

/// <summary>A <see cref="DiffModel"/> on screen. <see cref="IdPrefix"/> names its parts for the UI tests ("HistoryPatch").</summary>
public partial class DiffView : ContentView
{
    public static readonly BindableProperty IdPrefixProperty = BindableProperty.Create(nameof(IdPrefix), typeof(string), typeof(DiffView), String.Empty, propertyChanged: OnIdPrefixChanged);

    public DiffView() => this.InitializeComponent();

    public string IdPrefix
    {
        get => (string)this.GetValue(IdPrefixProperty);
        set => this.SetValue(IdPrefixProperty, value);
    }

    static void OnIdPrefixChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var view = (DiffView)bindable;
        var prefix = (string)newValue;
        view.UnifiedList.AutomationId = prefix + "Patch";
        view.SideList.AutomationId = prefix + "SideBySide";
        view.LayoutBox.AutomationId = prefix + "DiffLayout";
        view.WhitespaceBox.AutomationId = prefix + "IgnoreWhitespace";
    }
}

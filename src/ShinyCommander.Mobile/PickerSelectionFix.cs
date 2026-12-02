using System.ComponentModel;

namespace ShinyCommander;

/// <summary>
/// iOS / Android: a Picker's ItemsSource is set more than once while its page binds; each time its items are cleared
/// and the selection drops to -1, so it showed blank (Connections' protocol, Sharing's choices). The view models refuse
/// that -1 and keep their choice; once the items are back this has their bindings read again (IRefreshBindings), so
/// the picker shows it.
/// </summary>
public sealed class PickerSelectionFix : Behavior<Picker>
{
    protected override void OnAttachedTo(Picker picker)
    {
        base.OnAttachedTo(picker);
        picker.PropertyChanged += OnPickerPropertyChanged;
    }

    protected override void OnDetachingFrom(Picker picker)
    {
        picker.PropertyChanged -= OnPickerPropertyChanged;
        base.OnDetachingFrom(picker);
    }

    static void OnPickerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(Picker.ItemsSource) || sender is not Picker picker)
            return;

        // after the binding pass that set the items, so the selection binding reads against them
        picker.Dispatcher.Dispatch(() => Refresh(picker));
    }

    static void Refresh(Picker picker)
    {
        if (picker is { SelectedIndex: < 0, BindingContext: IRefreshBindings vm } && picker.Items.Count > 0)
            vm.RefreshBindings();
    }

    /// <summary>Adds the behaviour to every Picker in the app (an implicit style).</summary>
    public static void Apply(Application app)
    {
        var style = new Style(typeof(Picker)) { ApplyToDerivedTypes = true };
        style.Behaviors.Add(new PickerSelectionFix());
        app.Resources.Add(style);
    }
}

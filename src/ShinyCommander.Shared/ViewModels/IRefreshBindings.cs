namespace ShinyCommander.ViewModels;

/// <summary>
/// A view model whose bindings can be told to read everything again - for the mobile heads' Picker fix
/// (Mobile/PickerSelectionFix), whose selection binding can land before the items it selects from.
/// </summary>
public interface IRefreshBindings
{
    void RefreshBindings();
}

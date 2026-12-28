using System.Globalization;

namespace ShinyCommander.Converters;

/// <summary>
/// Resolves a palette entry from App resources for the current theme: "Header" finds HeaderLight/HeaderDark,
/// "Accent" finds Accent. Converters (rather than DataTriggers) are used for row/tab state because they
/// always produce an explicit value - the AppKit backend doesn't restore a trigger's setter on exit.
/// </summary>
public static class ThemeColors
{
    public static bool IsDark => Application.Current?.RequestedTheme == AppTheme.Dark;

    public static Color Get(string key)
    {
        var resources = Application.Current?.Resources;
        if (resources == null)
            return Colors.Transparent;

        if (key == "Transparent")
            return Colors.Transparent;

        if (key == "White")
            return Colors.White;

        var themed = key + (IsDark ? "Dark" : "Light");
        if (resources.TryGetValue(themed, out var t) && t is Color tc)
            return tc;

        return resources.TryGetValue(key, out var v) && v is Color c ? c : Colors.Transparent;
    }
}

public class RowBackgroundConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (value as string) switch
    {
        // the folder dragged files would drop into
        "DropTarget" => ThemeColors.Get("Accent").WithAlpha(0.28f),
        // the active panel's cursor is solid accent, the other panel's a soft tint of it
        "Active" or "ActiveMarked" => ThemeColors.Get("Accent"),
        "Inactive" or "InactiveMarked" => ThemeColors.Get("CursorInactive"),
        _ => Colors.Transparent
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public class RowTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (value as string) switch
    {
        // on the solid cursor: white, and a pale red for a marked file
        "Active" => ThemeColors.Get("CursorText"),
        "ActiveMarked" => ThemeColors.Get("MarkedOnCursor"),
        "Marked" or "InactiveMarked" => ThemeColors.Get("Marked"),
        _ => ThemeColors.Get("Text")
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public class RowFontConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is string s && s.EndsWith("Marked") || value as string == "Marked" ? FontAttributes.Bold : FontAttributes.None;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public class InvertBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

public class BoolToDoubleConverter : IValueConverter
{
    public double True { get; set; } = 1;
    public double False { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? this.True : this.False;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public class BoolToBoldConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? FontAttributes.Bold : FontAttributes.None;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>ConverterParameter "TrueKey|FalseKey", e.g. "Accent|Header" or "White|Text".</summary>
public class BoolToThemeColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var parts = (parameter as string ?? "Accent|Transparent").Split('|');
        return ThemeColors.Get(value is true ? parts[0] : parts.ElementAtOrDefault(1) ?? "Transparent");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>value == ConverterParameter (ribbon tab key) -> true.</summary>
public class RibbonTabVisibleConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Equals(value as string, parameter as string);
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public class RibbonTabBackgroundConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Equals(value as string, parameter as string) ? ThemeColors.Get("SegmentOn") : Colors.Transparent;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public class RibbonTabTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Equals(value as string, parameter as string) ? ThemeColors.Get("Text") : ThemeColors.Get("Subtle");
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A ribbon tab that is lit (true) draws at full strength; one with nothing to act on yet is dimmed.</summary>
public class RibbonTabLitConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? 1.0 : 0.45;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public class DriveIconConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is DriveEntry drive ? For(drive) : "database";

    public static string For(DriveEntry drive) => drive.Kind switch
    {
        DriveKind.Home => "home",
        DriveKind.Cloud => "cloud",
        DriveKind.Network => "wifi",
        DriveKind.Remote => drive.RootPath.StartsWith("s3:", StringComparison.Ordinal) || drive.RootPath.StartsWith("az:", StringComparison.Ordinal) ? "cloud" : "wifi",
        DriveKind.Special => drive.Name switch
        {
            "Downloads" => "download",
            "Documents" => "file-text",
            "Applications" => "rocket",
            // Android's shared storage
            "Download" => "download",
            "DCIM" or "Pictures" => "image",
            "Music" => "music",
            "Internal storage" => "database",
            _ => "folder"
        },
        _ => "database"
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

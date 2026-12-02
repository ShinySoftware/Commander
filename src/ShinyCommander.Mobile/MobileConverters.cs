using System.Globalization;

namespace ShinyCommander;

/// <summary>A row's second line: "12.4 KB · 2026-12-01 10:30" for a file, the date alone for a folder.</summary>
public class RowDetailConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not FileItemViewModel item || item.Entry.IsParentLink)
            return String.Empty;

        return item.IsDirectory || item.SizeText.Length == 0
            ? item.DateText
            : item.DateText.Length == 0 ? item.SizeText : $"{item.SizeText} · {item.DateText}";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A non-empty string -> true.</summary>
public class HasTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is string { Length: > 0 };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

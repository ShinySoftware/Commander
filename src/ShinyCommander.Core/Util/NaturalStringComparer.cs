namespace ShinyCommander.Core.Util;

/// <summary>
/// Case-insensitive natural order - runs of digits compare by value, so "file2" comes before "file10". The fallback for
/// platforms whose globalization has no CompareOptions.NumericOrdering (iOS).
/// </summary>
public sealed class NaturalStringComparer : StringComparer
{
    public static NaturalStringComparer Instance { get; } = new();

    public override int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x == null) return -1;
        if (y == null) return 1;

        var i = 0;
        var j = 0;
        while (i < x.Length && j < y.Length)
        {
            int result;
            if (Char.IsAsciiDigit(x[i]) && Char.IsAsciiDigit(y[j]))
            {
                var startX = i;
                var startY = j;
                while (i < x.Length && Char.IsAsciiDigit(x[i])) i++;
                while (j < y.Length && Char.IsAsciiDigit(y[j])) j++;
                result = CompareNumbers(x.AsSpan(startX, i - startX), y.AsSpan(startY, j - startY));
            }
            else
            {
                result = String.Compare(x, i, y, j, 1, StringComparison.CurrentCultureIgnoreCase);
                i++;
                j++;
            }

            if (result != 0)
                return result;
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }

    // by value without parsing (any length): fewer significant digits is smaller, then digit by digit
    static int CompareNumbers(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        a = a.TrimStart('0');
        b = b.TrimStart('0');
        if (a.Length != b.Length)
            return a.Length.CompareTo(b.Length);

        return a.SequenceCompareTo(b);
    }

    public override bool Equals(string? x, string? y) => this.Compare(x, y) == 0;

    public override int GetHashCode(string obj) => StringComparer.CurrentCultureIgnoreCase.GetHashCode(obj);
}

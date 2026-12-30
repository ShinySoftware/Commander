using System.Text.RegularExpressions;

namespace ShinyCommander.Core.Diagnostics;

/// <summary>
/// Takes what says what's on someone's computer out of text before it's reported - an exception's message, a log line:
/// paths, links, quoted names, the user's and computer's names, addresses. What's left says what went wrong, not where.
/// </summary>
/// <remarks>
/// Deliberately heavy handed: "Could not find file '/Users/sam/taxes.pdf'" becomes "Could not find file '&lt;path&gt;'".
/// A quoted word that reads like a parameter name (path, destinationFileName) is kept, as it says which argument
/// was wrong; anything else quoted is a name the user gave something.
/// </remarks>
public static partial class TelemetryScrubber
{
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string Scrub(string text)
    {
        if (String.IsNullOrEmpty(text))
            return text;

        var result = UrlPattern().Replace(text, "<url>");
        result = EmailPattern().Replace(result, "<email>");
        if (Home.Length > 1)
            result = result.Replace(Home, "~", OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        result = WindowsPathPattern().Replace(result, "<path>");
        result = UncPathPattern().Replace(result, "<path>");
        result = HomePathPattern().Replace(result, "<path>");
        result = UnixPathPattern().Replace(result, "<path>");
        result = QuotedPattern().Replace(result, Quoted);
        result = Ipv4Pattern().Replace(result, "<ip>");
        result = Word(result, Environment.UserName, "<user>");
        result = Word(result, Environment.MachineName, "<computer>");
        return result;
    }

    /// <summary>A quoted parameter name stays; any other quoted text - a file's or folder's name - goes.</summary>
    static string Quoted(Match match)
    {
        var inner = match.Groups["inner"].Value;
        if (inner == "<path>" || inner == "<url>" || ParameterName().IsMatch(inner))
            return match.Value;
        var quote = match.Groups["q"].Value;
        return $"{quote}<name>{(quote == "“" ? "”" : quote)}";
    }

    /// <summary>The user's or computer's name where it stands as a word of its own (a short one is left: it'd hit ordinary words).</summary>
    static string Word(string text, string word, string replacement)
        => word.Length < 3 ? text : Regex.Replace(text, $@"\b{Regex.Escape(word)}\b", replacement, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // scheme://anything - sftp://sam@nas.local/share, https://github.com/sam/private-repo
    [GeneratedRegex(@"\b[a-zA-Z][a-zA-Z0-9+.\-]*://[^\s'""<>]+")]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"\b[\w.+\-]+@[\w\-]+(\.[\w\-]+)+\b")]
    private static partial Regex EmailPattern();

    // A path's folders may have spaces in their names ("Secret Folder/") - a folder is known by the separator after it.
    // Its last part may too when it ends in an extension ("taxes 2026.pdf"); otherwise it ends at the first space, as
    // there's no telling the name from the sentence it's in.
    const string Name = @"[^\s'""<>/\\|]+(?: [^\s'""<>/\\|]+)*";
    const string Folders = @"(?:" + Name + @"[\\/])*";
    const string Last = @"(?:" + Name + @"\.[A-Za-z0-9]{1,8}\b|[^\s'""<>/\\|]+)?";

    // C:\Users\sam\..., D:/data/...
    [GeneratedRegex(@"\b[a-zA-Z]:[\\/]" + Folders + Last)]
    private static partial Regex WindowsPathPattern();

    // \\server\share\...
    [GeneratedRegex(@"\\\\" + Folders + Last)]
    private static partial Regex UncPathPattern();

    // ~/Documents/... (the home folder already turned into ~)
    [GeneratedRegex(@"~[\\/]" + Folders + Last)]
    private static partial Regex HomePathPattern();

    // /Users/sam/..., /mnt/data/x - not a lone "/", nor "a/b" or "1/2" in prose
    [GeneratedRegex(@"(?<![\w.:/<>~\\])/(?=[^\s'""<>/\\|])" + Folders + Last)]
    private static partial Regex UnixPathPattern();

    [GeneratedRegex(@"(?<q>['""“])(?<inner>[^'""“”\r\n]{1,300})['""”]")]
    private static partial Regex QuotedPattern();

    // path, sourceFileName, destDirName: lower camel case, letters only
    [GeneratedRegex(@"^[a-z]+([A-Z][a-z]+)*$")]
    private static partial Regex ParameterName();

    [GeneratedRegex(@"\b(25[0-5]|2[0-4]\d|1?\d?\d)(\.(25[0-5]|2[0-4]\d|1?\d?\d)){3}\b")]
    private static partial Regex Ipv4Pattern();
}

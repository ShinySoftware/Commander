using System.Diagnostics;
using System.Text;

namespace ShinyCommander.Core.Git;

/// <summary>What a git command printed and how it ended.</summary>
public sealed record GitResult(int ExitCode, string Output, string Error)
{
    public bool Ok => this.ExitCode == 0;

    /// <summary>The error to show: git's own words, or its output when it wrote its complaint there.</summary>
    public string Message => (this.Error.Trim().Length > 0 ? this.Error : this.Output).Trim();
}

/// <summary>A git command that didn't succeed - its message is git's.</summary>
public sealed class GitException(string message) : Exception(message);

/// <summary>
/// Runs the installed git. Desktop only - phones have none. On macOS the /usr/bin/git shim is only used when the
/// developer tools are really there: otherwise it pops the "install command line tools" dialog at the user.
/// </summary>
public static class GitCli
{
    static readonly Lazy<string?> Executable = new(Find);

    /// <summary>Overrides discovery (tests).</summary>
    public static string? ExecutableOverride { get; set; }

    public static string? Path => ExecutableOverride ?? Executable.Value;

    public static bool IsAvailable => Path != null;

    static string? Find()
    {
        if (OperatingSystem.IsIOS() || OperatingSystem.IsAndroid() || OperatingSystem.IsTvOS() || OperatingSystem.IsBrowser())
            return null;

        var name = OperatingSystem.IsWindows() ? "git.exe" : "git";
        var known = OperatingSystem.IsMacOS()
            ? new[] { "/opt/homebrew/bin/git", "/usr/local/bin/git" }
            : OperatingSystem.IsWindows()
                ? new[] { @"C:\Program Files\Git\cmd\git.exe", @"C:\Program Files (x86)\Git\cmd\git.exe" }
                : new[] { "/usr/bin/git", "/usr/local/bin/git" };

        var onPath = (Environment.GetEnvironmentVariable("PATH") ?? String.Empty)
            .Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => System.IO.Path.Combine(dir, name));

        return known.Concat(onPath).Where(File.Exists).FirstOrDefault(IsUsable);
    }

    static bool IsUsable(string path)
    {
        if (!OperatingSystem.IsMacOS() || path != "/usr/bin/git")
            return true;
        return Directory.Exists("/Library/Developer/CommandLineTools/usr/bin") || Directory.Exists("/Applications/Xcode.app");
    }

    /// <summary>
    /// Runs git in <paramref name="workDir"/>. <paramref name="onProgress"/> gets each line of stderr as it comes
    /// (git writes progress there, ending lines with \r); <paramref name="environment"/> adds variables.
    /// Never prompts: a missing credential fails instead of hanging on a terminal no one can see.
    /// </summary>
    public static async Task<GitResult> RunAsync(
        string workDir,
        IEnumerable<string> args,
        CancellationToken ct = default,
        Action<string>? onProgress = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var git = Path ?? throw new GitException("git isn't installed");
        var info = new ProcessStartInfo(git)
        {
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        info.Environment["LC_ALL"] = "C";
        if (environment != null)
        {
            foreach (var (key, value) in environment)
                info.Environment[key] = value;
        }

        using var process = Process.Start(info) ?? throw new GitException("git didn't start");
        process.StandardInput.Close();
        using var registration = ct.Register(() => Kill(process));

        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = ReadErrorAsync(process.StandardError, onProgress);
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        var result = new GitResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        ct.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>The same, throwing <see cref="GitException"/> unless git succeeds; its output.</summary>
    public static async Task<string> RunCheckedAsync(string workDir, IEnumerable<string> args, CancellationToken ct = default, Action<string>? onProgress = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var result = await RunAsync(workDir, args, ct, onProgress, environment).ConfigureAwait(false);
        return result.Ok ? result.Output : throw new GitException(result.Message.Length > 0 ? result.Message : $"git exited with {result.ExitCode}");
    }

    /// <summary>
    /// Runs git and writes what it prints, byte for byte, to <paramref name="target"/> (a file's contents at a
    /// revision may be an image). Throws <see cref="GitException"/> - and leaves no file - unless git succeeds.
    /// </summary>
    public static async Task SaveOutputAsync(string workDir, IEnumerable<string> args, string target, CancellationToken ct = default)
    {
        try
        {
            await using var file = File.Create(target);
            await RunToStreamAsync(workDir, args, file, null, ct).ConfigureAwait(false);
        }
        catch
        {
            File.Delete(target);
            throw;
        }
    }

    /// <summary>
    /// Runs git and hands back what it printed as bytes - a blob, which may be binary. <paramref name="input"/>, when
    /// given, is written to git's stdin first (git lfs smudge reads a pointer there). Throws unless git succeeds.
    /// </summary>
    public static async Task<byte[]> RunBytesAsync(string workDir, IEnumerable<string> args, byte[]? input = null, CancellationToken ct = default)
    {
        using var buffer = new MemoryStream();
        await RunToStreamAsync(workDir, args, buffer, input, ct).ConfigureAwait(false);
        return buffer.ToArray();
    }

    static async Task RunToStreamAsync(string workDir, IEnumerable<string> args, Stream output, byte[]? input, CancellationToken ct)
    {
        var git = Path ?? throw new GitException("git isn't installed");
        var info = new ProcessStartInfo(git)
        {
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        info.Environment["LC_ALL"] = "C";

        using var process = Process.Start(info) ?? throw new GitException("git didn't start");
        using var registration = ct.Register(() => Kill(process));

        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var copy = process.StandardOutput.BaseStream.CopyToAsync(output, CancellationToken.None);
        if (input != null)
        {
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(input, CancellationToken.None).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // git stopped reading - its exit code says why
            }
        }
        process.StandardInput.Close();
        await copy.ConfigureAwait(false);
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        var message = (await error.ConfigureAwait(false)).Trim();
        ct.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new GitException(message.Length > 0 ? message : $"git exited with {process.ExitCode}");
    }

    static async Task<string> ReadErrorAsync(StreamReader reader, Action<string>? onProgress)
    {
        var all = new StringBuilder();
        var line = new StringBuilder();
        var buffer = new char[1024];
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                var c = buffer[i];
                if (c is '\r' or '\n')
                {
                    if (line.Length > 0)
                    {
                        onProgress?.Invoke(line.ToString());
                        // progress lines repeat in place - only keep the finished ones
                        if (c == '\n')
                            all.AppendLine(line.ToString());
                    }
                    line.Clear();
                }
                else
                {
                    line.Append(c);
                }
            }
        }
        if (line.Length > 0)
        {
            onProgress?.Invoke(line.ToString());
            all.Append(line);
        }
        return all.ToString();
    }

    static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // gone already
        }
    }

    /// <summary>"Receiving objects:  45% (450/1000)" -> 0.45; null for lines without a percentage.</summary>
    public static double? ProgressFraction(string line)
    {
        var percent = line.IndexOf('%');
        if (percent <= 0)
            return null;

        var start = percent;
        while (start > 0 && Char.IsAsciiDigit(line[start - 1]))
            start--;
        return start < percent && Int32.TryParse(line.AsSpan(start, percent - start), out var value) ? value / 100.0 : null;
    }
}

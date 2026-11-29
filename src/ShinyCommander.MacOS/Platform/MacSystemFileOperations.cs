using System.Diagnostics;
using Foundation;
using Shiny;
using ShinyCommander.Core.Operations;
using ShinyCommander.Services;

namespace ShinyCommander;

/// <summary>
/// Copy and move done by Finder. <c>osascript</c> sends Finder the work, so Finder's own progress window shows and the
/// copy carries on if ShinyCommander quits. Finder can't be asked about a clash from a script (it fails instead), so clashes
/// are asked here first. Replacing goes to Finder; "keep both" is a <c>ditto</c> / <c>mv</c> to the new name in the same
/// script. Finder's scripted move copies when the target is on another volume, so the originals go to the Trash afterwards.
/// </summary>
[Singleton]
sealed class MacSystemFileOperations : ISystemFileOperations
{
    // argv: "copy" | "move", the target folder, then (flag, path, new name) per item. Flags: "n" plain, "r" replace,
    // "k" keep both (to the new name); a trailing "x" is a move to another volume (copied, then the original trashed).
    const string Script = """
        on run argv
            set isMove to (item 1 of argv) is "move"
            set destPath to item 2 of argv
            set plainItems to {}
            set replaceItems to {}
            set plainCopies to {}
            set replaceCopies to {}
            set trashAfter to {}
            repeat with i from 3 to (count of argv) by 3
                set flag to item i of argv
                set src to item (i + 1) of argv
                if flag starts with "k" then
                    set dst to quoted form of (destPath & "/" & (item (i + 2) of argv))
                    if isMove then
                        do shell script "/bin/mv -n " & quoted form of src & " " & dst
                    else
                        do shell script "/usr/bin/ditto " & quoted form of src & " " & dst
                    end if
                else
                    set f to (POSIX file src) as alias
                    set asCopy to (not isMove) or (flag ends with "x")
                    if flag ends with "x" then set end of trashAfter to f
                    if flag starts with "r" then
                        if asCopy then
                            set end of replaceCopies to f
                        else
                            set end of replaceItems to f
                        end if
                    else
                        if asCopy then
                            set end of plainCopies to f
                        else
                            set end of plainItems to f
                        end if
                    end if
                end if
            end repeat
            -- counted out here: inside the tell, count would be a question for Finder
            set nPlain to count of plainItems
            set nReplace to count of replaceItems
            set nPlainCopies to count of plainCopies
            set nReplaceCopies to count of replaceCopies
            set nTrash to count of trashAfter
            if nPlain + nReplace + nPlainCopies + nReplaceCopies = 0 then return
            set destFolder to (POSIX file destPath) as alias
            with timeout of 604800 seconds
                tell application "Finder"
                    if nPlain > 0 then move plainItems to destFolder
                    if nReplace > 0 then move replaceItems to destFolder with replacing
                    if nPlainCopies > 0 then duplicate plainCopies to destFolder
                    if nReplaceCopies > 0 then duplicate replaceCopies to destFolder with replacing
                    if nTrash > 0 then delete trashAfter
                end tell
            end timeout
        end run
        """;

    public string Name => "Finder";

    public async Task<OperationResult> TransferAsync(IReadOnlyList<string> sources, string targetDir, bool move, ConflictResolver onConflict)
    {
        var answers = new ConflictAnswers(onConflict);
        var targetVolume = Volume(targetDir);
        var args = new List<string> { move ? "move" : "copy", targetDir };
        var skipped = 0;

        foreach (var source in sources)
        {
            var target = Path.Combine(targetDir, Path.GetFileName(source.TrimEnd('/')));
            var crossVolume = move && Volume(source) != targetVolume ? "x" : String.Empty;

            // onto itself: Finder makes "name copy" for a copy, and a move there does nothing - no question either way
            var conflict = String.Equals(source, target, StringComparison.OrdinalIgnoreCase) ? null : ConflictAnswers.Between(source, target);
            var action = conflict == null ? (ConflictAction?)null : await answers.AskAsync(conflict);
            switch (action)
            {
                case ConflictAction.Skip:
                    skipped++;
                    break;

                case ConflictAction.KeepBoth:
                    args.AddRange(["k", source, Path.GetFileName(FileOperationService.UniqueName(target))]);
                    break;

                case ConflictAction.Overwrite:
                    args.AddRange(["r" + crossVolume, source, String.Empty]);
                    break;

                default:
                    args.AddRange(["n" + crossVolume, source, String.Empty]);
                    break;
            }
        }

        var count = sources.Count - skipped;
        if (count == 0)
            return new OperationResult(0, skipped, []);

        var error = await Run(args);
        return new OperationResult(error == null ? count : 0, skipped, error == null ? [] : [error]);
    }

    static ulong? Volume(string path)
    {
        try
        {
            return NSFileManager.DefaultManager.GetFileSystemAttributes(path)?.Number;
        }
        catch
        {
            return null;
        }
    }

    // null once Finder is done, otherwise what went wrong
    static async Task<string?> Run(IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo("/usr/bin/osascript")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(Script);
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        // never killed from here - the point is that it outlives us
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("osascript didn't start");
        var stderr = process.StandardError.ReadToEndAsync();
        await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        var message = (await stderr).Trim();

        if (process.ExitCode == 0)
            return null;

        // -128: stopped in Finder's window; -1743: not allowed to control Finder (Privacy & Security > Automation)
        if (message.Contains("(-128)"))
            throw new OperationCanceledException();
        if (message.Contains("(-1743)"))
            return L.SystemOps_NotAllowedFormat("Finder");

        return String.IsNullOrEmpty(message) ? L.SystemOps_FailedFormat("Finder", process.ExitCode) : message;
    }
}

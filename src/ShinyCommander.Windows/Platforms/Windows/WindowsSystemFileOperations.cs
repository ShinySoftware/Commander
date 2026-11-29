using System.Diagnostics;
using System.Text;
using Shiny;
using ShinyCommander.Core.Operations;
using ShinyCommander.Services;

namespace ShinyCommander;

/// <summary>
/// Copy and move done by Explorer's shell (SHFileOperation): its progress window, its replace / skip / keep both
/// questions and its undo. It runs in a PowerShell process of its own, so it carries on if ShinyCommander quits.
/// All the items go in one call, so there is one window for the lot.
/// </summary>
[Singleton]
sealed class WindowsSystemFileOperations : ISystemFileOperations
{
    const uint FoMove = 1;
    const uint FoCopy = 2;
    const int FofRenameOnCollision = 0x0008;
    const int FofAllowUndo = 0x0040;
    const int ErrorCancelled = 1223;

    // The paths come through the environment ('|' can't appear in a Windows path), never the command line.
    const string Script = """
        Add-Type -TypeDefinition @'
        using System;
        using System.Runtime.InteropServices;

        public static class ShinyShellTransfer
        {
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            struct SHFILEOPSTRUCT
            {
                public IntPtr hwnd;
                public uint wFunc;
                public string pFrom;
                public string pTo;
                public ushort fFlags;
                [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
                public IntPtr hNameMappings;
                public string lpszProgressTitle;
            }

            [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
            static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

            public static int Run(uint func, ushort flags, string from, string to)
            {
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = func,
                    fFlags = flags,
                    pFrom = String.Join("\0", from.Split('|')) + "\0\0",
                    pTo = to + "\0\0"
                };
                var result = SHFileOperation(ref op);
                if (result != 0)
                    return result;
                return op.fAnyOperationsAborted ? 1223 : 0;
            }
        }
        '@
        exit [ShinyShellTransfer]::Run([uint32]$env:SC_FUNC, [uint16]$env:SC_FLAGS, $env:SC_FROM, $env:SC_TO)
        """;

    public string Name => "Explorer";

    public async Task<OperationResult> TransferAsync(IReadOnlyList<string> sources, string targetDir, bool move, ConflictResolver onConflict)
    {
        // Explorer asks about clashes itself. Copying into the items' own folder makes "name - Copy", as a paste there does.
        var flags = FofAllowUndo;
        var target = Path.TrimEndingDirectorySeparator(targetDir);
        if (sources.Any(x => String.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(x)), target, StringComparison.OrdinalIgnoreCase)))
            flags |= FofRenameOnCollision;

        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-EncodedCommand");
        psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(Script)));
        psi.Environment["SC_FUNC"] = (move ? FoMove : FoCopy).ToString();
        psi.Environment["SC_FLAGS"] = flags.ToString();
        psi.Environment["SC_FROM"] = String.Join('|', sources);
        psi.Environment["SC_TO"] = target;

        // never killed from here - the point is that it outlives us
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("PowerShell didn't start");
        var stderr = process.StandardError.ReadToEndAsync();
        await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        var message = (await stderr).Trim();

        switch (process.ExitCode)
        {
            case 0:
                // Explorer's own skips aren't reported back - everything handed over counts as done
                return new OperationResult(sources.Count, 0, []);

            case ErrorCancelled:
                throw new OperationCanceledException();

            default:
                var error = String.IsNullOrEmpty(message) ? L.SystemOps_FailedFormat(this.Name, $"0x{process.ExitCode:X}") : message;
                return new OperationResult(0, 0, [error]);
        }
    }
}

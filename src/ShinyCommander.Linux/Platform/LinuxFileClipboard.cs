using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Shiny;
using ShinyCommander.Services;

namespace ShinyCommander;

/// <summary>
/// Files on the GTK clipboard, in the formats the file managers use: GNOME / Nautilus read and write
/// <c>x-special/gnome-copied-files</c> ("copy" or "cut", then one file:// URI a line); KDE / Dolphin use
/// <c>text/uri-list</c> with <c>application/x-kde-cutselection</c> = "1" for a cut. Everything is offered on a copy
/// or cut; a paste reads GNOME's first, then KDE's.
/// <para>
/// Straight to GDK: GirCore binds neither <c>gdk_clipboard_read_async</c> nor <c>gdk_content_provider_new_union</c>.
/// </para>
/// </summary>
[Singleton]
sealed partial class LinuxFileClipboard : IFileClipboard
{
    const string Gtk = "libgtk-4.so.1";
    const string GObject = "libgobject-2.0.so.0";
    const string GLib = "libglib-2.0.so.0";
    const string Gio = "libgio-2.0.so.0";

    const string GnomeFiles = "x-special/gnome-copied-files";
    const string UriList = "text/uri-list";
    const string KdeCut = "application/x-kde-cutselection";
    const string PlainText = "text/plain;charset=utf-8";

    // what we last put there - GDK serves our own content from the main loop, so it can't be read back synchronously
    ClipboardFiles last = ClipboardFiles.None;

    public bool HasFiles
    {
        get
        {
            var clipboard = Clipboard();
            if (clipboard == IntPtr.Zero)
                return false;
            if (gdk_clipboard_is_local(clipboard))
                return this.last.Paths.Count > 0;

            var formats = gdk_clipboard_get_formats(clipboard);
            return formats != IntPtr.Zero && (gdk_content_formats_contain_mime_type(formats, GnomeFiles) || gdk_content_formats_contain_mime_type(formats, UriList));
        }
    }

    public bool CanCut => true;

    public async Task<ClipboardFiles> GetFilesAsync()
    {
        var clipboard = Clipboard();
        if (clipboard == IntPtr.Zero)
            return ClipboardFiles.None;
        if (gdk_clipboard_is_local(clipboard))
            return this.last;

        var formats = gdk_clipboard_get_formats(clipboard);
        if (formats == IntPtr.Zero)
            return ClipboardFiles.None;

        // GNOME: "copy" / "cut", then the URIs
        if (gdk_content_formats_contain_mime_type(formats, GnomeFiles))
        {
            var lines = Lines(await Read(clipboard, GnomeFiles));
            if (lines.Count == 0)
                return ClipboardFiles.None;
            return new ClipboardFiles(Paths(lines.Skip(1)), lines[0] == "cut");
        }

        if (!gdk_content_formats_contain_mime_type(formats, UriList))
            return ClipboardFiles.None;

        // KDE: the URIs, with a cut flagged beside them
        var paths = Paths(Lines(await Read(clipboard, UriList)).Where(x => !x.StartsWith('#')));
        var cut = gdk_content_formats_contain_mime_type(formats, KdeCut) && (await Read(clipboard, KdeCut)).Trim() == "1";
        return new ClipboardFiles(paths, cut);
    }

    public Task SetFilesAsync(IReadOnlyList<string> paths, bool cut)
    {
        var clipboard = Clipboard();
        if (clipboard == IntPtr.Zero)
            throw new InvalidOperationException("No clipboard - is there a display?");

        var uris = paths.Select(ToUri).ToList();
        var content = new List<(string Mime, string Text)>
        {
            (GnomeFiles, (cut ? "cut" : "copy") + "\n" + String.Join('\n', uris)),
            (UriList, String.Concat(uris.Select(x => x + "\r\n"))),
            (PlainText, String.Join('\n', paths))
        };
        if (cut)
            content.Add((KdeCut, "1"));

        // the union takes the providers over; the clipboard keeps its own reference to the union
        var providers = content.Select(x => Provider(x.Mime, x.Text)).ToArray();
        var union = gdk_content_provider_new_union(providers, (nuint)providers.Length);
        gdk_clipboard_set_content(clipboard, union);
        g_object_unref(union);
        this.last = new ClipboardFiles(paths.ToList(), cut);
        return Task.CompletedTask;
    }

    public void Clear()
    {
        var clipboard = Clipboard();
        if (clipboard != IntPtr.Zero)
            gdk_clipboard_set_content(clipboard, IntPtr.Zero);
        this.last = ClipboardFiles.None;
    }

    static IntPtr Clipboard()
    {
        var display = gdk_display_get_default();
        return display == IntPtr.Zero ? IntPtr.Zero : gdk_display_get_clipboard(display);
    }

    static IntPtr Provider(string mime, string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var bytes = g_bytes_new(data, (nuint)data.Length);
        var provider = gdk_content_provider_new_for_bytes(mime, bytes);
        g_bytes_unref(bytes);
        return provider;
    }

    // file:///home/me/a%20b.txt - each segment escaped, so '#', '?' and '%' in names survive
    static string ToUri(string path) => "file://" + String.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    static List<string> Lines(string text) => text
        .Split('\n')
        .Select(x => x.Trim('\r', ' ', '\0'))
        .Where(x => x.Length > 0)
        .ToList();

    static List<string> Paths(IEnumerable<string> uris) => uris
        .Select(x => Uri.TryCreate(x, UriKind.Absolute, out var uri) ? uri : null)
        .Where(x => x is { IsFile: true })
        .Select(x => x!.LocalPath)
        .ToList();

    // gdk_clipboard_read_async: the callback hands over a GInputStream, drained off the UI thread
    static Task<string> Read(IntPtr clipboard, string mime)
    {
        var state = new ReadState(mime);
        var handle = GCHandle.Alloc(state);
        unsafe
        {
            gdk_clipboard_read_async(clipboard, state.MimeTypes, 0, IntPtr.Zero, &OnRead, GCHandle.ToIntPtr(handle));
        }
        return state.Result.Task;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnRead(IntPtr source, IntPtr result, IntPtr userData)
    {
        var handle = GCHandle.FromIntPtr(userData);
        var state = (ReadState)handle.Target!;
        handle.Free();
        state.Dispose();

        var stream = gdk_clipboard_read_finish(source, result, out _, out var error);
        if (stream == IntPtr.Zero)
        {
            if (error != IntPtr.Zero)
                g_error_free(error);
            state.Result.TrySetResult(String.Empty);
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                state.Result.TrySetResult(Drain(stream));
            }
            catch (Exception ex)
            {
                state.Result.TrySetException(ex);
            }
            finally
            {
                g_object_unref(stream);
            }
        });
    }

    static string Drain(IntPtr stream)
    {
        var all = new MemoryStream();
        var buffer = new byte[16 * 1024];
        var read = 1L;
        while (read > 0)
        {
            read = (long)g_input_stream_read(stream, buffer, (nuint)buffer.Length, IntPtr.Zero, out var error);
            if (read < 0)
            {
                if (error != IntPtr.Zero)
                    g_error_free(error);
                break;
            }
            all.Write(buffer, 0, (int)read);
        }
        g_input_stream_close(stream, IntPtr.Zero, out var closeError);
        if (closeError != IntPtr.Zero)
            g_error_free(closeError);
        return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
    }

    // the NULL-terminated mime type array GDK reads, kept until the read is done
    sealed class ReadState : IDisposable
    {
        readonly IntPtr mime;

        public ReadState(string mime)
        {
            this.mime = Marshal.StringToCoTaskMemUTF8(mime);
            this.MimeTypes = Marshal.AllocCoTaskMem(IntPtr.Size * 2);
            Marshal.WriteIntPtr(this.MimeTypes, 0, this.mime);
            Marshal.WriteIntPtr(this.MimeTypes, IntPtr.Size, IntPtr.Zero);
        }

        public IntPtr MimeTypes { get; }
        public TaskCompletionSource<string> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose()
        {
            Marshal.FreeCoTaskMem(this.MimeTypes);
            Marshal.FreeCoTaskMem(this.mime);
        }
    }

    [LibraryImport(Gtk)]
    private static partial IntPtr gdk_display_get_default();

    [LibraryImport(Gtk)]
    private static partial IntPtr gdk_display_get_clipboard(IntPtr display);

    [LibraryImport(Gtk)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool gdk_clipboard_is_local(IntPtr clipboard);

    [LibraryImport(Gtk)]
    private static partial IntPtr gdk_clipboard_get_formats(IntPtr clipboard);

    [LibraryImport(Gtk, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool gdk_content_formats_contain_mime_type(IntPtr formats, string mimeType);

    [LibraryImport(Gtk)]
    private static unsafe partial void gdk_clipboard_read_async(IntPtr clipboard, IntPtr mimeTypes, int ioPriority, IntPtr cancellable, delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void> callback, IntPtr userData);

    [LibraryImport(Gtk)]
    private static partial IntPtr gdk_clipboard_read_finish(IntPtr clipboard, IntPtr result, out IntPtr outMimeType, out IntPtr error);

    [LibraryImport(Gtk)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool gdk_clipboard_set_content(IntPtr clipboard, IntPtr provider);

    [LibraryImport(Gtk, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr gdk_content_provider_new_for_bytes(string mimeType, IntPtr bytes);

    [LibraryImport(Gtk)]
    private static partial IntPtr gdk_content_provider_new_union([In] IntPtr[] providers, nuint count);

    [LibraryImport(GLib)]
    private static partial IntPtr g_bytes_new([In] byte[] data, nuint size);

    [LibraryImport(GLib)]
    private static partial void g_bytes_unref(IntPtr bytes);

    [LibraryImport(GLib)]
    private static partial void g_error_free(IntPtr error);

    [LibraryImport(GObject)]
    private static partial void g_object_unref(IntPtr obj);

    [LibraryImport(Gio)]
    private static partial nint g_input_stream_read(IntPtr stream, [Out] byte[] buffer, nuint count, IntPtr cancellable, out IntPtr error);

    [LibraryImport(Gio)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool g_input_stream_close(IntPtr stream, IntPtr cancellable, out IntPtr error);
}

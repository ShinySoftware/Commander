#if DEBUG && SHINYCOMMANDER_DEVFLOW
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ICommand = System.Windows.Input.ICommand;
using Microsoft.Maui.DevFlow.Agent.Core;
using Shiny.Controls.Keyboard;

namespace ShinyCommander.Testing;

/// <summary>
/// DevFlow agent tools for the UI test suite, under the <c>org.shiny.commander</c> extension namespace:
/// <c>maui devflow extensions call org.shiny.commander &lt;tool&gt; '{json}'</c>.
/// <para>
/// DevFlow can tap and fill, but it cannot press keys - and ShinyCommander is a keyboard program. <c>key</c> feeds
/// real key strokes into Shiny's shortcut engine (the same entry point the AppKit/GTK key sources use), so a test
/// exercises the actual keymap: gesture parsing, CanExecute hand-back to the command line, TextInput rules.
/// Every mutating tool waits for the app to settle (listings loaded, operations finished) and returns the state.
/// </para>
/// </summary>
public static class UiTestHooks
{
    const string Namespace = "org.shiny.commander";

    public static void Register(AgentOptions options)
    {
        if (!UiTestMode.IsEnabled)
            return;

        var ext = options.RegisterExtension(Namespace, "ShinyCommander UI test hooks", 1);
        Map(ext, "state", "Panels, cursor, marks, dialogs and page - the whole observable app state", (_, _) => Task.FromResult<object>(true));
        Map(ext, "diag", "Turn the expensive state diagnostics (native view counts) on or off: { on = true }", (_, a) =>
        {
            diagnostics = !(a.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False);
            return Task.FromResult<object>(true);
        });
        Map(ext, "key", "Press a gesture through Shiny's shortcut engine: { gesture, textFocused = true }", Key);
        Map(ext, "type", "Replace the command line text: { text }", TypeText);
        Map(ext, "navigate", "Navigate a panel: { side = active, path }", Navigate);
        Map(ext, "cursor", "Activate a panel and put its cursor on an item: { side = active, name }", Cursor);
        Map(ext, "open_real", "Open a file in its app the way a double-click does, past test mode's recording (really opens it): { path }", OpenReal);
        Map(ext, "inline_name", "Type into the in-place name editor (F2, Rename tab…): { text, enter = true }", InlineName);
        Map(ext, "mark", "Mark items by name in the active panel: { names: [] }", Mark);
        Map(ext, "command", "Execute a MainViewModel command by name (without the Command suffix): { name, parameter }", Command);
        Map(ext, "answer", "Queue dialog answers: { answers: [] }", Answer);
        Map(ext, "reset", "Known state for the next test: { left, right }", Reset);
        Map(ext, "hold_job", "Start a background job that runs until stopped (or { seconds = 30 }) - Settle doesn't wait for it", HoldJob);
        Map(ext, "job", "Act on a job in the jobs pane, newest first: { index = 0, action = stop|goto|dismiss|errors|clear }", JobAction);
        Map(ext, "close_window", "Press the main window's close button (macOS) - the quit guard may stop it", CloseWindow);
        Map(ext, "sharing_png", "The Sharing window drawn by AppKit, as base64 PNG (DevFlow can't capture a page whose figures are moving)", SharingPng);
        Map(ext, "update_window", "Open the update window for a made-up release: { missed = true } shows three releases' notes, false one; { close = true } closes it", UpdateWindow);
        Map(ext, "theme", "Light or dark for the whole app: { name = light|dark|unspecified }", (_, a) =>
        {
            var name = a.TryGetProperty("name", out var n) ? n.GetString() : null;
            Application.Current!.UserAppTheme = Enum.TryParse<AppTheme>(name, true, out var theme) ? theme : AppTheme.Unspecified;
            return Task.FromResult<object>(true);
        });
        Map(ext, "update_png", "The update window drawn by AppKit, as base64 PNG", (_, _) => Task.FromResult<object>(WindowPng((Application.Current as App)?.UpdateWindow)));
        Map(ext, "window_png", "The main window drawn by AppKit with its titlebar, as base64 PNG", (_, _) => Task.FromResult<object>(WindowPng(Application.Current?.Windows.FirstOrDefault(), frame: true)));
        Map(ext, "sharing", "The shared folders: { port, running, shares: [{ name, id, link, dav, key }] }; { close = true } stops every share and closes the Sharing window", Sharing);
        Map(ext, "culture", "Switch the UI language live: { name = \"fr\" } - text already on screen stays; new pages and dialogs use it. Reset goes back to en", SetCulture);
        Map(ext, "connection", "Save a remote connection (in-memory settings, memory keychain): { protocol, name, host, port, user, secret, start, keyFile, region, endpoint } - returns its start path; { remove = name } deletes one", (_, a) =>
        {
            var connections = Service<RemoteConnections>();
            if (a.TryGetProperty("remove", out var remove))
            {
                foreach (var doomed in connections.All.Where(x => x.Name == remove.GetString()).ToList())
                    connections.Remove(doomed).GetAwaiter().GetResult();
                return Task.FromResult<object>(true);
            }

            string? Text(string name) => a.TryGetProperty(name, out var v) ? v.GetString() : null;
            var connection = new RemoteConnection
            {
                Name = Text("name") ?? "test",
                Protocol = Enum.Parse<RemoteProtocol>(Text("protocol") ?? "WebDav", true),
                Host = Text("host") ?? "127.0.0.1",
                Port = a.TryGetProperty("port", out var port) ? port.GetInt32() : 0,
                UserName = Text("user") ?? String.Empty,
                StartPath = Text("start") ?? "/",
                KeyFile = Text("keyFile"),
                Region = Text("region"),
                Endpoint = Text("endpoint")
            };
            connections.Save(connection, Text("secret"));
            return Task.FromResult<object>(connection.StartUri);
        });
        Map(ext, "github_sample", "Fill the open code hosting page with made-up pull requests and select one (no network): { tab = 0 }", (_, a) =>
        {
            if (OpenMode<ForgeViewModel>() is not { } vm)
                throw new InvalidOperationException("code hosting isn't open in a panel or as a page");
            vm.ShowSample(a.TryGetProperty("detail", out var d) ? d.GetInt32() : 0);
            return Task.FromResult<object>(true);
        });
        Map(ext, "clone_sample", "Fill the open Clone page with made-up accounts and repositories (no network)", (_, _) =>
        {
            if (OpenMode<CloneViewModel>() is not { } vm)
                throw new InvalidOperationException("Clone isn't open in a panel or as a page");
            vm.ShowSample();
            return Task.FromResult<object>(true);
        });
        Map(ext, "use_trash", "Deletes go to the (test) trash until reset: { on = true }", (_, a) =>
        {
            Service<AppSettings>().UseTrash = !(a.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False);
            return Task.FromResult<object>(true);
        });
        Map(ext, "telemetry", "Telemetry: { usage = true } turns usage on (as Settings does), { error = true } logs an error whose message names a file in the home folder - for checking what reaches Glint", (_, a) =>
        {
            if (a.TryGetProperty("usage", out var usage))
                Service<AppSettings>().ShareUsage = usage.ValueKind != JsonValueKind.False;
            if (a.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.True)
            {
                var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Secret Folder", "taxes-2026.pdf");
                Service<Microsoft.Extensions.Logging.ILoggerFactory>().CreateLogger("ShinyCommander.Telemetry")
                    .LogError(new FileNotFoundException($"Could not find file '{file}'."), "Opening {Path} failed", file);
            }
            return Task.FromResult<object>(true);
        });
        Map(ext, "show_tabs", "Folder tabs on or off, as the Settings switch does it, until reset: { on = true }", async (main, a) =>
        {
            Service<AppSettings>().HideTabs = a.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False;
            await main.Left.RefreshShowTabsAsync();
            await main.Right.RefreshShowTabsAsync();
            return (object)true;
        });
        Map(ext, "motion_icons", "Motion (line) file icons on or off, as the Settings switch does it, until reset: { on = true }", async (main, a) =>
        {
            Service<AppSettings>().MotionFileIcons = !(a.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False);
            await (main.Left.ActiveTab?.RefreshAsync() ?? Task.CompletedTask);
            await (main.Right.ActiveTab?.RefreshAsync() ?? Task.CompletedTask);
            return (object)true;
        });
        Map(ext, "previewer", "A preview plugin on or off, as its Settings switch does it, until reset: { key, on = true }", (main, a) =>
        {
            var previewers = Service<FilePreviewers>();
            var previewer = previewers.All.Single(x => x.Key == Str(a, "key"));
            previewers.SetEnabled(previewer, !(a.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False));
            return Task.FromResult((object)true);
        });
        Map(ext, "preview_js", "Runs JavaScript in the preview panel's web view (HTML / PDF previews) and returns the result: { script }", PreviewJs);
        Map(ext, "click_at", "A real mouse click (macOS): mouse down/up NSEvents through the window at page point { x, y, secondary = false, clicks = 1, modifiers = \"shift+cmd\" } - AppKit hit-testing and all. Returns the native view under it (hit) and the MAUI elements behind it (element)", ClickAt);
        Map(ext, "drag_from", "Drag and drop (macOS): the files a drag started at page point { x, y } would carry - real hit testing, no drag session", DragFrom);
        Map(ext, "drop_at", "Drag and drop (macOS): drops { paths: [...], allowed = \"copy+move\" } at page point { x, y } as a drag from Finder would - the operation it chose, or none", DropAt);
        Map(ext, "real_dialogs", "Show the real dialogs instead of answering from the queue: { on = true }", RealDialogs);
        ext.MapTool("state_now", "The state without waiting for the app to settle (while a real dialog is open)", "POST", "state_now",
            async _ => HttpResponse.Json(await MainThread.InvokeOnMainThreadAsync(() => new { result = (object)true, state = Snapshot(MainViewModel.Current!) })));
    }

    static void Map(AgentExtension ext, string name, string description, Func<MainViewModel, JsonElement, Task<object>> action)
        => ext.MapTool(name, description, "POST", name, async request =>
        {
            try
            {
                using var doc = JsonDocument.Parse(String.IsNullOrWhiteSpace(request.Body) ? "{}" : request.Body);
                var args = doc.RootElement.Clone();
                var result = await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    var main = MainViewModel.Current ?? throw new InvalidOperationException("MainViewModel not created yet");
                    var r = await action(main, args);
                    await Settle(main);
                    return new { result = r, state = Snapshot(main) };
                });
                return HttpResponse.Json(result);
            }
            catch (Exception ex)
            {
                // the client only sees "500" - the whole story goes to the app log (artifacts/app.log)
                Console.Error.WriteLine($"[uitest hook] {name} failed: {ex}");
                return HttpResponse.Error($"{name}: {ex.GetType().Name}: {ex.Message}", 500, details: ex.ToString());
            }
        });

    static T Service<T>() where T : notnull => IPlatformApplication.Current!.Services.GetRequiredService<T>();

    // straight to WKWebView: MAUI's EvaluateJavaScriptAsync wraps the script in eval(), which the HTML preview's
    // script-src 'none' policy refuses
    static async Task<object> PreviewJs(MainViewModel main, JsonElement args)
    {
        var script = Str(args, "script") ?? "document.body.innerText";
#if MACOS_APPKIT
        if (main.Preview.PluginView?.Handler?.PlatformView is WebKit.WKWebView web)
        {
            var result = await web.EvaluateJavaScriptAsync(script);
            return result?.ToString() ?? "(null)";
        }
#endif
        return main.Preview.PluginView is WebView view ? (object)(await view.EvaluateJavaScriptAsync(script) ?? "(null)") : "(no web view)";
    }

    static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static PanelViewModel Panel(MainViewModel main, JsonElement args) => Str(args, "side")?.ToLowerInvariant() switch
    {
        "left" => main.Left,
        "right" => main.Right,
        _ => main.ActivePanel
    };

    /// <summary>Waits until both listings are loaded, no operation is running and the quick view has loaded.</summary>
    static async Task Settle(MainViewModel main, int timeoutMs = 20_000)
    {
        await Task.Delay(30);
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var busy = (main.IsOperationRunning && !OnlyHeldJobs(main))
                || main.IsCommandRunning
                || main.Left.ActiveTab?.IsLoading == true
                || main.Right.ActiveTab?.IsLoading == true
                || main.Left.ActiveTab?.IsReadingMetadata == true
                || main.Right.ActiveTab?.IsReadingMetadata == true
                || main.Preview.IsLoading;
            if (!busy)
                break;
            await Task.Delay(25);
        }
        await Task.Delay(30); // let dispatched follow-ups (cursor scroll, quick view debounce) run
    }

    const string HoldTitle = "Test hold";

    // a hold_job runs until a test stops it - waiting for it would only time out
    static bool OnlyHeldJobs(MainViewModel main)
    {
        var running = main.Jobs.Jobs.Where(x => x.IsRunning).ToList();
        return running.Count > 0 && running.Count == main.Jobs.PendingCount && running.All(x => x.Title == HoldTitle);
    }

    // --- tools ----------------------------------------------------------------------------------

    static KeyboardShortcutEngine Engine
        => (KeyboardShortcutEngine)Type.GetType("Shiny.Maui.Controls.KeyboardShortcutManager, Shiny.Maui.Controls", true)!
            .GetProperty("Engine", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;

    static async Task<object> Key(MainViewModel main, JsonElement args)
    {
        var gesture = KeyGesture.Parse(Str(args, "gesture") ?? throw new ArgumentException("gesture is required"));
        // the command line normally has focus in ShinyCommander, so strokes arrive "while typing" unless told otherwise
        var textFocused = !(args.TryGetProperty("textFocused", out var tf) && tf.ValueKind == JsonValueKind.False);
        var engine = Engine;
        var window = Application.Current?.Windows.FirstOrDefault();
        var handled = false;

        foreach (var chord in gesture.Chords)
        {
            var mods = chord.Modifiers.Resolve(engine.Platform);
            var (code, ch) = chord.Kind switch
            {
                KeyKind.Letter => ("Key" + chord.Key, mods.HasFlag(KeyModifiers.Shift) ? chord.Key : chord.Key.ToLowerInvariant()),
                KeyKind.Digit => ("Digit" + chord.Key, chord.Key),
                KeyKind.Character => ((string?)null, chord.Key),
                _ => (chord.Key, chord.Key == "Space" ? " " : (string?)null)
            };
            var down = new KeyStroke { Code = code, Character = ch, Modifiers = mods, IsTextInputFocused = textFocused };
            handled |= engine.Process(down, window);
            engine.Process(down with { IsKeyUp = true }, window);
            await Task.Delay(10);
        }

        // a shortcut's command may be async (copy, navigate) - give it a moment to start before settling
        await Task.Delay(60);
        return new { handled };
    }

    static Task<object> TypeText(MainViewModel main, JsonElement args)
    {
        main.CommandText = Str(args, "text") ?? String.Empty;
        return Task.FromResult<object>(true);
    }

    static async Task<object> Navigate(MainViewModel main, JsonElement args)
    {
        var panel = Panel(main, args);
        await panel.NavigateAsync(Str(args, "path") ?? throw new ArgumentException("path is required"));
        return true;
    }

    // test mode records what a double-click opens instead of opening it - this one goes all the way, through the
    // platform launcher, to check that last step
    static async Task<object> OpenReal(MainViewModel main, JsonElement args)
    {
        var path = Str(args, "path") ?? throw new ArgumentException("path is required");
        if (ShinyCommander.Core.Platform.ShellLauncher.Native is not { } native)
            throw new InvalidOperationException("no native launcher on this platform");
        return new { opened = await native.OpenAsync(path) };
    }

    // what typing does - DevFlow's fill ends editing on the native field, which commits an in-place edit before Enter.
    // Enter commits the way Return does; a synthetic Completed would look like AppKit's spurious one and be ignored
    static Task<object> InlineName(MainViewModel main, JsonElement args)
    {
        var root = Application.Current?.Windows.FirstOrDefault()?.Page as IVisualTreeElement ?? throw new InvalidOperationException("no page");
        var entry = Descendants(root).OfType<Entry>().FirstOrDefault(x => x.AutomationId?.EndsWith("InlineName", StringComparison.Ordinal) == true)
            ?? throw new InvalidOperationException("no name is being edited in place");
        entry.Text = Str(args, "text") ?? String.Empty;
        if (!(args.TryGetProperty("enter", out var enter) && enter.ValueKind == JsonValueKind.False))
            main.CommitInlineEdit(entry.Text);
        return Task.FromResult<object>(true);
    }

    static Task<object> Cursor(MainViewModel main, JsonElement args)
    {
        var panel = Panel(main, args);
        main.Activate(panel);
        var tab = panel.ActiveTab ?? throw new InvalidOperationException("panel has no tab");
        var name = Str(args, "name") ?? throw new ArgumentException("name is required");
        var item = tab.Items.FirstOrDefault(x => x.Entry.Name == name) ?? throw new ArgumentException($"'{name}' is not in {tab.Path}");
        tab.SetCursor(item);
        return Task.FromResult<object>(true);
    }

    static Task<object> Mark(MainViewModel main, JsonElement args)
    {
        var tab = main.ActivePanel.ActiveTab ?? throw new InvalidOperationException("panel has no tab");
        foreach (var n in args.GetProperty("names").EnumerateArray())
        {
            var item = tab.Items.FirstOrDefault(x => x.Entry.Name == n.GetString()) ?? throw new ArgumentException($"'{n.GetString()}' is not in {tab.Path}");
            if (!item.IsMarked)
                tab.ToggleMark(item);
        }
        return Task.FromResult<object>(true);
    }

    static async Task<object> Command(MainViewModel main, JsonElement args)
    {
        var name = Str(args, "name") ?? throw new ArgumentException("name is required");
        var parameter = Str(args, "parameter");
        var target = name.StartsWith("panel.", StringComparison.Ordinal) ? (object)main.ActivePanel : main;
        var prop = target.GetType().GetProperty(name.Replace("panel.", String.Empty) + "Command") ?? throw new ArgumentException($"no command '{name}'");
        var command = (ICommand)prop.GetValue(target)!;
        if (!command.CanExecute(parameter))
            return new { executed = false };

        if (command is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand async)
            await async.ExecuteAsync(parameter);
        else
            command.Execute(parameter);
        return new { executed = true };
    }

    static Task<object> HoldJob(MainViewModel main, JsonElement args)
    {
        var seconds = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("seconds", out var s) ? s.GetInt32() : 30;
        // reports like a real copy - 40 files, 3 GB, at a steady pace - so the speed and time left have something to show
        const int files = 40;
        const long total = 3L * 1024 * 1024 * 1024;
        main.Jobs.Start(HoldTitle, FileOperationKind.Copy, null, async (progress, ct) =>
        {
            var steps = seconds * 10;
            for (var i = 0; i < steps; i++)
            {
                await Task.Delay(100, ct);
                var done = i * files / steps;
                progress.Report(new OperationProgress(FileOperationKind.Copy, $"held/file-{done + 1:00}.bin", total * i / steps, total, done, files));
            }
            return new OperationResult(files, 0, []);
        });
        return Task.FromResult<object>(true);
    }

    static async Task<object> JobAction(MainViewModel main, JsonElement args)
    {
        var action = Str(args, "action") ?? throw new ArgumentException("action is required");
        if (action == "clear")
        {
            main.ClearCompletedJobsCommand.Execute(null);
            return true;
        }

        var index = args.TryGetProperty("index", out var i) ? i.GetInt32() : 0;
        var job = main.Jobs.Jobs.ElementAtOrDefault(index) ?? throw new ArgumentException($"no job {index} (there are {main.Jobs.Jobs.Count})");
        switch (action)
        {
            case "stop":
                main.StopJobCommand.Execute(job);
                await job.Completion;
                break;
            case "goto":
                await main.GoToJobCommand.ExecuteAsync(job);
                break;
            case "dismiss":
                main.DismissJobCommand.Execute(job);
                break;
            case "errors":
                await main.ShowJobErrorsCommand.ExecuteAsync(job);
                break;
            default:
                throw new ArgumentException($"unknown action '{action}'");
        }
        return true;
    }

    static async Task<object> CloseWindow(MainViewModel main, JsonElement args)
    {
#if MACOS_APPKIT
        if (Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView is AppKit.NSWindow ns)
        {
            // what the red button does: ask the delegate, close if it agrees
            var closing = ns.Delegate?.WindowShouldClose(ns) ?? true;
            await Task.Delay(100); // the guard's question is asked asynchronously
            return new { closing };
        }
#endif
        await Task.CompletedTask;
        throw new NotSupportedException("close_window is macOS only");
    }

    static Task<object> SetCulture(MainViewModel main, JsonElement args)
    {
        Strings.ApplyLanguage(Str(args, "name") ?? "en");
        return Task.FromResult<object>(System.Globalization.CultureInfo.CurrentUICulture.Name);
    }

    static async Task<object> ClickAt(MainViewModel main, JsonElement args)
    {
#if MACOS_APPKIT
        var x = args.GetProperty("x").GetDouble();
        var y = args.GetProperty("y").GetDouble();
        if (Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView is not AppKit.NSWindow ns || ns.ContentView is not { } content)
            throw new InvalidOperationException("no window");

        // page points are top-down from the content view; window coordinates are bottom-up
        var point = new CoreGraphics.CGPoint(x, content.Frame.Height - y);
        var hit = content.Superview?.HitTest(point);
        var chain = new List<string>();
        for (var v = hit; v != null && chain.Count < 12; v = v.Superview)
            chain.Add(v.GetType().Name);
        if (args.TryGetProperty("hitOnly", out var ho) && ho.GetBoolean())
            return new { hit = String.Join(" < ", chain), element = HitElement(hit) };

        // a button's mouseDown tracks the mouse in a loop until mouse-up arrives from the event queue - so queue the up
        // first, then deliver the down. The up is stamped after the down: a click gesture recognizer (what a MAUI tap is on
        // AppKit) ignores an up that predates its down
        var secondary = args.TryGetProperty("secondary", out var sec) && sec.GetBoolean();
        // clicks = 2 is a double-click: a second down/up pair with AppKit's click count at 2
        var clicks = args.TryGetProperty("clicks", out var c) ? c.GetInt32() : 1;
        // modifiers = "shift", "cmd", "shift+cmd", ... - held for the click (Shift / ⌘ selection)
        var keys = (Str(args, "modifiers") ?? String.Empty).ToLowerInvariant();
        var flags = (AppKit.NSEventModifierMask)0;
        if (keys.Contains("shift"))
            flags |= AppKit.NSEventModifierMask.ShiftKeyMask;
        if (keys.Contains("cmd"))
            flags |= AppKit.NSEventModifierMask.CommandKeyMask;
        if (keys.Contains("alt"))
            flags |= AppKit.NSEventModifierMask.AlternateKeyMask;
        // a click on an inactive app's window only brings it forward (AppKit's first click) - unless ⌘ is held. The test
        // app is usually behind whatever you're doing, so bring it forward the way a first click would have
        if (!AppKit.NSApplication.SharedApplication.Active || !ns.IsKeyWindow)
        {
#pragma warning disable CA1422 // the cooperative Activate() is refused while another app is in front
            AppKit.NSApplication.SharedApplication.ActivateIgnoringOtherApps(true);
#pragma warning restore CA1422
            ns.MakeKeyAndOrderFront(null);
            // activation lands a moment later; a click before then is still a first click
            for (var wait = 0; wait < 20 && !(AppKit.NSApplication.SharedApplication.Active && ns.IsKeyWindow); wait++)
                await Task.Delay(100);
            await Task.Delay(200);
        }
        for (var i = 1; i <= clicks; i++)
        {
            var now = NSProcessInfoUptime();
            var down = AppKit.NSEvent.MouseEvent(secondary ? AppKit.NSEventType.RightMouseDown : AppKit.NSEventType.LeftMouseDown, point, flags, now, ns.WindowNumber, null, 0, i, 1f);
            var up = AppKit.NSEvent.MouseEvent(secondary ? AppKit.NSEventType.RightMouseUp : AppKit.NSEventType.LeftMouseUp, point, flags, now + 0.05, ns.WindowNumber, null, 0, i, 0f);
            AppKit.NSApplication.SharedApplication.PostEvent(up, false);
            ns.SendEvent(down);
            if (i < clicks)
                await Task.Delay(120);
        }
        await Task.Delay(500); // a dialog animates out
        return new { hit = String.Join(" < ", chain), element = HitElement(hit) };
#else
        await Task.CompletedTask;
        throw new NotSupportedException("click_at is macOS only");
#endif
    }

    // a mode shown in a panel (the active one first) - or, on a phone, the page it is
    static T? OpenMode<T>() where T : class, IPanelMode
    {
        if (Shell.Current?.CurrentPage?.BindingContext is T page)
            return page;
        if (MainViewModel.Current is not { } main)
            return null;
        return new[] { main.ActivePanel, main.InactivePanel }.Select(x => x.ActiveTab?.Mode).OfType<T>().FirstOrDefault();
    }

    static Task<object> DragFrom(MainViewModel main, JsonElement args)
    {
        var drag = PanelDragDrop.Current ?? throw new InvalidOperationException("drag and drop isn't attached");
        return Task.FromResult<object>(drag.GetDragSource(WindowPoint(args)).Select(x => x.Path).ToList());
    }

    static Task<object> DropAt(MainViewModel main, JsonElement args)
    {
        var drag = PanelDragDrop.Current ?? throw new InvalidOperationException("drag and drop isn't attached");
        var paths = args.GetProperty("paths").EnumerateArray().Select(x => x.GetString()!).ToList();
        var allowedText = (Str(args, "allowed") ?? "copy+move").ToLowerInvariant();
        var allowed = (allowedText.Contains("copy") ? DragOperations.Copy : DragOperations.None)
            | (allowedText.Contains("move") ? DragOperations.Move : DragOperations.None);

        var point = WindowPoint(args);
        var op = drag.DragOver(point, paths, allowed);
        var dropped = drag.Drop(point, paths, allowed);
        return Task.FromResult<object>(dropped ? op.ToString().ToLowerInvariant() : "none");
    }

    // page points are top-down from the content view; AppKit's window coordinates are bottom-up
    static Point WindowPoint(JsonElement args)
    {
        var x = args.GetProperty("x").GetDouble();
        var y = args.GetProperty("y").GetDouble();
#if MACOS_APPKIT
        if (Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView is AppKit.NSWindow { ContentView: { } content })
            return new Point(x, content.Frame.Height - y);
#endif
        return new Point(x, y);
    }

#if MACOS_APPKIT
    // the MAUI elements behind the native view chain, innermost first - "Type#AutomationId"
    static string HitElement(AppKit.NSView? hit)
    {
        var all = Application.Current?.Windows.FirstOrDefault()?.Page is IVisualTreeElement root
            ? root.GetVisualTreeDescendants().OfType<VisualElement>().Where(x => x.Handler?.PlatformView is AppKit.NSView).ToList()
            : [];
        var chain = new List<string>();
        for (var v = hit; v != null && chain.Count < 8; v = v.Superview)
            chain.AddRange(all.Where(x => ReferenceEquals(x.Handler!.PlatformView, v)).Select(x => x.GetType().Name + "#" + x.AutomationId));
        return String.Join(" < ", chain);
    }

    static double NSProcessInfoUptime() => Foundation.NSProcessInfo.ProcessInfo.SystemUptime;
#endif

    static Task<object> Answer(MainViewModel main, JsonElement args)
    {
        Service<UiTestDialogs>().Enqueue(args.GetProperty("answers").EnumerateArray().Select(x => x.GetString() ?? String.Empty));
        return Task.FromResult<object>(true);
    }

    static Task<object> RealDialogs(MainViewModel main, JsonElement args)
    {
        Service<UiTestDialogs>().UseRealDialogs = !(args.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.False);
        return Task.FromResult<object>(true);
    }

    /// <summary>A real dialog a failed test left open would swallow the next test's keys - press its way out.</summary>
    static async Task DismissDialogs()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var root = Application.Current?.Windows.FirstOrDefault()?.Page as IVisualTreeElement;
            var dialog = root == null ? null : Descendants(root).FirstOrDefault(x => x.GetType().Name == "DialogView" && x is VisualElement { IsVisible: true });
            if (dialog == null)
                return;

            var buttons = Descendants(dialog).OfType<Button>().ToList();
            var button = buttons.FirstOrDefault(b => b.Text is "Cancel" or "No") ?? buttons.LastOrDefault();
            if (button == null)
                return;
            ((IButtonController)button).SendClicked();
            await Task.Delay(400); // dialog animates out
        }
    }

    // the AppKit ribbon's buttons drawn pressed in (toggles that are on), by AutomationId
    static List<string> RibbonPressed()
        => Application.Current?.Windows.FirstOrDefault()?.Page is IVisualTreeElement root
            ? Descendants(root).OfType<Border>().Where(RibbonButtonState.GetIsChecked).Select(x => x.AutomationId).ToList()
            : [];

    static IEnumerable<IVisualTreeElement> Descendants(IVisualTreeElement element)
    {
        foreach (var child in element.GetVisualChildren())
        {
            yield return child;
            foreach (var d in Descendants(child))
                yield return d;
        }
    }

    static Task<object> SharingPng(MainViewModel main, JsonElement args) => Task.FromResult<object>(WindowPng((Application.Current as App)?.SharingWindow));

    /// <summary>A window drawn by AppKit, as base64 PNG; empty when it isn't open (or off macOS).</summary>
    static string WindowPng(Window? mauiWindow, bool frame = false)
    {
#if MACOS_APPKIT
        // the frame: the content view's parent, which draws the titlebar too
        if (mauiWindow?.Handler?.PlatformView is AppKit.NSWindow window && (frame ? window.ContentView?.Superview : window.ContentView) is { } view)
        {
            var rep = view.BitmapImageRepForCachingDisplayInRect(view.Bounds);
            if (rep != null)
            {
                view.CacheDisplay(view.Bounds, rep);
                var png = rep.RepresentationUsingTypeProperties(AppKit.NSBitmapImageFileType.Png);
                return Convert.ToBase64String(png.ToArray());
            }
        }
#endif
        return "";
    }

    static Task<object> UpdateWindow(MainViewModel main, JsonElement args)
    {
        var app = (App)Application.Current!;
        if (args.TryGetProperty("close", out var close) && close.ValueKind == JsonValueKind.True)
        {
            if (app.UpdateWindow is { } open)
                app.CloseWindow(open);
            return Task.FromResult<object>(true);
        }

        var missed = !(args.TryGetProperty("missed", out var m) && m.ValueKind == JsonValueKind.False);
        var page = new Uri("https://github.com/ShinySoftware/Commander/releases");
        var now = DateTimeOffset.Now;
        var release = new AppRelease(
            "9.1.0",
            "ShinyCommander 9.1.0: Faster folders",
            "### New\n- Folder listings load **twice as fast**\n- Icons come in as you scroll\n\n### Fixed\n- `Shift+F6` renames in place again\n- Copying to a full disk says so",
            now,
            false,
            page,
            new Uri(page, "download/v9.1.0/app.zip"));
        if (missed)
        {
            release = release with
            {
                Missed =
                [
                    new ReleaseNotes(release.Version, release.Headline, release.Notes, now),
                    new ReleaseNotes("9.0.1", "", "- The ribbon remembers the last tab\n- Fixed a crash opening empty zips", now.AddDays(-12)),
                    new ReleaseNotes("9.0.0", "Sharing", "Share any folder on your network, with a QR code for your phone.", now.AddDays(-30))
                ]
            };
        }
        app.ShowUpdate(release);
        return Task.FromResult<object>(true);
    }

    static async Task<object> Sharing(MainViewModel main, JsonElement args)
    {
        var sharing = Service<SharingService>();
        if (args.TryGetProperty("close", out var close) && close.GetBoolean())
        {
            await sharing.StopAllAsync();
            (Application.Current as App)?.CloseSharing();
        }

        var server = sharing.Server;
        var baseUrl = $"http://127.0.0.1:{server.Port}";
        return new
        {
            port = server.Port,
            running = server.IsRunning,
            shares = server.Shares.Select(x => new
            {
                name = x.Name,
                id = x.Id,
                link = ShinyCommander.Share.ShareServer.PageUrl(x, baseUrl, true),
                dav = ShinyCommander.Share.ShareServer.DavUrl(x, baseUrl),
                key = x.Options.Key
            }).ToList()
        };
    }

    static async Task<object> Reset(MainViewModel main, JsonElement args)
    {
        diagnostics = false;
        await DismissDialogs();
        // no shares, no Sharing window, carried into the next test
        if (Service<SharingService>().IsSharing)
            await Service<SharingService>().StopAllAsync();
        Service<SharingService>().Monitor.ClearHistory();
        (Application.Current as App)?.CloseSharing();
        // back to the main page
        var nav = Shell.Current?.Navigation;
        if (nav != null)
        {
            while (nav.ModalStack.Count > 0)
                await nav.PopModalAsync(false);
            if (nav.NavigationStack.Count > 1)
                await nav.PopToRootAsync(false);
        }

        Strings.ApplyLanguage(Environment.GetEnvironmentVariable("SHINYCOMMANDER_LANG") is { Length: > 0 } lang ? lang : "en");
        var settings = Service<AppSettings>();
        settings.ShowHidden = false;
        settings.ConfirmDelete = true;
        settings.UseTrash = false; // the use_trash tool turns it on - into a test folder, never the real Trash
        settings.ExtractToFolderPerArchive = true;
        settings.FriendlySizes = false;
        settings.HideTabs = false;

        Service<ColumnSet>().Reset();
        Service<FileColumns>().NotifyChanged();

        Service<UiTestDialogs>().Reset();
        main.CancelInlineEdit();
        main.CommandText = String.Empty;
        main.ShowOutput = false;
        await main.Jobs.StopAllAndWait(TimeSpan.FromSeconds(5));
        main.Jobs.ClearFinished();
        main.ShowJobs = false;
        main.StackPanels = false;
        main.PanelSplit = 0.5;
        main.IsPathEditing = false;
        main.IsFilterEditing = false;
        main.IsModeEditing = false;
        Service<PanelClipboard>().Clear();

        main.Preview.IsOpen = false;
        main.Preview.Position = PreviewPosition.Right;
        Service<AppSettings>().DisabledPreviewers = null;
        Service<AppSettings>().ColumnSets = null;
        Service<AppSettings>().DisabledColumnSets = null;
        Service<AppSettings>().AlwaysColumns = null;
        Service<AppSettings>().MotionFileIcons = false;
        UiTestMode.Opened.Clear();
        Service<FolderSetups>().Clear();
        foreach (var (panel, path) in new[] { (main.Left, Str(args, "left")), (main.Right, Str(args, "right")) })
        {
            panel.ShowTree = false;
            panel.TreeWidth = 240;
            panel.ShowQuickFilter = false;
            panel.ViewMode = PanelViewMode.Details;
            foreach (var t in panel.Tabs)
            {
                t.LeaveMode();
                t.IsLocked = false;
                t.Alias = null;
                t.ColorKey = null;
                t.IconKey = null;
            }
            await panel.RefreshShowTabsAsync();
            while (panel.Tabs.Count > 1)
                panel.CloseTab(panel.Tabs[^1]);

            if (panel.ActiveTab is { } tab)
            {
                tab.QuickFilter = String.Empty;
                tab.IsBranchView = false;
                tab.SortDescending = false;
                tab.SortColumn = SortColumn.Name;
                tab.SortKey = null;
                if (path != null)
                    await tab.NavigateAsync(path);
                else
                    await tab.RefreshAsync();
                tab.MarkAll(false);
                tab.SetCursor(0);
            }
        }
        main.Activate(main.Left);
        return true;
    }

    // --- state ----------------------------------------------------------------------------------

    static bool diagnostics;

    static object Snapshot(MainViewModel main)
    {
        var dialogs = Service<UiTestDialogs>();
        var columns = Service<ColumnSet>();
        return new
        {
            page = Shell.Current?.CurrentPage?.GetType().Name,
            activeSide = main.ActivePanel == main.Left ? "left" : "right",
            stackPanels = main.StackPanels,
            panelSplit = main.PanelSplit,
            commandText = main.CommandText,
            commandOutput = main.CommandOutput.Length > 4000 ? main.CommandOutput[^4000..] : main.CommandOutput,
            showOutput = main.ShowOutput,
            isOperationRunning = main.IsOperationRunning,
            showJobs = main.ShowJobs,
            jobs = main.Jobs.Jobs.Select(j => new
            {
                title = j.Title,
                state = j.State.ToString(),
                subtitle = j.Subtitle,
                canGoTo = j.CanGoTo,
                destination = j.Destination?.Directory,
                errors = j.Errors
            }).ToList(),
            ribbonTab = main.RibbonTab,
            inGitRepo = main.InGitRepo,
            ribbonPressed = RibbonPressed(),
            columns = Enum.GetValues<PanelColumn>().Where(columns.IsVisible).Select(x => x.ToString()).ToList(),
            left = PanelState(main.Left),
            right = PanelState(main.Right),
            preview = new
            {
                isOpen = main.Preview.IsOpen,
                position = main.Preview.Position.ToString(),
                size = main.Preview.Size,
                title = main.Preview.Title,
                kind = main.Preview.Kind?.ToString(),
                previewer = main.Preview.PreviewerKey,
                // the plugin's own view, not the wrapper that releases it
                viewType = (main.Preview.PluginView is PreviewHost host ? host.Content : main.Preview.PluginView)?.GetType().Name,
                info = main.Preview.Info,
                text = main.Preview.Text.Length > 500 ? main.Preview.Text[..500] : main.Preview.Text
            },
            opened = UiTestMode.Opened.ToList(),
            dialogs = dialogs.Log,
            pendingAnswers = dialogs.PendingAnswers,
            focus = NativeFocus(),
            // counting every NSView is itself slow - only when a test asks for it (the "diag" tool)
            nativeViews = diagnostics ? NativeViewCount() : 0,
            nativeViewTypes = diagnostics ? NativeViewTypes() : null,
            shortcuts = Service<Shiny.Maui.Controls.IKeyboardShortcutService>().GetActiveShortcuts().Count,
            managedMb = GC.GetTotalMemory(false) / 1024 / 1024
        };
    }

    /// <summary>
    /// Which Entry really has the keyboard: the native first responder, not MAUI's IsFocused (which the AppKit
    /// backend doesn't keep up to date). Its AutomationId, "dialog" for a dialog's field, "(other)" or null.
    /// </summary>
    static string? NativeFocus()
    {
#if MACOS_APPKIT
        var window = Application.Current?.Windows.FirstOrDefault();
        if (window?.Handler?.PlatformView is not AppKit.NSWindow nsWindow)
            return null;

        var responder = nsWindow.FirstResponder;
        if (responder == null)
            return null;

        // while a field is being edited the window's shared field editor (an NSTextView) is first responder, and
        // the field is its delegate; the backend may also wrap the NSTextField in a container view
        var candidates = new List<AppKit.NSView>();
        if (responder is AppKit.NSView rv)
            candidates.Add(rv);
        if (responder is AppKit.NSTextView tv && tv.Delegate is AppKit.NSView dv)
            candidates.Add(dv);

        if (window.Page is not IVisualTreeElement root)
            return "(other:" + responder.GetType().Name + ")";
        foreach (var entry in Descendants(root).OfType<Entry>())
        {
            if (entry.Handler?.PlatformView is not AppKit.NSView pv)
                continue;
            if (candidates.Any(c => ReferenceEquals(c, pv) || c.IsDescendantOf(pv)))
            {
                for (Element? e = entry; e != null; e = e.Parent)
                {
                    if (e.GetType().Name == "DialogView")
                        return "dialog";
                }
                return entry.AutomationId ?? "(entry)";
            }
        }
        return "(other:" + responder.GetType().Name + ")";
#else
        return null;
#endif
    }

    /// <summary>Every NSView under the window - what a page change detaches and re-attaches.</summary>
    static int NativeViewCount()
    {
#if MACOS_APPKIT
        if (Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView is not AppKit.NSWindow w || w.ContentView is not { } root)
            return 0;
        static int Count(AppKit.NSView v) => 1 + v.Subviews.Sum(Count);
        return Count(root);
#else
        return 0;
#endif
    }

    static string NativeViewTypes()
    {
#if MACOS_APPKIT
        if (Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView is not AppKit.NSWindow w || w.ContentView is not { } root)
            return "";
        var counts = new Dictionary<string, int>();
        int constraints = 0;
        var owners = new Dictionary<string, int>();
        var translating = 0;
        void Walk(AppKit.NSView v)
        {
            var n = v.GetType().Name;
            counts[n] = counts.GetValueOrDefault(n) + 1;
            constraints += v.Constraints.Length;
            if (v.TranslatesAutoresizingMaskIntoConstraints)
                translating++;
            foreach (var c in v.Constraints)
            {
                var cn = c.GetType().Name;
                if (cn.Contains("Autoresizing"))
                    continue;
                var key = $"{n}:{cn}";
                owners[key] = owners.GetValueOrDefault(key) + 1;
            }
            foreach (var c in v.Subviews)
                Walk(c);
        }
        Walk(root);
        return $"constraints={constraints}; translating={translating}; real constraint owners: {String.Join(", ", owners.Select(x => $"{x.Key}={x.Value}"))}; " + String.Join(", ", counts.OrderByDescending(x => x.Value).Take(14).Select(x => $"{x.Key}={x.Value}"));
#else
        return "";
#endif
    }

    static object PanelState(PanelViewModel p)
    {
        var tab = p.ActiveTab;
        return new
        {
            isActive = p.IsActive,
            path = p.Path,
            mode = p.Mode?.GetType().Name.Replace("ViewModel", String.Empty),
            viewMode = p.ViewMode.ToString(),
            showTree = p.ShowTree,
            treePath = p.TreePath,
            treeWidth = p.TreeWidth,
            showQuickFilter = p.ShowQuickFilter,
            thumbnailSpan = p.ThumbnailSpan,
            tabs = p.Tabs.Select(t => t.Path).ToList(),
            lockedTabs = p.Tabs.Select(t => t.IsLocked).ToList(),
            tabTitles = p.Tabs.Select(t => t.Title).ToList(),
            tabColors = p.Tabs.Select(t => t.ColorKey).ToList(),
            tabIcons = p.Tabs.Select(t => t.IconKey).ToList(),
            showTabs = p.ShowTabs,
            activeTab = tab == null ? -1 : p.Tabs.IndexOf(tab),
            cursor = tab?.CursorIndex ?? -1,
            cursorName = tab?.CursorItem?.Entry.Name,
            markedCount = tab?.MarkedCount ?? 0,
            status = tab?.StatusText,
            error = tab?.Error,
            isArchive = tab?.IsArchive ?? false,
            isReadOnlyArchive = tab?.IsReadOnlyArchive ?? false,
            archiveBadge = tab?.ArchiveBadge,
            quickFilter = tab?.QuickFilter,
            isBranchView = tab?.IsBranchView ?? false,
            sort = tab == null ? null : $"{(tab.SortColumn == SortColumn.Custom ? ColumnHeader.CustomPrefix + tab.SortKey : tab.SortColumn)}{(tab.SortDescending ? " desc" : String.Empty)}",
            setup = tab?.Setup?.Path,
            setupSubfolders = tab?.Setup?.IncludeSubfolders ?? false,
            panelColumns = Enum.GetValues<PanelColumn>().Where(p.Columns.IsOn).Select(x => x.ToString()).ToList(),
            columnSet = tab?.ColumnSet?.Key,
            customColumns = tab?.CustomColumns.Select(c => c.Key).ToList(),
            customHeaders = p.Headers.Where(h => h.IsCustom).Select(h => h.Text).ToList(),
            headers = p.Headers.Select(h => h.Key).ToList(),
            isReadingMetadata = tab?.IsReadingMetadata ?? false,
            canGoBack = tab?.CanGoBack ?? false,
            items = tab?.Items.Select(i => new
            {
                name = i.Entry.Name,
                dir = i.Entry.IsDirectory,
                parent = i.Entry.IsParentLink,
                marked = i.IsMarked,
                size = i.Entry.Size,
                sizeText = i.SizeText,
                custom = tab.CustomColumns.Count == 0 ? null : tab.CustomColumns.Select(i.CustomText).ToList()
            }).ToList()
        };
    }
}
#endif

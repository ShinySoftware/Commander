# ShinyCommander

A modern, keyboard-first, dual-pane file manager in the spirit of Total Commander — built with .NET MAUI for
**Windows** (WinUI), **macOS** (native AppKit via [maui-labs](https://github.com/dotnet/maui-labs), not Catalyst)
and **Linux** (GTK4 via maui-labs), and dressed in [Shiny Controls](https://github.com/shinyorg/controls).

**[shinysoftware.github.io/Commander](https://shinysoftware.github.io/Commander/)** · [Docs](https://shinysoftware.github.io/Commander/docs/) · [Download](https://github.com/ShinySoftware/Commander/releases/latest)

![ShinyCommander on macOS](docs/screenshots/main.png)

| | |
|---|---|
| ![Tab menu](docs/screenshots/tab-menu.png)<br>**Folder tabs** - lock, rename, colour and give each tab an icon | ![Breadcrumbs](docs/screenshots/breadcrumbs.png)<br>**Breadcrumbs** - every crumb drops down the folders inside it |
| ![Archives](docs/screenshots/archive.png)<br>**Archives as folders** - zip, 7z and tar, changed in place | ![Preview panel](docs/screenshots/office-preview.png)<br>**Preview panel** - the file under the cursor, from photos and songs to Word, Excel and PowerPoint |
| ![Custom columns](docs/screenshots/custom-columns.png)<br>**Custom columns** - duration, artist, dimensions, camera, read from the files | ![Folder setup](docs/screenshots/folder-setup.png)<br>**Folder setups** - a folder remembers its own columns, sort and view |
| ![Columns screen](docs/screenshots/columns.png)<br>**Columns screen** - any column in any folder, in your order | ![Rename in place](docs/screenshots/rename.png)<br>**Rename in place (F2)** - on the row, tile or tab |
| ![Dark mode](docs/screenshots/dark.png)<br>**Dark mode** - follows the system, or pick one in Settings | ![Thumbnails](docs/screenshots/thumbnails.png)<br>**Thumbnails** per panel |
| ![Lister](docs/screenshots/viewer.png)<br>**Lister (F3)** - text, hex, images and rendered Markdown | ![Find files](docs/screenshots/find.png)<br>**Find files (Alt+F7)** |
| ![Multi-rename](docs/screenshots/multi-rename.png)<br>**Multi-rename** with a live preview | ![Settings](docs/screenshots/settings.png)<br>**Settings** |
| ![Code hosting](docs/screenshots/hosting.png)<br>**Code hosting (Primary+Alt+G)** - pull requests, diffs and checks from GitHub, GitLab, Gitea and Azure DevOps | ![Clone](docs/screenshots/clone.png)<br>**Clone** - any repository from any of your accounts |
| ![Git](docs/screenshots/git.png)<br>**Git in the panels** - branch, ahead / behind and a badge on every changed row | ![Pane toolbar](docs/screenshots/customize-toolbar.png)<br>**Pane toolbar** - choose the buttons beside each path |
| ![Media preview](docs/screenshots/media-preview.png)<br>**Music and video** in the preview panel | |

<sub>Regenerate with `tests/ShinyCommander.UITests/run.sh --readme-screenshots`. The product website in
[`website/`](website) uses the same pictures.</sub>

## Features

| | |
|---|---|
| **Dual panels** | side by side or stacked top/bottom (Primary+Shift+L), drive chips with a free-space meter, sortable columns, TC-style cursor + red marks, status line, auto-refresh (FileSystemWatcher), everything restored on the next launch |
| **Folder tabs** | tabs sit on top of each panel like folder tabs, with the marked count as a badge. Right-click a tab to **lock** it (it stays on its folder - going anywhere else opens a new tab - and can't close until unlocked), **rename** it, give it a **colour** and an **icon**. Home, Desktop, Documents, Downloads and cloud folders start as locked tabs. When there are more tabs than fit, the row scrolls and fades out at the edge instead of showing a scroll bar. Tabs can be turned off in Settings |
| **Breadcrumbs** | the path is a breadcrumb trail: click a crumb to go there, click its `›` to drop down the folders inside it, or click the pencil to type a path |
| **Views** | details or thumbnails per panel (Primary+Shift+F1 / Primary+F2), a Columns screen for every detail column - built-in and custom, in any order, for every folder or a remembered one (Primary+Shift+K), an optional folder tree in each panel that follows the panel's folder and resizes with a drag (Primary+F8), a preview panel docked right of or under both panels (Ctrl+Q) |
| **Keyboard** | the full TC keymap (F2–F8, Insert/Space/Shift-arrows marking, Tab, Backspace, Alt+F7, Ctrl+B/R/H/T/W/U/D…) via Shiny's cross-platform keyboard-shortcut engine; `Primary` = ⌘ on Mac, Ctrl elsewhere. F1 shows a reference generated from the live shortcut registry |
| **Command line** | typing goes to the command line; `cd` is handled internally, everything else runs through the system shell with output streamed into a console pane |
| **Archives** | Enter opens an archive like a folder. **zip** (+ jar/nupkg/docx/apk/…), **7z**, **tar**, **tar.gz**, **tar.bz2** and **tar.zst** work like folders: copy and move in and out (archive to archive too), delete, rename, move within, new folder, new file, multi-rename, and edit a file (F4) to save it back into the archive. rar, tar.xz and lone .gz/.bz2/.xz are read-only. Tar changes keep links, permissions and macOS metadata; 7z is written by a built-in writer |
| **Pack & unpack** | Pack (Alt+F5) files or whole folders - everything under them - into a new or existing zip, 7z, tar, tar.gz, tar.bz2 or tar.zst; Unpack (Alt+F9) any supported archive, one folder per archive if you like |
| **Operations** | copy/move/delete with byte progress, conflict resolution (overwrite / all / older / skip / keep both), move-by-rename fast path, trash/recycle bin (⌘⌫ on a Mac, like Finder) |
| **Mouse & drag and drop** | click, Shift+click (a range from the last click) and Primary+click (add or remove one row) select like Finder and Explorer, on every platform. On macOS, drag files out of a panel - the selection, or just the row you grabbed - to the other panel, a folder row, Finder, the Desktop or another app, and drop files in from other apps; Finder's rules pick the operation (a move on the same volume, a copy onto another, or archive or server; ⌥ forces a copy, ⌘ a move). A drop back where the files already are does nothing |
| **Background jobs (Primary+J)** | copy, move, delete, pack and unpack run in the background while you keep working: live progress per job, Stop, Go To (opens where the result went, cursor on it), Clear Completed. Closing or quitting while a job runs asks first. While jobs (or a share's transfers) run the computer is kept from sleeping - when plugged in by default; Settings → Keep awake can leave it to the system or keep it awake on battery too |
| **Lister (F3)** | text, hex, images, rendered Markdown — also for files inside archives; N/P walks the folder |
| **Preview panel** | Ctrl+Q opens a panel beside (or under) both file panels that shows whatever is under the cursor: images (with camera and date taken), rendered Markdown, HTML (scripts off), PDF, SQLite tables and their first rows, audio and video (Shiny MediaElement), and Word, Excel and PowerPoint files, read-only (Shiny's Office viewers; not on Linux), else text or hex; folders get a size summary. Preview plugins (`IFilePreviewer` in `Services/Previewers`, registered with `AddFilePreviewer<T>()`) can each be turned off in Settings; the dock side and size are remembered. Enter or a double-click opens the file in its default app, or asks which app when none is set. Word, Excel, PowerPoint, OpenDocument and EPUB files are zips, but they open in their app too; Primary+PageDown goes inside any zip-based file as an archive |
| **Editor (F4)** | F4 picks an editor by file type (`IFileEditor` plugins in `Services/Editors`, registered with `AddFileEditor<T>()`): the database and photo editors below, else the text editor (Markdown files get Shiny's MarkdownEditor with live preview) or your external editor - inside an archive or on a server too, saving back into it |
| **Folder setups** | the global settings for every folder, except the few you remember: Folder Setup (Primary+Shift+V, or the View tab) saves a folder's columns, custom columns, sort and view mode - for that folder alone or with its subfolders, where the nearest saved folder wins. Changes made there update its setup; a badge on the path row shows one is in use and opens the same menu, and Settings lists them to forget |
| **Custom columns** | a folder that's mostly one kind of file gets that kind's columns, read from inside the files in the background: photos (dimensions, date taken, camera, lens, aperture, shutter, ISO, focal length, orientation, GPS), video (duration, dimensions, codecs), music (duration, title, artist, album, track, year, genre, bitrate, sample rate), documents (PDF and Office pages, words, author), text and code (lines), zip/7z/rar (files, unpacked size) and apps (version, company). Click a header to sort by it. Each column set can be turned off or given other columns in Settings; the Columns screen (Primary+Shift+K) puts any column in every folder, in any order - blank for files it doesn't apply to. Only the files on screen are read (more as you scroll), every file when sorting by one. Columns are plugins: `IFileColumn` and `FileColumnSet`, registered with `AddFileColumn` / `AddFileColumnSet` (`Services/BuiltInColumns.cs`) |
| **Database editor** | F4 on a SQLite file (`.db`, `.sqlite`, `.sqlite3`, `.db3` - checked by its header, so `Thumbs.db` still opens as text): tables, views, indexes and triggers; rows a page at a time with in-place edit, insert and delete; a table designer (columns, types, keys, defaults, foreign keys - ALTER where SQLite can, otherwise its create-copy-drop rebuild keeping rows, indexes and triggers); editable CREATE statements; a diagram of every table and foreign key where a drag between tables adds a key; and a SQL box |
| **Photo metadata** | F4 on a JPEG edits its EXIF - title, description, keywords, author, copyright, date taken, camera, GPS - without re-encoding the picture; remove the location or all metadata; every tag listed |
| **Find files** | wildcard masks with TC syntax (`*.cs;*.xaml \| bin/ obj/`), content search, size filter, go-to-file |
| **Multi-rename (Ctrl/⌘+M)** | `[N] [N2-5] [E] [C] [P] [YMD] [hms]` placeholders, search/replace (plain or regex), case, counters, live preview, undo - on disk and inside archives |
| **Share (Primary+Shift+E)** | the marked files - or the one under the cursor - to the system share sheet (AirDrop, Mail, Messages on a Mac; Nearby Share and apps on Windows). A folder is zipped first, and a file inside an archive or on a server is copied out first, as a background job |
| **Serve a folder (Primary+Shift+P)** | serves the folder under the cursor over HTTP to anyone on your network, or anywhere through a [pinggy.io](https://pinggy.io) public address: a browser page to browse, download (folders as zip), upload by drag and drop (big files resumably), make folders, rename and delete - whatever the share allows: download only, a drop box, download and upload, or full access. An optional key (in the link, or typed), an expiry (time or number of downloads), a speed limit, hidden files on or off, and a Bonjour listing. The same folder is a WebDAV mount for Finder, Explorer or another ShinyCommander. Shares without a key never go through the public address. Nothing is saved: closing the app ends every share |
| **Sharing window (Primary+Shift+J)** | every shared folder with its link, WebDAV address, key and QR code; downloads and uploads as they happen with speed, progress and time left (and Stop); who has connected (Block / Unblock); an activity log; the port, the pinggy token (kept in the keychain), keeping the computer awake while sharing, and a toast for each upload |
| **Code hosting as a connection** | GitHub, GitLab, Gitea (and Forgejo) and Azure DevOps accounts open in a panel like any server - `gh://`, `gl://`, `gitea://`, `ado://`: accounts or groups or projects, their repositories, branches (`feature∕x`) and files, on the cloud services or your own servers. Sign in to GitHub with its device flow (or a token); the others take a personal access token, kept in the keychain. Copy out, view and preview; copying in, editing (F4), deleting, renaming and new folders each make **one commit** on the branch. A new folder in a repository is a branch, in an account a private repository; repositories are never deleted from here. GitHub and Gitea repositories have an `@releases` folder: copy assets out to download, in to upload; a new folder drafts a release |
| **Git in the panels** | inside a git work tree the path row shows the branch, commits ahead / behind and the number of changes (click it to switch branch), and each row a badge - **M**odified, **A**dded, **U**ntracked, **R**enamed, **D**eleted, **!** conflict; a dot on folders with changes inside. The Git tab commits the marked files or everything (Primary+Alt+C), shows a file's changes (Primary+Alt+D), pulls, pushes, fetches and switches or makes branches (Primary+Alt+B) - long ones as background jobs - and clones a repository into the other panel - the Clone page lists every repository of every saved account (filter as you type, add an account right there), or takes a URL on a saved account's server, with that account's token. Desktop only, with git installed |
| **Pull requests (Primary+Alt+G)** | for any saved account: pull (merge) requests - review requested, yours, involved, one repository - issues (work items on Azure DevOps), notifications (to-dos on GitLab) and CI runs (Actions, pipelines, builds), for the repository the panel is in or everything. A pull request shows its conversation, changed files with their diffs and its checks; comment, approve, request changes, merge, close and reopen, wherever the service allows it. Runs can be re-run or cancelled and their logs opened. Open on Web takes whatever is under the cursor to the website |
| **Synchronize dirs** | compare trees by date/size/content, per-row direction, copy both ways |
| **Customizable** | choose the buttons beside each path (right-click the path row), columns, view mode and tree per panel, theme, panel font size, external editor |
| **Updates** | the macOS build checks GitHub releases at launch and every ten minutes (or on Check for Updates) and opens a window with the notes of every release since yours; Install downloads it and restarts as the new version, Don't show again skips that release |
| **Languages** | English, French and Spanish - follows the system language, or pick one in Settings (applies on the next launch) |
| **Also** | branch view, quick filter (Ctrl+F), directory hotlist (Primary+D), swap panels, compare files by content |

## Tech stack

**C# / .NET 11** throughout. One shared **.NET MAUI** UI runs on three native heads: **WinUI** on Windows, **AppKit**
on macOS and **GTK4** on Linux (the last two from [maui-labs](https://github.com/dotnet/maui-labs)). The file-system
core (`ShinyCommander.Core`), the remote providers (`ShinyCommander.Remote`) and the folder server (`ShinyCommander.Share`)
are plain .NET with no UI dependency; the page a shared folder opens in is a Blazor WebAssembly app (`ShinyCommander.Web`)
embedded in the server's assembly. Build with `-p:SkipFrontendBuild=true` to skip publishing it during inner-loop work
(a share's page then falls back to the WebDAV mount's own file manager).
Tests use xUnit v3, and the UI suite drives the real app through MAUI DevFlow.

| Library | Version | Used for |
|---|---|---|
| **UI & platforms** | | |
| [.NET MAUI](https://github.com/dotnet/maui) (`Microsoft.Maui.Controls`) | 11.0.20 | the UI framework - one shared UI for all three platforms |
| [maui-labs](https://github.com/dotnet/maui-labs) (`Microsoft.Maui.Platforms.MacOS`, `.MacOS.Essentials`) | 0.1.0-preview.19 | the native AppKit macOS head (not Mac Catalyst) |
| [maui-labs](https://github.com/dotnet/maui-labs) (`Microsoft.Maui.Platforms.Linux.Gtk4`, `.Linux.Gtk4.Essentials`) | 0.1.0-preview.19 | the GTK4 Linux head |
| [Shiny.Maui.Controls](https://github.com/shinyorg/controls) | 3.2.1 | ribbon, motion icons, keyboard shortcuts, dialogs, toasts, data grids, table views, pills, badges, progress bars, buttons |
| [Shiny.Maui.Controls.Markdown](https://github.com/shinyorg/controls) | 3.2.1 | Markdown in the lister, the editor and F1 help |
| [Shiny.Maui.Controls.Desktop](https://github.com/shinyorg/controls) | 3.2.1 | AppKit / GTK keyboard sources for the shortcuts |
| [Shiny.Maui.Controls.Diagram](https://github.com/shinyorg/controls) | 3.2.1 | the database editor's schema diagram |
| [Shiny.Maui.Controls.Barcodes](https://github.com/shinyorg/controls) | 3.2.1 | the QR code of a share's link |
| **App architecture** | | |
| [Shiny.Maui.Shell](https://github.com/shinyorg/maui) | 8.0.1 | ViewModel-first navigation (`[ShellMap]`, `[ShellProperty]`) |
| [Shiny.Mediator.Maui](https://github.com/shinyorg/mediator) | 7.0.0 | file-system-changed and go-to events between pages |
| [Shiny.Extensions.DependencyInjection](https://github.com/shinyorg/extensions) | 6.0.3 | `[Singleton]` source-generated service registration |
| [Shiny.Extensions.Stores](https://github.com/shinyorg/extensions) | 6.0.3 | `[Bind]` persisted settings |
| [Shiny.Extensions.Localization.Generator](https://github.com/shinyorg/extensions) | 2.1.2 | strongly typed `StringsLocalized` from the `.resx` files |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | 8.4.2 | `[ObservableProperty]` / `[RelayCommand]` view models |
| [Microsoft.Extensions.Localization](https://github.com/dotnet/runtime) | 11.0.1 | the resource-string plumbing the localization generator builds on |
| [Microsoft.Extensions.Logging.Debug](https://github.com/dotnet/runtime) | 11.0.1 | debug logging |
| **Files & formats** | | |
| System.IO.Compression · System.Formats.Tar (.NET) | 10.0 | zip read/write; tar read/write |
| [SharpCompress](https://github.com/adamhathcock/sharpcompress) | 1.0.0 | reading 7z, rar and compressed tars; bzip2 / zstd compression and the LZMA encoder behind the 7z writer |
| [ExifLibNet](https://github.com/oozcitak/exiflibrary) | 2.1.4 | lossless EXIF edits in JPEGs |
| [TagLibSharp](https://github.com/mono/taglib-sharp) | 2.3.0 | duration, dimensions and tags of audio, video and pictures for the custom columns (LGPL-2.1, used unmodified) |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | 11.0.1 | the SQLite database editor |
| **Servers & cloud** | | |
| [SSH.NET](https://github.com/sshnet/SSH.NET) | 2026.0.1 | SFTP |
| [FluentFTP](https://github.com/robinrodricks/FluentFTP) | 55.1.0 | FTP and FTPS |
| [AWSSDK.S3](https://github.com/aws/aws-sdk-net) | 4.1.100.2 | Amazon S3 and S3-compatible storage (MinIO, R2, Wasabi, B2) |
| [Azure.Storage.Blobs](https://github.com/Azure/azure-sdk-for-net) | 12.30.2 | Azure Blob storage |
| [Shiny.Net.Discovery](https://github.com/shinyorg/shiny) | 7.4.0 | finding file servers on the network (Bonjour / mDNS) |
| **Sharing** | | |
| [Shiny.Net.HttpServer](https://shinylib.net/httpserver) (`.WebDav`, `.Tus`, `.Ssh`, `.Discovery`) | 4.0.0 | the folder server: HTTP, WebDAV, resumable uploads (tus), the pinggy.io tunnel and the Bonjour listing |
| [Blazor WebAssembly](https://github.com/dotnet/aspnetcore) | 11.0.1 | the page a shared folder opens in |
| **Testing** | | |
| [Microsoft.Maui.DevFlow](https://github.com/dotnet/maui-labs) (`.Agent`, `.Agent.Gtk`, `.Client`) | 0.1.0-preview.19.26623.4 | the in-app agent and client the UI tests drive the real app through (Debug only) |
| [xunit.v3](https://github.com/xunit/xunit) · xunit.runner.visualstudio | 4.0.4 · 4.0.2 | tests |
| [Shouldly](https://github.com/shouldly/shouldly) | 4.3.0 | test assertions |
| Microsoft.NET.Test.Sdk | 18.12.0 | test runner |

## Translations

Every piece of UI text lives in `src/ShinyCommander.Shared/Resources/Strings/`: `Strings.resx` (English) plus
`Strings.fr.resx` and `Strings.es.resx`. The generator turns each key into a property on `StringsLocalized` (a method
ending in `Format` when the text has `{0}` placeholders). Code reads them through `L` (`L.Delete_TrashTitle`,
`L.Op_CopyTitleFormat(what)`), XAML through `{l:Tr Key}` - `{l:Tr Cmd_Copy, Suffix=' (F5)'}` appends untranslated
text such as a shortcut. The ribbon's keys (`Cmd_*`, `Ribbon_*`) come from the table in `tools/ribbon.py`, which
reports any it can't find.

To add a language, copy `Strings.resx` to `Strings.<culture>.resx`, translate the values, and add it to
`Strings.Languages` so Settings offers it. `tests/ShinyCommander.Core.Tests/LocalizationTests.cs` fails if a
language is missing a key or a `{0}` placeholder, or if the XAML uses a key that doesn't exist. In Debug, an unknown
`{l:Tr}` key throws as the page is built.

## Layout

```
src/ShinyCommander.Core      net11.0 - VFS (disk + archives), operations, search, multi-rename, compare  (no MAUI)
src/ShinyCommander.Shared    shared MAUI UI as linked source (ShinyCommander.Shared.props)
src/ShinyCommander.Windows   net11.0-windows WinUI head
src/ShinyCommander.MacOS     net11.0-macos AppKit head (maui-labs)
src/ShinyCommander.Linux     net11.0 GTK4 head (maui-labs)
tests/ShinyCommander.Core.Tests
tools/ribbon.py              generates the ribbon markup from one command table
tests/ShinyCommander.UITests UI tests driving the real macOS app via DevFlow (docs/testing.md)
website/                     the product website and its docs (website/docs) - shinysoftware.github.io/Commander
docs/ROADMAP.md              planned: custom button bar + user commands, side-by-side file diff
docs/RELEASING.md            tag a version → signed/notarized macOS, Windows installer, Linux .deb/.rpm
```

The UI is shared as linked source because there's no Linux TFM and each head compiles its own XAML and source
generators — the same pattern maui-labs and Shiny's own samples use.

## Testing

```bash
dotnet test --project tests/ShinyCommander.Core.Tests                 # core, ~1s
tests/ShinyCommander.UITests/run.sh                         # the real macOS app through MAUI DevFlow, ~5 min
tests/ShinyCommander.UITests/run.sh --no-build -t F5_copies # one test, seconds (attaches to the running test app)
```

The UI suite never types on your desktop or touches your settings - see [docs/testing.md](docs/testing.md).

## Build & run

```bash
dotnet test --project tests/ShinyCommander.Core.Tests

# macOS (AppKit)
dotnet build src/ShinyCommander.MacOS && open src/ShinyCommander.MacOS/bin/Debug/net11.0-macos/osx-arm64/ShinyCommander.app

# Linux (needs GTK 4 / WebKitGTK typelibs - see the maui-labs Linux.Gtk4 README)
dotnet run --project src/ShinyCommander.Linux

# Windows (on Windows)
dotnet build src/ShinyCommander.Windows
```

## Platform notes

* **macOS AppKit:** Shiny's `Ribbon` body doesn't draw on the AppKit head yet (it builds its tab bodies after the
  native view exists), so that head swaps in a ribbon-styled bar generated from the same command table
  (`tools/ribbon.py`). Windows and Linux use the Shiny Ribbon directly.
* Row/tab visuals use converters rather than `DataTrigger`s because the AppKit backend doesn't restore trigger
  setters on exit.

---

<p align="center">
  Built by<br>
  <img src="art/shinysoft-logo.png" alt="ShinySoft Technologies" width="200">
</p>

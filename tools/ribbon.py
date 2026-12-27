#!/usr/bin/env python3
"""
Generates the ribbon markup in Views/MainPage.xaml from one command table:
  * <shiny:Ribbon>  - Shiny's ribbon, used on Windows + Linux
  * AppKitRibbon    - the macOS AppKit head's bar of plain layouts (a segmented control of tabs over one slim row
                      of commands), as the Shiny ribbon's body doesn't draw there (it is built after the native view exists)
  * Services/CommandCatalog.g.cs - every command, for the customizable pane toolbar
Run after editing RIBBON:  python3 tools/ribbon.py

The text is localized: the table's English is what Strings.resx must hold for each key (Cmd_<command>,
Ribbon_Tab_<key>, Ribbon_Group_<title>) - the script lists keys missing from Strings.resx / .fr / .es.
"""
import re, pathlib

# every icon in the one neutral colour: the labels and groups do the telling apart
ICON = "{AppThemeBinding Light={StaticResource SubtleLight}, Dark={StaticResource SubtleDark}}"

RIBBON = [
 ("Files","files",ICON,[
   ("Transfer",[("Copy","copy","CopyCommand","L","F5"),("Move","arrow-right","MoveCommand","L","F6"),("Delete","trash","DeleteCommand","L","F8"),("Jobs","hourglass","ToggleJobsCommand","L","Primary+J")]),
   ("Create",[("New Folder","folder","MakeDirectoryCommand","S","F7"),("New File","file","NewFileCommand","S","Shift+F4"),("Rename","edit","RenameCommand","S","F2")]),
   ("Open",[("View","eye","ViewCommand","L","F3"),("Edit","file-text","EditCommand","S","F4"),("Terminal","external-link","OpenTerminalCommand","S","Primary+O"),("Reveal","search","RevealInFileManagerCommand","S","Primary+E")]),
   ("Archive",[("Pack","download","PackCommand","S","Alt+F5"),("Unpack","upload","UnpackCommand","S","Alt+F9")]),
   ("Share",[("Share","share","ShareCommand","L","Primary+Shift+E"),("Serve Folder","signal","ServeFolderCommand","S","Primary+Shift+P"),("Sharing","activity","ToggleSharingCommand","S","Primary+Shift+J")]),
   ("Clipboard",[("Copy Paths","clipboard","CopyPathsToClipboardCommand","S","Primary+Shift+C"),("Name to Cmd","arrow-down","CopyNameToCommandLineCommand","S","Primary+Enter")]),
   ("Info",[("Folder Size","chart","CalculateFolderSizesCommand","L","Alt+Shift+Enter")]),
 ]),
 ("Selection","select",ICON,[
   ("Mark",[("Select All","check-circle","SelectAllCommand","L","Primary+A"),("Unselect All","x-circle","DeselectAllCommand","S","Primary+Shift+A"),("Invert","shuffle","InvertSelectionCommand","S","Primary+I")]),
   ("By pattern",[("Select Group…","filter","SelectGroupCommand","S","Primary+G"),("Unselect Group…","close","DeselectGroupCommand","S","Primary+Shift+G"),("Same Extension","tag","SelectSameExtensionCommand","S","Alt+Shift+E")]),
 ]),
 ("View","view",ICON,[
   ("Panel",[("Reread","refresh","RefreshCommand","L","Primary+R"),("Hidden Files","eye","ToggleHiddenCommand","S","Primary+H"),("Branch View","expand","BranchViewCommand","S","Primary+B"),("Quick Filter","filter","QuickFilterCommand","S","Primary+F")]),
   ("Show",[("Thumbnails","image","ThumbnailViewCommand","L","Primary+Shift+F1"),("Details","menu","DetailsViewCommand","S","Primary+F2"),("Columns…","sort","ChooseColumnsCommand","S","Primary+Shift+K"),("Folder Setup…","bookmark","SetUpFolderCommand","S","Primary+Shift+V"),("Folder Tree","folder-open","ToggleTreeCommand","S","Primary+F8")]),
   ("Layout",[("Preview","zoom-in","QuickViewCommand","L","Ctrl+Q"),("Stack Panels","collapse","TogglePanelLayoutCommand","S","Primary+Shift+L"),("Swap","repeat","SwapPanelsCommand","S","Primary+U"),("Target = Source","link","TargetEqualsSourceCommand","S","Primary+.")]),
   ("Tabs",[("New Tab","plus","NewTabCommand","S","Primary+T"),("Close Tab","close","CloseTabCommand","S","Primary+W"),("Next Tab","chevron-right","NextTabCommand","S","Ctrl+Tab")]),
 ]),
 ("Go","go",ICON,[
   ("History",[("Back","arrow-left","GoBackCommand","L","Alt+Left"),("Forward","arrow-right","GoForwardCommand","S","Alt+Right"),("Parent","arrow-up","GoParentCommand","S","Backspace")]),
   ("Places",[("Home","home","GoHomeCommand","L","Primary+Shift+H"),("Root","database","GoRootCommand","S","Primary+\\"),("Hotlist","star","HotlistCommand","S","Primary+D")]),
   ("Drives",[("Left Drive…","compass","DriveMenuLeftCommand","S","Alt+F1"),("Right Drive…","compass","DriveMenuRightCommand","S","Alt+F2"),("Other Panel","chevron-right","OpenInOtherPanelCommand","S","Primary+Right")]),
   ("Remote",[("Connect…","wifi","ConnectionsCommand","L","Primary+K")]),
 ]),
 ("Tools","tools",ICON,[
   ("Find",[("Find Files","search","FindCommand","L","Alt+F7")]),
   ("Batch",[("Multi-Rename","edit","MultiRenameCommand","L","Primary+M")]),
   ("Compare",[("Sync Dirs","refresh","SynchronizeCommand","L","Primary+Shift+S"),("Compare Files","activity","CompareFilesCommand","S","Primary+Shift+F2")]),
   ("App",[("Settings","settings","SettingsCommand","S","Primary+,"),("Keyboard Help","help","HelpCommand","S","F1"),("Check for Updates","rocket","CheckForUpdatesCommand","S","")]),
 ]),
 ("Git","git",ICON,[
   ("Changes",[("Commit…","check","GitCommitCommand","L","Primary+Alt+C"),("Show Changes","file-text","GitDiffCommand","S","Primary+Alt+D")]),
   ("Sync",[("Pull","download","GitPullCommand","L",""),("Push","upload","GitPushCommand","S",""),("Fetch","refresh","GitFetchCommand","S","")]),
   ("Branch",[("Switch Branch…","shuffle","GitSwitchBranchCommand","L","Primary+Alt+B")]),
   ("Hosting",[("Pull Requests","book","HostingCommand","L","Primary+Alt+G"),("Open on Web","external-link","OpenOnWebCommand","S",""),("Clone…","copy","GitCloneCommand","S","")]),
 ]),
]

# toggles: drawn pressed while the bool (on MainViewModel) is true. The Shiny ribbon's RibbonToggleButton binds it
# two-way and runs no command - it flips the bool itself, so the setter does the command's work. The AppKit ribbon
# keeps the command and reads the bool through RibbonButtonState.IsChecked.
STATE = {
 "ToggleJobsCommand": "ShowJobs",
 "ToggleHiddenCommand": "ShowHidden",
 "BranchViewCommand": "IsBranchView",
 "QuickFilterCommand": "ShowQuickFilter",
 "ThumbnailViewCommand": "IsThumbnails",
 "DetailsViewCommand": "IsDetails",
 "ToggleTreeCommand": "ShowTree",
 "QuickViewCommand": "Preview.IsOpen",
 "TogglePanelLayoutCommand": "StackPanels",
}

def esc(s): return s.replace("&","&amp;").replace('"',"&quot;")

# --------------------------------------------------------------- localization keys
def cmd_key(cmd): return "Cmd_" + cmd[:-len("Command")]
def tab_key(key): return "Ribbon_Tab_" + key
def group_key(title): return "Ribbon_Group_" + re.sub(r"[^A-Za-z0-9]", "", title.title())
def tr(key): return "{l:Tr " + key + "}"
def tr_tip(key, sc):
    if not sc: return tr(key)  # a command without a shortcut: just its name
    # the markup parser treats \ as an escape - "Primary+\\" must arrive doubled
    return "{l:Tr " + key + ", Suffix=' (" + esc(sc).replace("\\", "\\\\") + ")'}"

# ---------------------------------------------------------------- Shiny Ribbon (Windows / Linux)
def shiny_item(text, icon, cmd, size, sc, color):
    sz = 'Large' if size=='L' else 'Small'
    px = 30 if size=='L' else 18
    kind, action = ("RibbonToggleButton", f'IsChecked="{{Binding {STATE[cmd]}}}"') if cmd in STATE else ("RibbonButton", f'Command="{{Binding {cmd}}}"')
    return f'''                    <shiny:{kind} Text="{tr(cmd_key(cmd))}" Size="{sz}" {action}{f' Shortcut="{esc(sc)}"' if sc else ""} Tooltip="{tr_tip(cmd_key(cmd), sc)}">
                        <shiny:RibbonButton.IconTemplate>
                            <DataTemplate><shiny:MotionIconView Icon="{icon}" Color="{color}" Trigger="Appear" StrokeWidth="2" WidthRequest="{px}" HeightRequest="{px}" /></DataTemplate>
                        </shiny:RibbonButton.IconTemplate>
                    </shiny:{kind}>'''

def shiny_ribbon():
    o=['''        <shiny:Ribbon x:Name="MainRibbon"
                      Grid.Row="0"
                      ApplicationButtonText="ShinyCommander"
                      ApplicationButtonCommand="{Binding HelpCommand}"
                      AccentColor="{StaticResource Accent}"
                      AllowCollapse="True"
                      ShowTooltips="True">
            <shiny:Ribbon.QuickAccessItems>
                <shiny:RibbonButton Text="{l:Tr Cmd_Settings}" Size="Small" Command="{Binding SettingsCommand}" Tooltip="{l:Tr Cmd_Settings}">
                    <shiny:RibbonButton.IconTemplate><DataTemplate><shiny:MotionIconView Icon="settings" Trigger="Appear" WidthRequest="16" HeightRequest="16" /></DataTemplate></shiny:RibbonButton.IconTemplate>
                </shiny:RibbonButton>
                <shiny:RibbonButton Text="{l:Tr Ribbon_Help}" Size="Small" Command="{Binding HelpCommand}" Tooltip="{l:Tr Cmd_Help, Suffix=' (F1)'}">
                    <shiny:RibbonButton.IconTemplate><DataTemplate><shiny:MotionIconView Icon="help" Trigger="Appear" WidthRequest="16" HeightRequest="16" /></DataTemplate></shiny:RibbonButton.IconTemplate>
                </shiny:RibbonButton>
            </shiny:Ribbon.QuickAccessItems>''']
    for tab,key,color,groups in RIBBON:
        o.append(f'            <shiny:RibbonTab Title="{tr(tab_key(key))}" Key="{key}">')
        for gt,items in groups:
            o.append(f'                <shiny:RibbonGroup Title="{tr(group_key(gt))}">')
            o += [shiny_item(*it, color) for it in items]
            o.append('                </shiny:RibbonGroup>')
        o.append('            </shiny:RibbonTab>')
    o.append('        </shiny:Ribbon>')
    return "\n".join(o)

# ---------------------------------------------------------------- AppKit ribbon (plain layouts)
# the click target: a clear Label over the whole button. On the AppKit head a real click on a MotionIconView (or a
# Border) never reaches a tap recognizer - a click on a button's icon did nothing - while a Label's always does. The
# Border keeps one too, for its padding and for UI automation (DevFlow taps the element with the AutomationId); AppKit
# hands a click to the innermost recognizer only, so nothing runs twice
def ak_hit(cmd): return f'<Label Text=" "><Label.GestureRecognizers><TapGestureRecognizer Command="{{Binding {cmd}}}" /></Label.GestureRecognizers></Label>'

def ak_checked(cmd): return f' views:RibbonButtonState.IsChecked="{{Binding {STATE[cmd]}}}"' if cmd in STATE else ""

# one button shape for every command: a small icon and its name, in one slim row. A small ("S") command's name is
# marked RibbonCompactLabel - MainPage hides those when the row is wider than the window, leaving their icons and
# tooltips, so the row never runs off the edge
def ak_button(text, icon, cmd, size, sc, color):
    compact = '' if size == 'L' else ' ClassId="RibbonCompactLabel"'
    return f'''                        <Border Style="{{StaticResource RibbonLarge}}" AutomationId="ribbon-{cmd[:-7]}"{ak_checked(cmd)} ToolTipProperties.Text="{tr_tip(cmd_key(cmd), sc)}">
                            <Border.GestureRecognizers><TapGestureRecognizer Command="{{Binding {cmd}}}" /></Border.GestureRecognizers>
                            <Grid>
                                <HorizontalStackLayout Spacing="6">
                                    <shiny:MotionIconView Icon="{icon}" Color="{color}" Trigger="Appear,Hover,Press" StrokeWidth="2" WidthRequest="15" HeightRequest="15" VerticalOptions="Center" />
                                    <Label Text="{tr(cmd_key(cmd))}"{compact} Style="{{StaticResource RibbonText}}" VerticalTextAlignment="Center" />
                                </HorizontalStackLayout>
                                {ak_hit(cmd)}
                            </Grid>
                        </Border>'''

def appkit_ribbon():
    o=['''        <Grid x:Name="AppKitRibbon" Grid.Row="0" RowDefinitions="44,40" IsVisible="False" Style="{StaticResource Toolbar}">
            <Grid ColumnDefinitions="Auto,*,Auto" Padding="10,6,12,0" ColumnSpacing="10">
                <!-- the tabs: one segmented control, the chosen one raised -->
                <Border Style="{StaticResource Segment}">
                    <HorizontalStackLayout Spacing="0">''']
    for tab,key,color,_ in RIBBON:
        o.append(f'''                        <Border Style="{{StaticResource SegmentItem}}" AutomationId="ribbon-tab-{key}" BackgroundColor="{{Binding RibbonTab, Converter={{StaticResource RibbonTabBackground}}, ConverterParameter={key}}}">
                            <Border.GestureRecognizers><TapGestureRecognizer Command="{{Binding SelectRibbonTabCommand}}" CommandParameter="{key}" /></Border.GestureRecognizers>
                            <Label Text="{tr(tab_key(key))}" FontSize="12.5" VerticalTextAlignment="Center" TextColor="{{Binding RibbonTab, Converter={{StaticResource RibbonTabText}}, ConverterParameter={key}}}" />
                        </Border>''')
    o.append('''                    </HorizontalStackLayout>
                </Border>
                <HorizontalStackLayout Grid.Column="2" Spacing="12">
                    <!-- opens the command palette (Primary+P): every command by name, and a file search -->
                    <Border AutomationId="PaletteBox" WidthRequest="300" HeightRequest="28" Padding="10,0,6,0" StrokeShape="RoundRectangle 8" StrokeThickness="1" VerticalOptions="Center"
                            Stroke="{AppThemeBinding Light={StaticResource BorderLight}, Dark={StaticResource BorderDark}}"
                            BackgroundColor="{AppThemeBinding Light={StaticResource PanelLight}, Dark={StaticResource PanelDark}}"
                            ToolTipProperties.Text="{l:Tr Key_Palette, Suffix=' (Primary+P)'}">
                        <Border.GestureRecognizers><TapGestureRecognizer Command="{Binding OpenPaletteCommand}" /></Border.GestureRecognizers>
                        <Grid ColumnDefinitions="Auto,*,Auto" ColumnSpacing="8">
                            <shiny:MotionIconView Icon="search" StrokeWidth="2" WidthRequest="13" HeightRequest="13" VerticalOptions="Center" Color="{AppThemeBinding Light={StaticResource SubtleLight}, Dark={StaticResource SubtleDark}}" />
                            <Label Grid.Column="1" Text="{l:Tr Palette_Placeholder}" FontSize="12.5" VerticalTextAlignment="Center" LineBreakMode="TailTruncation" TextColor="{AppThemeBinding Light={StaticResource SubtleLight}, Dark={StaticResource SubtleDark}}" />
                            <Border Grid.Column="2" Style="{StaticResource KeyCapKey}"><Label Text="⌘P" Style="{StaticResource KeyCapKeyText}" /></Border>
                            <Label Grid.ColumnSpan="3" Text=" "><Label.GestureRecognizers><TapGestureRecognizer Command="{Binding OpenPaletteCommand}" /></Label.GestureRecognizers></Label>
                        </Grid>
                    </Border>
                    <shiny:MotionIconView Icon="settings" Trigger="Hover,Press" Command="{Binding SettingsCommand}" Color="{AppThemeBinding Light={StaticResource SubtleLight}, Dark={StaticResource SubtleDark}}" WidthRequest="17" HeightRequest="17" VerticalOptions="Center" ToolTipProperties.Text="{l:Tr Cmd_Settings, Suffix=' (Primary+,)'}" />
                    <shiny:MotionIconView Icon="help" Trigger="Hover,Press" Command="{Binding HelpCommand}" Color="{AppThemeBinding Light={StaticResource SubtleLight}, Dark={StaticResource SubtleDark}}" WidthRequest="17" HeightRequest="17" VerticalOptions="Center" ToolTipProperties.Text="{l:Tr Cmd_Help, Suffix=' (F1)'}" />
                </HorizontalStackLayout>
            </Grid>
            <!-- the chosen tab's commands, groups split by a thin rule -->
            <Grid x:Name="RibbonRows" Grid.Row="1" Padding="8,0" SizeChanged="OnRibbonSizeChanged">''')
    for tab,key,color,groups in RIBBON:
        o.append(f'''                    <HorizontalStackLayout ClassId="RibbonRow-{key}" Spacing="1" IsVisible="{{Binding RibbonTab, Converter={{StaticResource RibbonTabVisible}}, ConverterParameter={key}}}">''')
        for gi,(gt,items) in enumerate(groups):
            if gi>0:
                o.append('                        <BoxView Style="{StaticResource RibbonDivider}" />')
            o += [ak_button(*it, color) for it in items]
        o.append('                    </HorizontalStackLayout>')
    o.append('''            </Grid>
        </Grid>''')
    return "\n".join(o)

root = pathlib.Path(__file__).resolve().parent.parent / "src/ShinyCommander.Shared/Views/MainPage.xaml"
s = root.read_text()
block = "        <!-- RIBBON:BEGIN (generated by tools/ribbon.py - edit the table there) -->\n" + shiny_ribbon() + "\n\n" + appkit_ribbon() + "\n        <!-- RIBBON:END -->"
if "RIBBON:BEGIN" in s:
    s = re.sub(r"        <!-- RIBBON:BEGIN.*?RIBBON:END -->", lambda m: block, s, flags=re.S)
else:
    s = re.sub(r"        <shiny:Ribbon x:Name=\"MainRibbon\".*?</shiny:Ribbon>", lambda m: block, s, flags=re.S)
root.write_text(s)
# ---------------------------------------------------------------- command catalog (pane toolbar)
def cs(v): return '"' + v.replace('\\', '\\\\').replace('"', '\\"') + '"'
entries, cases = [], []
for tab,tkey,_,groups in RIBBON:
    for _,items in groups:
        for text,icon,cmd,_,sc in items:
            key = cmd[:-len("Command")]
            entries.append(f"        new({cs(key)}, {cs(icon)}, {cs(sc)}, {cs(tkey)}),")
            cases.append(f"        {cs(key)} => vm.{cmd},")
catalog = pathlib.Path(__file__).resolve().parent.parent / "src/ShinyCommander.Shared/Services/CommandCatalog.g.cs"
catalog.write_text("""// <auto-generated> by tools/ribbon.py from the ribbon table - edit the table there, then rerun it. </auto-generated>
namespace ShinyCommander.Services;

public static partial class CommandCatalog
{
    /// <summary>Every command, in ribbon order.</summary>
    public static IReadOnlyList<AppCommand> All { get; } =
    [
""" + "\n".join(entries) + """
    ];

    /// <summary>The command behind a key, on the main view model; null for a key that no longer exists.</summary>
    public static System.Windows.Input.ICommand? Resolve(MainViewModel vm, string key) => key switch
    {
""" + "\n".join(cases) + """
        _ => null
    };
}
""")

print("ribbon regenerated:", sum(len(i) for _,_,_,g in RIBBON for _,i in g), "commands")

# ---------------------------------------------------------------- check the strings
expected = {"Ribbon_Help": "Help"}
for tab,key,_,groups in RIBBON:
    expected[tab_key(key)] = tab
    for gt,items in groups:
        expected[group_key(gt)] = gt
        for text,_,cmd,_,_ in items:
            expected[cmd_key(cmd)] = text

import xml.etree.ElementTree as ET
res = pathlib.Path(__file__).resolve().parent.parent / "src/ShinyCommander.Shared/Resources/Strings"
for name in ["Strings.resx", "Strings.fr.resx", "Strings.es.resx"]:
    have = {d.get("name"): d.findtext("value") for d in ET.parse(res / name).getroot().iter("data")}
    missing = [k for k in expected if k not in have]
    wrong = [k for k in expected if name == "Strings.resx" and k in have and have[k] != expected[k]]
    if missing: print(f"{name}: missing {', '.join(missing)}")
    if wrong: print(f"{name}: differs from the table: {', '.join(wrong)}")

if "--keys" in __import__("sys").argv:
    import json
    print(json.dumps(expected, ensure_ascii=False, indent=1))

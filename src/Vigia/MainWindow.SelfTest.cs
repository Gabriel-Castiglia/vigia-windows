// Vigia -- self-test in the real window, out of sight (--self-test <log>).
// Copyright (C) 2026 Gabriel Castiglia. Licensed under the GNU GPL, version 2 only.
// Date: November 14, 2026
// SPDX-License-Identifier: GPL-2.0-only

using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace Vigia;

/// <summary>What only the real app shows: per-monitor DPI, the sidebar, autosave and
/// its switch, the live reload and its green marks, [[name]] links. The window sits off the screen and never takes
/// the focus (App.OnStartup), with a profile of its own that is deleted afterwards; jstest.py covers the page.
/// Each line of the log is "ok", "FAIL" or the summary; the exit code is the number of failures.</summary>
public partial class MainWindow
{
    internal string? SelfTestLog { get; set; }
    private readonly StringBuilder _testOut = new();
    private int _testFailures;

    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr h);
    [DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr c);

    private void Check(string name, bool ok, string detail = "")
    {
        if (!ok) _testFailures++;
        _testOut.AppendLine((ok ? "ok   " : "FAIL ") + name + (ok || detail.Length == 0 ? "" : ": " + detail));
    }

    private static async Task<bool> WaitFor(Func<Task<bool>> cond, double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { if (await cond()) return true; await Task.Delay(100); }
        return await cond();
    }

    /// <summary>--render-chrome: the window in the language just set in Strings.Lang (menus, toolbar, panes, tabs).</summary>
    internal void RelocalizeForTest() { BuildMenu(); LocalizeFeatures(); RefreshTabs(); UpdateStatus(); }

    private async Task<int> JsInt(string expr) => int.TryParse(await Js(expr), out var n) ? n : -1;

    /// <summary>Opens a tree row's right-click menu as a right click does: the menu is built in ContextMenuOpening.</summary>
    private static System.Windows.Controls.ContextMenu? OpenRowMenu(System.Windows.Controls.TreeViewItem row)
    {
        var args = (System.Windows.Controls.ContextMenuEventArgs)Activator.CreateInstance(typeof(System.Windows.Controls.ContextMenuEventArgs),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, new object[] { row, true }, null)!;
        row.RaiseEvent(args);
        return row.ContextMenu;
    }

    internal async Task RunSelfTestAsync()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "vigia-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            // DPI: per monitor (v2) from app.manifest; WPF alone is system aware (1)
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            int aware = GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(hwnd));
            Check("dpi: per-monitor awareness", aware == 2, $"awareness {aware}");

            // Japanese: every key translated, access keys in the Japanese form, the language picked from Windows
            var missingJa = Strings.MissingJa().ToList();
            Check("japanese: every interface text has a Japanese one", missingJa.Count == 0, string.Join(", ", missingJa));
            var keepLang = Strings.Lang; Strings.Lang = "ja";
            bool jaPlain = Strings.Plain("Open") == "開く…" && Strings.Plain("Files") == "ファイル パネル" && Strings.Get("File") == "ファイル(_F)";
            Strings.Lang = "en"; bool enPlain = Strings.Plain("Open") == Strings.Get("Open").Replace("_", "");
            Strings.Lang = keepLang;
            Check("japanese: access keys \"(_F)\" are left out of tooltips and buttons", jaPlain && enPlain, "");
            Check("japanese: chosen from a Japanese Windows, and listed in the Language menu",
                  Strings.ForCulture("ja") == "ja" && Strings.ForCulture("es") == "es" && Strings.ForCulture("fr") == "en" && Strings.Languages.Any(l => l.Code == "ja"), "");
            Strings.Lang = "es"; var keysEs = Strings.Keys("Ctrl+Shift+S");
            Strings.Lang = "ja"; var keysJa = Strings.Keys("Ctrl+Shift+S");
            // the English text keeps Shift whatever the language of this Windows
            Strings.Lang = "en"; var prevEn = Strings.Get("Prev");
            Strings.Lang = keepLang;
            Check("spanish: shortcuts say Mayús, as a Spanish keyboard does (English and Japanese keep Shift)",
                  keysEs == "Ctrl+Mayús+S" && keysJa == "Ctrl+Shift+S" && !prevEn.Contains("Mayús"), keysEs);
            // a draft and its note go together: a broken note takes its draft along, and a draft left alone is cleared
            Directory.CreateDirectory(RecoveryDir);
            var brokenNote = Path.Combine(RecoveryDir, "selftestbroken.json"); File.WriteAllText(brokenNote, "{ not json");
            var brokenDraft = Path.ChangeExtension(brokenNote, ".md"); File.WriteAllText(brokenDraft, "text");
            var lonely = Path.Combine(RecoveryDir, "selftestlonely.md"); File.WriteAllText(lonely, "text");
            File.SetLastWriteTime(lonely, DateTime.Now.AddDays(-2));
            await OfferRecoveryAsync();
            Check("recovery: no draft is left without its note", !File.Exists(brokenNote) && !File.Exists(brokenDraft) && !File.Exists(lonely), "");
            Check("autosave: on by default", new Settings().AutoSave);
            // the window's own shortcuts (focus outside the page) are the page's
            const System.Windows.Input.ModifierKeys ctl = System.Windows.Input.ModifierKeys.Control, sh = System.Windows.Input.ModifierKeys.Shift;
            Check("keys: the window's shortcuts match the page's (Ctrl+Shift+O is the outline, not Open)",
                  WindowShortcut(System.Windows.Input.Key.O, ctl | sh) == "outline" && WindowShortcut(System.Windows.Input.Key.O, ctl) == "open"
                  && WindowShortcut(System.Windows.Input.Key.F, ctl) == "find" && WindowShortcut(System.Windows.Input.Key.F, ctl | sh) == "search"
                  && WindowShortcut(System.Windows.Input.Key.H, ctl) == "replace" && WindowShortcut(System.Windows.Input.Key.OemPlus, ctl) == "zoom+"
                  && WindowShortcut(System.Windows.Input.Key.D0, ctl) == "zoom0" && WindowShortcut(System.Windows.Input.Key.Tab, ctl | sh) == "prevtab"
                  && WindowShortcut(System.Windows.Input.Key.O, System.Windows.Input.ModifierKeys.None) == null
                  && WindowShortcut(System.Windows.Input.Key.E, ctl) == null, "");
            _settings.AutoSave = true; AutoSaveBtn.IsChecked = true;
            await SetReadOnly(false); await SetMode("visual");

            // the sidebar: Files above Contents in one column
            _settings.FilesPanel = true; _settings.Outline = true;
            SetLayout("left", "left", "rows", false); UpdateLayout();
            var f = FilesPane.TranslatePoint(new Point(0, 0), this); var o = OutlinePane.TranslatePoint(new Point(0, 0), this);
            var w = Web.TranslatePoint(new Point(0, 0), this);
            Check("sidebar: Files above Contents, same column and width",
                  f.Y < o.Y && Math.Abs(f.X - o.X) < 1 && Math.Abs(FilesPane.ActualWidth - OutlinePane.ActualWidth) < 1 && FilesPane.ActualHeight > 50 && o.X < w.X,
                  $"files {f} {FilesPane.ActualWidth}x{FilesPane.ActualHeight}, outline {o} {OutlinePane.ActualWidth}");

            // every other layout, measured: where each pane ends up against the text
            (Point F, Point O, Point W) Measure(string fs, string os, string arr, bool of)
            {
                SetLayout(fs, os, arr, of); UpdateLayout();
                return (FilesPane.TranslatePoint(new Point(0, 0), this), OutlinePane.TranslatePoint(new Point(0, 0), this), Web.TranslatePoint(new Point(0, 0), this));
            }
            var m = Measure("left", "left", "cols", false);
            Check("layout: Files | Contents | text", Math.Abs(m.F.Y - m.O.Y) < 1 && m.F.X < m.O.X && m.O.X < m.W.X && OutlinePane.ActualWidth > 100, $"{m}");
            m = Measure("left", "left", "rows", true);
            Check("layout: Contents above Files (swapped)", m.O.Y < m.F.Y && Math.Abs(m.F.X - m.O.X) < 1 && m.F.X < m.W.X, $"{m}");
            m = Measure("left", "right", "rows", false);
            Check("layout: Files | text | Contents", m.F.X < m.W.X && m.W.X < m.O.X && OutlinePane.ActualWidth > 100, $"{m}");
            m = Measure("right", "left", "rows", false);
            Check("layout: Contents | text | Files", m.O.X < m.W.X && m.W.X < m.F.X && FilesPane.ActualWidth > 100, $"{m}");
            m = Measure("right", "right", "rows", false);
            Check("layout: text | Files above Contents", m.W.X < m.F.X && m.F.Y < m.O.Y && Math.Abs(m.F.X - m.O.X) < 1 && SideColumn.ActualWidth == 0, $"{m}");
            m = Measure("right", "right", "cols", true);
            Check("layout: text | Contents | Files", m.W.X < m.O.X && m.O.X < m.F.X && Math.Abs(m.F.Y - m.O.Y) < 1, $"{m}");
            _settings.Outline = false;
            m = Measure("left", "right", "rows", false);
            Check("layout: a pane that is off takes no room", RightColumn.ActualWidth == 0 && OutlinePane.Visibility != Visibility.Visible && m.F.X < m.W.X, $"right {RightColumn.ActualWidth}");
            _settings.Outline = true;
            // dragging a pane by its title: the place under the pointer
            SetLayout("left", "left", "rows", false); UpdateLayout();
            double bw = BodyGrid.ActualWidth, bh = BodyGrid.ActualHeight;
            _dockPane = OutlinePane;
            var t1 = DockTargetAt(new Point(bw - 20, bh / 2)); var t2 = DockTargetAt(new Point(bw / 2, bh / 2));
            _dockPane = FilesPane;
            var t3 = DockTargetAt(new Point(20, bh * 0.9)); var t4 = DockTargetAt(new Point(20, bh / 2));
            _dockPane = null;
            Check("drag a pane: right edge, middle (nothing), below and beside the other pane",
                  t1 is { Side: "right", Arrange: null } && t2 == null && t3 is { Side: "left", Arrange: "rows", PaneFirst: false } && t4 is { Side: "left", Arrange: "cols", PaneFirst: true },
                  $"{t1} | {t2} | {t3} | {t4}");
            SetLayout("left", "left", "rows", false); UpdateLayout();

            // a third pane (Search) placed like the others, a width per layout
            Check("search and recent: off by default", !new Settings().SearchPanel && !new Settings().RecentPanel);
            Check("theme: sky blue is the default colour, and an unknown one falls back to it", new Settings().Accent == "sky" && Accents.Get("nope").Key == "sky");
            _settings.SearchPanel = true; _settings.SearchSide = "left"; _settings.PaneOrder = new() { "files", "outline", "search" };
            SetLayout("left", "left", "rows", false); UpdateLayout();
            var s1 = SearchPane.TranslatePoint(new Point(0, 0), this); f = FilesPane.TranslatePoint(new Point(0, 0), this); o = OutlinePane.TranslatePoint(new Point(0, 0), this);
            Check("layout: three panes one above the other", f.Y < o.Y && o.Y < s1.Y && Math.Abs(f.X - s1.X) < 1 && SearchPane.ActualHeight > 60, $"{f} {o} {s1}");
            DockTo("search", new DockTarget("left", "rows", true, Rect.Empty, "")); UpdateLayout();
            s1 = SearchPane.TranslatePoint(new Point(0, 0), this); f = FilesPane.TranslatePoint(new Point(0, 0), this);
            Check("drag a pane: Search dropped above the others goes first", s1.Y < f.Y && _settings.PaneOrder[0] == "search", string.Join(",", _settings.PaneOrder));
            DockTo("search", new DockTarget("right", null, true, Rect.Empty, "")); UpdateLayout();
            s1 = SearchPane.TranslatePoint(new Point(0, 0), this); w = Web.TranslatePoint(new Point(0, 0), this);
            Check("drag a pane: Search alone on the right", s1.X > w.X && RightColumn.ActualWidth > 100 && SideColumn.ActualWidth > 100, $"{s1} {w}");
            _settings.SearchPanel = false; _settings.SearchSide = "left";
            SetLayout("left", "left", "rows", false);
            _settings.LayoutWidths[WidthKey("left", PanesOn("left"))] = 333; ApplySideLayout(); UpdateLayout();
            double wRows = SideColumn.ActualWidth;
            SetLayout("left", "left", "cols", false); UpdateLayout(); double wCols = SideColumn.ActualWidth;
            SetLayout("left", "left", "rows", false); UpdateLayout();
            Check("layout: each layout keeps its own width", Math.Abs(wRows - 333) < 1 && Math.Abs(SideColumn.ActualWidth - 333) < 1 && wCols > 400, $"rows {wRows}, cols {wCols}, back {SideColumn.ActualWidth}");

            // search in the folders: every match counted, tool and hidden folders left out
            var sd = Path.Combine(tmp, "search"); Directory.CreateDirectory(Path.Combine(sd, "sub")); Directory.CreateDirectory(Path.Combine(sd, "node_modules"));
            File.WriteAllText(Path.Combine(sd, "a.md"), "# Alpha\n\nthe Gryphon and the gryphon\nnothing\n");
            File.WriteAllText(Path.Combine(sd, "sub", "b.md"), "one gryphon\n");
            File.WriteAllText(Path.Combine(sd, "node_modules", "c.md"), "gryphon\n");
            File.WriteAllText(Path.Combine(sd, "d.txt"), "gryphon\n");
            var res = SearchFolders(new[] { sd }, "gryphon", false, CancellationToken.None, out bool cutS);
            var resCase = SearchFolders(new[] { sd }, "Gryphon", true, CancellationToken.None, out _);
            var hitsA = FindInText("x gryphon\ny\nGRYPHON gryphon\n", "gryphon", false);
            Check("search: matches in Markdown files only, not in tool folders; case on demand; counted from the top",
                  res.Count == 2 && res.Sum(r => r.Hits.Count) == 3 && !cutS && resCase.Sum(r => r.Hits.Count) == 1
                  && hitsA.Count == 3 && hitsA[2].Line == 3 && hitsA[2].Occurrence == 2 && hitsA[1].Column == 0 && hitsA[2].Column == 8,
                  string.Join(" | ", res.Select(r => Path.GetFileName(r.Path) + ":" + r.Hits.Count)));
            Check("profiles: only test leftovers are cleaned up", Settings.TestProfileName.IsMatch("SelfTest-0123abcd") && Settings.TestProfileName.IsMatch("RenderChrome-ffffffff")
                  && !Settings.TestProfileName.IsMatch("My notes") && !Settings.TestProfileName.IsMatch("SelfTest-xyz") && !Settings.TestProfileName.IsMatch("SelfTest-0123abcd2"), "");

            // favourites: one list for every tree, first block of the panel, following a rename
            var favDir = Path.Combine(tmp, "fav"); Directory.CreateDirectory(favDir);
            var fa = Path.Combine(favDir, "a.md"); File.WriteAllText(fa, "# A\n");
            OpenFolder(favDir, showPanel: true);
            _settings.FavoriteFiles.Clear();
            ToggleFavorite(fa);
            var firstBlock = FilesTree.Items.OfType<System.Windows.Controls.TreeViewItem>().FirstOrDefault();
            Check("favourites: the starred file shows in the first block", firstBlock?.Tag as string == FavTag
                  && firstBlock.Items.OfType<System.Windows.Controls.TreeViewItem>().Any(i => i.Tag as string == fa), $"first {firstBlock?.Tag}");
            var fb = Path.Combine(favDir, "b.md");
            await MovePath(fa, fb, false);
            Check("favourites: follow a rename", _settings.FavoriteFiles.Contains(fb, StringComparer.OrdinalIgnoreCase) && !_settings.FavoriteFiles.Contains(fa, StringComparer.OrdinalIgnoreCase),
                  string.Join(" | ", _settings.FavoriteFiles));
            var fc = Path.Combine(favDir, "c.md"); File.WriteAllText(fc, "# C\n");
            var fsub = Path.Combine(favDir, "folder"); Directory.CreateDirectory(fsub);
            ToggleFavorite(fc); ToggleFavorite(fsub);
            var favRows = FilesTree.Items.OfType<System.Windows.Controls.TreeViewItem>().First().Items.OfType<System.Windows.Controls.TreeViewItem>().Select(i => i.Tag as string).ToList();
            Check("favourites: a folder too, shown before the files", favRows.Count == 3 && favRows[0] == fsub && favRows[1] == fb && favRows[2] == fc, string.Join(" | ", favRows));
            MoveFavoriteTo(fc, fb);
            favRows = FilesTree.Items.OfType<System.Windows.Controls.TreeViewItem>().First().Items.OfType<System.Windows.Controls.TreeViewItem>().Select(i => i.Tag as string).ToList();
            Check("favourites: dragged onto another one, it takes its place", favRows.Count == 3 && favRows[1] == fc && favRows[2] == fb, string.Join(" | ", favRows));
            // right-click on a favourite: Move up / Move down among the files (its menu is built when it opens)
            var fcRow = FilesTree.Items.OfType<System.Windows.Controls.TreeViewItem>().First().Items.OfType<System.Windows.Controls.TreeViewItem>().First(i => i.Tag as string == fc);
            var fcMenu = OpenRowMenu(fcRow);
            var favUp = fcMenu?.Items.OfType<System.Windows.Controls.MenuItem>().FirstOrDefault(m => m.Header as string == Strings.Get("FavUp"));
            var favDown = fcMenu?.Items.OfType<System.Windows.Controls.MenuItem>().FirstOrDefault(m => m.Header as string == Strings.Get("FavDown"));
            bool favMenuOk = favUp is { IsEnabled: false } && favDown is { IsEnabled: true };   // a folder is above it, a file below
            favDown?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent, favDown));
            favRows = FilesTree.Items.OfType<System.Windows.Controls.TreeViewItem>().First().Items.OfType<System.Windows.Controls.TreeViewItem>().Select(i => i.Tag as string).ToList();
            Check("favourites: right-click → Move up / Move down", favMenuOk && favRows.Count == 3 && favRows[1] == fb && favRows[2] == fc,
                  $"menu {favMenuOk} | " + string.Join(" | ", favRows));
            _settings.Recent.Insert(0, fb); _settings.RecentPanel = false; ToggleRecentPanel();
            var blocks = FilesTree.Items.OfType<System.Windows.Controls.TreeViewItem>().Select(i => i.Tag as string).ToList();
            Check("recent: when turned on, a block under the favourites", blocks.Count >= 2 && blocks[0] == FavTag && blocks[1] == RecentTag, string.Join(" | ", blocks));
            ToggleRecentPanel();
            ToggleFavorite(fb); ToggleFavorite(fc); ToggleFavorite(fsub);
            Check("favourites: the block goes when the list is empty", _settings.FavoriteFiles.Count == 0
                  && FilesTree.Items.OfType<System.Windows.Controls.TreeViewItem>().All(i => i.Tag as string != FavTag), "");

            // updates: versions, and the files of a release (without a .sigv2 only its page is offered)
            Check("updates: newer versions", IsNewer("v2.1.0", "2.0.9") && !IsNewer("2.0.0", "2.0.0") && !IsNewer("x", "1.0.0"), "");
            const string gh = "https://github.com/x/";
            var signed = UpdateAssets(new (string, string?)[] { ("Vigia-Setup-9.9.9.exe.sig", gh + "s"), ("Vigia-Setup-9.9.9.exe.sigv2", gh + "s2"), ("Vigia-Setup-9.9.9.exe", gh + "e") });
            var old = UpdateAssets(new (string, string?)[] { ("Vigia-Setup-9.9.9.exe", gh + "e"), ("Vigia-Setup-9.9.9.exe.sig", gh + "s") });
            var odd = UpdateAssets(new (string, string?)[] { ("Vigia-Setup-9 9.exe", gh + "e"), ("Vigia-Setup-9.9.9.exe", "http://x/e") });
            Check("updates: the installer and its .sigv2; a .sig alone is no signature",
                  signed.Setup == gh + "e" && signed.SetupName == "Vigia-Setup-9.9.9.exe" && signed.Signature == gh + "s2"
                  && old.Setup == gh + "e" && old.Signature == null && odd.Setup == null, "");
            // a real signature by the first of the accepted keys, over exactly those bytes
            static byte[] Utf8(string s) => System.Text.Encoding.UTF8.GetBytes(s);
            var text = Utf8("release signature self-test");
            const string textSig = "HaLluI+PRtEKtKsdaz1kJSJrVOsOJ60e+t56kN1xFf+7WCYqiqP9QxSjo5hc6QY8LYybYEDxsqvATYyZVw3gJQ==";
            var badSig = textSig[..10] + (textSig[10] == 'A' ? 'B' : 'A') + textSig[11..];
            Check("updates: release signature", ReleaseSignature.Valid(text, textSig + "\n")
                  && ReleaseSignature.Valid(text, textSig, Convert.FromBase64String(ReleaseSignature.Keys[0]))
                  && !ReleaseSignature.Valid(text, textSig, Convert.FromBase64String(ReleaseSignature.Keys[1]))
                  && !ReleaseSignature.Valid(Utf8("Release signature self-test"), textSig)
                  && !ReleaseSignature.Valid(text, badSig) && !ReleaseSignature.Valid(text, "")
                  && !ReleaseSignature.Valid(text, null) && !ReleaseSignature.Valid(text, "not base64!"), "");
            // and one of an installer (these bytes) of version 0.0.1: good for this program, that version and those bytes only
            var setup = Utf8("selftest\n");
            const string setupHash = "107b87b724478f9e49e8d27cb81c2df60c5d1390730529ce1352d88216ffaedd";
            const string setupSig = "YsZyEr5ne1nG0d6n728LQVykNTAMTm8Q3QGKFENH6AjINBpTCBlVQ0/xdDnUfD91OT56S38aWujSKeQXarx4XA==";
            Check("updates: what is signed is the program, the version and the installer's SHA-256",
                  ReleaseSignature.Manifest("0.0.1", setup) == "vigia-windows 0.0.1 " + setupHash
                  && ReleaseSignature.Valid(Utf8("vigia-windows 0.0.1 " + setupHash), setupSig)
                  && !ReleaseSignature.Valid(Utf8("vigia-linux 0.0.1 " + setupHash), setupSig)
                  && !ReleaseSignature.Valid(Utf8("vigia-windows 0.0.2 " + setupHash), setupSig)
                  && !ReleaseSignature.Valid(Utf8("vigia-windows 0.0.1 " + setupHash[..^1] + "e"), setupSig)
                  && !ReleaseSignature.Valid(Utf8("vigia-windows 0.0.1 " + setupHash + "\n"), setupSig), ReleaseSignature.Manifest("0.0.1", setup));
            Check("updates: an installer signed as another version, changed, or with a signature of something else is refused",
                  ReleaseSignature.ValidInstaller(setup, "0.0.1", setupSig) && !ReleaseSignature.ValidInstaller(setup, "0.0.2", setupSig)
                  && !ReleaseSignature.ValidInstaller(Utf8("Selftest\n"), "0.0.1", setupSig) && !ReleaseSignature.ValidInstaller(setup, "0.0.1", textSig)
                  && !ReleaseSignature.ValidInstaller(setup, "0.0.1", null), "");
            Check("updates: an empty, cut, doubled or malformed signature file is refused",
                  new[] { "", "\n", "not base64!", setupSig[..^4], setupSig[..44], setupSig + setupSig, setupSig + "\n" + setupSig }
                      .All(s => !ReleaseSignature.ValidInstaller(setup, "0.0.1", s)), "");

            // the installer must also say it is Vigía's, of the version offered
            Check("updates: only Vigía's installer of the version offered", IsSetupOf("9.9.9", "Vigía   ", 9, 9, 9) && IsSetupOf("9.9", "Vigía", 9, 9, 0)
                  && !IsSetupOf("9.9.9", "Vigía", 3, 2, 0) && !IsSetupOf("9.9.9", "Another", 9, 9, 9) && !IsSetupOf("9.9.9", null, 9, 9, 9) && !IsSetupOf("x", "Vigía", 9, 9, 9), "");

            // menus: an access key twice in one menu would have to be pressed twice and confirmed
            var twice = new List<string>();
            void SeekKeys(string lang, string menu, System.Windows.Controls.ItemCollection items)
            {
                var keys = items.OfType<System.Windows.Controls.MenuItem>().Select(i => (i.Header as string ?? "").Replace("__", ""))
                                .Where(h => h.Contains('_') && h.IndexOf('_') < h.Length - 1).Select(h => char.ToUpperInvariant(h[h.IndexOf('_') + 1])).ToList();
                foreach (var k in keys.GroupBy(k => k).Where(g => g.Count() > 1)) twice.Add($"{lang} {menu}: {k.Key}");
                foreach (var i in items.OfType<System.Windows.Controls.MenuItem>()) SeekKeys(lang, i.Header as string ?? "", i.Items);
            }
            foreach (var (code, _) in Strings.Languages) { Strings.Lang = code; BuildMenu(); SeekKeys(code, "bar", MainMenu.Items); }
            Strings.Lang = keepLang; BuildMenu();
            Check("menus: no access key twice in a menu", twice.Count == 0, string.Join(" | ", twice));

            // the command line: a drive's root as Explorer passes it, a file whose name starts with a hyphen
            var dashed = Path.Combine(tmp, "-notes.md"); File.WriteAllText(dashed, "# D\n");
            var keepCwd = Environment.CurrentDirectory; Environment.CurrentDirectory = tmp;
            bool hyphen = !App.IsOption("-notes.md") && App.IsOption("-nothing.md") && App.IsOption("--new-window") && !App.IsOption("a.md");
            Environment.CurrentDirectory = keepCwd;
            Check("command line: a drive's root in quotes, a file that starts with a hyphen", App.PathArg("D:\"") == @"D:\" && App.PathArg(@"C:\a b") == @"C:\a b" && hyphen, "");

            // dedicated instances: two files of the same name do not share one
            var profs = Path.Combine(tmp, "profiles");
            var same1 = Path.Combine(tmp, "one", "README.md"); var same2 = Path.Combine(tmp, "two", "README.md");
            string d11 = DedicatedName(same1, profs), d21 = DedicatedName(same2, profs), d12 = DedicatedName(same1, profs), d22 = DedicatedName(same2, profs);
            Check("dedicated instances: one for each path, the same one every time", d11 == "README" && d12 == d11 && d21 != d11 && d21.StartsWith("README-") && d22 == d21, $"{d11} {d21} {d12} {d22}");

            // reading and writing: encodings, and the line ends of a file that mixes them
            var u8 = DecodeDocument(Encoding.UTF8.GetBytes("a\r\nñ\r\n")); var sjis = DecodeDocument(new byte[] { 0x83, 0x65, 0x0A });
            var u16 = DecodeDocument(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("ñ\n")).ToArray());
            Check("reading: UTF-8 with its line ends; another encoding is told apart", u8 is { Utf8: true, Crlf: true, Bom: false, Text: "a\r\nñ\r\n" }
                  && sjis is { Utf8: false } && u16 is { Utf8: false, Text: "ñ\n" } && DecodeDocument(new byte[] { 0xEF, 0xBB, 0xBF, 0x61 }) is { Utf8: true, Bom: true, Text: "a" }, "");
            Check("writing: the line ends of the file", WithLineEnds("a\nX\nc\n", "a\r\nb\r\nc\r\n", true) == "a\r\nX\r\nc\r\n" && WithLineEnds("a\nX\n", "a\nb\n", false) == "a\nX\n"
                  && WithLineEnds("a\nX\nc\nd\n", "a\r\nb\nc\nd\r\n", false) == "a\r\nX\nc\nd\r\n" && WithLineEnds("a\nb\nnew\nc", "a\nb\r\nc", false) == "a\nb\r\nnew\nc", "");

            // file operations of the tree: rename, drop into a folder, undo and redo; the open document follows
            var ops = Path.Combine(tmp, "ops"); var sub = Path.Combine(ops, "sub");
            Directory.CreateDirectory(sub);
            var n1 = Path.Combine(ops, "one.md"); File.WriteAllText(n1, "# One\n");
            OpenPath(n1);
            await WaitFor(() => Task.FromResult(string.Equals(_path, n1, StringComparison.OrdinalIgnoreCase)), 10);
            var n2 = Path.Combine(ops, "two.md");
            bool renamed = await MovePath(n1, n2, true);
            Check("files: rename on disk, the open document follows", renamed && File.Exists(n2) && !File.Exists(n1) && _path == n2, $"path {_path}");
            var n3 = Path.Combine(sub, "two.md");
            Check("files: drop target rules", CanDrop(n2, sub) && !CanDrop(n2, ops) && !CanDrop(sub, sub), "");
            bool dropped = await MovePath(n2, n3, true);
            Check("files: drop into a folder", dropped && File.Exists(n3) && _path == n3, $"path {_path}");
            await UndoFileOp(); bool u1 = File.Exists(n2) && _path == n2;
            await UndoFileOp(); bool u2 = File.Exists(n1) && _path == n1 && !FilesUndo.IsEnabled && FilesRedo.IsEnabled;
            Check("files: undo twice goes back to the start", u1 && u2, $"path {_path}");
            await RedoFileOp(); await RedoFileOp();
            Check("files: redo twice comes back", File.Exists(n3) && _path == n3 && !FilesRedo.IsEnabled, $"path {_path}");
            var caseDir = Path.Combine(ops, "Sub");
            bool cased = await MovePath(sub, caseDir, true);
            Check("files: a folder renamed only in case, with the open file inside",
                  cased && Directory.GetDirectories(ops).Select(Path.GetFileName).Contains("Sub") && _path == Path.Combine(caseDir, "two.md"), $"path {_path}");
            Check("files: two items cannot share a name", !await MovePath(Path.Combine(caseDir, "two.md"), caseDir, false), "");
            Check("files: names Windows changes or refuses are refused",
                  ValidName("a.md") && !ValidName("a.md.") && !ValidName("a.md ") && !ValidName("NUL.md") && !ValidName("com1") && ValidName("CONTENTS.md"), "");
            var moved = Path.Combine(caseDir, "two.md");
            Check("files: Open recent follows a rename", _settings.Recent.Contains(moved, StringComparer.OrdinalIgnoreCase)
                  && !_settings.Recent.Contains(n1, StringComparer.OrdinalIgnoreCase), string.Join(" | ", _settings.Recent.Take(4)));

            // new Markdown file and new folder (toolbar): into the folder selected in the tree, the folder of the
            // selected file, or the default folder; a free name offered; never over an existing item
            OpenFolder(ops, showPanel: true); UpdateLayout();
            DefaultNewDir = Path.Combine(tmp, "default new");
            bool r1 = RevealPath(caseDir);
            var d1 = NewItemDir(out bool def1);
            RevealPath(moved);
            var d2 = NewItemDir(out bool def2);
            if (FilesTree.SelectedItem is System.Windows.Controls.TreeViewItem selRow) selRow.IsSelected = false;
            var d3 = NewItemDir(out bool def3);
            Check("new items: where they go", r1 && PathCmp.Equals(d1, caseDir) && !def1 && PathCmp.Equals(d2, caseDir) && !def2
                  && d3 == DefaultNewDir && def3, $"{d1} | {d2} | {d3}");
            var notes = CreateNewItem(caseDir, "Notes", false);
            Check("new items: a file gets .md and its name as a heading", PathCmp.Equals(notes, Path.Combine(caseDir, "Notes.md"))
                  && File.ReadAllText(notes).StartsWith("# Notes"), notes);
            bool Refuses(Action a) { try { a(); return false; } catch (InvalidOperationException) { return true; } }
            Check("new items: an existing or invalid name is refused, nothing overwritten",
                  Refuses(() => CreateNewItem(caseDir, "Notes.md", false)) && Refuses(() => CreateNewItem(caseDir, "NUL", true))
                  && Refuses(() => CreateNewItem(caseDir, "two.md", true)) && File.ReadAllText(notes).StartsWith("# Notes"), "");
            Check("new items: a free name is offered", FreeName(caseDir, "Notes", ".md") == "Notes 2.md" && FreeName(caseDir, "Fresh", "") == "Fresh", "");
            var newDir = CreateNewItem(caseDir, "Folder A", true);
            RefreshTree(); RevealPath(newDir);
            RefreshTree();   // as the folder watcher does: the new folder stays selected for the next file
            Check("new items: a folder, still selected after the tree is rebuilt", Directory.Exists(newDir)
                  && PathCmp.Equals((FilesTree.SelectedItem as System.Windows.Controls.TreeViewItem)?.Tag as string, newDir) && PathCmp.Equals(NewItemDir(out _), newDir),
                  (FilesTree.SelectedItem as System.Windows.Controls.TreeViewItem)?.Tag as string ?? "none");
            var inDefault = CreateNewItem(DefaultNewDir, "First", false);
            Check("new items: the default folder is made when needed", File.Exists(inDefault), inDefault);

            // delete (right-click or the Delete key): the file's tab closes, it leaves Favourites; a folder goes whole.
            // The self-test deletes for good: its files never reach the user's Recycle Bin.
            DeletePermanently = true;
            var gone = CreateNewItem(caseDir, "Gone", false);
            OpenPath(gone);
            await WaitFor(() => Task.FromResult(PathCmp.Equals(_path, gone)), 10);
            ToggleFavorite(gone);
            bool delFile = await DeletePath(gone);
            Check("delete: a file, its tab closed and out of Favourites", delFile && !File.Exists(gone) && !PathCmp.Equals(_path, gone)
                  && !_tabs.Any(x => PathCmp.Equals(x.Path, gone)) && !_settings.FavoriteFiles.Contains(gone, PathCmp), $"path {_path}");
            // a tab restored at start but never shown keeps its file in PendingOpen: it closes with the file too
            var pending = CreateNewItem(caseDir, "Pending", false);
            var pendingTab = AddTab(pending, _tabs.Count);
            RefreshTabs();
            bool delPending = await DeletePath(pending);
            Check("delete: a tab not shown yet closes with its file", delPending && !_tabs.Contains(pendingTab) && FindTab(pending) == null, $"tabs {_tabs.Count}");
            // a file Windows does not let go keeps its tab and what was typed in it
            var kept = CreateNewItem(caseDir, "Kept", false);
            await OpenPathAsync(kept);
            AutoSaveBtn.IsChecked = false;
            await Js("mdApp.focus(); mdApp.insertText('unsaved ')");
            await WaitFor(() => Task.FromResult(_dirty), 3);
            bool delKept;
            using (new FileStream(kept, FileMode.Open, FileAccess.Read, FileShare.Read)) delKept = await DeletePath(kept);
            Check("delete: refused by Windows, the tab stays with its unsaved changes", !delKept && File.Exists(kept) && FindTab(kept) is { Dirty: true }, $"path {_path} dirty {_dirty}");
            await DeletePath(kept);
            AutoSaveBtn.IsChecked = true;
            var inside = CreateNewItem(newDir, "Inside", false);
            bool delDir = await DeletePath(newDir);
            Check("delete: a folder with what it holds", delDir && !Directory.Exists(newDir) && !File.Exists(inside), "");
            Check("delete: the open folders themselves are not deleted from the tree", !CanEditNode(ops), "");
            Check("delete: missing item refused", !await DeletePath(newDir), "");
            Check("delete: a network share has no Recycle Bin (asked and deleted for good), a fixed drive has one",
                  !HasRecycleBin(@"\\server\share\a.md") && HasRecycleBin(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "x.md")), "");
            bool wasLocked = _settings.TreeLocked;
            _settings.TreeLocked = true; UpdateNewItemTools();
            bool lockedOff = _newItemTools.All(b => !b.IsEnabled) && !DeleteEntry(notes).IsEnabled && !NewItemEntry(caseDir, false).IsEnabled;
            _settings.TreeLocked = false; UpdateNewItemTools();
            bool unlockedOn = _newItemTools.All(b => b.IsEnabled) && DeleteEntry(notes).IsEnabled && NewItemEntry(caseDir, true).IsEnabled;
            _settings.TreeLocked = wasLocked; UpdateNewItemTools();
            Check("new items and delete: only with the tree unlocked, greyed out while it is locked", lockedOff && unlockedOn && _newItemTools.Length == 2, "");
            await NewDocAsync();

            // pictures: beside the document, in a parent folder (../), by an absolute path, and a ![[name]] found in
            // another folder of the panel; doc.local addresses go both ways
            Check("pictures: addresses go both ways", DocPath(DocUrl(@"C:\a b\c.png")) == @"C:\a b\c.png"
                  && DocPath(DocUrl(@"\\nas\share\d.png")) == @"\\nas\share\d.png" && DocPath("https://doc.local/x/y.png") == null,
                  DocUrl(@"C:\a b\c.png") + " " + DocUrl(@"\\nas\share\d.png"));
            var pics = Path.Combine(tmp, "pics"); var pdoc = Path.Combine(pics, "notes", "doc");
            Directory.CreateDirectory(pdoc); Directory.CreateDirectory(Path.Combine(pics, "att"));
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEklEQVR4nGNgYGD4z8DAwMDAAAAMAAH0xGq5AAAAAElFTkSuQmCC");
            File.WriteAllBytes(Path.Combine(pdoc, "here.png"), png);
            File.WriteAllBytes(Path.Combine(pics, "notes", "up one.png"), png);
            File.WriteAllBytes(Path.Combine(pics, "att", "far.png"), png);
            var outside = Path.Combine(tmp, "outside.png"); File.WriteAllBytes(outside, png);
            var pmd = Path.Combine(pdoc, "pics.md");
            File.WriteAllText(pmd, "# P\n\n![a](here.png)\n\n![b](<../up one.png>)\n\n![c](" + outside + ")\n\n![[far.png]]\n\n![gone](nothing.png)\n");
            OpenFolder(pics, showPanel: true);
            await LoadFileAsync(pmd);
            await SetMode("preview");
            bool shown = await WaitFor(async () => await JsInt("Array.from(document.querySelectorAll('#preview img')).filter(i => i.complete && i.naturalWidth === 2).length") == 4
                                         && await JsInt("document.querySelectorAll('#preview .gm-img-missing').length") == 1, 6);
            Check("pictures: beside, in ../, by absolute path and ![[name]] in another folder; a missing one boxed", shown,
                  await Js("Array.from(document.querySelectorAll('#preview img, #preview .gm-img-missing')).map(i => (i.src || i.title) + ':' + (i.naturalWidth ?? '-')).join(' ')"));
            Check("pictures: a file that is not a picture, outside the document's reach, is not served",
                  !InReach(Path.Combine(tmp, "auto.md")) && InReach(Path.Combine(pics, "att", "far.png")) && IsPicture(outside), "");

            // the page's Content-Security-Policy leaves alone what documents use: local pictures (above), Mermaid,
            // KaTeX, the full highlight.js set and a data: picture, with no violation reported
            await Js("window.__cspv = []; document.addEventListener('securitypolicyviolation', e => window.__cspv.push(e.violatedDirective + ' ' + e.blockedURI))");
            var cspMd = Path.Combine(pdoc, "csp.md");
            File.WriteAllText(cspMd, "# CSP\n\n```mermaid\nflowchart LR\n  A --> B\n```\n\n$E=mc^2$\n\n```fortran\nprogram p\nend program p\n```\n\n![d](data:image/png;base64,"
                + Convert.ToBase64String(png) + ")\n");
            await LoadFileAsync(cspMd);
            bool cspOk = await WaitFor(async () => await JsInt("(document.querySelector('#preview pre.mermaid svg') ? 1 : 0) + (document.querySelector('#preview .katex') ? 1 : 0)"
                + " + (document.querySelector('#preview code.language-fortran:not([data-hl-lang]) span') ? 1 : 0)"
                + " + Array.from(document.querySelectorAll('#preview img')).filter(i => i.src.startsWith('data:') && i.naturalWidth === 2).length") == 4, 15);
            int cspPolicy = await JsInt("document.querySelector('meta[http-equiv=\"Content-Security-Policy\"]') ? 1 : 0");
            Check("content security policy: Mermaid, KaTeX, rare languages and data: pictures still work, nothing blocked",
                  cspOk && cspPolicy == 1 && await JsInt("window.__cspv.length") == 0,
                  await Js("window.__cspv.join(' | ') + ' svg:' + !!document.querySelector('#preview pre.mermaid svg') + ' katex:' + !!document.querySelector('#preview .katex')"));
            // an exported page carries the document's pictures inside it; a missing one and a web one keep their address
            var exported = EmbedPictures($"<p><img src=\"{DocUrl(Path.Combine(pdoc, "here.png"))}\" alt=\"a\"><img data-embed=\"far.png\" src=\"{DocUrl(Path.Combine(pdoc, "far.png"))}\">"
                + $"<img src=\"{DocUrl(Path.Combine(pdoc, "nothing.png"))}\"><img src=\"https://example.com/x.png\"></p>", pmd);
            Check("export: local pictures (beside the document and ![[name]]) are written into the page",
                  System.Text.RegularExpressions.Regex.Matches(exported, "src=\"data:image/png;base64,").Count == 2 && exported.Contains("nothing.png") && exported.Contains("https://example.com/x.png"), exported);
            // formulas need no network either: KaTeX's sheet goes in with its twenty fonts, none left as a file address
            var katex = KatexCssInline(Path.Combine(AppDir, "wwwroot", "lib"));
            Check("export: KaTeX's style sheet carries its fonts inside the page",
                  System.Text.RegularExpressions.Regex.Matches(katex, "url\\(data:font/woff2;base64,").Count == 20 && !katex.Contains("url(fonts/"),
                  katex.Length.ToString());
            await SetMode("visual");
            await NewDocAsync();

            // autosave writes after a pause; the switch turns it off and on
            var a = Path.Combine(tmp, "auto.md");
            File.WriteAllText(a, "# Auto\n\nbody\n");
            await LoadFileAsync(a);
            await Js("mdApp.focus(); mdApp.insertText('typed ')");
            bool ok = await WaitFor(() => Task.FromResult(!_dirty && File.ReadAllText(a).Contains("typed")), 4);
            Check("autosave: the file is written after a pause and the window is clean", ok, File.ReadAllText(a));
            AutoSaveBtn.IsChecked = false;
            await Js("mdApp.focus(); mdApp.insertText('manual ')");
            await Task.Delay(2500);
            Check("autosave: the switch off leaves the file alone", _dirty && !File.ReadAllText(a).Contains("manual"), File.ReadAllText(a));
            AutoSaveBtn.IsChecked = true;
            ok = await WaitFor(() => Task.FromResult(!_dirty && File.ReadAllText(a).Contains("manual")), 4);
            Check("autosave: the switch on saves what was pending", ok && _settings.AutoSave, File.ReadAllText(a));

            // another program writes: the text is shown and what changed is marked
            await Task.Delay(600);
            File.WriteAllText(a, "# Auto\n\nbody\n\nOutside, from another program.\n");
            ok = await WaitFor(async () => await JsInt("mdApp.getMarkdown().includes('Outside') ? 1 : 0") == 1, 4);
            int marked = await JsInt("mdApp.changesMarked()");
            Check("live reload: another program's change is shown and marked in green", ok && marked > 0 && !_dirty, $"shown {ok}, marked {marked}");

            // the page cannot be reloaded from inside, and one whose process dies comes back with its document
            await Js("location.reload()");
            await Task.Delay(800);
            Check("page: a reload leaves the document as it is", _ready && await JsInt("mdApp.getMarkdown().includes('Outside') ? 1 : 0") == 1, await Js("mdApp.getMarkdown()"));
            AutoSaveBtn.IsChecked = false;
            await Js("mdApp.focus(); mdApp.insertText('drafted ')");
            await WaitFor(() => Task.FromResult(_dirty), 3);
            await SaveRecoveryAsync();
            var onDisk = File.ReadAllText(a);
            _ = Web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.crash", "{}");
            await WaitFor(() => Task.FromResult(!_ready), 10);
            ok = await WaitFor(() => Task.FromResult(_ready), 20) && await JsInt("mdApp.getMarkdown().includes('drafted') ? 1 : 0") == 1;
            Check("page: after its process dies the draft is back, still unsaved, and the file was not touched", ok && _dirty && _path == a && File.ReadAllText(a) == onDisk, $"ready {_ready} dirty {_dirty}");
            AutoSaveBtn.IsChecked = true;
            await WaitFor(() => Task.FromResult(!_dirty), 4);

            // a file in another encoding: shown, locked, never written over
            var sj = Path.Combine(tmp, "sjis.md"); var sjBytes = new byte[] { 0x23, 0x20, 0x83, 0x65, 0x83, 0x58, 0x83, 0x67, 0x0A };
            File.WriteAllBytes(sj, sjBytes);
            ok = await OpenPathAsync(sj);
            await Js("mdApp.insertText('lost ')");
            bool wrote = await SaveAsync(false, auto: true);
            Check("encoding: a file that is not UTF-8 is read only and is never written over", ok && _cur.NotUtf8 && !wrote && !CanAutoSave() && File.ReadAllBytes(sj).SequenceEqual(sjBytes), "");
            await CloseTabAsync(_cur);

            // a file changed with no notice of it, then saved by hand: the question. Escape and closing it neither write
            // nor reload, and the next save asks again
            var behind = Path.Combine(tmp, "behind.md");
            File.WriteAllText(behind, "# Behind\n");
            AutoSaveBtn.IsChecked = false;
            ok = await OpenPathAsync(behind);
            await Js("mdApp.focus(); mdApp.insertText('mine ')");
            await WaitFor(() => Task.FromResult(_dirty), 3);
            _cur.Watcher?.Dispose(); _cur.Watcher = null;
            const string theirs = "# Written by another program\n";
            File.WriteAllText(behind, theirs);
            async Task<(bool Answered, bool Saved)> SaveAnswering(Action<ChoiceDialog> answer)
            {
                var save = SaveAsync(false);
                ChoiceDialog? question = null;
                await WaitFor(() => Task.FromResult(save.IsCompleted || (question = OwnedWindows.OfType<ChoiceDialog>().FirstOrDefault(d => d.IsVisible)) != null), 5);
                if (question != null) answer(question);
                bool answered = question is { IsVisible: false };
                if (question is { IsVisible: true }) question.Close();
                return (answered, await save);
            }
            async Task<bool> Untouched() => File.ReadAllText(behind) == theirs && _dirty && _cur.DiskText != theirs
                                            && await JsInt("mdApp.getMarkdown().includes('mine') ? 1 : 0") == 1;
            var byEscape = await SaveAnswering(d => d.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(d)!, 0, System.Windows.Input.Key.Escape) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent }));
            Check("save: Escape in the question about a file changed on disk cancels: nothing is written or reloaded",
                  ok && byEscape is { Answered: true, Saved: false } && await Untouched(), $"{byEscape} dirty {_dirty}: {File.ReadAllText(behind)}");
            var byClosing = await SaveAnswering(d => d.Close());
            Check("save: the next save asks again, and closing the question cancels too",
                  byClosing is { Answered: true, Saved: false } && await Untouched(), $"{byClosing} dirty {_dirty}: {File.ReadAllText(behind)}");
            var byKeeping = await SaveAnswering(d => d.ChooseForTest(0));
            Check("save: Keep my changes writes them over the file",
                  byKeeping is { Answered: true, Saved: true } && !_dirty && File.ReadAllText(behind).Contains("mine"), $"{byKeeping} dirty {_dirty}: {File.ReadAllText(behind)}");
            AutoSaveBtn.IsChecked = true;
            await CloseTabAsync(_cur);

            // [[name]] links: found in the open folders, a missing one marked, a click opens the file
            var root = Path.Combine(tmp, "wiki"); Directory.CreateDirectory(Path.Combine(root, "sub"));
            var w1 = Path.Combine(root, "home.md"); var w2 = Path.Combine(root, "sub", "Note-B.md");
            File.WriteAllText(w1, "# Home\n\nSee [[note-b]] and [[gone]] and `[[in code]]`.\n");
            File.WriteAllText(w2, "# B\n");
            OpenFolder(root, showPanel: true);
            await LoadFileAsync(w1);
            await SetMode("preview");
            ok = await WaitFor(async () => await JsInt("document.querySelectorAll('#preview a.wikilink').length") == 2
                                         && await JsInt("document.querySelectorAll('#preview a.wikilink.missing').length") == 1, 4);
            Check("wiki: names found in the open folders, the missing one marked, code untouched", ok,
                  await Js("Array.from(document.querySelectorAll('#preview a')).map(a => a.className + ':' + a.textContent).join(' ')"));
            OpenWiki("note-b");
            ok = await WaitFor(() => Task.FromResult(string.Equals(_path, w2, StringComparison.OrdinalIgnoreCase)), 4);
            Check("wiki: a link opens the file of that name", ok, _path ?? "(none)");
            await SetMode("visual");

            // tabs: a file per tab, each keeps its own document and unsaved text, a file is never open twice
            var tabsDir = Path.Combine(tmp, "tabs"); var deep = Path.Combine(tabsDir, "sub", "deeper");
            Directory.CreateDirectory(deep);
            var ta = Path.Combine(tabsDir, "a.md"); var tb = Path.Combine(tabsDir, "b.md");
            File.WriteAllText(ta, "# Tab A\n\nalpha\n"); File.WriteAllText(tb, "# Tab B\n\nbeta\n");
            File.WriteAllText(Path.Combine(deep, "c.md"), "# C\n");
            Check("tabs: reopening them at start is off by default", !new Settings().RestoreTabs);
            bool oa = await OpenPathAsync(ta), ob = await OpenPathAsync(tb);
            var tabA = FindTab(ta); var tabB = FindTab(tb);
            Check("tabs: each file opens in a tab of its own, the last one shown",
                  oa && ob && tabA != null && tabB != null && tabA != tabB && _cur == tabB && TabPanel.Children.Count == _tabs.Count,
                  $"{oa} {ob} tabs {_tabs.Count} headers {TabPanel.Children.Count} path {_path}");
            await ActivateAsync(tabA!);
            ok = _path == ta && await JsInt("mdApp.getMarkdown().includes('alpha') ? 1 : 0") == 1 && tabA!.View!.Visibility == Visibility.Visible && tabB!.View!.Visibility != Visibility.Visible;
            Check("tabs: switching shows the other document and hides the first", ok, _path ?? "(none)");
            int count = _tabs.Count;
            ok = await OpenPathAsync(tb);
            Check("tabs: a file already open is shown again, not opened twice", ok && _cur == tabB && _tabs.Count == count, $"tabs {_tabs.Count}, was {count}");
            AutoSaveBtn.IsChecked = false;
            await Js("mdApp.focus(); mdApp.insertText('kept ')");
            await WaitFor(() => Task.FromResult(_dirty), 3);
            await ActivateAsync(tabA!); await ActivateAsync(tabB!);
            ok = _dirty && await JsInt("mdApp.getMarkdown().includes('kept') ? 1 : 0") == 1 && tabB!.Dot!.Visibility == Visibility.Visible;
            Check("tabs: a hidden tab keeps its unsaved changes, marked on its tab", ok, $"dirty {_dirty}");
            AutoSaveBtn.IsChecked = true;   // writes what was pending
            await WaitFor(() => Task.FromResult(!_dirty), 4);
            await Task.Delay(600);
            File.WriteAllText(ta, "# Tab A\n\nalpha changed outside\n");
            bool noted = await WaitFor(() => Task.FromResult(tabA!.ChangedOnDisk), 4);
            await ActivateAsync(tabA!);
            ok = await WaitFor(async () => await JsInt("mdApp.getMarkdown().includes('outside') ? 1 : 0") == 1, 4);
            Check("tabs: a change on disk to a hidden tab is noted, and shown when the tab is", noted && ok, $"noted {noted}, shown {ok}");
            ok = await CloseTabAsync(tabB!);
            Check("tabs: closing one takes it out", ok && FindTab(tb) == null && _tabs.Count == count - 1, $"tabs {_tabs.Count}");
            await ReopenClosedTabAsync();
            Check("tabs: Reopen closed tab brings it back", FindTab(tb) != null && _path == tb, _path ?? "(none)");
            tabB = FindTab(tb);   // reopening makes a new tab: the closed one is gone for good

            // the session: kept only with the option on, untitled tabs left out, the shown tab remembered
            _settings.RestoreTabs = true; SaveTabSession();
            ok = _settings.OpenTabs.Contains(ta, PathCmp) && _settings.OpenTabs.Contains(tb, PathCmp) && _settings.OpenTabs.All(SafeFileExists)
                 && PathCmp.Equals(_settings.OpenTabs[_settings.ActiveTab], tb);
            Check("tabs: with Reopen tabs at start on, the session keeps every file and the shown one", ok,
                  string.Join(" | ", _settings.OpenTabs) + " active " + _settings.ActiveTab);
            _settings.RestoreTabs = false; SaveTabSession();
            Check("tabs: with it off, nothing is kept", _settings.OpenTabs.Count == 0, string.Join(" | ", _settings.OpenTabs));
            Check("tabs: an update reopens every tab, the shown one last", TabFiles().LastOrDefault() == tb && TabFiles().Contains(ta), string.Join(" | ", TabFiles()));

            // the spare page: started ahead, taken by the next tab that needs a page, set up when taken
            var tc = Path.Combine(tabsDir, "c.md"); File.WriteAllText(tc, "# Tab C\n\n```haskell\nmain = putStrLn \"hi\"\n```\n");
            bool spareUp = await WaitFor(() => Task.FromResult(_spare is { Started: true } s && s.Held.Count > 0), 20);
            int taken = SpareTaken;
            ok = await OpenPathAsync(tc);
            Check("tabs: a new tab takes the page started ahead", spareUp && ok && SpareTaken == taken + 1 && _path == tc
                  && await JsInt("mdApp.getMarkdown().includes('Tab C') ? 1 : 0") == 1, $"spare {spareUp} taken {SpareTaken - taken} path {_path}");
            // a code block in a language the bundle lacks: highlighted once the full set is loaded
            await SetMode("preview");
            ok = await WaitFor(async () => await JsInt("document.querySelectorAll('#preview code.language-haskell span[class^=hljs-]').length") > 0
                                         && await JsInt("document.querySelectorAll('#preview code[data-hl-lang]').length") == 0, 6);
            Check("preview: a rare language loads the full highlighter", ok, await Js("document.querySelector('#preview code') ? document.querySelector('#preview code').outerHTML.slice(0, 160) : 'none'"));
            await SetMode("visual");
            // the preview tab: a click in the panel opens a passing tab the next click reuses; typing keeps it
            var pv1 = Path.Combine(tabsDir, "p1.md"); var pv2 = Path.Combine(tabsDir, "p2.md");
            File.WriteAllText(pv1, "# P1\n"); File.WriteAllText(pv2, "# P2\n");
            bool wasPreview = _settings.PreviewTab; _settings.PreviewTab = true;
            int before = _tabs.Count;
            ok = await OpenPathAsync(pv1, preview: true);
            var p1Tab = FindTab(pv1);
            bool p1 = ok && p1Tab is { Preview: true } && p1Tab.Label!.FontStyle == FontStyles.Italic && _tabs.Count == before + 1;
            ok = await OpenPathAsync(pv2, preview: true);
            var p2Tab = FindTab(pv2);
            Check("tabs: a preview tab is reused by the next click in the panel", p1 && ok && FindTab(pv1) == null && p2Tab is { Preview: true } && _tabs.Count == before + 1,
                  $"p1 {p1} tabs {_tabs.Count} was {before}");
            AutoSaveBtn.IsChecked = false;
            await Js("mdApp.focus(); mdApp.insertText('typed ')");
            await WaitFor(() => Task.FromResult(_dirty), 3);
            Check("tabs: typing keeps a preview tab", p2Tab is { Preview: false } && p2Tab.Label!.FontStyle == FontStyles.Normal, $"preview {p2Tab?.Preview}");
            AutoSaveBtn.IsChecked = true;
            await WaitFor(() => Task.FromResult(!_dirty), 4);
            ok = await OpenPathAsync(pv1, preview: true);
            Check("tabs: a kept tab is not reused", ok && FindTab(pv2) != null && FindTab(pv1) is { Preview: true } && _tabs.Count == before + 2, $"tabs {_tabs.Count}");
            _settings.PreviewTab = wasPreview;

            // spell check: English, Spanish and Japanese at once; a word is right when any of them knows it
            var langs3 = new List<string> { "en", "es", "ja" };
            var bad = SpellChecker.Misspelled(new[] { "hello", "mundo", "canción", "xqzwrt", "日本語" }, langs3, new HashSet<string>());
            Check("spell: several languages at once, Japanese never marked", bad.Count == 1 && bad[0] == "xqzwrt", string.Join(",", bad));
            Check("spell: suggestions", SpellChecker.Suggest("helo", langs3).Contains("hello"), string.Join(",", SpellChecker.Suggest("helo", langs3)));
            // every bundled dictionary loads (a newer .aff that the Hunspell port could not read would leave its language
            // silently unchecked), and the Spanish of Uruguay knows the voseo that the general one marks
            var notLoaded = new[] { "en", "es", "es-UY" }.Where(SpellChecker.Missing).ToList();
            Check("spell: every bundled dictionary loads", notLoaded.Count == 0, string.Join(",", notLoaded));
            var voseo = new[] { "tenés", "querés", "mirá", "Montevideo" };
            var badEs = SpellChecker.Misspelled(voseo, new[] { "es" }, new HashSet<string>());
            var badUy = SpellChecker.Misspelled(voseo, new[] { "es-UY" }, new HashSet<string>());
            Check("spell: es-UY knows the voseo", badUy.Count == 0 && badEs.Contains("tenés"), $"es: {string.Join(",", badEs)} es-UY: {string.Join(",", badUy)}");
            Check("spell: the typographic apostrophe", SpellChecker.Misspelled(new[] { "don’t", "it’s", "don't" }, new[] { "en" }, new HashSet<string>()).Count == 0, "");
            var spf = Path.Combine(tabsDir, "spell.md"); File.WriteAllText(spf, "# Spell\n\nhello mundo xqzwrt vbnmqp\n");
            bool wasSpell = _settings.Spell; var wasLangs = _settings.SpellLangs.ToList();
            _settings.SpellLangs = langs3.ToList();
            await SetSpellAsync(true);
            ok = await OpenPathAsync(spf);
            string Marked() => "[...new Set(Array.from(document.querySelectorAll('.gm-misspelled')).map(e => e.dataset.word))].sort().join(',')"  /* the Visual and Markdown editors both mark */;
            ok = ok && await WaitFor(async () => await Js(Marked()) == "\"vbnmqp,xqzwrt\"", 8);
            Check("spell: the page marks the unknown words only", ok, await Js(Marked()));
            await SpellAcceptAsync("xqzwrt", permanent: false);
            ok = await WaitFor(async () => await Js(Marked()) == "\"vbnmqp\"", 4);
            Check("spell: Ignore unmarks the word", ok && SpellChecker.IsIgnored("xqzwrt"), await Js(Marked()));
            await SpellAcceptAsync("vbnmqp", permanent: true);
            ok = await WaitFor(async () => await Js(Marked()) == "\"\"", 4);
            Check("spell: Add to dictionary unmarks it and keeps it in the settings", ok && _settings.SpellWords.Contains("vbnmqp"), await Js(Marked()));
            await SetSpellAsync(false);
            Check("spell: turned off, nothing is marked", await WaitFor(async () => await JsInt("document.querySelectorAll('.gm-misspelled').length") == 0, 3), "");
            _settings.SpellWords.Remove("vbnmqp"); SpellChecker.ForgetSession();
            _settings.SpellLangs = wasLangs; await SetSpellAsync(wasSpell);
            foreach (var x in new[] { FindTab(pv1), FindTab(pv2), FindTab(tc), FindTab(spf) }) if (x != null) await CloseTabAsync(x);

            // a save that is still writing when another tab is asked for finishes on its own tab: the switch waits for
            // it, and neither file takes the other's path or text
            await ActivateAsync(tabA!);
            AutoSaveBtn.IsChecked = false;
            await Js("mdApp.focus(); mdApp.insertText('raced ')");
            await WaitFor(() => Task.FromResult(_dirty), 3);
            var racing = SaveAsync(false);
            await ActivateAsync(tabB!);
            bool raceSaved = await racing;
            bool onB = _cur == tabB, aClean = !tabA!.Dirty;
            bool aHas = File.ReadAllText(ta).Contains("raced"), bHas = File.ReadAllText(tb).Contains("raced");
            ok = raceSaved && onB && tabA.Path == ta && tabB!.Path == tb && aClean && aHas && !bHas;
            Check("save: a tab switch during a save waits for it, each file keeps its own text", ok,
                  $"saved {raceSaved}, on B {onB}, A clean {aClean}, A has it {aHas}, B has it {bHas}, A {tabA.Path}, B {tabB!.Path}");
            AutoSaveBtn.IsChecked = true;

            // writing in one step: the text, its BOM, a read-only file refused as before, no temporary file left behind
            var atomicDir = Path.Combine(tmp, "atomic"); Directory.CreateDirectory(atomicDir);
            var af = Path.Combine(atomicDir, "a.md");
            File.WriteAllText(af, "old\n");
            AtomicFile.WriteAllText(af, "new text\r\n", new UTF8Encoding(true));
            var afBytes = File.ReadAllBytes(af);
            bool afOk = afBytes.Length > 3 && afBytes[0] == 0xEF && File.ReadAllText(af) == "new text\r\n";
            File.SetAttributes(af, FileAttributes.ReadOnly);
            bool refused = false;
            try { AtomicFile.WriteAllText(af, "x", new UTF8Encoding(false)); } catch (UnauthorizedAccessException) { refused = true; }
            File.SetAttributes(af, FileAttributes.Normal);
            ok = afOk && refused && File.ReadAllText(af) == "new text\r\n" && Directory.GetFiles(atomicDir).Length == 1;
            Check("save: written in one step, BOM kept, a read-only file refused, nothing left behind", ok, string.Join(" | ", Directory.GetFiles(atomicDir).Select(Path.GetFileName)));

            // a save raises file-name events the Files panel must not rebuild the tree for; a new file still does
            int treeEvents = 0;
            using (var fw = new FileSystemWatcher(atomicDir) { NotifyFilter = NotifyFilters.FileName, IncludeSubdirectories = true })
            {
                fw.Created += (_, e) => { if (!AtomicFile.IsTemporaryName(e.FullPath)) Interlocked.Increment(ref treeEvents); };
                fw.Deleted += (_, e) => { if (!AtomicFile.IsTemporaryName(e.FullPath)) Interlocked.Increment(ref treeEvents); };
                fw.Renamed += (_, e) => { if (!(AtomicFile.ExplainedByWrite(e.FullPath) && AtomicFile.ExplainedByWrite(e.OldFullPath))) Interlocked.Increment(ref treeEvents); };
                fw.EnableRaisingEvents = true;
                for (int i = 0; i < 3; i++) AtomicFile.WriteAllText(af, $"save {i}\n", new UTF8Encoding(false));
                await Task.Delay(500);
                int afterSaves = treeEvents;
                AtomicFile.WriteAllText(Path.Combine(atomicDir, "brand-new.md"), "new\n", new UTF8Encoding(false));
                await Task.Delay(500);
                ok = afterSaves == 0 && treeEvents > 0 && AtomicFile.IsTemporaryName("a.md~RF1a2b3c.TMP") && AtomicFile.IsTemporaryName(".a.md.0123abcd.tmp")
                     && !AtomicFile.IsTemporaryName("notes.md") && AtomicFile.JustReplaced(af) && !AtomicFile.JustReplaced(Path.Combine(atomicDir, "brand-new.md"));
                Check("files panel: a save does not rebuild the tree, a new file does", ok, $"after saves {afterSaves}, after new file {treeEvents}");
            }

            // settings.json unreadable: the copy of the previous save is read, not the defaults
            var probe = new Settings { TextWidth = 1280 }; probe.Save();
            probe.TextWidth = 1600; probe.Save();
            File.WriteAllText(Settings.FilePathForTest, "{ broken");
            var back = Settings.Load();
            Check("settings: a broken settings.json gives the previous save, not the defaults", back.TextWidth == 1280, $"width {back.TextWidth}");
            _settings.Save();   // the window's own settings again

            // the tree's button: collapse all while something is open, expand all (every level) when all is closed
            CloseAllFolders(); OpenFolder(tabsDir, showPanel: true); UpdateLayout();
            CollapseAllTrees();
            bool closedAll = !AnyExpanded() && (string)FilesCollapse.Content == "";
            int opened = ExpandAllTrees();
            bool deepOpen = false;
            void Seek(System.Windows.Controls.ItemCollection items)
            {
                foreach (var i in items.OfType<System.Windows.Controls.TreeViewItem>())
                {
                    if (i.Tag is string p && PathCmp.Equals(p, deep) && i.IsExpanded) deepOpen = true;
                    Seek(i.Items);
                }
            }
            Seek(FilesTree.Items);
            Check("tree: Collapse all, then Expand all opens every level; the button follows", closedAll && deepOpen && opened >= 3 && (string)FilesCollapse.Content == "",
                  $"closed {closedAll}, deep {deepOpen}, opened {opened}, glyph {(int)((string)FilesCollapse.Content)[0]:X}");
            ToggleExpandAll();
            Check("tree: the button collapses again", !AnyExpanded() && (string)FilesCollapse.Content == "", "");

            // closing every tab leaves one empty untitled document
            await CloseTabsAsync(_tabs.AsEnumerable().Reverse());
            Check("tabs: Close all tabs leaves one empty untitled tab", _tabs.Count == 1 && _path == null && !_dirty && TabPanel.Children.Count == 1, $"tabs {_tabs.Count} path {_path}");
        }
        catch (Exception ex) { Check("self-test ran to the end", false, ex.ToString()); }
        finally
        {
            _testOut.AppendLine(_testFailures == 0 ? "self-test: all passed" : $"self-test: {_testFailures} failed");
            try { File.WriteAllText(SelfTestLog!, _testOut.ToString()); } catch { }
            _dirty = false; _closingConfirmed = true;
            StopFeatures();
            try { Directory.Delete(tmp, true); } catch { }
            Application.Current.Shutdown(_testFailures);
        }
    }
}

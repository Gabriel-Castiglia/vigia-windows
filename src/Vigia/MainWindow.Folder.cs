// Vigia -- main window: the Files panel.
// Copyright (C) 2026 Gabriel Castiglia. Licensed under the GNU GPL, version 2 only.
// Date: November 10, 2026
// SPDX-License-Identifier: GPL-2.0-only

using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Vigia;

/// <summary>Files panel: one tree per open folder (subfolders and Markdown files), like the explorer of
/// VS Code or Obsidian. Each folder is a block with its own pastel colour; a click opens the file beside it.
/// The trees follow the disk: files and folders that appear, are renamed or are deleted (also a whole open
/// folder, or a network drive that goes away and comes back) are reflected without breaking anything.</summary>
public partial class MainWindow
{
    private static readonly HashSet<string> SkippedDirs = new(StringComparer.OrdinalIgnoreCase)
        { ".git", ".svn", ".hg", "node_modules", "bin", "obj", ".vs", ".vscode", ".idea", "__pycache__", "$RECYCLE.BIN", "System Volume Information" };
    private const string Placeholder = "…";
    private static readonly StringComparer PathCmp = Paths.Cmp;

    private readonly List<string> _roots = new();                    // open folders, in the order they were opened
    private readonly HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);   // open folders not reachable now
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private string? _revealedPath;
    private string? _expandNext;                                     // folder just added: open it after the rebuild
    private bool _folderInit;
    private readonly DispatcherTimer _folderRefresh = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _folderProbe = new() { Interval = TimeSpan.FromSeconds(4) };
    private bool _probing;

    /// <summary>Called from the constructor: wires the panel and reopens the folders of the last session
    /// (plus the one passed on the command line).</summary>
    private void InitFolder(string? startFolder)
    {
        _folderRefresh.Tick += (_, _) => { _folderRefresh.Stop(); RefreshTree(); };
        _folderProbe.Tick += (_, _) => ProbeRoots();
        FilesTree.PreviewMouseLeftButtonUp += OnTreeClick;
        FilesTree.PreviewKeyDown += OnTreeKey;
        FilesTree.MouseDoubleClick += OnTreeDoubleClick;
        FilesOpenBtn.Click += (_, _) => PickFolder();
        FilesAdd.Click += (_, _) => PickFolder();
        FilesRefresh.Click += (_, _) => RefreshTree();
        FilesCollapse.Click += (_, _) => ToggleExpandAll();
        // the panel's title (FOLDERS, FILES) shows whole or not at all: cut short beside the buttons it says nothing
        FilesHeader.SizeChanged += (_, _) => FitFilesTitle();
        FilesTitle.SizeChanged += (_, _) => FitFilesTitle();
        // the button follows every folder that opens or closes, by hand or by code (bubbled from the rows)
        FilesTree.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler((_, _) => ScheduleExpandButton()));
        FilesTree.AddHandler(TreeViewItem.CollapsedEvent, new RoutedEventHandler((_, _) => ScheduleExpandButton()));
        InitFileOps();
        FilesOptions.Click += (_, _) => { var m = OptionsMenu(); m.PlacementTarget = FilesOptions; m.Placement = PlacementMode.Bottom; m.IsOpen = true; };
        InitLayout();
        InitFavorites();
        InitSearch();
        // 1.4 and earlier kept a single folder
        if (_settings.Folders.Count == 0 && _settings.Folder != null) _settings.Folders.Add(_settings.Folder);
        _settings.Folder = null;
        // what opens at start: the folders of the last session, nothing, or only the pinned ones
        _settings.PinnedFolders.RemoveAll(string.IsNullOrWhiteSpace);
        var start = _settings.StartupFolders switch
        {
            "clean" => new List<string>(),
            "pinned" => _settings.PinnedFolders.ToList(),
            _ => _settings.Folders.Concat(_settings.PinnedFolders).ToList(),
        };
        foreach (var d in start)
            if (!_roots.Contains(d, PathCmp)) _roots.Add(d);
        if (_settings.StartupFolders != "restore") SaveRoots();
        LocalizeFolder();
        if (startFolder != null) OpenFolder(startFolder, showPanel: true);
        else { RefreshTree(); ApplyFilesVisibility(); }
        _folderProbe.Start();
        _folderInit = true;
    }

    /// <summary>Self-test (--render-chrome): show the panel empty (no dirs) or with folders and one file selected.</summary>
    internal void TestFolder(string? select, params string[] dirs)
    {
        _settings.FilesPanel = true;
        LocalizeFolder();
        CloseAllFolders();
        foreach (var d in dirs) OpenFolder(d);
        if (select != null) { _path = select; _revealedPath = null; RevealCurrent(); _path = null; }
        ApplyFilesVisibility();
    }

    private void LocalizeFolder()
    {
        FilesEmpty.Text = Strings.Get("FilesEmpty");
        FilesOpenBtn.Content = Strings.Get("FilesOpenBtn");
        FilesAdd.ToolTip = Strings.Get("FolderAdd");
        FilesOptions.ToolTip = Strings.Get("FolderOptions");
        FilesRefresh.ToolTip = Strings.Get("Refresh");
        UpdateExpandButton();
        UpdateFileOpButtons();
        if (_folderInit) LocalizeSearch();
        FilesTitle.Text = Strings.Get(_roots.Count > 0 ? "RecentFolders" : "FilesTitle");
        FitFilesTitle();
        if (_roots.Count > 0) RefreshTree();   // context menus are built with the interface language
    }

    private static string FolderLabel(string dir)
    {
        var name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar));
        return string.IsNullOrEmpty(name) ? dir : name;
    }

    private void SaveRoots()
    {
        _settings.Folders = _roots.ToList(); _settings.Save();
        // the open folders are where [[name]] links are looked up: the GitHub view asks again
        if (_ready) { Wiki.Forget(); _ = Js("mdApp.refreshWikiLinks()"); }
    }

    // ------------------------------------------------------------------ open / close
    private void PickFolder()
    {
        string? start = _roots.LastOrDefault(d => !_missing.Contains(d)) ?? (_path != null ? Path.GetDirectoryName(_path) : null);
        var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = start };
        try { if (dlg.ShowDialog(this) == true) OpenFolder(dlg.FolderName); } catch { }
    }

    /// <summary>Adds a folder as one more tree (at the end, in opening order). Opening one that is already
    /// there just shows it.</summary>
    private void OpenFolder(string dir, bool showPanel = true)
    {
        try { dir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar); if (dir.EndsWith(':')) dir += Path.DirectorySeparatorChar; }
        catch { return; }
        if (!SafeDirExists(dir))
        {
            MessageBox.Show(this, string.Format(Strings.Get("FolderMissing"), dir), "Vigía", MessageBoxButton.OK, MessageBoxImage.Warning);
            _settings.RecentFolders.RemoveAll(p => PathCmp.Equals(p, dir)); _settings.Save(); BuildMenu();
            return;
        }
        _seen[dir] = (false, true);
        if (!_roots.Contains(dir, PathCmp)) { _roots.Add(dir); SaveRoots(); }
        _settings.AddRecentFolder(dir);
        if (showPanel) _settings.FilesPanel = true;
        _settings.Save();
        _expandNext = _roots.First(r => PathCmp.Equals(r, dir));
        RefreshTree();
        ApplyFilesVisibility();
        BuildMenu();
    }

    private bool IsPinned(string dir) => _settings.PinnedFolders.Contains(dir, PathCmp);

    private void TogglePin(string dir)
    {
        if (IsPinned(dir)) _settings.PinnedFolders.RemoveAll(p => PathCmp.Equals(p, dir));
        else _settings.PinnedFolders.Add(dir);
        _settings.Save();
        RefreshTree();
    }

    private void CloseRoot(string dir)
    {
        _roots.RemoveAll(r => PathCmp.Equals(r, dir));
        _settings.PinnedFolders.RemoveAll(p => PathCmp.Equals(p, dir));   // closing a pinned folder unpins it
        _settings.FolderColorMap.Remove(dir);
        StopWatching(dir);
        _missing.Remove(dir);
        SaveRoots();
        RefreshTree();
        ApplyFilesVisibility();
        BuildMenu();
    }

    private void CloseAllFolders()
    {
        foreach (var d in _roots.ToList()) StopWatching(d);
        _roots.Clear(); _missing.Clear();
        SaveRoots();
        RefreshTree();   // the favourites stay
        FilesTitle.Text = Strings.Get("FilesTitle"); FitFilesTitle();
        ApplyFilesVisibility();
        BuildMenu();
    }

    private void MoveRoot(string dir, int delta)
    {
        int i = _roots.FindIndex(r => PathCmp.Equals(r, dir)), j = i + delta;
        if (i < 0 || j < 0 || j >= _roots.Count) return;
        (_roots[i], _roots[j]) = (_roots[j], _roots[i]);
        _settings.FolderSort = "opened";
        SaveRoots();
        RefreshTree();
    }

    private void ToggleFiles()
    {
        _settings.FilesPanel = !_settings.FilesPanel; _settings.Save();
        ApplyFilesVisibility(); BuildMenu();
    }

    private void ApplyFilesVisibility()
    {
        ApplySideLayout();
        bool open = _roots.Count > 0 || _settings.FavoriteFiles.Count > 0 || (_settings.RecentPanel && _settings.Recent.Count > 0);   // favourites and recent files show without any folder
        FilesEmptyPanel.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        FilesTree.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        FilesHeaderButtons.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        FilesTitle.Text = Strings.Get(open ? "RecentFolders" : "FilesTitle"); FitFilesTitle();
    }

    // ------------------------------------------------------------------ order and colours
    /// <summary>Pinned folders first (in the order they were pinned), then the rest by the chosen order.</summary>
    private IEnumerable<string> OrderedRoots()
    {
        var pinned = _settings.PinnedFolders.Where(p => _roots.Contains(p, PathCmp)).Select(p => _roots.First(r => PathCmp.Equals(r, p))).ToList();
        return pinned.Concat(SortedRoots(_roots.Where(r => !pinned.Contains(r, PathCmp)).ToList()));
    }

    private IEnumerable<string> SortedRoots(List<string> roots) => _settings.FolderSort switch
    {
        "az" => roots.OrderBy(FolderLabel, StringComparer.CurrentCultureIgnoreCase),
        "za" => roots.OrderByDescending(FolderLabel, StringComparer.CurrentCultureIgnoreCase),
        "modified" => roots.OrderByDescending(d => { try { return _missing.Contains(d) ? DateTime.MinValue : Directory.GetLastWriteTime(d); } catch { return DateTime.MinValue; } }),
        _ => roots,
    };

    /// <summary>Hue (degrees) of an open folder: chosen by hand, or tones of the theme colour, or spread
    /// around the colour wheel (multicolour). The position in opening order keeps it stable when sorting.</summary>
    private double RootHue(string dir, out bool grey)
    {
        grey = false;
        if (_settings.FolderColorMap.TryGetValue(dir, out var h) && double.TryParse(h, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var manual)) return manual;
        int i = Math.Max(0, _roots.FindIndex(r => PathCmp.Equals(r, dir)));
        var (ah, asat, _) = ToHsl((Color)ColorConverter.ConvertFromString(Accents.Get(_settings.Accent).Light));
        if (_settings.FolderColors == "multi") return (ah + i * 137.508) % 360;
        if (asat < 0.15) grey = true;   // black / white themes: shades of grey
        double[] steps = { 0, 22, -22, 44, -44, 66, -66, 11, -11, 33, -33 };
        return (ah + steps[i % steps.Length] + 360) % 360;
    }

    private (Brush Fill, Brush Edge) RootBrushes(string dir)
    {
        if (_settings.FolderColors == "none") return (Brushes.Transparent, Brushes.Transparent);
        bool dark = ChromeIsDark();
        double hue = RootHue(dir, out bool grey);
        int i = Math.Max(0, _roots.FindIndex(r => PathCmp.Equals(r, dir)));
        double s = grey ? 0 : 1;
        Color fill = dark ? FromHsl(hue, 0.30 * s, grey ? 0.17 + (i % 4) * 0.025 : 0.20) : FromHsl(hue, 0.65 * s, grey ? 0.95 - (i % 4) * 0.02 : 0.94);
        Color edge = dark ? FromHsl(hue, 0.55 * s, grey ? 0.55 : 0.62) : FromHsl(hue, 0.55 * s, grey ? 0.55 : 0.58);
        return (new SolidColorBrush(fill), new SolidColorBrush(edge));
    }

    /// <summary>The chrome as it is painted now (the theme applied, which "Automatic" resolves).</summary>
    private static bool ChromeIsDark() =>
        Application.Current.Resources["Gm.Chrome"] is SolidColorBrush b && ToHsl(b.Color).L < 0.5;

    private static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), l = (max + min) / 2, d = max - min;
        if (d < 1e-9) return (0, 0, l);
        double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60, s, l);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        var (r, g, b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x) : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    // ------------------------------------------------------------------ tree
    // What was last found at a path on another computer. The window never waits for a server that does not answer:
    // ProbeRoots asks in the background and the panel is rebuilt when an answer changes.
    private readonly Dictionary<string, (bool File, bool Dir)> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _notAsked = new(StringComparer.OrdinalIgnoreCase);   // open folders shown before their first answer

    private static (bool File, bool Dir) Look(string path) { bool file = SafeFileExists(path); return (file, !file && SafeDirExists(path)); }

    /// <summary>What is at a path: asked now on this computer, as last found on another one (null: not asked yet).</summary>
    private (bool File, bool Dir)? Known(string path) =>
        !Paths.IsRemote(path) ? Look(path) : _seen.TryGetValue(path, out var s) ? s : null;

    /// <summary>Rebuilds every tree keeping the open folders open and the current file selected.
    /// Never throws: an unreachable folder is shown as such and checked again later.</summary>
    private void RefreshTree()
    {
        try
        {
            var expanded = new HashSet<string>(PathCmp);
            var known = new HashSet<string>(PathCmp);
            void Collect(ItemCollection items)
            {
                foreach (var i in items.OfType<TreeViewItem>())
                {
                    if (i.Tag is not string p) continue;
                    known.Add(p);
                    if (i.IsExpanded) { expanded.Add(p); Collect(i.Items); }
                }
            }
            Collect(FilesTree.Items);
            // the selected row (a folder chosen for a new file, say) is selected again after the rebuild
            var selected = (FilesTree.SelectedItem as TreeViewItem)?.Tag as string;
            var scroll = FindChild<ScrollViewer>(FilesTree);
            double offset = scroll?.VerticalOffset ?? 0;
            FilesTree.Items.Clear();
            foreach (var block in new[] { MakeFavoritesRoot(), MakeRecentRoot() })
            {
                if (block == null) continue;
                FilesTree.Items.Add(block);
                var tag = (string)block.Tag;
                if (expanded.Contains(tag) || !known.Contains(tag)) { block.IsExpanded = true; Restore(block.Items, expanded); }
            }
            foreach (var root in OrderedRoots().ToList())
            {
                var found = Known(root);
                bool ok = found is { Dir: true };
                bool first = ok && _notAsked.Remove(root);
                if (found == null) _notAsked.Add(root);
                if (ok) { _missing.Remove(root); WatchRoot(root); } else { _missing.Add(root); StopWatching(root); }
                var node = MakeRoot(root, ok);
                FilesTree.Items.Add(node);
                bool open = ok && (first || expanded.Contains(root) || !known.Contains(root) || PathCmp.Equals(root, _expandNext));
                if (open) { node.IsExpanded = true; Restore(node.Items, expanded); }
            }
            _expandNext = null;
            if (_notAsked.Count > 0) ProbeRoots();
            // Rebuilt because a file came or went (the folder watchers, a sync, another program writing): the current
            // file was already shown, so the folders stay as the user left them and the list does not scroll.
            bool shown = _path != null && _revealedPath != null && PathCmp.Equals(_revealedPath, _path);
            if (shown)
            {
                SelectCurrentQuietly();
                if (selected != null && !PathCmp.Equals(selected, _path)) SelectQuietly(selected);
                if (scroll != null) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => scroll.ScrollToVerticalOffset(offset));
            }
            else { _revealedPath = null; RevealCurrent(); }
            UpdateExpandButton();
        }
        catch { }
    }

    /// <summary>Selects the current file's row if its folder is open, without opening folders or scrolling.</summary>
    private void SelectCurrentQuietly()
    {
        if (_path != null) SelectQuietly(_path);
    }

    /// <summary>Selects a row if it is in view (its folders open), without opening folders or scrolling.</summary>
    private void SelectQuietly(string path)
    {
        TreeViewItem? found = null;
        void Look(ItemCollection items)
        {
            foreach (var i in items.OfType<TreeViewItem>())
            {
                if (i.Tag is string p && PathCmp.Equals(p, path)) found = i;   // the last one: its folder, not Favourites
                if (i.IsExpanded) Look(i.Items);
            }
        }
        Look(FilesTree.Items);
        if (found != null) found.IsSelected = true;
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var c = VisualTreeHelper.GetChild(parent, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } deeper) return deeper;
        }
        return null;
    }

    private void FitFilesTitle()
    {
        var full = new TextBlock { Text = FilesTitle.Text, FontSize = FilesTitle.FontSize, FontWeight = FilesTitle.FontWeight, FontFamily = FilesTitle.FontFamily };
        full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double room = FilesHeader.ActualWidth - FilesHeaderButtons.ActualWidth - 4;
        FilesTitle.Visibility = full.DesiredSize.Width <= room ? Visibility.Visible : Visibility.Hidden;
    }

    private bool _expandButtonQueued;

    /// <summary>Updates the expand / collapse button once the current batch of opening and closing is over.</summary>
    private void ScheduleExpandButton()
    {
        if (_expandButtonQueued) return;
        _expandButtonQueued = true;
        Dispatcher.BeginInvoke(() => { _expandButtonQueued = false; UpdateExpandButton(); }, DispatcherPriority.Background);
    }

    /// <summary>A row that names a file and, in grey, the folder it is in (Favourites, RECENT, the Search pane).</summary>
    private static void SetNameAndPlace(TextBlock t, string path, string? place = null)
    {
        t.Inlines.Clear();
        t.Inlines.Add(new Run(Path.GetFileName(path)));
        var where = new Run("   " + (place ?? FolderLabel(Path.GetDirectoryName(path) ?? path))) { FontSize = 11, FontWeight = FontWeights.Normal };
        where.SetResourceReference(TextElement.ForegroundProperty, "Gm.TextMuted");
        t.Inlines.Add(where);
    }

    private static void Restore(ItemCollection items, HashSet<string> expanded)
    {
        foreach (var i in items.OfType<TreeViewItem>())
            if (i.Tag is string p && expanded.Contains(p)) { i.IsExpanded = true; Restore(i.Items, expanded); }
    }

    private TreeViewItem MakeRoot(string dir, bool available)
    {
        var (fill, edge) = RootBrushes(dir);
        var icon = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("Gm.Icons"), FontSize = 13, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        if (_settings.FolderColors == "none") icon.SetResourceReference(TextBlock.ForegroundProperty, "Gm.FolderIcon"); else icon.Foreground = edge;
        var name = new TextBlock { Text = FolderLabel(dir).ToUpperInvariant(), FontSize = 11.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var header = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        header.Children.Add(icon);
        if (IsPinned(dir))
        {
            var pin = new TextBlock { Text = "\uE718", FontFamily = (FontFamily)FindResource("Gm.Icons"), FontSize = 11, Margin = new Thickness(6, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = Strings.Get("FolderPinnedTip") };
            pin.SetResourceReference(TextBlock.ForegroundProperty, "Gm.TextMuted");
            DockPanel.SetDock(pin, Dock.Right);
            header.Children.Add(pin);
        }
        if (!available)
        {
            var note = new TextBlock { Text = "  " + Strings.Get("FolderUnavailable"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            note.SetResourceReference(TextBlock.ForegroundProperty, "Gm.TextMuted");
            DockPanel.SetDock(note, Dock.Right);
            header.Children.Add(note);
            name.SetResourceReference(TextBlock.ForegroundProperty, "Gm.TextMuted");
        }
        header.Children.Add(name);
        var item = new TreeViewItem { Header = header, Tag = dir, ToolTip = dir, Style = (Style)FindResource("Gm.FilesRoot"), Background = fill, BorderBrush = edge };
        AutomationProperties.SetName(item, FolderLabel(dir));   // the header is a panel: without this Narrator reads no name
        ToolTipService.SetInitialShowDelay(item, 900);
        if (available) { item.Items.Add(Placeholder); item.Expanded += OnNodeExpanded; }
        item.ContextMenu = RootMenu(dir);
        return item;
    }

    /// <summary>One level: subfolders first, then Markdown files, each sorted by name. Hidden and
    /// system entries and tool folders (.git, node_modules, bin, obj…) are left out.</summary>
    private void Populate(ItemCollection items, string dir)
    {
        List<string> dirs, files;
        try
        {
            var info = new DirectoryInfo(dir);
            dirs = info.EnumerateDirectories()
                .Where(d => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !SkippedDirs.Contains(d.Name))
                .Select(d => d.FullName).OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase).ToList();
            files = info.EnumerateFiles()
                .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && Paths.IsMarkdown(f.Name))
                .Select(f => f.FullName).OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch { return; }   // gone or no access: show it empty
        foreach (var d in dirs) items.Add(MakeNode(d, true));
        foreach (var f in files) items.Add(MakeNode(f, false));
    }

    /// <summary>A row of a tree. <paramref name="extendMenu"/> adds entries to its right-click menu each time that
    /// menu is built (Favourites adds Move up / Move down).</summary>
    private TreeViewItem MakeNode(string path, bool isDir, Action<ContextMenu>? extendMenu = null)
    {
        var icon = new TextBlock
        {
            Text = isDir ? "" : "", FontFamily = (FontFamily)FindResource("Gm.Icons"), FontSize = 13,
            Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, isDir ? "Gm.FolderIcon" : "Gm.TextMuted");
        var name = new TextBlock { Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var header = new DockPanel { Background = Brushes.Transparent };
        DockPanel.SetDock(icon, Dock.Left);
        header.Children.Add(icon);
        AddStar(header, path);   // a star on the right: filled for a favourite, on hover for the rest (files and folders)
        header.Children.Add(name);

        // the style is set here: ItemContainerStyle only reaches items generated by the TreeView itself
        var item = new TreeViewItem { Header = header, Tag = path, ToolTip = path, Style = (Style)FindResource("Gm.FilesItem") };
        AutomationProperties.SetName(item, Path.GetFileName(path));   // the header is a panel: without this Narrator reads no name
        ToolTipService.SetInitialShowDelay(item, 900);
        if (isDir)
        {
            item.Items.Add(Placeholder);   // filled when first expanded
            item.Expanded += OnNodeExpanded;
        }
        // the menu is built when it opens: building one for every row made rebuilding the tree (which the folder
        // watchers do often) slow on large folders. A row in Favourites opens its file without touching the tree.
        item.ContextMenu = new ContextMenu();
        item.ContextMenuOpening += (_, e) =>
        {
            if (!ReferenceEquals(Ancestor<TreeViewItem>(e.OriginalSource as DependencyObject), item)) return;   // a row inside this one
            var menu = isDir ? FolderMenu(path) : FileMenu(path, InFavorites(item));
            extendMenu?.Invoke(menu);
            item.ContextMenu = menu;
        };
        return item;
    }

    private void OnNodeExpanded(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender) || sender is not TreeViewItem item) return;
        if (item.Items.Count == 1 && item.Items[0] is string)
        {
            item.Items.Clear();
            Populate(item.Items, (string)item.Tag);
        }
    }

    private void CollapseAllTrees() { foreach (var i in FilesTree.Items.OfType<TreeViewItem>()) CollapseAll(i); UpdateExpandButton(); }

    private static void CollapseAll(TreeViewItem item)
    {
        foreach (var c in item.Items.OfType<TreeViewItem>()) CollapseAll(c);
        item.IsExpanded = false;
    }

    /// <summary>Most folders "Expand all" opens: subfolders are read from disk as they open, so a tree as big as a
    /// whole drive stops there instead of freezing the window.</summary>
    internal const int ExpandCap = 1500;

    /// <summary>Opens every folder of the panel (the Favourites and Recent blocks too), level by level, so the upper
    /// levels are all open when the cap is reached. Returns the number of folders opened.</summary>
    internal int ExpandAllTrees()
    {
        var queue = new Queue<TreeViewItem>(FilesTree.Items.OfType<TreeViewItem>());
        int opened = 0;
        while (queue.Count > 0 && opened < ExpandCap)
        {
            var item = queue.Dequeue();
            if (item.Items.Count == 0) continue;                    // an empty folder, or a file
            if (item.Tag is string p && _missing.Contains(p)) continue;   // an open folder not reachable now
            item.IsExpanded = true;                                  // reads the folder the first time (OnNodeExpanded)
            opened++;
            foreach (var c in item.Items.OfType<TreeViewItem>()) queue.Enqueue(c);
        }
        if (queue.Count > 0) Flash(string.Format(Strings.Get("ExpandCapped"), ExpandCap));
        UpdateExpandButton();
        return opened;
    }

    /// <summary>True when any row of the panel is open (a folder, or the Favourites / Recent block).</summary>
    private bool AnyExpanded() => FilesTree.Items.OfType<TreeViewItem>().Any(AnyExpanded);

    private static bool AnyExpanded(TreeViewItem i) => i.IsExpanded || i.Items.OfType<TreeViewItem>().Any(AnyExpanded);

    /// <summary>The button of the panel's title: Collapse all while something is open, Expand all when everything is closed.</summary>
    private void ToggleExpandAll() { if (AnyExpanded()) CollapseAllTrees(); else ExpandAllTrees(); }

    private void UpdateExpandButton()
    {
        bool collapse = AnyExpanded();
        FilesCollapse.Content = collapse ? "" : "";
        FilesCollapse.ToolTip = Strings.Get(collapse ? "CollapseAll" : "ExpandAll");
    }

    private static T? Ancestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    /// <summary>A click on a folder row opens or closes it; on a file row it opens the file.</summary>
    private void OnTreeClick(object sender, MouseButtonEventArgs e)
    {
        var src = e.OriginalSource as DependencyObject;
        if (Ancestor<ToggleButton>(src) != null) return;   // the chevron toggles by itself
        if (Ancestor<TreeViewItem>(src) is not { Tag: string path } item) return;
        if (StarClicked(src, path)) { e.Handled = true; return; }   // the star of a row: favourite or not
        if (path.StartsWith("::", StringComparison.Ordinal)) { item.IsExpanded = !item.IsExpanded; return; }   // Favourites / Recent title
        Activate(item, path, preview: true);
    }

    /// <summary>A double click on a file row keeps its tab (no longer the passing one): the first click opened it.</summary>
    private void OnTreeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Ancestor<TreeViewItem>(e.OriginalSource as DependencyObject) is not { Tag: string path } || path.StartsWith("::", StringComparison.Ordinal)) return;
        if (FindTab(path) is { Preview: true } t) KeepTab(t);
    }

    private void OnTreeKey(object sender, KeyEventArgs e)
    {
        if (TreeFileKey(e)) { e.Handled = true; return; }
        if (e.Key != Key.Enter || FilesTree.SelectedItem is not TreeViewItem { Tag: string path } item) return;
        e.Handled = true;
        if (path.StartsWith("::", StringComparison.Ordinal)) { item.IsExpanded = !item.IsExpanded; return; }   // Favourites / Recent title
        Activate(item, path);
    }

    private void Activate(TreeViewItem item, string path, bool preview = false)
    {
        if (_roots.Contains(path, PathCmp) && _missing.Contains(path)) { Flash(string.Format(Strings.Get("FolderMissing"), path).Replace('\n', ' ')); return; }
        if (item.Items.Count > 0 || SafeDirExists(path)) { item.IsExpanded = !item.IsExpanded; return; }
        if (!File.Exists(path)) { Flash(Strings.Get("ItemGone")); RefreshTree(); return; }   // deleted meanwhile
        if (PathCmp.Equals(path, _path)) { if (!preview) KeepTab(_cur); return; }
        // a file opened from Favourites leaves the folders as they are: no opening down to it, no scrolling;
        // opened from its folder, the panel follows it again
        if (InFavorites(item)) _noReveal.Add(path); else _noReveal.Remove(path);
        OpenPath(path, preview);
    }

    /// <summary>Files opened from Favourites: RevealCurrent leaves the tree alone for them.</summary>
    private readonly HashSet<string> _noReveal = new(StringComparer.OrdinalIgnoreCase);

    private static bool InFavorites(TreeViewItem item)
    {
        for (var p = ItemsControl.ItemsControlFromItemContainer(item); p != null; p = ItemsControl.ItemsControlFromItemContainer(p))
            if (p is TreeViewItem { Tag: FavTag }) return true;
        return false;
    }

    // ------------------------------------------------------------------ menus
    private MenuItem MenuEntry(string text, Action run, bool? check = null, bool enabled = true)
    {
        var mi = new MenuItem { Header = text, IsEnabled = enabled };
        if (check.HasValue) { mi.IsCheckable = true; mi.IsChecked = check.Value; }
        mi.Click += (_, _) => { try { run(); } catch (Exception ex) { CommandFailed(ex); } };
        return mi;
    }

    /// <summary>A menu command that failed says so in the status bar (the clipboard held by another program, for
    /// example).</summary>
    private void CommandFailed(Exception ex)
    {
        LogError("menu", ex);
        Flash(string.Format(Strings.Get("MoveFailed"), ex.Message));
    }

    private ContextMenu FileMenu(string path, bool fromFavorites = false) => new()
    {
        Items =
        {
            MenuEntry(Strings.Plain("FileOpen"), () =>
            {
                if (!File.Exists(path)) { Flash(Strings.Get("ItemGone")); RefreshTree(); return; }
                if (PathCmp.Equals(path, _path)) return;
                if (fromFavorites) _noReveal.Add(path); else _noReveal.Remove(path);   // as a click on the row (Activate)
                OpenPath(path);
            }),
            // an extra window of this instance, as File → New window: a dedicated instance's own profile, or the main one
            MenuEntry(Strings.Get("OpenNewWindow"), () => { if (Settings.Profile != null) StartSelf("--profile", Settings.Profile, "--new-window", path); else StartSelf("--new-window", path); }),
            MenuEntry(Strings.Get("OpenDedicated"), () => OpenDedicated(path)),
            MenuEntry(Strings.Get("DedicatedShortcut"), () => DedicatedShortcut(path)),
            new Separator(),
            FavoriteEntry(path),
            new Separator(),
            MenuEntry(Strings.Plain("OpenFolder"), () => ShowInExplorer(path, true)),
            MenuEntry(Strings.Get("CopyPath"), () => Clipboard.SetText(path)),
            RenameEntry(path),
            DeleteEntry(path),
            new Separator(),
            MenuEntry(Strings.Get("ConvertTxt"), () => ConvertToText(path)),
        },
    };

    /// <summary>"Convert to TXT": the file as it reads in the GitHub view (app.js plainText), as UTF-8 text with
    /// Windows line ends, next to it as name.txt. The Markdown file is not touched and an existing .txt is never
    /// overwritten (name (2).txt, name (3).txt...).</summary>
    private async void ConvertToText(string path)
    {
        try
        {
            try
            {
                if (!File.Exists(path)) { Flash(Strings.Get("ItemGone")); RefreshTree(); return; }
                var source = await File.ReadAllTextAsync(path);      // follows a BOM, UTF-8 otherwise
                var text = JsonSerializer.Deserialize<string>(await Js("mdApp.plainText(" + JsonSerializer.Serialize(source) + ")"));
                if (text == null) { Flash(string.Format(Strings.Get("TxtFailed"), Path.GetFileName(path))); return; }
                var dir = Path.GetDirectoryName(path)!;
                var name = Path.GetFileNameWithoutExtension(path);
                var target = Path.Combine(dir, name + ".txt");
                for (int n = 2; File.Exists(target); n++) target = Path.Combine(dir, $"{name} ({n}).txt");
                using (var fs = new FileStream(target, FileMode.CreateNew))
                using (var w = new StreamWriter(fs, new UTF8Encoding(false))) w.Write(text.Replace("\n", "\r\n"));
                Flash(string.Format(Strings.Get("TxtDone"), Path.GetFileName(target)));
            }
            catch (Exception e) { Flash(string.Format(Strings.Get("TxtFailed"), e.Message)); }
        }
        catch (Exception ex) { LogError("ConvertToText", ex); }
    }

    private ContextMenu FolderMenu(string path) => new()
    {
        Items =
        {
            NewItemEntry(path, false),
            NewItemEntry(path, true),
            new Separator(),
            MenuEntry(Strings.Plain("OpenFolder"), () => ShowInExplorer(path, false)),
            MenuEntry(Strings.Get("CopyPath"), () => Clipboard.SetText(path)),
            RenameEntry(path),
            DeleteEntry(path),
            new Separator(),
            FavoriteEntry(path),
            MenuEntry(Strings.Get("Refresh"), RefreshTree),
        },
    };

    private ContextMenu RootMenu(string dir)
    {
        bool manual = _settings.FolderSort == "opened";
        int i = _roots.FindIndex(r => PathCmp.Equals(r, dir));
        var color = new MenuItem { Header = Strings.Get("FolderColor"), IsEnabled = _settings.FolderColors != "none" };
        color.Items.Add(MenuEntry(Strings.Get("FolderColorAuto"), () => { _settings.FolderColorMap.Remove(dir); _settings.Save(); RefreshTree(); }, !_settings.FolderColorMap.ContainsKey(dir)));
        color.Items.Add(new Separator());
        for (int k = 0; k < 12; k++)
        {
            double hue = k * 30;
            string key = hue.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var mi = MenuEntry(Strings.Get("Hue" + key), () => { _settings.FolderColorMap[dir] = key; _settings.Save(); RefreshTree(); },
                               _settings.FolderColorMap.TryGetValue(dir, out var cur) && cur == key);
            mi.Icon = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(FromHsl(hue, 0.6, ChromeIsDark() ? 0.45 : 0.75)) };
            color.Items.Add(mi);
        }
        return new ContextMenu
        {
            Items =
            {
                NewItemEntry(dir, false, !_missing.Contains(dir)),
                NewItemEntry(dir, true, !_missing.Contains(dir)),
                new Separator(),
                MenuEntry(Strings.Get(IsPinned(dir) ? "FolderUnpin" : "FolderPin"), () => TogglePin(dir)),
                MenuEntry(Strings.Get("FolderCloseOne"), () => CloseRoot(dir)),
                color,
                MenuEntry(Strings.Get("FolderUp"), () => MoveRoot(dir, -1), enabled: manual && i > 0),
                MenuEntry(Strings.Get("FolderDown"), () => MoveRoot(dir, +1), enabled: manual && i >= 0 && i < _roots.Count - 1),
                new Separator(),
                MenuEntry(Strings.Get("OpenDedicated"), () => OpenDedicated(dir), enabled: !_missing.Contains(dir)),
                MenuEntry(Strings.Get("DedicatedShortcut"), () => DedicatedShortcut(dir)),
                new Separator(),
                MenuEntry(Strings.Plain("OpenFolder"), () => ShowInExplorer(dir, false), enabled: !_missing.Contains(dir)),
                MenuEntry(Strings.Get("CopyPath"), () => Clipboard.SetText(dir)),
                MenuEntry(Strings.Get("Refresh"), RefreshTree),
            },
        };
    }

    /// <summary>The ⋯ button of the panel: order of the folders, colours, and folder-wide actions.</summary>
    private ContextMenu OptionsMenu()
    {
        var m = new ContextMenu();
        m.Items.Add(new MenuItem { Header = Strings.Get("FolderSortTitle"), IsEnabled = false, FontSize = 11 });
        foreach (var (key, label) in new[] { ("opened", "FolderSortOpened"), ("az", "FolderSortAz"), ("za", "FolderSortZa"), ("modified", "FolderSortModified") })
            m.Items.Add(MenuEntry(Strings.Get(label), () => { _settings.FolderSort = key; _settings.Save(); RefreshTree(); }, _settings.FolderSort == key));
        m.Items.Add(new Separator());
        m.Items.Add(new MenuItem { Header = Strings.Get("FolderColorsTitle"), IsEnabled = false, FontSize = 11 });
        foreach (var (key, label) in new[] { ("theme", "FolderColorsTheme"), ("multi", "FolderColorsMulti"), ("none", "FolderColorsNone") })
            m.Items.Add(MenuEntry(Strings.Get(label), () => { _settings.FolderColors = key; _settings.Save(); RefreshTree(); }, _settings.FolderColors == key));
        m.Items.Add(new Separator());
        m.Items.Add(new MenuItem { Header = Strings.Get("StartupTitle"), IsEnabled = false, FontSize = 11 });
        foreach (var mi in StartupItems()) m.Items.Add(mi);
        m.Items.Add(new Separator());
        m.Items.Add(MenuEntry(Strings.Get("RecentShow"), ToggleRecentPanel, _settings.RecentPanel));
        m.Items.Add(new Separator());
        m.Items.Add(MenuEntry(Strings.Get("FolderAdd"), PickFolder));
        m.Items.Add(MenuEntry(Strings.Get("ExpandAll"), () => ExpandAllTrees()));
        m.Items.Add(MenuEntry(Strings.Get("CollapseAll"), CollapseAllTrees));
        m.Items.Add(MenuEntry(Strings.Get("FolderCloseAll"), CloseAllFolders));
        return m;
    }

    /// <summary>"When Vigía starts" choices (panel ⋯ menu and File → Folders at start).</summary>
    internal IEnumerable<MenuItem> StartupItems()
    {
        foreach (var (key, label, tip) in new[] { ("restore", "StartupRestore", "StartupRestoreTip"), ("clean", "StartupClean", "StartupCleanTip"), ("pinned", "StartupPinned", "StartupPinnedTip") })
        {
            var mi = MenuEntry(Strings.Get(label), () => { _settings.StartupFolders = key; _settings.Save(); BuildMenu(); }, _settings.StartupFolders == key);
            mi.ToolTip = Strings.Get(tip);
            yield return mi;
        }
    }

    // ------------------------------------------------------------------ dedicated instances
    /// <summary>Profile name for a file or folder: its name without extension. Two with the same name do not share an
    /// instance: the profile notes whose it is (target.txt), and another path adds a short code made from the path. A
    /// profile without that note is taken by the first one that opens it.</summary>
    internal static string DedicatedName(string path, string? profilesDir = null)
    {
        var name = Directory.Exists(path) ? FolderLabel(path) : Path.GetFileNameWithoutExtension(path);
        try
        {
            var dir = Path.Combine(profilesDir ?? Path.Combine(Settings.BaseDir, "profiles"), Settings.SafeName(name));
            var note = Path.Combine(dir, "target.txt");
            if (File.Exists(note) && !PathCmp.Equals(File.ReadAllText(note).Trim(), path))
                return name + "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..6].ToLowerInvariant();
            Directory.CreateDirectory(dir);
            File.WriteAllText(note, path);
        }
        catch { /* not noted: the name alone decides */ }
        return name;
    }

    /// <summary>Opens the file or folder in its own Vigia (separate window, settings and session).
    /// Opening it again brings that window to the front.</summary>
    private static void OpenDedicated(string path) => StartSelf("--profile", DedicatedName(path), path);

    /// <summary>Desktop shortcut that always opens this file or folder in its dedicated Vigia.</summary>
    private void DedicatedShortcut(string path)
    {
        object? shell = null, l = null;
        try
        {
            var name = DedicatedName(path);
            var lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Settings.SafeName(name) + " (Vigía).lnk");
            Type t = Type.GetTypeFromProgID("WScript.Shell")!;
            shell = Activator.CreateInstance(t)!;
            dynamic link = ((dynamic)shell).CreateShortcut(lnk);
            l = link;
            link.TargetPath = Environment.ProcessPath!;
            link.Arguments = $"--profile {QuoteArg(name)} {QuoteArg(path)}";
            link.WorkingDirectory = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            link.IconLocation = Environment.ProcessPath! + ",0";   // follows the theme colour (View → Theme)
            link.Description = "Vigía — " + name;
            link.Save();
            Accents.ApplyToSystem(_settings.Accent);
            Flash(string.Format(Strings.Get("DedicatedDone"), Path.GetFileName(lnk)));
        }
        catch { Flash(Strings.Get("DedicatedFail")); }
        finally { Accents.ReleaseCom(l); Accents.ReleaseCom(shell); }   // the shell's objects, not left to the finalizer
    }

    /// <summary>One command-line argument in quotes. Backslashes before the closing quote are doubled: "D:\" alone
    /// would read as D:" followed by the rest of the line (a drive's root as a dedicated instance).</summary>
    internal static string QuoteArg(string a)
    {
        int n = 0;
        while (n < a.Length && a[a.Length - 1 - n] == '\\') n++;
        return "\"" + a.Replace("\"", "\\\"") + new string('\\', n) + "\"";
    }

    private static void StartSelf(params string[] args)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try { Process.Start(psi); } catch { }
    }

    private static void ShowInExplorer(string path, bool select)
    {
        try
        {
            if (select) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch { }
    }

    // ------------------------------------------------------------------ follow the disk
    private static bool SafeDirExists(string dir) { try { return Directory.Exists(dir); } catch { return false; } }

    private void ScheduleRefresh() => Dispatcher.BeginInvoke(() => { _folderRefresh.Stop(); _folderRefresh.Start(); });

    private void WatchRoot(string dir)
    {
        if (_watchers.ContainsKey(dir)) return;
        try
        {
            var w = new FileSystemWatcher(dir) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName, InternalBufferSize = 64 * 1024 };
            // a save (ours: AtomicFile) creates, renames and deletes temporary files: not a change of the tree. A
            // temporary file renamed to a NEW name is (a file created by Save as), so it refreshes.
            w.Created += (_, e) => { if (!AtomicFile.IsTemporaryName(e.FullPath)) ScheduleRefresh(); };
            w.Deleted += (_, e) => { if (!AtomicFile.IsTemporaryName(e.FullPath)) ScheduleRefresh(); };
            w.Renamed += (_, e) => { if (!(AtomicFile.ExplainedByWrite(e.FullPath) && AtomicFile.ExplainedByWrite(e.OldFullPath))) ScheduleRefresh(); };
            // the folder itself was deleted, or a network drive went away, or too many changes at once
            w.Error += (_, _) => Dispatcher.BeginInvoke(() => { _seen.Remove(dir); StopWatching(dir); ScheduleRefresh(); });
            w.EnableRaisingEvents = true;
            _watchers[dir] = w;
        }
        catch { }
    }

    private void StopWatching(string dir)
    {
        if (_watchers.Remove(dir, out var w)) try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
    }

    /// <summary>Every few seconds, off the UI thread (a lost network drive can take long to answer): has an
    /// open folder disappeared or come back? The watchers do not always report the folder itself. The favourites and
    /// recent files on other computers are asked about here too (Known).</summary>
    private void ProbeRoots()
    {
        if (_probing) return;
        var roots = _roots.ToList();
        var listed = _settings.FavoriteFiles.Concat(_settings.RecentPanel ? _settings.Recent : Enumerable.Empty<string>());
        var ask = roots.Concat(listed.Where(Paths.IsRemote)).Distinct(PathCmp).ToList();
        if (ask.Count == 0) return;
        _probing = true;
        var missingNow = _missing.ToHashSet(PathCmp);
        Task.Run(() =>
        {
            var found = ask.AsParallel().WithDegreeOfParallelism(8).Select(p => (Path: p, At: Look(p))).ToList();   // one dead server does not hold up the rest
            Dispatcher.BeginInvoke(() =>
            {
                _probing = false;
                bool changed = found.Any(f => roots.Contains(f.Path, PathCmp) && f.At.Dir == missingNow.Contains(f.Path));
                foreach (var (path, at) in found.Where(f => Paths.IsRemote(f.Path)))
                {
                    changed |= !_seen.TryGetValue(path, out var was) || was != at;
                    _seen[path] = at;
                }
                if (changed) RefreshTree();
            });
        });
    }

    /// <summary>Opens the folders down to the current file and selects it (called when the file changes).</summary>
    private void RevealCurrent()
    {
        if (_roots.Count == 0 || _path == null || _revealedPath == _path) return;
        _revealedPath = _path;
        if (_noReveal.Contains(_path)) return;   // opened from Favourites: the tree stays as it is
        if (!RevealPath(_path) && FilesTree.SelectedItem is TreeViewItem s) s.IsSelected = false;
    }

    /// <summary>Opens the folders down to a file or folder of an open folder, selects its row and scrolls to it.
    /// False when no open folder holds it.</summary>
    private bool RevealPath(string path)
    {
        var root = _roots.Where(r => Paths.IsOrUnder(path, r)).OrderByDescending(r => r.Length).FirstOrDefault();   // the innermost open folder
        if (root == null || _missing.Contains(root)) return false;
        var node = FilesTree.Items.OfType<TreeViewItem>().FirstOrDefault(i => PathCmp.Equals(i.Tag as string, root));
        if (node == null) return false;
        node.IsExpanded = true;
        var target = node;
        var items = node.Items;
        var current = root;
        var rest = path.Length > root.TrimEnd(Path.DirectorySeparatorChar).Length + 1 ? path.Substring(root.TrimEnd(Path.DirectorySeparatorChar).Length + 1) : "";
        foreach (var part in rest.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            var next = items.OfType<TreeViewItem>().FirstOrDefault(i => PathCmp.Equals(i.Tag as string, current));
            if (next == null) return true;
            target = next;
            if (SafeDirExists(current) && !PathCmp.Equals(current, path)) { next.IsExpanded = true; items = next.Items; }
        }
        target.IsSelected = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => target.BringIntoView());
        return true;
    }
}

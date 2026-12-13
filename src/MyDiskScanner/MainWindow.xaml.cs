using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using MyDiskScanner.Core;
using MyDiskScanner.Services;
using MyDiskScanner.ViewModels;

namespace MyDiskScanner;

public partial class MainWindow : Window, ICleanupHost
{
    /// <summary>Size = mesure active (physique ou logique).</summary>
    enum SortMode { Size, Physical, Logical, Name, Files, Modified }

    readonly RowCollection _rows = new();
    readonly HashSet<FsNode> _expanded = new();
    readonly Dictionary<GridViewColumn, (string Key, SortMode Mode)> _sortColumns = new();
    readonly DispatcherTimer _scanTimer;
    readonly DispatcherTimer _memTimer;
    readonly Stopwatch _scanWatch = new();

    FsNode? _root, _mapRoot, _selected;
    SortMode _sort = SortMode.Size;
    bool _sortDesc = true;
    Dictionary<string, int> _extColors = new();
    string? _highlightExt;
    bool _scanning;
    Scanner? _scanner;
    CancellationTokenSource? _scanCts;
    long _scanExpected;
    TimeSpan _lastElapsed;
    bool _lastInterrupted;
    List<DriveItem> _drives = new();
    IReadOnlyList<string> _scanPaths = [];
    bool _suppressExtSelection;
    List<ExtStat> _extStats = new();
    CleanupWindow? _cleanup;
    readonly DispatcherTimer _searchTimer;
    CancellationTokenSource? _searchCts;
    FileSearch.Result? _searchResult;
    /// <summary>Résultats de la recherche active, pour la carte (null : pas de recherche).</summary>
    HashSet<FsNode>? _searchSet;
    bool _suppressSearchSelection;
    /// <summary>Nombre maximal de lignes affichées (les plus grosses) ; la carte montre toutes les correspondances.</summary>
    const int SearchDisplayLimit = 1000;

    public MainWindow()
    {
        InitializeComponent();

        TreeList.ItemsSource = _rows;
        TreeList.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(TreeHeader_Click));
        _sortColumns[ColName] = ("Col.Name", SortMode.Name);
        _sortColumns[ColBar] = ("Col.Share", SortMode.Size);
        _sortColumns[ColPercent] = ("%", SortMode.Size);
        _sortColumns[ColPhysical] = ("Col.Physical", SortMode.Physical);
        _sortColumns[ColLogical] = ("Col.Logical", SortMode.Logical);
        _sortColumns[ColFiles] = ("Col.Files", SortMode.Files);
        _sortColumns[ColModified] = ("Col.Modified", SortMode.Modified);
        UpdateSortHeaders();

        Treemap.NodeClicked += n => SelectNode(n);
        Treemap.NodeDoubleClicked += n => ZoomMapTo(n.IsDirectory && n.HasChildren ? n : n.Parent);
        Treemap.NodeHovered += n => StatusText.Text = n == null ? Describe(_selected) : Describe(n);

        TreeList.ContextMenu = BuildContextMenu();
        Treemap.ContextMenu = BuildContextMenu();
        SearchList.ContextMenu = BuildContextMenu();

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchTimer.Tick += (_, _) => _ = RunSearchAsync();

        _scanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _scanTimer.Tick += (_, _) => UpdateScanProgress();
        _memTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _memTimer.Tick += (_, _) => UpdateMemory();
        _memTimer.Start();

        ThemeManager.Changed += OnThemeChanged;
        Loc.Changed += OnLanguageChanged;
        FlowDirection = Loc.FlowDirection;
        UpdateLanguageButton();
        SourceInitialized += (_, _) => ApplyTitleBar();
        Loaded += OnLoaded;
        PreviewKeyDown += Window_PreviewKeyDown;

        UpdateThemeIcon();
        UpdateMeasureButtons();
        UpdateColorizer();
        UpdateCommands();
        UpdateMemory();
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        var args = Environment.GetCommandLineArgs();
        // "C:\" (menu contextuel d'un lecteur) arrive en C:" : le \ final échappe le guillemet.
        string? path = args.Length > 1 ? args[1].Trim().TrimEnd('"') : null;
        if (path is { Length: 2 } && path[1] == ':') path += "\\";
        if (path != null && Directory.Exists(path))
            _ = StartScanAsync([path], DriveItem.ExpectedBytesFor(path));
        else
            ShowStartPanel();
    }

    // ───────────────────────────── Analyse ─────────────────────────────

    void ShowStartPanel()
    {
        if (_scanning) return;
        _drives = DriveItem.GetAll();
        foreach (var d in _drives)
            d.IsSelected = _scanPaths.Any(p => string.Equals(p, d.Root, StringComparison.OrdinalIgnoreCase));
        DriveList.ItemsSource = _drives;
        UpdateDriveSelectionUi();
        BackToResultsButton.Visibility = _root != null ? Visibility.Visible : Visibility.Collapsed;
        StartPanel.Visibility = Visibility.Visible;
        StatusText.Text = "";
        UpdateCommands();
    }

    void HideStartPanel()
    {
        StartPanel.Visibility = Visibility.Collapsed;
        UpdateCommands();
    }

    void Drive_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: DriveItem d }) return;
        d.IsSelected = !d.IsSelected;
        UpdateDriveSelectionUi();
    }

    void Drive_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: DriveItem d }) return;
        e.Handled = true;
        _ = StartScanAsync([d.Root], d.UsedBytes);
    }

    void AllDrives_Click(object sender, RoutedEventArgs e)
    {
        bool all = _drives.Count > 0 && _drives.All(d => d.IsSelected);
        foreach (var d in _drives) d.IsSelected = !all;
        UpdateDriveSelectionUi();
    }

    void ScanSelected_Click(object sender, RoutedEventArgs e) => ScanSelectedDrives();

    void ScanSelectedDrives()
    {
        var sel = _drives.Where(d => d.IsSelected).ToList();
        if (sel.Count == 0) return;
        _ = StartScanAsync(sel.Select(d => d.Root).ToList(), sel.Sum(d => d.UsedBytes));
    }

    void UpdateDriveSelectionUi()
    {
        int n = _drives.Count(d => d.IsSelected);
        ScanSelectedButton.IsEnabled = n > 0;
        ScanSelectedText.Text = n switch
        {
            0 => Loc.T("Start.SelectDrive"),
            1 => Loc.T("Start.ScanOne"),
            _ when n == _drives.Count => Loc.F("Start.ScanAll", n),
            _ => Loc.F("Start.ScanN", n),
        };
        AllDrivesIcon.Text = _drives.Count > 0 && n == _drives.Count ? "" : "";
    }

    void Folder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("Start.FolderDialog") };
        if (dlg.ShowDialog(this) == true) _ = StartScanAsync([dlg.FolderName], DriveItem.ExpectedBytesFor(dlg.FolderName));
    }

    void Back_Click(object sender, RoutedEventArgs e) => HideStartPanel();

    void NewScan_Click(object sender, RoutedEventArgs e) => ShowStartPanel();

    void Stop_Click(object sender, RoutedEventArgs e) => _scanCts?.Cancel();

    async Task StartScanAsync(IReadOnlyList<string> paths, long expectedBytes)
    {
        if (_scanning || paths.Count == 0) return;
        var roots = new List<FsNode>();
        foreach (var path in paths)
        {
            try { roots.Add(Scanner.CreateRoot(path)); }
            catch (Exception ex)
            {
                ShowError(Loc.F("Scan.ErrorOpen", path, ex.Message));
                return;
            }
        }

        // Plusieurs lecteurs : une racine virtuelle les regroupe.
        var root = roots.Count == 1
            ? roots[0]
            : Scanner.CreateVirtualRoot(Loc.F("Scan.VirtualRoot", roots.Count, string.Join("  ", roots.Select(r => r.Name.TrimEnd('\\')))));

        HideStartPanel();
        var scanner = new Scanner();
        var cts = BeginScanUi(Loc.F("Scan.Title", root.Name), expectedBytes, scanner);
        try
        {
            if (roots.Count == 1) await RunWithLargeStack(() => scanner.ScanInto(root, cts.Token));
            else await Task.Run(() => scanner.ScanMany(root, roots, cts.Token));
            _scanPaths = paths;
            var stats = await Task.Run(() => ExtensionStats.Compute(root));
            var elapsed = _scanWatch.Elapsed;

            _root = root;
            _mapRoot = root;
            _selected = root;
            _expanded.Clear();
            _expanded.Add(root);
            _highlightExt = null;
            ApplyExtStats(stats);
            _lastElapsed = elapsed;
            _lastInterrupted = cts.IsCancellationRequested;
            Title = $"MyDiskScanner — {root.Name}";
        }
        catch (Exception ex)
        {
            ShowError(Loc.F("Scan.Failed", ex.Message));
        }
        finally
        {
            EndScanUi();
        }

        if (_root == root)
        {
            Treemap.Root = root;
            AfterTreeChanged(root, renderMap: true);
            TreeList.Focus();
        }
    }

    async Task RescanAsync(FsNode? dir)
    {
        if (_scanning || dir == null || _root == null) return;
        if (!dir.IsDirectory) dir = dir.Parent; // fichier ou case d'espace libre : son dossier
        if (dir == null) return;
        if (dir == _root)
        {
            await StartScanAsync(_scanPaths, _scanPaths.Sum(DriveItem.ExpectedBytesFor));
            return;
        }

        long oldSize = dir.Size, oldAlloc = dir.Allocated, oldFiles = dir.Files, oldFolders = dir.Folders;
        var scanner = new Scanner();
        var cts = BeginScanUi(Loc.F("Scan.RefreshTitle", dir.Name), 0, scanner);
        var root = _root;
        try
        {
            // On referme le dossier : ses anciennes lignes vont disparaître.
            int idx = _rows.IndexOfNode(dir);
            if (idx >= 0) Collapse(idx);

            dir.Flags &= ~NodeFlags.AccessDenied;
            dir.LastWriteUtc = default;
            await RunWithLargeStack(() => scanner.ScanInto(dir, cts.Token));
            FsTree.Propagate(dir.Parent, dir.Size - oldSize, dir.Allocated - oldAlloc, dir.Files - oldFiles, dir.Folders - oldFolders);
            var stats = await Task.Run(() => ExtensionStats.Compute(root));
            ApplyExtStats(stats);
            _expanded.Add(dir);
        }
        catch (Exception ex)
        {
            ShowError(Loc.F("Scan.RefreshFailed", ex.Message));
        }
        finally
        {
            EndScanUi();
        }
        AfterTreeChanged(dir, renderMap: true);
    }

    CancellationTokenSource BeginScanUi(string title, long expected, Scanner scanner)
    {
        _scanning = true;
        _searchTimer.Stop();
        _searchCts?.Cancel(); // l'arbre va changer pendant l'analyse
        _scanCts = new CancellationTokenSource();
        _scanner = scanner;
        _scanExpected = expected;
        ScanTitle.Text = title;
        ScanProgress.IsIndeterminate = expected <= 0;
        ScanProgress.Value = 0;
        ScanPercent.Text = expected > 0 ? "0 %" : "";
        ScanPanel.Visibility = Visibility.Visible;
        _scanWatch.Restart();
        _scanTimer.Start();
        UpdateScanProgress();
        UpdateCommands();
        return _scanCts;
    }

    void EndScanUi()
    {
        _scanTimer.Stop();
        _scanWatch.Stop();
        ScanPanel.Visibility = Visibility.Collapsed;
        _scanning = false;
        _scanner = null;
        UpdateCommands();
    }

    void UpdateScanProgress()
    {
        var s = _scanner;
        if (s == null) return;
        long bytes = s.Bytes;
        ScanFiles.Text = Fmt.Count(s.Files);
        ScanFolders.Text = Fmt.Count(s.Directories);
        ScanSize.Text = Fmt.Size(bytes);
        ScanCurrent.Text = s.CurrentPath;
        var elapsed = _scanWatch.Elapsed;
        var timing = Loc.F("Scan.Duration", Fmt.Duration(elapsed));
        if (_scanExpected > 0)
        {
            // Avancement = octets physiques lus / espace utilisé du ou des lecteurs.
            // Plafonné à 99 % : quelques fichiers système (MFT…) ne sont jamais lisibles.
            double p = Math.Min(0.99, (double)bytes / _scanExpected);
            ScanProgress.Value = p;
            ScanPercent.Text = ((int)(p * 100)).ToString() + " %";
            if (p >= 0.05 && elapsed.TotalSeconds >= 3)
            {
                var remaining = TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - p) / p);
                timing += "  ·  " + Loc.F("Scan.Remaining", Fmt.Duration(remaining));
            }
        }
        else
        {
            ScanPercent.Text = "";
        }
        ScanElapsed.Text = timing;
    }

    /// <summary>Exécute l'analyse sur un thread dédié à grosse pile (arborescences très profondes).</summary>
    static Task RunWithLargeStack(Action action, bool sta = false)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { action(); tcs.SetResult(); }
            catch (Exception ex) { tcs.SetException(ex); }
        }, 64 * 1024 * 1024)
        { IsBackground = true, Name = "Scan" };
        if (sta) t.SetApartmentState(ApartmentState.STA); // opérations du Shell (corbeille)
        t.Start();
        return tcs.Task;
    }

    // ───────────────────────────── Arborescence ─────────────────────────────

    IEnumerable<FsNode> SortedChildren(FsNode n)
    {
        var kids = n.Children ?? [];
        // Les enfants sont déjà triés par mesure active décroissante.
        bool matchesStored = _sort == SortMode.Size
            || (_sort == SortMode.Physical && FsNode.UsePhysical)
            || (_sort == SortMode.Logical && !FsNode.UsePhysical);
        if (matchesStored && _sortDesc) return kids;
        var copy = (FsNode[])kids.Clone();
        Comparison<FsNode> cmp = _sort switch
        {
            SortMode.Name => static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
            SortMode.Files => static (a, b) => a.Files.CompareTo(b.Files),
            SortMode.Modified => static (a, b) => a.LastWriteUtc.CompareTo(b.LastWriteUtc),
            SortMode.Physical => static (a, b) => a.Allocated.CompareTo(b.Allocated),
            SortMode.Logical => static (a, b) => a.Size.CompareTo(b.Size),
            _ => static (a, b) => a.Weight.CompareTo(b.Weight),
        };
        if (_sortDesc)
        {
            var inner = cmp;
            cmp = (a, b) => inner(b, a);
        }
        Array.Sort(copy, cmp);
        return copy;
    }

    void AppendRows(List<TreeRow> list, FsNode n, int depth)
    {
        var row = new TreeRow(n, depth);
        list.Add(row);
        if (n.HasChildren && _expanded.Contains(n))
        {
            row.IsExpanded = true;
            foreach (var c in SortedChildren(n)) AppendRows(list, c, depth + 1);
        }
    }

    void RebuildRows()
    {
        var sv = FindScrollViewer(TreeList);
        double offset = sv?.VerticalOffset ?? 0;
        var list = new List<TreeRow>();
        if (_root != null) AppendRows(list, _root, 0);
        _rows.ResetWith(list);
        if (sv != null)
            Dispatcher.BeginInvoke(() => sv.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
    }

    void Expand(int index)
    {
        var row = _rows[index];
        if (row.IsExpanded || !row.Node.HasChildren) return;
        row.IsExpanded = true;
        _expanded.Add(row.Node);
        var list = new List<TreeRow>(row.Node.Children!.Length);
        foreach (var c in SortedChildren(row.Node)) AppendRows(list, c, row.Depth + 1);
        _rows.InsertRange(index + 1, list);
    }

    void Collapse(int index)
    {
        var row = _rows[index];
        if (!row.IsExpanded) return;
        row.IsExpanded = false;
        _expanded.Remove(row.Node);
        int end = index + 1;
        while (end < _rows.Count && _rows[end].Depth > row.Depth)
        {
            _expanded.Remove(_rows[end].Node);
            end++;
        }
        bool selectionInside = _selected != null && row.Node.IsAncestorOf(_selected);
        _rows.RemoveRange(index + 1, end - index - 1);
        if (selectionInside)
        {
            TreeList.SelectedItem = row;
            TreeList.ScrollIntoView(row);
        }
    }

    void Toggle(TreeRow row)
    {
        int i = _rows.IndexOf(row);
        if (i < 0) return;
        if (row.IsExpanded) Collapse(i); else Expand(i);
    }

    /// <summary>Sélectionne un nœud dans la liste en dépliant ses parents.</summary>
    void SelectNode(FsNode? node, bool focus = false)
    {
        if (node == null || _root == null || !FsTree.IsAttached(node, _root)) return;
        var chain = new List<FsNode>();
        for (var p = node.Parent; p != null; p = p.Parent) chain.Add(p);
        chain.Reverse();
        int start = 0;
        foreach (var a in chain)
        {
            int i = _rows.IndexOfNode(a, start);
            if (i < 0) i = _rows.IndexOfNode(a);
            if (i < 0) return;
            Expand(i);
            start = i;
        }
        int idx = _rows.IndexOfNode(node, start);
        if (idx < 0) idx = _rows.IndexOfNode(node);
        if (idx < 0) return;
        var row = _rows[idx];
        TreeList.SelectedItem = row;
        TreeList.ScrollIntoView(row);
        if (focus)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (TreeList.ItemContainerGenerator.ContainerFromItem(row) is ListViewItem item) item.Focus();
            }, DispatcherPriority.Loaded);
        }
    }

    void TreeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TreeList.SelectedItem is not TreeRow row) return;
        _selected = row.Node;
        Treemap.SetSelected(row.Node);
        StatusText.Text = Describe(row.Node);
        UpdateCommands();
    }

    void TreeList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { Tag: "toggle", DataContext: TreeRow row })
        {
            Toggle(row);
            e.Handled = true;
        }
    }

    void TreeList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { Tag: "toggle" }) return;
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(TreeList, d) is ListViewItem { DataContext: TreeRow row })
        {
            if (row.Node.HasChildren) Toggle(row);
            else if (!row.Node.IsDirectory) OpenNode(row.Node); // sans effet sur l'espace libre
        }
    }

    void TreeList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (TreeList.SelectedItem is not TreeRow row) return;
        int i = _rows.IndexOf(row);
        if (i < 0) return;
        switch (e.Key)
        {
            case Key.Right:
            case Key.Add:
                if (row.Node.HasChildren && !row.IsExpanded) Expand(i);
                else if (row.IsExpanded && i + 1 < _rows.Count) SelectNode(_rows[i + 1].Node, true);
                e.Handled = true;
                break;
            case Key.Left:
            case Key.Subtract:
                if (row.IsExpanded) Collapse(i);
                else if (row.Node.Parent != null) SelectNode(row.Node.Parent, true);
                e.Handled = true;
                break;
            case Key.Enter:
                if (row.Node.HasChildren) Toggle(row);
                else OpenNode(row.Node);
                e.Handled = true;
                break;
        }
    }

    void TreeHeader_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: { } col }) return;
        if (!_sortColumns.TryGetValue(col, out var info)) return;
        if (_sort == info.Mode) _sortDesc = !_sortDesc;
        else
        {
            _sort = info.Mode;
            _sortDesc = info.Mode != SortMode.Name;
        }
        UpdateSortHeaders();
        var sel = _selected;
        RebuildRows();
        SelectNode(sel);
    }

    void UpdateSortHeaders()
    {
        foreach (var (col, info) in _sortColumns)
        {
            // Tri par « mesure active » : la flèche va sur la colonne de cette mesure.
            var effective = _sort == SortMode.Size ? (FsNode.UsePhysical ? SortMode.Physical : SortMode.Logical) : _sort;
            bool active = info.Mode == effective && (col != ColBar && col != ColPercent);
            var title = Loc.T(info.Key);
            col.Header = active ? $"{title}  {(_sortDesc ? "▼" : "▲")}" : title;
        }
    }

    /// <summary>Après une modification de l'arbre : reconstruit la liste et la carte.</summary>
    void AfterTreeChanged(FsNode? select, bool renderMap)
    {
        if (_mapRoot == null || !FsTree.IsAttached(_mapRoot, _root)) _mapRoot = _root;
        if (_root != null) FreeSpace.Refresh(_root, App.Settings.ShowFreeSpace, Loc.T("Tree.FreeSpace"));
        if (select != null && select.IsFreeSpace) select = select.Parent;
        RebuildRows();
        if (renderMap)
        {
            Treemap.Root = _mapRoot;
            Treemap.Render();
        }
        var target = select != null && FsTree.IsAttached(select, _root) ? select : _root;
        SelectNode(target);
        UpdateSummary();
        UpdateMapPath();
        UpdateCommands();
        _cleanup?.Reload();
        RestartSearch();
    }

    // ───────────────────────────── Extensions & couleurs ─────────────────────────────

    void ApplyExtStats(List<ExtStat> stats)
    {
        _extStats = stats;
        _extColors = Palette.Assign(stats);
        long total = 0;
        foreach (var s in stats) total += s.Weight;
        ExtSizeCol.Header = Loc.T(FsNode.UsePhysical ? "Col.Physical" : "Col.Logical");
        var rows = stats.Select(s => new ExtRow(s, total, _extColors.TryGetValue(s.Ext, out var c) ? c : Palette.Other)).ToList();
        _suppressExtSelection = true;
        ExtList.ItemsSource = rows;
        var hl = rows.FirstOrDefault(r => r.Ext == _highlightExt);
        ExtList.SelectedItem = hl;
        if (hl == null) _highlightExt = null;
        _suppressExtSelection = false;
        UpdateColorizer();
    }

    void ExtList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressExtSelection) return;
        _highlightExt = (ExtList.SelectedItem as ExtRow)?.Ext;
        UpdateColorizer();
        Treemap.Render();
    }

    void UpdateColorizer()
    {
        var colors = _extColors;
        var hl = _highlightExt;
        var found = _searchSet;
        int bg = ToRgb(ThemeManager.GetColor("TreemapBgBrush"));
        Treemap.BackgroundColor = bg;
        Treemap.Colorizer = n =>
        {
            int c = n.IsDirectory ? Palette.Directory
                : n.IsFreeSpace ? Palette.FreeSpace
                : n.Ext != null && colors.TryGetValue(n.Ext, out var v) ? v : Palette.Other;
            bool dim = (hl != null && (n.IsDirectory || n.Ext != hl))
                       || (found != null && !FileSearch.IsInResults(n, found));
            if (dim) c = Palette.Dim(c, bg);
            return c;
        };
    }

    static int ToRgb(Color c) => (c.R << 16) | (c.G << 8) | c.B;

    // ───────────────────────────── Carte ─────────────────────────────

    void ZoomMapTo(FsNode? dir)
    {
        if (dir == null || !dir.IsDirectory || dir == _mapRoot) return;
        _mapRoot = dir;
        Treemap.Root = dir;
        Treemap.Render();
        UpdateMapPath();
        UpdateCommands();
    }

    void ZoomOut_Click(object sender, RoutedEventArgs e) => ZoomMapTo(_mapRoot?.Parent);
    void ZoomReset_Click(object sender, RoutedEventArgs e) => ZoomMapTo(_root);

    void UpdateMapPath()
    {
        MapPathText.Text = _root?.FullPath ?? "";
        bool zoomed = _mapRoot != null && _root != null && _mapRoot != _root;
        MapZoomBar.Visibility = zoomed ? Visibility.Visible : Visibility.Collapsed;
        MapZoomPath.Text = zoomed ? _mapRoot!.FullPath : "";
    }

    // ───────────────────────────── Actions sur les fichiers ─────────────────────────────

    ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        var items = new List<(MenuItem Item, Func<FsNode?, bool> Enabled)>();

        void Add(string header, string glyph, string gesture, Action action, Func<FsNode?, bool> enabled)
        {
            var mi = new MenuItem
            {
                Header = header,
                InputGestureText = gesture,
                Icon = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 14 },
            };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
            items.Add((mi, enabled));
        }

        Func<FsNode?, bool> any = n => n != null;
        Func<FsNode?, bool> real = n => n != null && !n.IsSynthetic;
        Func<FsNode?, bool> notRoot = n => CanDelete(n) && !_scanning;

        Add(Loc.T("Menu.Open"), "", Loc.T("Key.Enter"), () => OpenNode(_selected), real);
        Add(Loc.T("Menu.Explorer"), "", "Ctrl+E", () => Reveal(_selected), real);
        Add(Loc.T("Menu.CopyPath"), "", "Ctrl+C", () => CopyPath(_selected), real);
        Add(Loc.T("Menu.PowerShell"), "", "", () => PowerShellHere(_selected), real);
        menu.Items.Add(new Separator());
        Add(Loc.T("Menu.Refresh"), "", "F5", () => _ = RescanAsync(_selected), n => n != null && !_scanning);
        Add(Loc.T("Menu.ShowInMap"), "", "", () => ZoomMapTo(_selected?.IsDirectory == true ? _selected : _selected?.Parent), any);
        menu.Items.Add(new Separator());
        Add(Loc.T("Menu.Recycle"), "", Loc.T("Key.Del"), () => _ = DeleteAsync(_selected, false), notRoot);
        Add(Loc.T("Menu.DeletePermanent"), "", Loc.T("Key.ShiftDel"), () => _ = DeleteAsync(_selected, true), notRoot);

        menu.Opened += (_, _) =>
        {
            foreach (var (item, enabled) in items) item.IsEnabled = enabled(_selected);
        };
        return menu;
    }

    static bool CanDelete(FsNode? n) => n is { Parent: not null, IsSynthetic: false, IsScanRoot: false };

    void OpenNode(FsNode? n)
    {
        if (n == null || n.IsSynthetic) return;
        try { Process.Start(new ProcessStartInfo(n.FullPath) { UseShellExecute = true }); }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    void Reveal(FsNode? n)
    {
        if (n == null || n.IsSynthetic) return;
        try
        {
            var path = n.FullPath;
            if (n.IsScanRoot) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    void CopyPath(FsNode? n)
    {
        if (n == null || n.IsSynthetic) return;
        try
        {
            Clipboard.SetText(n.FullPath);
            StatusText.Text = Loc.F("Status.PathCopied", n.FullPath);
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    void PowerShellHere(FsNode? n)
    {
        if (n == null || n.IsSynthetic) return;
        var dir = n.IsDirectory ? n.FullPath : n.Parent?.FullPath;
        if (dir == null) return;
        foreach (var exe in new[] { "pwsh.exe", "powershell.exe" })
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = true });
                return;
            }
            catch { }
        }
        ShowError(Loc.T("Error.NoPowerShell"));
    }

    async Task DeleteAsync(FsNode? n, bool permanent)
    {
        if (n == null || !CanDelete(n) || _scanning || _root == null) return;
        var path = n.FullPath;
        var sizes = Loc.F("Delete.Sizes", Fmt.Size(n.Allocated), Fmt.Size(n.Size));
        var what = n.IsDirectory ? Loc.F("Delete.ThisFolder", Fmt.Count(n.Files), sizes) : Loc.F("Delete.ThisFile", sizes);
        var msg = Loc.F(permanent ? "Delete.ConfirmPermanent" : "Delete.ConfirmRecycle", what, path);
        if (MessageBox.Show(this, msg, Loc.T("Delete.ConfirmTitle"), MessageBoxButton.YesNo,
                permanent ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var option = permanent ? RecycleOption.DeletePermanently : RecycleOption.SendToRecycleBin;
        try
        {
            if (n.IsDirectory) FileSystem.DeleteDirectory(path, UIOption.AllDialogs, option, UICancelOption.DoNothing);
            else FileSystem.DeleteFile(path, UIOption.AllDialogs, option, UICancelOption.DoNothing);
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }

        bool stillThere = n.IsDirectory ? Directory.Exists(path) : File.Exists(path);
        if (stillThere)
        {
            // Annulé ou partiellement supprimé : on resynchronise ce dossier.
            if (n.IsDirectory) await RescanAsync(n);
            return;
        }

        var parent = n.Parent;
        int idx = _rows.IndexOfNode(n);
        if (idx >= 0) Collapse(idx);
        FsTree.Remove(n);
        var root = _root;
        var stats = await Task.Run(() => ExtensionStats.Compute(root));
        ApplyExtStats(stats);
        AfterTreeChanged(parent, renderMap: true);
        StatusText.Text = Loc.F(permanent ? "Status.Deleted" : "Status.Recycled", path);
    }

    // ───────────────────────────── Langue, aide, à propos ─────────────────────────────

    HelpWindow? _help;

    void Language_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = LanguageButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var lang in Loc.Languages)
        {
            var mi = new MenuItem { Header = lang.NativeName, IsCheckable = true, IsChecked = lang.Code == Loc.Current.Code };
            mi.Click += (_, _) =>
            {
                App.Settings.Language = lang.Code;
                App.Settings.Save();
                Loc.SetLanguage(lang.Code);
            };
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    void UpdateLanguageButton() => LanguageText.Text = Loc.Current.NativeName;

    /// <summary>Rafraîchit tous les textes construits par le code (le XAML se met à jour seul).</summary>
    void OnLanguageChanged()
    {
        UpdateLanguageButton();
        UpdateThemeIcon();
        UpdateSortHeaders();
        TreeList.ContextMenu = BuildContextMenu();
        Treemap.ContextMenu = BuildContextMenu();
        SearchList.ContextMenu = BuildContextMenu();
        UpdateSearchSummary();
        if (StartPanel.Visibility == Visibility.Visible && !_scanning)
        {
            var selected = _drives.Where(d => d.IsSelected).Select(d => d.Root).ToHashSet();
            _drives = DriveItem.GetAll();
            foreach (var d in _drives) d.IsSelected = selected.Contains(d.Root);
            DriveList.ItemsSource = _drives;
        }
        UpdateDriveSelectionUi();
        if (_root != null && !_scanning)
        {
            ApplyExtStats(_extStats);
            AfterTreeChanged(_selected, renderMap: false);
        }
        UpdateMemory();
    }

    void Help_Click(object sender, RoutedEventArgs e) => OpenHelp();

    void OpenHelp()
    {
        if (_help == null)
        {
            _help = new HelpWindow { Owner = this };
            _help.Closed += (_, _) => _help = null;
            _help.Show();
        }
        else
        {
            if (_help.WindowState == WindowState.Minimized) _help.WindowState = WindowState.Normal;
            _help.Activate();
        }
    }

    void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    // ───────────────────────────── Nettoyage ─────────────────────────────

    void Cleanup_Click(object sender, RoutedEventArgs e) => OpenCleanup();

    void OpenCleanup()
    {
        if (_root == null || _scanning) return;
        if (_cleanup == null)
        {
            _cleanup = new CleanupWindow(this) { Owner = this };
            _cleanup.Closed += (_, _) => _cleanup = null;
            _cleanup.Show();
            _cleanup.Reload();
        }
        else
        {
            if (_cleanup.WindowState == WindowState.Minimized) _cleanup.WindowState = WindowState.Normal;
            _cleanup.Activate();
        }
    }

    FsNode? ICleanupHost.Root => _root;
    bool ICleanupHost.IsBusy => _scanning;

    void ICleanupHost.ShowInTree(FsNode node)
    {
        if (_root == null || !FsTree.IsAttached(node, _root)) return;
        if (StartPanel.Visibility == Visibility.Visible) HideStartPanel();
        SelectNode(node, focus: true);
        Activate();
    }

    async Task<CleanupRunner.Result?> ICleanupHost.RunCleanupAsync(IReadOnlyList<CleanupItem> items, bool permanent)
    {
        if (_scanning || _root == null) return null;
        var root = _root;
        // Revalidation : l'arbre a pu changer depuis le calcul des suggestions.
        var valid = items.Where(i => i.Node is { IsVirtual: false } && FsTree.IsAttached(i.Node, root)
                                     && (i.Action != CleanupAction.DeleteItem || CanDelete(i.Node))).ToList();
        if (valid.Count == 0) return null;

        long before = root.Allocated - FreeSpace.Total(root);
        var scanner = new Scanner();
        var cts = BeginScanUi(Loc.T(permanent ? "Cleanup.Running" : "Cleanup.Recycling"), 0, scanner);
        CleanupRunner.Result? result = null;
        try
        {
            await RunWithLargeStack(() =>
            {
                var r = CleanupRunner.Run(valid, permanent,
                    (i, _) => Dispatcher.BeginInvoke(() => ScanTitle.Text = Loc.F("Cleanup.Progress", i + 1, valid.Count)), cts.Token);

                // Mise à jour de l'arbre (l'interface est bloquée par le panneau d'avancement).
                foreach (var n in r.Removed)
                    if (FsTree.IsAttached(n, root)) FsTree.Remove(n);
                Dispatcher.BeginInvoke(() => ScanTitle.Text = Loc.T("Cleanup.Updating"));
                foreach (var dir in r.ToRescan)
                {
                    if (!FsTree.IsAttached(dir, root)) continue;
                    long oldSize = dir.Size, oldAlloc = dir.Allocated, oldFiles = dir.Files, oldFolders = dir.Folders;
                    dir.Flags &= ~NodeFlags.AccessDenied;
                    scanner.ScanInto(dir, CancellationToken.None);
                    FsTree.Propagate(dir.Parent, dir.Size - oldSize, dir.Allocated - oldAlloc, dir.Files - oldFiles, dir.Folders - oldFolders);
                }
                result = r;
            }, sta: true);

            var stats = await Task.Run(() => ExtensionStats.Compute(root));
            ApplyExtStats(stats);
        }
        catch (Exception ex)
        {
            ShowError(Loc.F("Cleanup.Failed", ex.Message));
        }
        finally
        {
            EndScanUi();
        }

        // Espace analysé uniquement : la case d'espace libre grossit d'autant après AfterTreeChanged.
        long freed = Math.Max(0, before - (root.Allocated - FreeSpace.Total(root)));
        AfterTreeChanged(_selected, renderMap: true);
        if (result == null) return null;
        StatusText.Text = Loc.F(permanent ? "Status.CleanupDone" : "Status.CleanupDoneRecycle", Fmt.Size(freed));
        return result with { Freed = freed };
    }

    // ───────────────────────────── Recherche par nom ─────────────────────────────

    string SearchQuery => SearchBox.Text.Trim();

    void FocusSearch()
    {
        if (!SearchBorder.IsEnabled) return;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = SearchBox.Text.Length == 0;
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        SearchClearButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        _searchTimer.Stop();
        if (SearchQuery.Length == 0) ClearSearchResults();
        else _searchTimer.Start(); // on attend une courte pause dans la frappe
    }

    void SearchBox_FocusChanged(object sender, KeyboardFocusChangedEventArgs e) =>
        SearchBorder.SetResourceReference(Border.BorderBrushProperty, SearchBox.IsKeyboardFocusWithin ? "AccentBrush" : "DividerBrush");

    void SearchClear_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                if (SearchBox.Text.Length > 0) SearchBox.Clear();
                else TreeList.Focus();
                e.Handled = true;
                break;
            case Key.Enter:
                if (_searchTimer.IsEnabled) _ = RunSearchAsync(focusResults: true); // sans attendre la pause
                else FocusSearchResults();
                e.Handled = true;
                break;
            case Key.Down:
                FocusSearchResults();
                e.Handled = true;
                break;
        }
    }

    /// <summary>Relance la recherche active après une modification de l'arbre (analyse, suppression, mesure…).</summary>
    void RestartSearch()
    {
        if (SearchQuery.Length > 0 && !_scanning) _ = RunSearchAsync();
    }

    async Task RunSearchAsync(bool focusResults = false)
    {
        _searchTimer.Stop();
        _searchCts?.Cancel();
        var root = _root;
        var match = FileSearch.CreateMatcher(SearchQuery);
        if (root == null || match == null || _scanning) return;

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        ShowSearchPanel(true);
        if (_searchResult == null) SearchSummary.Text = Loc.T("Search.Searching");

        FileSearch.Result res;
        try { res = await Task.Run(() => FileSearch.Run(root, match, cts.Token), cts.Token); }
        catch (OperationCanceledException) { return; }
        if (cts.IsCancellationRequested || root != _root) return;

        _searchResult = res;
        _searchSet = res.Set;
        var rows = res.Matches.Take(SearchDisplayLimit).Select(n => new SearchRow(n)).ToList();
        _suppressSearchSelection = true;
        SearchList.ItemsSource = rows;
        SearchList.SelectedItem = rows.FirstOrDefault(r => r.Node == _selected);
        _suppressSearchSelection = false;
        UpdateSearchSummary();
        UpdateColorizer();
        Treemap.Render();
        if (focusResults) FocusSearchResults();
    }

    void ClearSearchResults()
    {
        _searchCts?.Cancel();
        bool hadResults = _searchSet != null;
        _searchResult = null;
        _searchSet = null;
        SearchList.ItemsSource = null;
        ShowSearchPanel(false);
        if (hadResults)
        {
            UpdateColorizer();
            Treemap.Render();
        }
    }

    void ShowSearchPanel(bool show)
    {
        SearchPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ExtList.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }

    void UpdateSearchSummary()
    {
        SearchSizeCol.Header = Loc.T(FsNode.UsePhysical ? "Col.Physical" : "Col.Logical");
        var r = _searchResult;
        if (r == null) return;
        int n = r.Matches.Count;
        SearchSummary.Text = n == 0 ? Loc.F("Search.NoResults", SearchQuery)
            : n > SearchDisplayLimit ? Loc.F("Search.ResultsCapped", Fmt.Count(n), Fmt.Size(r.Weight), Fmt.Count(SearchDisplayLimit))
            : Loc.F("Search.Results", Fmt.Count(n), Fmt.Size(r.Weight));
    }

    void FocusSearchResults()
    {
        if (SearchList.Items.Count == 0) return;
        if (SearchList.SelectedIndex < 0) SearchList.SelectedIndex = 0;
        var item = SearchList.SelectedItem;
        SearchList.ScrollIntoView(item);
        Dispatcher.BeginInvoke(() =>
        {
            if (SearchList.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem li) li.Focus();
        }, DispatcherPriority.Loaded);
    }

    void SearchList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSearchSelection || SearchList.SelectedItem is not SearchRow row) return;
        SelectNode(row.Node); // l'arbre et la carte suivent
    }

    void SearchList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(SearchList, d) is ListViewItem { DataContext: SearchRow row })
            SelectNode(row.Node, focus: true);
    }

    void SearchList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (SearchList.SelectedItem is not SearchRow row) return;
        if (e.Key == Key.Enter)
        {
            SelectNode(row.Node, focus: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && SearchList.SelectedIndex == 0)
        {
            FocusSearch();
            e.Handled = true;
        }
    }

    // ───────────────────────────── Barre d'outils / clavier ─────────────────────────────

    void Refresh_Click(object sender, RoutedEventArgs e) => _ = RescanAsync(_selected ?? _root);
    void Explorer_Click(object sender, RoutedEventArgs e) => Reveal(_selected);
    void Delete_Click(object sender, RoutedEventArgs e) => _ = DeleteAsync(_selected, false);

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_scanning)
        {
            if (e.Key == Key.Escape) { _scanCts?.Cancel(); e.Handled = true; }
            return;
        }

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (ctrl && e.Key == Key.O) { ShowStartPanel(); e.Handled = true; return; }
        if (e.Key == Key.F1) { OpenHelp(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.F) { FocusSearch(); e.Handled = true; return; }
        // La zone de recherche garde ses touches (Retour arrière, Suppr, Ctrl+C…) : voir SearchBox_PreviewKeyDown.
        if (SearchBox.IsKeyboardFocusWithin) return;

        if (StartPanel.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape && _root != null) { HideStartPanel(); e.Handled = true; }
            else if (e.Key == Key.Enter) { ScanSelectedDrives(); e.Handled = true; }
            else if (ctrl && e.Key == Key.A) { AllDrives_Click(this, e); e.Handled = true; }
            return;
        }

        switch (e.Key)
        {
            case Key.F5:
                _ = RescanAsync(_selected ?? _root);
                e.Handled = true;
                break;
            case Key.F6:
                ToggleFreeSpace();
                e.Handled = true;
                break;
            case Key.Delete:
                _ = DeleteAsync(_selected, shift);
                e.Handled = true;
                break;
            case Key.C when ctrl:
                CopyPath(_selected);
                e.Handled = true;
                break;
            case Key.E when ctrl:
                Reveal(_selected);
                e.Handled = true;
                break;
            case Key.L when ctrl:
                OpenCleanup();
                e.Handled = true;
                break;
            case Key.Back:
                ZoomMapTo(_mapRoot?.Parent);
                e.Handled = true;
                break;
            case Key.Escape:
                if (ExtList.SelectedItem != null) ExtList.SelectedItem = null;
                else if (SearchBox.Text.Length > 0) SearchBox.Clear();
                else if (_mapRoot != _root) ZoomMapTo(_root);
                e.Handled = true;
                break;
        }
    }

    void UpdateCommands()
    {
        bool ready = _root != null && !_scanning && StartPanel.Visibility != Visibility.Visible;
        RefreshButton.IsEnabled = ready;
        ZoomOutButton.IsEnabled = ready && _mapRoot?.Parent != null;
        ZoomResetButton.IsEnabled = ready && _mapRoot != _root;
        ExplorerButton.IsEnabled = ready && _selected is { IsSynthetic: false };
        DeleteButton.IsEnabled = ready && CanDelete(_selected);
        CleanupButton.IsEnabled = ready;
        SearchBorder.IsEnabled = ready;
        SearchBorder.Opacity = ready ? 1 : 0.5;
    }

    // ───────────────────────────── Thème ─────────────────────────────

    // ───────────────────────────── Mesure : physique / logique ─────────────────────────────

    void Physical_Click(object sender, RoutedEventArgs e) => _ = SetMeasureAsync(true);
    void Logical_Click(object sender, RoutedEventArgs e) => _ = SetMeasureAsync(false);

    async Task SetMeasureAsync(bool physical)
    {
        if (FsNode.UsePhysical == physical || _scanning) return;
        FsNode.UsePhysical = physical;
        App.Settings.SizeMode = physical ? "physical" : "logical";
        App.Settings.Save();
        UpdateMeasureButtons();
        UpdateSortHeaders();

        if (_root != null)
        {
            var root = _root;
            var stats = _extStats;
            await Task.Run(() =>
            {
                FsTree.ResortAll(root);
                ExtensionStats.Sort(stats);
            });
            ApplyExtStats(stats);
            AfterTreeChanged(_selected, renderMap: true);
        }
    }

    // ───────────────────────────── Espace libre ─────────────────────────────

    void FreeSpace_Click(object sender, RoutedEventArgs e)
    {
        ToggleFreeSpace();
        FreeSpaceButton.IsChecked = App.Settings.ShowFreeSpace; // refusé pendant une analyse : on remet l'état réel
    }

    void ToggleFreeSpace()
    {
        if (_scanning) return;
        App.Settings.ShowFreeSpace = !App.Settings.ShowFreeSpace;
        App.Settings.Save();
        UpdateMeasureButtons();
        if (_root != null) AfterTreeChanged(_selected, renderMap: true);
    }

    void UpdateMeasureButtons()
    {
        FreeSpaceButton.IsChecked = App.Settings.ShowFreeSpace;
        foreach (var (button, active) in new[] { (PhysicalButton, FsNode.UsePhysical), (LogicalButton, !FsNode.UsePhysical) })
        {
            if (active)
            {
                button.SetResourceReference(BackgroundProperty, "CardBrush");
                button.SetResourceReference(ForegroundProperty, "AccentBrush");
                button.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                button.Background = Brushes.Transparent;
                button.SetResourceReference(ForegroundProperty, "SubtleTextBrush");
                button.FontWeight = FontWeights.Normal;
            }
        }
    }

    void Theme_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.Apply(!ThemeManager.IsDark);
        App.Settings.Theme = ThemeManager.IsDark ? "dark" : "light";
        App.Settings.Save();
    }

    void OnThemeChanged()
    {
        UpdateThemeIcon();
        ApplyTitleBar();
        UpdateColorizer();
        Treemap.Render();
    }

    void UpdateThemeIcon()
    {
        ThemeIcon.Text = ThemeManager.IsDark ? "" : ""; // soleil / lune
        ThemeButton.ToolTip = Loc.T(ThemeManager.IsDark ? "Toolbar.ThemeLight" : "Toolbar.ThemeDark");
    }

    void ApplyTitleBar() =>
        NativeMethods.ApplyTitleBar(this, ThemeManager.IsDark, ThemeManager.GetColor("PanelBrush"), ThemeManager.GetColor("TextBrush"));

    // ───────────────────────────── Divers ─────────────────────────────

    static string Describe(FsNode? n)
    {
        if (n == null) return "";
        if (n.IsFreeSpace) return Loc.F("Status.FreeSpace", n.Parent?.FullPath ?? "", Fmt.Size(n.Allocated));
        var s = Loc.F("Status.Describe", n.FullPath, Fmt.Size(n.Allocated), Fmt.Size(n.Size));
        if (n.IsDirectory) s += Loc.F("Status.DescribeDir", Fmt.Count(n.Files), Fmt.Count(n.Folders));
        return s;
    }

    void UpdateSummary()
    {
        long free = FreeSpace.Total(_root);
        SummaryText.Text = _root == null ? ""
            : Loc.F("Status.Summary", Fmt.Count(_root.Files), Fmt.Count(_root.Folders), Fmt.Size(_root.Allocated - free), Fmt.Size(_root.Size - free),
                Loc.F("Scan.Done", Fmt.Duration(_lastElapsed)) + (_lastInterrupted ? " " + Loc.T("Scan.Interrupted") : ""));
    }

    void UpdateMemory()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            MemoryText.Text = Loc.F("Status.Memory", Fmt.Size(p.WorkingSet64));
        }
        catch { }
    }

    void ShowError(string message) =>
        MessageBox.Show(this, message, "MyDiskScanner", MessageBoxButton.OK, MessageBoxImage.Warning);

    static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var r = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (r != null) return r;
        }
        return null;
    }
}

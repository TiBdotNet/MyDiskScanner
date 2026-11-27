using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MyDiskScanner.Core;
using MyDiskScanner.Services;
using MyDiskScanner.ViewModels;

namespace MyDiskScanner;

/// <summary>Ce que la fenêtre Nettoyage attend de la fenêtre principale.</summary>
public interface ICleanupHost
{
    FsNode? Root { get; }
    bool IsBusy { get; }
    void ShowInTree(FsNode node);
    Task<CleanupRunner.Result?> RunCleanupAsync(IReadOnlyList<CleanupItem> items, bool permanent);
}

/// <summary>
/// Fenêtre dédiée au nettoyage : regroupe par catégorie ce qui peut être supprimé pour gagner
/// de la place, avec un niveau de confiance (sans risque / à vérifier / conseil).
/// Par défaut, seuls les éléments « sans risque » sont cochés.
/// </summary>
public partial class CleanupWindow : Window
{
    readonly ICleanupHost _host;
    List<CleanupCategoryRow> _categories = new();
    CancellationTokenSource? _analysisCts;
    bool _busy;
    /// <summary>Choix de l'utilisateur, conservés quand les suggestions sont recalculées.</summary>
    readonly Dictionary<FsNode, bool> _userChecks = new();

    public CleanupWindow(ICleanupHost host)
    {
        InitializeComponent();
        _host = host;
        ThemeManager.Changed += ApplyTitleBar;
        Loc.Changed += OnLanguageChanged;
        FlowDirection = Loc.FlowDirection;
        SourceInitialized += (_, _) => ApplyTitleBar();
        Closed += (_, _) =>
        {
            ThemeManager.Changed -= ApplyTitleBar;
            Loc.Changed -= OnLanguageChanged;
            _analysisCts?.Cancel();
        };
        PreviewKeyDown += Window_PreviewKeyDown;
        UpdateSelection();
    }

    /// <summary>Les lignes recalculent leurs textes : on reconstruit simplement les suggestions.</summary>
    void OnLanguageChanged() => Reload();

    void ApplyTitleBar() =>
        NativeMethods.ApplyTitleBar(this, ThemeManager.IsDark, ThemeManager.GetColor("PanelBrush"), ThemeManager.GetColor("TextBrush"));

    // ───────────── Analyse ─────────────

    /// <summary>Recalcule les suggestions à partir de l'arbre actuel de la fenêtre principale.</summary>
    public async void Reload()
    {
        var root = _host.Root;
        _analysisCts?.Cancel();
        if (root == null)
        {
            ShowMessage("\uE721", Loc.T("Cleanup.NoScan.Title"), Loc.T("Cleanup.NoScan.Text"));
            SetCategories(new());
            return;
        }

        var cts = _analysisCts = new CancellationTokenSource();
        if (_categories.Count == 0) ShowMessage("\uE721", Loc.T("Cleanup.Searching.Title"), Loc.T("Cleanup.Searching.Text"));
        SubtitleText.Text = Loc.F("Cleanup.SubtitleFrom", root.Name);
        List<CleanupItem> items;
        try
        {
            items = await Task.Run(() => CleanupAnalyzer.Analyze(root, cts.Token), cts.Token);
        }
        catch (OperationCanceledException) { return; }
        if (cts.IsCancellationRequested || _host.Root != root) return;

        // Coches : le choix de l'utilisateur, sinon « sans risque » par défaut.
        bool IsChecked(CleanupItem i) =>
            _userChecks.TryGetValue(i.Node, out var v) ? v : i.Category.Risk == CleanupRisk.Safe;

        var cats = items
            .GroupBy(i => i.Category)
            .Select(g => new CleanupCategoryRow(g.Key, g, IsChecked))
            .OrderBy(c => c.Risk)
            .ThenByDescending(c => c.TotalBytes)
            .ToList();
        SetCategories(cats);

        if (cats.Count == 0)
            ShowMessage("\uE73E", Loc.T("Cleanup.Nothing.Title"), Loc.T("Cleanup.Nothing.Text"));
        else
            MessagePanel.Visibility = Visibility.Collapsed;
    }

    void SetCategories(List<CleanupCategoryRow> cats)
    {
        var previous = (CategoryList.SelectedItem as CleanupCategoryRow)?.Category;
        foreach (var c in _categories) c.SelectionChanged -= OnSelectionChanged;
        _categories = cats;
        foreach (var c in cats) c.SelectionChanged += OnSelectionChanged;

        CategoryList.ItemsSource = cats;
        CategoryList.SelectedItem = cats.FirstOrDefault(c => c.Category == previous) ?? cats.FirstOrDefault();

        long safe = cats.Where(c => c.Risk == CleanupRisk.Safe).Sum(c => c.TotalBytes);
        long review = cats.Where(c => c.Risk == CleanupRisk.Review).Sum(c => c.TotalBytes);
        SafeTotalText.Text = cats.Count == 0 ? "—" : Fmt.Size(safe);
        ReviewTotalText.Text = cats.Count == 0 ? "—" : Fmt.Size(review);
        UpdateSelection();
    }

    void ShowMessage(string glyph, string title, string text)
    {
        MessageIcon.Text = glyph;
        MessageTitle.Text = title;
        MessageText.Text = text;
        MessagePanel.Visibility = Visibility.Visible;
    }

    void Reload_Click(object sender, RoutedEventArgs e) => Reload();

    // ───────────── Sélection ─────────────

    void OnSelectionChanged()
    {
        // Mémorise les choix pour qu'un recalcul ne les écrase pas.
        foreach (var c in _categories)
            foreach (var i in c.Items)
                _userChecks[i.Node] = i.IsChecked;
        UpdateSelection();
    }

    IEnumerable<CleanupItemRow> CheckedItems => _categories.SelectMany(c => c.Items).Where(i => i.IsChecked);

    void UpdateSelection()
    {
        var sel = CheckedItems.ToList();
        long bytes = sel.Sum(i => i.Item.Bytes);
        SelectionText.Text = sel.Count == 0
            ? Loc.T("Cleanup.NoSelection")
            : Loc.F("Cleanup.Selection", CleanupCategoryRow.ItemsText(sel.Count), Fmt.Size(bytes));
        DeleteText.Text = sel.Count == 0 ? Loc.T("Cleanup.Clean") : Loc.F("Cleanup.CleanSize", Fmt.Size(bytes));
        bool can = sel.Count > 0 && !_busy;
        DeleteButton.IsEnabled = can;
        RecycleButton.IsEnabled = can;
        ReloadButton.IsEnabled = !_busy;
        var current = ItemList.SelectedItem as CleanupItemRow;
        ShowInTreeButton.IsEnabled = current != null && !_busy;
        ExplorerButton.IsEnabled = current != null;
    }

    void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ItemList.ItemsSource = (CategoryList.SelectedItem as CleanupCategoryRow)?.Items;
        UpdateSelection();
    }

    void ItemList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelection();

    void ItemList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(ItemList, d) is ListViewItem { DataContext: CleanupItemRow row })
            ShowInTree(row);
    }

    void ItemList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ItemList.SelectedItem is not CleanupItemRow row) return;
        if (e.Key == Key.Space)
        {
            row.IsChecked = !row.IsChecked;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            ShowInTree(row);
            e.Handled = true;
        }
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (e.Key == Key.E && Keyboard.Modifiers == ModifierKeys.Control) { Reveal(ItemList.SelectedItem as CleanupItemRow); e.Handled = true; }
        else if (e.Key == Key.F5) { Reload(); e.Handled = true; }
    }

    void ShowInTree_Click(object sender, RoutedEventArgs e) => ShowInTree(ItemList.SelectedItem as CleanupItemRow);
    void Explorer_Click(object sender, RoutedEventArgs e) => Reveal(ItemList.SelectedItem as CleanupItemRow);

    void ShowInTree(CleanupItemRow? row)
    {
        if (row == null || _busy) return;
        _host.ShowInTree(row.Node);
    }

    void Reveal(CleanupItemRow? row)
    {
        if (row == null) return;
        try { Process.Start("explorer.exe", $"/select,\"{row.Node.FullPath}\""); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "MyDiskScanner", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // ───────────── Nettoyage ─────────────

    void Recycle_Click(object sender, RoutedEventArgs e) => _ = CleanAsync(permanent: false);
    void Delete_Click(object sender, RoutedEventArgs e) => _ = CleanAsync(permanent: true);

    async Task CleanAsync(bool permanent)
    {
        if (_busy) return;
        if (_host.IsBusy)
        {
            MessageBox.Show(this, Loc.T("Cleanup.Busy"),
                "MyDiskScanner", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var sel = CheckedItems.Select(i => i.Item).ToList();
        if (sel.Count == 0) return;

        long bytes = sel.Sum(i => i.Bytes);
        int review = sel.Count(i => i.Category.Risk == CleanupRisk.Review);
        bool recycleBin = sel.Any(i => i.Action == CleanupAction.EmptyRecycleBin);
        var lines = new List<string>
        {
            Loc.F(permanent ? "Cleanup.Confirm.Permanent" : "Cleanup.Confirm.Recycle", CleanupCategoryRow.ItemsText(sel.Count), Fmt.Size(bytes)),
            "",
        };
        foreach (var g in sel.GroupBy(i => i.Category).OrderBy(g => g.Key.Order))
            lines.Add($"  •  {g.Key.Title} : {Fmt.Size(g.Sum(i => i.Bytes))}");
        lines.Add("");
        if (review > 0)
            lines.Add(Loc.F("Cleanup.Confirm.Review", CleanupCategoryRow.ItemsText(review)));
        lines.Add(Loc.T(permanent ? "Cleanup.Confirm.Irreversible" : "Cleanup.Confirm.RecycleNote"));
        if (recycleBin) lines.Add(Loc.T("Cleanup.Confirm.EmptyBin"));
        lines.Add(Loc.T("Cleanup.Confirm.InUse"));

        if (MessageBox.Show(this, string.Join("\n", lines), Loc.T("Cleanup.Confirm.Title"), MessageBoxButton.YesNo,
                permanent || review > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        _busy = true;
        UpdateSelection();
        ShowMessage("\uEA99", Loc.T("Cleanup.InProgress.Title"), Loc.T("Cleanup.InProgress.Text"));
        CleanupRunner.Result? result;
        try
        {
            result = await _host.RunCleanupAsync(sel, permanent);
        }
        finally
        {
            _busy = false;
        }
        foreach (var i in sel) _userChecks.Remove(i.Node);
        // La fenêtre principale a modifié l'arbre : elle déclenche Reload(). On s'assure du rafraîchissement.
        Reload();
        if (result != null)
        {
            var msg = Loc.F("Cleanup.Result", Fmt.Size(result.Freed), CleanupCategoryRow.ItemsText(result.Done));
            if (result.Failed > 0)
                msg += "  " + Loc.F("Cleanup.Result.Failed", CleanupCategoryRow.ItemsText(result.Failed));
            SubtitleText.Text = msg;
        }
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using MyDiskScanner.Core;
using MyDiskScanner.Services;

namespace MyDiskScanner.ViewModels;

public abstract class Notifier : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Une suggestion de nettoyage (fichier ou dossier) dans la fenêtre Nettoyage.</summary>
public sealed class CleanupItemRow : Notifier
{
    bool _isChecked;

    public CleanupItemRow(CleanupItem item, CleanupCategoryRow owner, bool isChecked)
    {
        Item = item;
        Owner = owner;
        _isChecked = isChecked && item.Action != CleanupAction.None;
        Location = item.Node.Parent?.FullPath ?? "";
    }

    public CleanupItem Item { get; }
    public CleanupCategoryRow Owner { get; }
    public FsNode Node => Item.Node;

    public bool CanCheck => Item.Action != CleanupAction.None;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value || !CanCheck) return;
            _isChecked = value;
            OnChanged(nameof(IsChecked));
            Owner.ChildChanged();
        }
    }

    /// <summary>Change la coche sans prévenir la catégorie (mise à jour groupée).</summary>
    internal void SetCheckedSilently(bool value)
    {
        if (_isChecked == value || !CanCheck) return;
        _isChecked = value;
        OnChanged(nameof(IsChecked));
    }

    public string Name => Node.IsScanRoot ? Node.FullPath : Node.Name;
    public string Location { get; }
    public string Icon => Node.IsDirectory ? "" : "";
    public bool IsDirectory => Node.IsDirectory;
    public string SizeText => Fmt.Size(Item.Bytes);
    public string FilesText => Node.IsDirectory ? Fmt.Count(Node.Files) : "";
    public string ModifiedText => Fmt.Date(Node.LastWriteUtc);
    public string Note => Item.Note ?? "";
}

/// <summary>Une catégorie de nettoyage et ses éléments.</summary>
public sealed class CleanupCategoryRow : Notifier
{
    bool _bulk;

    public CleanupCategoryRow(CleanupCategory category, IEnumerable<CleanupItem> items, Func<CleanupItem, bool> isChecked)
    {
        Category = category;
        Items = items.Select(i => new CleanupItemRow(i, this, isChecked(i))).ToList();
        TotalBytes = Items.Sum(i => i.Item.Bytes);
    }

    public CleanupCategory Category { get; }
    public List<CleanupItemRow> Items { get; }
    public long TotalBytes { get; }

    public event Action? SelectionChanged;

    public string Title => Category.Title;
    public string Description => Category.Description;
    public string Glyph => Category.Glyph;
    public CleanupRisk Risk => Category.Risk;
    public bool CanCheck => Category.Risk != CleanupRisk.Advice;

    public string RiskText => Category.Risk switch
    {
        CleanupRisk.Safe => Loc.T("Cleanup.Risk.Safe"),
        CleanupRisk.Review => Loc.T("Cleanup.Risk.Review"),
        _ => Loc.T("Cleanup.Risk.Advice"),
    };

    public string SizeText => Fmt.Size(TotalBytes);
    public string CountText => ItemsText(Items.Count);

    public static string ItemsText(int n) => n == 1 ? Loc.T("Cleanup.Items.One") : Loc.F("Cleanup.Items.Many", Fmt.Count(n));

    public long SelectedBytes => Items.Where(i => i.IsChecked).Sum(i => i.Item.Bytes);
    public int SelectedCount => Items.Count(i => i.IsChecked);

    /// <summary>Case à trois états : tout, rien ou une partie des éléments.</summary>
    public bool? IsChecked
    {
        get
        {
            if (!CanCheck) return false;
            int n = SelectedCount;
            return n == 0 ? false : n == Items.Count ? true : null;
        }
        set
        {
            if (!CanCheck) return;
            // Un clic sur une case partielle la coche entièrement.
            bool v = value ?? true;
            _bulk = true;
            foreach (var i in Items) i.SetCheckedSilently(v);
            _bulk = false;
            ChildChanged();
        }
    }

    internal void ChildChanged()
    {
        if (_bulk) return;
        OnChanged(nameof(IsChecked));
        SelectionChanged?.Invoke();
    }
}

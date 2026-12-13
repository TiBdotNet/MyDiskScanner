using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using MyDiskScanner.Core;
using MyDiskScanner.Services;

namespace MyDiskScanner.ViewModels;

/// <summary>Une ligne de l'arborescence « aplatie » (liste virtualisée).</summary>
public sealed class TreeRow : INotifyPropertyChanged
{
    bool _isExpanded;

    public TreeRow(FsNode node, int depth)
    {
        Node = node;
        Depth = depth;
    }

    public FsNode Node { get; }
    public int Depth { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            OnChanged(nameof(IsExpanded));
            OnChanged(nameof(Chevron));
        }
    }

    public bool IsDirectory => Node.IsDirectory;
    public Thickness Indent => new(4 + Depth * 18, 0, 0, 0);
    public string Chevron => Node.HasChildren ? (IsExpanded ? "" : "") : "";

    public string Icon
    {
        get
        {
            if (Node.IsVirtual) return "";                              // ordinateur
            if (Node.IsScanRoot && Node.Name.Length <= 3) return "";    // lecteur
            if (Node.IsFreeSpace) return "";                          // espace libre (case vide)
            if ((Node.Flags & NodeFlags.ReparsePoint) != 0) return "";  // lien
            return Node.IsDirectory ? "" : "";
        }
    }

    public string Name => (Node.Flags & NodeFlags.AccessDenied) != 0 ? Node.Name + "   " + Loc.T("Tree.AccessDenied") : Node.Name;

    public double Fraction =>
        Node.Parent == null ? 1 : Node.Parent.Weight > 0 ? (double)Node.Weight / Node.Parent.Weight : 0;

    public double BarWidth => Math.Clamp(Fraction * 100, 0, 100);
    public string PercentText => Fmt.Percent(Fraction);
    public string PhysicalText => Fmt.Size(Node.Allocated);
    public string LogicalText => Fmt.Size(Node.Size);
    /// <summary>La colonne de la mesure active est en gras, l'autre en retrait.</summary>
    public FontWeight PhysicalWeight => FsNode.UsePhysical ? FontWeights.SemiBold : FontWeights.Normal;
    public FontWeight LogicalWeight => FsNode.UsePhysical ? FontWeights.Normal : FontWeights.SemiBold;
    public double PhysicalOpacity => FsNode.UsePhysical ? 1 : 0.6;
    public double LogicalOpacity => FsNode.UsePhysical ? 0.6 : 1;
    /// <summary>Écart notable entre logique et physique (fichier fragmenté, compressé, cloud…).</summary>
    public bool SizesDiffer => Node.Size > 0 && Node.Allocated < Node.Size / 2;
    public string FilesText => Node.IsDirectory ? Fmt.Count(Node.Files) : "";
    public string ModifiedText => Fmt.Date(Node.LastWriteUtc);

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnChanged(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>
/// Collection observable capable d'insérer/supprimer des plages entières.
/// Les grosses opérations émettent un seul « Reset » au lieu de centaines de milliers de notifications :
/// c'est ce qui permet d'ouvrir un dossier de 500 000 fichiers sans figer l'interface.
/// </summary>
public sealed class RowCollection : ObservableCollection<TreeRow>
{
    const long SmallOpBudget = 4_000_000;

    List<TreeRow> Inner => (List<TreeRow>)Items;

    public void InsertRange(int index, List<TreeRow> rows)
    {
        if (rows.Count == 0) return;
        if ((long)rows.Count * (Count + 1) < SmallOpBudget && rows.Count <= 2000)
        {
            for (int i = 0; i < rows.Count; i++) Insert(index + i, rows[i]);
            return;
        }
        CheckReentrancy();
        Inner.InsertRange(index, rows);
        RaiseReset();
    }

    public void RemoveRange(int index, int count)
    {
        if (count <= 0) return;
        if ((long)count * (Count + 1) < SmallOpBudget && count <= 2000)
        {
            for (int i = count - 1; i >= 0; i--) RemoveAt(index + i);
            return;
        }
        CheckReentrancy();
        Inner.RemoveRange(index, count);
        RaiseReset();
    }

    public void ResetWith(List<TreeRow> rows)
    {
        CheckReentrancy();
        Inner.Clear();
        Inner.AddRange(rows);
        RaiseReset();
    }

    public int IndexOfNode(FsNode node, int start = 0)
    {
        var l = Inner;
        for (int i = Math.Max(0, start); i < l.Count; i++)
            if (l[i].Node == node) return i;
        return -1;
    }

    void RaiseReset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs("Count"));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

public sealed class ExtRow
{
    public ExtRow(ExtStat s, long total, int color)
    {
        Ext = s.Ext;
        Display = s.Ext.Length == 0 ? Loc.T("Ext.None") : s.Ext;
        Bytes = s.Weight;
        Count = s.Count;
        Fraction = total > 0 ? (double)s.Weight / total : 0;
        var b = new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color));
        b.Freeze();
        Brush = b;
    }

    public string Ext { get; }
    public string Display { get; }
    public long Bytes { get; }
    public long Count { get; }
    public double Fraction { get; }
    public Brush Brush { get; }
    public string SizeText => Fmt.Size(Bytes);
    public string PercentText => Fmt.Percent(Fraction);
    public string CountText => Fmt.Count(Count);
}

/// <summary>Une ligne de résultat de la recherche par nom.</summary>
public sealed class SearchRow
{
    public SearchRow(FsNode node) => Node = node;

    public FsNode Node { get; }
    public bool IsDirectory => Node.IsDirectory;
    public string Icon => (Node.Flags & NodeFlags.ReparsePoint) != 0 ? "" : Node.IsDirectory ? "" : "";
    public string Name => Node.Name;
    public string SizeText => Fmt.Size(Node.Weight);
    public string FolderText => Node.Parent?.FullPath ?? "";
}

public sealed class DriveItem : INotifyPropertyChanged
{
    bool _isSelected;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckGlyph)));
        }
    }

    public string CheckGlyph => IsSelected ? "" : "";
    public event PropertyChangedEventHandler? PropertyChanged;

    public required string Root { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string Detail { get; init; }
    public string PercentText { get; init; } = "";
    public long UsedBytes { get; init; }
    public GridLength UsedStar { get; init; }
    public GridLength FreeStar { get; init; }
    public bool IsCritical { get; init; }

    public static List<DriveItem> GetAll()
    {
        var list = new List<DriveItem>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                long total = d.TotalSize, free = d.TotalFreeSpace, used = total - free;
                double frac = total > 0 ? (double)used / total : 0;
                string type = TypeName(d.DriveType);
                string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? type : d.VolumeLabel;
                list.Add(new DriveItem
                {
                    Root = d.RootDirectory.FullName,
                    Title = $"{label} ({d.Name.TrimEnd('\\')})",
                    Subtitle = $"{type} · {d.DriveFormat}",
                    Detail = Loc.F("Drive.Free", Fmt.Size(free), Fmt.Size(total)),
                    PercentText = (frac * 100).ToString("0", Loc.Culture) + " %",
                    UsedBytes = used,
                    UsedStar = new GridLength(Math.Max(frac, 0.0001), GridUnitType.Star),
                    FreeStar = new GridLength(Math.Max(1 - frac, 0.0001), GridUnitType.Star),
                    IsCritical = frac >= 0.9,
                });
            }
            catch { }
        }
        return list;
    }

    public static long ExpectedBytesFor(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (root != null && string.Equals(full.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                var d = new DriveInfo(root);
                return d.TotalSize - d.TotalFreeSpace;
            }
        }
        catch { }
        return 0;
    }

    static string TypeName(DriveType t) => t switch
    {
        DriveType.Fixed => Loc.T("Drive.Fixed"),
        DriveType.Removable => Loc.T("Drive.Removable"),
        DriveType.Network => Loc.T("Drive.Network"),
        DriveType.CDRom => Loc.T("Drive.CDRom"),
        DriveType.Ram => Loc.T("Drive.Ram"),
        _ => Loc.T("Drive.Other"),
    };
}

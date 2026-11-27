using System;
using System.Collections.Generic;
using System.IO;

namespace MyDiskScanner.Core;

/// <summary>
/// Cases « espace libre » : une par lecteur analysé en entier, ajoutée comme enfant de la racine
/// du lecteur pour voir dans l'arborescence et la carte la place encore disponible.
/// </summary>
public static class FreeSpace
{
    static FsNode[] ScanRoots(FsNode root) => root.IsVirtual ? root.Children ?? [] : [root];

    /// <summary>Racines d'analyse qui sont des lecteurs entiers (C:\, D:\…).</summary>
    static IEnumerable<FsNode> DriveRoots(FsNode root)
    {
        foreach (var r in ScanRoots(root))
        {
            if (!r.IsScanRoot || !r.IsDirectory) continue;
            var path = r.FullPath;
            if (string.Equals(path, Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase)) yield return r;
        }
    }

    /// <summary>Retire puis, si demandé, recrée les cases avec l'espace libre actuel des lecteurs.</summary>
    public static void Refresh(FsNode root, bool show, string name)
    {
        Remove(root);
        if (!show) return;
        foreach (var r in new List<FsNode>(DriveRoots(root)))
        {
            long free;
            try { free = new DriveInfo(r.FullPath).TotalFreeSpace; }
            catch { continue; }
            if (free <= 0) continue;
            var node = new FsNode
            {
                Name = name,
                Parent = r,
                Size = free,
                Allocated = free,
                Flags = NodeFlags.FreeSpace,
            };
            r.Children = [.. r.Children ?? [], node];
            FsTree.Propagate(r, free, free, 0, 0);
        }
    }

    public static void Remove(FsNode root)
    {
        var found = new List<FsNode>();
        foreach (var r in ScanRoots(root))
            foreach (var c in r.Children ?? [])
                if (c.IsFreeSpace) found.Add(c);
        foreach (var n in found) FsTree.Remove(n);
    }

    /// <summary>Total des cases d'espace libre (pour ne compter que l'espace analysé).</summary>
    public static long Total(FsNode? root)
    {
        if (root == null) return 0;
        long total = 0;
        foreach (var r in ScanRoots(root))
            foreach (var c in r.Children ?? [])
                if (c.IsFreeSpace) total += c.Allocated;
        return total;
    }
}

using System;
using System.Text;

namespace MyDiskScanner.Core;

[Flags]
public enum NodeFlags : byte
{
    None = 0,
    Directory = 1,
    ReparsePoint = 2,
    AccessDenied = 4,
    /// <summary>Racine virtuelle regroupant plusieurs lecteurs (aucun chemin réel).</summary>
    Virtual = 8,
    /// <summary>Case « espace libre » d'un lecteur (aucun fichier réel).</summary>
    FreeSpace = 16,
}

/// <summary>
/// Un fichier ou un dossier. Volontairement compact (champs publics, pas de chemin stocké)
/// pour tenir des millions d'entrées en mémoire.
/// </summary>
public sealed class FsNode
{
    public string Name = "";
    public FsNode? Parent;
    /// <summary>Enfants triés par taille décroissante. null pour un fichier.</summary>
    public FsNode[]? Children;
    /// <summary>Taille logique : somme des tailles déclarées des fichiers (EndOfFile).</summary>
    public long Size;
    /// <summary>Taille physique : espace réellement alloué sur le disque.</summary>
    public long Allocated;
    /// <summary>Nombre de fichiers (1 pour un fichier).</summary>
    public long Files;
    /// <summary>Nombre de sous-dossiers (récursif).</summary>
    public long Folders;
    public DateTime LastWriteUtc;
    /// <summary>Extension en minuscules, internée ("" si aucune). null pour un dossier.</summary>
    public string? Ext;
    public NodeFlags Flags;

    /// <summary>Mesure active pour la carte, les pourcentages et le tri : physique (défaut) ou logique.</summary>
    public static volatile bool UsePhysical = true;

    /// <summary>Taille selon la mesure active.</summary>
    public long Weight => UsePhysical ? Allocated : Size;

    public bool IsDirectory => (Flags & NodeFlags.Directory) != 0;
    public bool HasChildren => Children is { Length: > 0 };
    public bool IsVirtual => (Flags & NodeFlags.Virtual) != 0;
    public bool IsFreeSpace => (Flags & NodeFlags.FreeSpace) != 0;
    /// <summary>Élément sans chemin réel : racine virtuelle ou case d'espace libre.</summary>
    public bool IsSynthetic => (Flags & (NodeFlags.Virtual | NodeFlags.FreeSpace)) != 0;
    /// <summary>Racine réelle d'une analyse (lecteur ou dossier choisi), sous une éventuelle racine virtuelle.</summary>
    public bool IsScanRoot => !IsVirtual && (Parent == null || Parent.IsVirtual);

    public string FullPath
    {
        get
        {
            if (Parent == null || IsScanRoot) return Name;
            int depth = 0;
            for (var n = this; n != null && !n.IsVirtual; n = n.Parent) depth++;
            var parts = new string[depth];
            int i = depth;
            for (var n = this; n != null && !n.IsVirtual; n = n.Parent) parts[--i] = n.Name;
            var sb = new StringBuilder(parts[0], 256);
            for (int k = 1; k < parts.Length; k++)
            {
                if (sb.Length > 0 && sb[^1] != '\\') sb.Append('\\');
                sb.Append(parts[k]);
            }
            return sb.ToString();
        }
    }

    public bool IsAncestorOf(FsNode? node)
    {
        for (var p = node?.Parent; p != null; p = p.Parent)
            if (p == this) return true;
        return false;
    }

    public override string ToString() => Name;
}

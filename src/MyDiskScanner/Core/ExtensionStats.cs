using System.Collections.Generic;

namespace MyDiskScanner.Core;

public sealed class ExtStat
{
    public string Ext = "";
    /// <summary>Taille logique cumulée.</summary>
    public long Bytes;
    /// <summary>Taille physique cumulée.</summary>
    public long Allocated;
    public long Count;

    public long Weight => FsNode.UsePhysical ? Allocated : Bytes;
}

public static class ExtensionStats
{
    public static List<ExtStat> Compute(FsNode root)
    {
        var map = new Dictionary<string, ExtStat>();
        var stack = new Stack<FsNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            var kids = n.Children;
            if (kids == null) continue;
            foreach (var c in kids)
            {
                if (c.IsDirectory)
                {
                    stack.Push(c);
                    continue;
                }
                if (c.IsFreeSpace) continue;
                var ext = c.Ext ?? "";
                if (!map.TryGetValue(ext, out var s)) map[ext] = s = new ExtStat { Ext = ext };
                s.Bytes += c.Size;
                s.Allocated += c.Allocated;
                s.Count++;
            }
        }
        var list = new List<ExtStat>(map.Values);
        Sort(list);
        return list;
    }

    /// <summary>Trie selon la mesure active.</summary>
    public static void Sort(List<ExtStat> list) => list.Sort((a, b) => b.Weight.CompareTo(a.Weight));
}

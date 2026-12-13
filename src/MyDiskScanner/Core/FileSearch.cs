using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace MyDiskScanner.Core;

/// <summary>
/// Recherche par nom dans l'arbre déjà analysé (aucun accès disque).
/// La requête est découpée en mots qui doivent tous correspondre au nom :
/// un mot simple est cherché comme sous-chaîne, un mot avec * ou ? est un motif sur le nom entier (ex. *.iso).
/// </summary>
public static class FileSearch
{
    public sealed class Result
    {
        /// <summary>Correspondances triées par taille décroissante (mesure active).</summary>
        public required List<FsNode> Matches { get; init; }
        /// <summary>Toutes les correspondances, pour la mise en évidence dans la carte.</summary>
        public required HashSet<FsNode> Set { get; init; }
        /// <summary>Taille totale, sans compter deux fois un fichier situé dans un dossier trouvé.</summary>
        public long Weight { get; init; }
    }

    public static Func<string, bool>? CreateMatcher(string query)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0) return null;
        var tests = terms.Select(CreateTermMatcher).ToArray();
        if (tests.Length == 1) return tests[0];
        return name =>
        {
            foreach (var t in tests)
                if (!t(name)) return false;
            return true;
        };
    }

    static Func<string, bool> CreateTermMatcher(string term)
    {
        if (term.IndexOfAny(['*', '?']) < 0)
            return name => name.Contains(term, StringComparison.OrdinalIgnoreCase);
        var pattern = "^" + Regex.Escape(term).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
        var rx = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        return rx.IsMatch;
    }

    public static Result Run(FsNode root, Func<string, bool> match, CancellationToken ct)
    {
        var matches = new List<FsNode>();
        long weight = 0;
        var stack = new Stack<(FsNode Node, bool InsideMatch)>();
        stack.Push((root, false));
        int counter = 0;
        while (stack.Count > 0)
        {
            if ((++counter & 4095) == 0) ct.ThrowIfCancellationRequested();
            var (n, inside) = stack.Pop();
            bool hit = false;
            // Racines (lecteurs, racine virtuelle) et cases d'espace libre ne sont pas des résultats.
            if (!n.IsSynthetic && !n.IsScanRoot && match(n.Name))
            {
                hit = true;
                matches.Add(n);
                if (!inside) weight += n.Weight;
            }
            if (n.Children is { } kids)
                foreach (var c in kids) stack.Push((c, inside || hit));
        }
        ct.ThrowIfCancellationRequested();
        matches.Sort(static (a, b) => b.Weight.CompareTo(a.Weight));
        return new Result { Matches = matches, Set = new HashSet<FsNode>(matches, ReferenceEqualityComparer.Instance), Weight = weight };
    }

    /// <summary>Vrai si le nœud ou l'un de ses dossiers parents fait partie des résultats.</summary>
    public static bool IsInResults(FsNode node, HashSet<FsNode> set)
    {
        for (var n = node; n != null; n = n.Parent)
            if (set.Contains(n)) return true;
        return false;
    }
}

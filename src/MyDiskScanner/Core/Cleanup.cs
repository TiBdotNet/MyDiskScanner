using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using MyDiskScanner.Services;

namespace MyDiskScanner.Core;

/// <summary>Niveau de confiance d'une suggestion de nettoyage.</summary>
public enum CleanupRisk
{
    /// <summary>Recréé automatiquement par Windows ou l'application : aucune donnée perdue.</summary>
    Safe,
    /// <summary>Probablement inutile, mais à regarder avant de supprimer.</summary>
    Review,
    /// <summary>Ne se supprime pas comme un fichier : un réglage permet de récupérer la place.</summary>
    Advice,
}

public enum CleanupAction
{
    /// <summary>Supprime l'élément lui-même (fichier ou dossier).</summary>
    DeleteItem,
    /// <summary>Vide le dossier mais le conserve (Temp, caches…).</summary>
    DeleteContents,
    /// <summary>Vide la corbeille du lecteur (SHEmptyRecycleBin).</summary>
    EmptyRecycleBin,
    /// <summary>Aucune suppression possible : conseil seulement.</summary>
    None,
}

public sealed class CleanupCategory
{
    public required string Id { get; init; }
    /// <summary>Titre et description traduits (clés Cleanup.Cat.{Id}.Title / .Desc).</summary>
    public string Title => Loc.T($"Cleanup.Cat.{Id}.Title");
    public string Description => Loc.T($"Cleanup.Cat.{Id}.Desc");
    public required string Glyph { get; init; }
    public required CleanupRisk Risk { get; init; }
    public int Order { get; init; }
}

public sealed class CleanupItem
{
    public required FsNode Node { get; init; }
    public required CleanupCategory Category { get; init; }
    public required CleanupAction Action { get; init; }
    /// <summary>Clé de traduction de la remarque (Cleanup.Note.*), ou null.</summary>
    public string? NoteKey { get; init; }
    public string? Note => NoteKey == null ? null : Loc.T(NoteKey);
    /// <summary>Espace récupérable : la taille réellement occupée sur le disque.</summary>
    public long Bytes => Node.Allocated;
}

/// <summary>
/// Repère, dans l'arbre déjà analysé, ce qui peut être supprimé pour gagner de la place.
/// Aucun accès disque : tout se déduit des chemins, noms, tailles et dates de la dernière analyse.
/// Les chemins connus sont rangés dans un arbre de préfixes (relatif à la racine du lecteur,
/// « * » = n'importe quel dossier) parcouru en même temps que l'arborescence : le coût reste
/// proportionnel au nombre de nœuds, sans construire un seul chemin complet.
/// </summary>
public static class CleanupAnalyzer
{
    // ───────────── Catégories ─────────────

    public static readonly CleanupCategory Temp = new()
    {
        Id = "temp", Order = 0, Glyph = "\uE7C3", Risk = CleanupRisk.Safe,
    };
    public static readonly CleanupCategory Browser = new()
    {
        Id = "browser", Order = 1, Glyph = "\uE774", Risk = CleanupRisk.Safe,
    };
    public static readonly CleanupCategory AppCache = new()
    {
        Id = "appcache", Order = 2, Glyph = "\uE8F1", Risk = CleanupRisk.Safe,
    };
    public static readonly CleanupCategory WindowsUpdate = new()
    {
        Id = "wu", Order = 3, Glyph = "\uE895", Risk = CleanupRisk.Safe,
    };
    public static readonly CleanupCategory Dumps = new()
    {
        Id = "dumps", Order = 4, Glyph = "\uE7BA", Risk = CleanupRisk.Safe,
    };
    public static readonly CleanupCategory RecycleBin = new()
    {
        Id = "recycle", Order = 5, Glyph = "\uE74D", Risk = CleanupRisk.Safe,
    };
    public static readonly CleanupCategory DevCache = new()
    {
        Id = "devcache", Order = 6, Glyph = "\uE943", Risk = CleanupRisk.Safe,
    };
    public static readonly CleanupCategory DevBuild = new()
    {
        Id = "devbuild", Order = 7, Glyph = "\uE74C", Risk = CleanupRisk.Review,
    };
    public static readonly CleanupCategory OldWindows = new()
    {
        Id = "oldwin", Order = 8, Glyph = "\uE7F8", Risk = CleanupRisk.Review,
    };
    public static readonly CleanupCategory Downloads = new()
    {
        Id = "downloads", Order = 9, Glyph = "\uE896", Risk = CleanupRisk.Review,
    };
    public static readonly CleanupCategory Logs = new()
    {
        Id = "logs", Order = 10, Glyph = "\uE9F9", Risk = CleanupRisk.Review,
    };
    public static readonly CleanupCategory BigOld = new()
    {
        Id = "bigold", Order = 11, Glyph = "\uE823", Risk = CleanupRisk.Review,
    };
    public static readonly CleanupCategory Hibernation = new()
    {
        Id = "hiber", Order = 12, Glyph = "\uE708", Risk = CleanupRisk.Advice,
    };

    const long MinBytes = 1L << 20;                 // en dessous de 1 Mo : bruit
    const long DownloadMinBytes = 5L << 20;
    const long LogMinBytes = 50L << 20;
    const long BigFileMinBytes = 1L << 30;

    // ───────────── Arbre de préfixes ─────────────

    [Flags]
    enum Zone : byte
    {
        None = 0,
        /// <summary>Windows, Program Files, ProgramData, AppData : pas d'heuristiques (projets, gros fichiers).</summary>
        Protected = 1,
        Downloads = 2,
    }

    sealed class Trie
    {
        public readonly Dictionary<string, Trie> Children = new(StringComparer.OrdinalIgnoreCase);
        public Trie? Any;
        public CleanupCategory? Category;
        public CleanupAction Action;
        public Zone Zone;

        public Trie Add(string pattern)
        {
            var t = this;
            foreach (var seg in pattern.Split('\\'))
            {
                if (seg == "*") t = t.Any ??= new Trie();
                else if (!t.Children.TryGetValue(seg, out var next)) t = t.Children[seg] = next = new Trie();
                else t = next;
            }
            return t;
        }
    }

    static readonly Trie Rules = BuildRules();

    static Trie BuildRules()
    {
        var root = new Trie();
        void Rule(CleanupCategory c, CleanupAction a, params string[] patterns)
        {
            foreach (var p in patterns)
            {
                var t = root.Add(p);
                t.Category = c;
                t.Action = a;
            }
        }
        void Mark(Zone z, params string[] patterns)
        {
            foreach (var p in patterns) root.Add(p).Zone |= z;
        }

        const string L = @"Users\*\AppData\Local\";
        const string R = @"Users\*\AppData\Roaming\";
        var contents = CleanupAction.DeleteContents;

        Rule(Temp, contents, @"Windows\Temp", L + "Temp");

        var browsers = new[]
        {
            L + @"Google\Chrome\User Data\*\", L + @"Microsoft\Edge\User Data\*\",
            L + @"BraveSoftware\Brave-Browser\User Data\*\", L + @"Vivaldi\User Data\*\",
        };
        foreach (var b in browsers)
            Rule(Browser, contents, b + "Cache", b + "Code Cache", b + "GPUCache", b + @"Service Worker\CacheStorage");
        Rule(Browser, contents, L + @"Mozilla\Firefox\Profiles\*\cache2", L + @"Microsoft\Windows\INetCache");

        Rule(AppCache, contents,
            L + "D3DSCache", L + @"NVIDIA\DXCache", L + @"NVIDIA\GLCache",
            L + @"AMD\DxCache", L + @"AMD\DxcCache", L + @"AMD\VkCache",
            R + @"Microsoft\Teams\Cache", R + @"discord\Cache", R + @"discord\Code Cache",
            R + @"Slack\Cache", R + @"Code\Cache", R + @"Code\CachedData", R + @"Code\CachedExtensionVSIXs",
            L + @"Spotify\Data");

        Rule(WindowsUpdate, contents, @"Windows\SoftwareDistribution\Download",
            @"Windows\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache");

        Rule(Dumps, contents, @"Windows\Minidump", @"Windows\LiveKernelReports",
            @"ProgramData\Microsoft\Windows\WER\ReportArchive", @"ProgramData\Microsoft\Windows\WER\ReportQueue",
            L + "CrashDumps", L + @"Microsoft\Windows\WER\ReportArchive", L + @"Microsoft\Windows\WER\ReportQueue");

        Rule(RecycleBin, CleanupAction.EmptyRecycleBin, "$Recycle.Bin");

        Rule(DevCache, contents, @"Users\*\.nuget\packages", L + @"NuGet\v3-cache", L + "npm-cache",
            L + @"Yarn\Cache", L + @"pip\Cache", @"Users\*\.gradle\caches", @"Users\*\.cargo\registry\cache");

        Rule(OldWindows, CleanupAction.DeleteItem, "Windows.old", "$WINDOWS.~BT", "$Windows.~WS");

        Mark(Zone.Protected, "Windows", "Program Files", "Program Files (x86)", "ProgramData",
            "System Volume Information", "Recovery", @"Users\*\AppData");
        Mark(Zone.Downloads, @"Users\*\Downloads");
        return root;
    }

    static void Step(List<Trie> from, string name, List<Trie> to)
    {
        to.Clear();
        foreach (var s in from)
        {
            if (s.Children.TryGetValue(name, out var t)) to.Add(t);
            if (s.Any != null) to.Add(s.Any);
        }
    }

    // ───────────── Analyse ─────────────

    static readonly List<Trie> NoStates = [];

    readonly record struct Frame(FsNode Node, List<Trie> States, Zone Zone);

    public static List<CleanupItem> Analyze(FsNode root, CancellationToken ct = default)
    {
        var items = new List<CleanupItem>();
        var now = DateTime.UtcNow;
        var ctx = new Context(items, now.AddDays(-90), now.AddDays(-365));

        if (root.IsVirtual)
        {
            foreach (var r in root.Children ?? []) AnalyzeScanRoot(r, ctx, ct);
        }
        else AnalyzeScanRoot(root, ctx, ct);

        items.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        return items;
    }

    sealed record Context(List<CleanupItem> Items, DateTime OldDownload, DateTime OldFile);

    static void AnalyzeScanRoot(FsNode scanRoot, Context ctx, CancellationToken ct)
    {
        if (!scanRoot.IsDirectory) return;

        // Position de la racine analysée dans l'arbre de préfixes (ex. « C:\Users\maxim » → Users\maxim).
        string full = scanRoot.FullPath;
        string rel = full[(Path.GetPathRoot(full)?.Length ?? 0)..];
        var states = new List<Trie> { Rules };
        var zone = Zone.None;
        var tmp = new List<Trie>();
        foreach (var seg in rel.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            Step(states, seg, tmp);
            (states, tmp) = (tmp, states);
            foreach (var s in states)
            {
                zone |= s.Zone;
                if (s.Category != null)
                {
                    // On analyse l'intérieur d'un dossier de nettoyage : il est proposé tel quel.
                    AddRuleMatch(scanRoot, s, ctx);
                    return;
                }
            }
        }
        var stack = new Stack<Frame>();
        stack.Push(new Frame(scanRoot, states, zone));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var f = stack.Pop();
            if (f.Node.Children is not { Length: > 0 } kids) continue;
            foreach (var k in kids)
            {
                if (k.IsFreeSpace) continue;
                if (!k.IsDirectory)
                {
                    CheckFile(k, f.Zone, ctx);
                    continue;
                }
                if ((k.Flags & NodeFlags.ReparsePoint) != 0) continue;

                // Hors des chemins connus (presque tout l'arbre) : aucune allocation.
                var next = f.States.Count > 0 ? new List<Trie>(2) : NoStates;
                var z = f.Zone;
                CleanupCategory? matched = null;
                Trie? matchState = null;
                if (f.States.Count > 0)
                {
                    Step(f.States, k.Name, next);
                    foreach (var s in next)
                    {
                        z |= s.Zone;
                        if (s.Category != null) { matched = s.Category; matchState = s; }
                    }
                }
                if (matched != null)
                {
                    AddRuleMatch(k, matchState!, ctx);
                    continue; // tout le contenu est déjà compté
                }
                if ((z & Zone.Protected) == 0 && TryDevArtifact(k, ctx)) continue;
                stack.Push(new Frame(k, next, z));
            }
        }
    }

    static void AddRuleMatch(FsNode node, Trie rule, Context ctx)
    {
        if (node.Allocated < MinBytes) return;
        string? note = rule.Action switch
        {
            CleanupAction.DeleteContents => "Cleanup.Note.Contents",
            CleanupAction.EmptyRecycleBin => "Cleanup.Note.RecycleBin",
            _ => null,
        };
        ctx.Items.Add(new CleanupItem { Node = node, Category = rule.Category!, Action = rule.Action, NoteKey = note });
    }

    /// <summary>Dossiers de compilation ou de dépendances, reconnus par le fichier de projet voisin.</summary>
    static bool TryDevArtifact(FsNode dir, Context ctx)
    {
        var parent = dir.Parent;
        if (parent?.Children == null) return false;
        string? note = dir.Name.ToLowerInvariant() switch
        {
            "node_modules" when HasSibling(parent, static n => n.Equals("package.json", StringComparison.OrdinalIgnoreCase))
                => "Cleanup.Note.Npm",
            "bin" or "obj" when HasSibling(parent, IsDotNetProject)
                => "Cleanup.Note.DotNet",
            "target" when HasSibling(parent, static n => n.Equals("Cargo.toml", StringComparison.OrdinalIgnoreCase))
                => "Cleanup.Note.Rust",
            ".vs" when HasSibling(parent, static n => n.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
                => "Cleanup.Note.Vs",
            "__pycache__" => "Cleanup.Note.Python",
            _ => null,
        };
        if (note == null) return false;
        if (dir.Allocated >= MinBytes)
            ctx.Items.Add(new CleanupItem { Node = dir, Category = DevBuild, Action = CleanupAction.DeleteItem, NoteKey = note });
        return true;
    }

    static bool IsDotNetProject(string name) =>
        name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase);

    static bool HasSibling(FsNode parent, Func<string, bool> match)
    {
        foreach (var c in parent.Children!)
            if (!c.IsDirectory && match(c.Name)) return true;
        return false;
    }

    static void CheckFile(FsNode f, Zone zone, Context ctx)
    {
        long bytes = f.Allocated;
        if (bytes < MinBytes) return;
        var ext = f.Ext;

        if (ext == ".dmp")
        {
            Add(f, Dumps, CleanupAction.DeleteItem, null, ctx);
            return;
        }
        if (f.Parent is { IsScanRoot: true } && f.Name.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase))
        {
            Add(f, Hibernation, CleanupAction.None, "Cleanup.Note.Hiber", ctx);
            return;
        }
        if ((ext == ".log" || ext == ".etl") && bytes >= LogMinBytes)
        {
            Add(f, Logs, CleanupAction.DeleteItem, null, ctx);
            return;
        }
        if ((zone & Zone.Downloads) != 0 && bytes >= DownloadMinBytes && IsOld(f, ctx.OldDownload))
        {
            Add(f, Downloads, CleanupAction.DeleteItem, null, ctx);
            return;
        }
        if ((zone & Zone.Protected) == 0 && bytes >= BigFileMinBytes && IsOld(f, ctx.OldFile))
            Add(f, BigOld, CleanupAction.DeleteItem, null, ctx);
    }

    static bool IsOld(FsNode f, DateTime limit) => f.LastWriteUtc.Year >= 1980 && f.LastWriteUtc < limit;

    static void Add(FsNode n, CleanupCategory c, CleanupAction a, string? note, Context ctx) =>
        ctx.Items.Add(new CleanupItem { Node = n, Category = c, Action = a, NoteKey = note });
}

/// <summary>Exécute un nettoyage sur le disque, en tolérant les fichiers verrouillés ou protégés.</summary>
public static class CleanupRunner
{
    public sealed record Result(int Done, int Failed, List<FsNode> Removed, List<FsNode> ToRescan)
    {
        /// <summary>Espace libéré sur le disque (renseigné après mise à jour de l'arbre).</summary>
        public long Freed { get; init; }
    }

    /// <summary>
    /// Supprime les éléments demandés. Ne modifie pas l'arbre : renvoie les nœuds disparus
    /// et les dossiers à ré-analyser (vidés ou partiellement supprimés).
    /// </summary>
    public static Result Run(IReadOnlyList<CleanupItem> items, bool permanent, Action<int, string>? progress, CancellationToken ct)
    {
        int done = 0, failed = 0;
        var removed = new List<FsNode>();
        var rescan = new List<FsNode>();
        for (int i = 0; i < items.Count; i++)
        {
            if (ct.IsCancellationRequested) break;
            var item = items[i];
            var node = item.Node;
            var path = node.FullPath;
            progress?.Invoke(i, path);
            try
            {
                switch (item.Action)
                {
                    case CleanupAction.EmptyRecycleBin:
                        EmptyRecycleBin(Path.GetPathRoot(path) ?? path);
                        break;
                    case CleanupAction.DeleteContents:
                        foreach (var entry in SafeEnumerate(path))
                        {
                            if (ct.IsCancellationRequested) break;
                            DeleteEntry(entry, permanent);
                        }
                        break;
                    case CleanupAction.DeleteItem:
                        DeleteEntry(path, permanent);
                        break;
                    default:
                        continue;
                }
            }
            catch { }

            bool exists = node.IsDirectory ? Directory.Exists(path) : File.Exists(path);
            if (!exists)
            {
                removed.Add(node);
                done++;
            }
            else
            {
                if (node.IsDirectory) rescan.Add(node);
                if (item.Action == CleanupAction.DeleteItem) failed++; else done++;
            }
        }
        return new Result(done, failed, removed, rescan);
    }

    static IEnumerable<string> SafeEnumerate(string dir)
    {
        try { return Directory.GetFileSystemEntries(dir); }
        catch { return []; }
    }

    static void DeleteEntry(string path, bool permanent)
    {
        if (permanent) DeletePermanently(path);
        else Recycle(path);
    }

    /// <summary>Suppression récursive qui continue malgré les erreurs et ne suit jamais les liens.</summary>
    static void DeletePermanently(string path)
    {
        FileAttributes attr;
        try { attr = File.GetAttributes(path); }
        catch { return; }

        if ((attr & FileAttributes.Directory) != 0)
        {
            // Jonction ou lien symbolique : on retire le lien, jamais sa cible.
            if ((attr & FileAttributes.ReparsePoint) == 0)
                foreach (var e in SafeEnumerate(path)) DeletePermanently(e);
            try
            {
                if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
                Directory.Delete(path, false);
            }
            catch { }
        }
        else
        {
            try
            {
                if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
                File.Delete(path);
            }
            catch { }
        }
    }

    // ───────────── Shell ─────────────

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

    const uint FO_DELETE = 3;
    const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40,
        FOF_NOCONFIRMMKDIR = 0x200, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>
    /// Envoi silencieux à la corbeille. FOF_WANTNUKEWARNING : si l'élément est trop gros pour
    /// la corbeille, Windows demande avant de le supprimer définitivement.
    /// </summary>
    static void Recycle(string path)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT | FOF_NOCONFIRMMKDIR | FOF_WANTNUKEWARNING,
        };
        SHFileOperation(ref op);
    }

    static void EmptyRecycleBin(string driveRoot)
    {
        const uint SHERB_NOCONFIRMATION = 1, SHERB_NOPROGRESSUI = 2, SHERB_NOSOUND = 4;
        SHEmptyRecycleBin(IntPtr.Zero, driveRoot, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
    }
}

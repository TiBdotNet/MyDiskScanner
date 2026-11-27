using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace MyDiskScanner.Core;

/// <summary>
/// Scanner parallèle. Chaque dossier est lu par lots de 64 Ko via GetFileInformationByHandleEx
/// (FILE_FULL_DIR_INFO), qui donne en un seul appel la taille logique (EndOfFile) ET la taille
/// réellement allouée sur le disque (AllocationSize). Les fichiers fragmentés (sparse),
/// compressés ou dédupliqués sont ensuite précisés avec GetCompressedFileSize.
/// Les jonctions et liens symboliques ne sont pas suivis.
/// </summary>
public sealed class Scanner
{
    long _files, _dirs, _bytes;
    volatile string _current = "";

    public long Files => Interlocked.Read(ref _files);
    public long Directories => Interlocked.Read(ref _dirs);
    /// <summary>Octets physiques analysés (comparable à l'espace utilisé du lecteur).</summary>
    public long Bytes => Interlocked.Read(ref _bytes);
    public string CurrentPath => _current;

    const int ParallelDepth = 10;
    const int BufferSize = 64 * 1024;

    [ThreadStatic] static byte[]? t_buffer;

    static readonly EnumerationOptions FallbackOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        BufferSize = BufferSize,
    };

    /// <summary>Tri décroissant selon la mesure active (physique ou logique).</summary>
    public static readonly Comparison<FsNode> BySizeDesc = static (a, b) => b.Weight.CompareTo(a.Weight);

    public static FsNode CreateRoot(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            full = full.TrimEnd('\\', '/');
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException(full);
        var node = new FsNode { Name = full, Flags = NodeFlags.Directory };
        try { node.LastWriteUtc = Directory.GetLastWriteTimeUtc(full); } catch { }
        return node;
    }

    public static FsNode CreateVirtualRoot(string name) =>
        new() { Name = name, Flags = NodeFlags.Directory | NodeFlags.Virtual };

    /// <summary>
    /// Analyse plusieurs racines (lecteurs) en parallèle, une par thread — chaque disque
    /// travaille en même temps — puis les rassemble sous la racine virtuelle.
    /// </summary>
    public void ScanMany(FsNode virtualRoot, IReadOnlyList<FsNode> roots, CancellationToken ct)
    {
        var threads = new List<Thread>();
        foreach (var r in roots)
        {
            r.Parent = virtualRoot;
            var t = new Thread(() =>
            {
                try { ScanInto(r, ct); }
                catch (Exception) { r.Flags |= NodeFlags.AccessDenied; r.Children ??= []; }
            }, 64 * 1024 * 1024) { IsBackground = true, Name = "Scan " + r.Name };
            t.Start();
            threads.Add(t);
        }
        foreach (var t in threads) t.Join();
        Aggregate(virtualRoot, [.. roots]);
    }

    /// <summary>Analyse (ou ré-analyse) le contenu d'un dossier. Remplace ses enfants.</summary>
    public void ScanInto(FsNode dir, CancellationToken ct) => ScanDir(dir, dir.FullPath, 0, ct);

    void ScanDir(FsNode dir, string path, int depth, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            dir.Children ??= [];
            return;
        }

        _current = path;
        var kids = new List<FsNode>();

        if (!EnumerateNative(dir, path, kids))
        {
            kids.Clear();
            EnumerateFallback(dir, path, kids);
        }

        List<FsNode>? subdirs = null;
        long fileBytes = 0, fileCount = 0;
        foreach (var n in kids)
        {
            n.Parent = dir;
            if (n.IsDirectory)
            {
                if ((n.Flags & NodeFlags.ReparsePoint) == 0) (subdirs ??= new List<FsNode>()).Add(n);
                else n.Children = [];
            }
            else
            {
                fileBytes += n.Allocated;
                fileCount++;
            }
        }

        Interlocked.Add(ref _files, fileCount);
        Interlocked.Add(ref _bytes, fileBytes);
        Interlocked.Increment(ref _dirs);

        if (subdirs != null)
        {
            if (subdirs.Count > 1 && depth < ParallelDepth)
                Parallel.ForEach(subdirs, s => ScanDir(s, Join(path, s.Name), depth + 1, ct));
            else
                foreach (var s in subdirs) ScanDir(s, Join(path, s.Name), depth + 1, ct);
        }

        Aggregate(dir, kids.ToArray());
    }

    static string Join(string path, string name) =>
        path.Length > 0 && path[^1] == '\\' ? path + name : string.Concat(path, "\\", name);

    // ───────────── Lecture native (tailles logique + physique en un seul appel) ─────────────

    const uint FILE_LIST_DIRECTORY = 0x0001;
    const uint FILE_SHARE_ALL = 0x7;
    const uint OPEN_EXISTING = 3;
    const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    const int FileFullDirectoryInfo = 14;
    const int FileFullDirectoryRestartInfo = 15;
    const int ERROR_NO_MORE_FILES = 18;
    const int ERROR_FILE_NOT_FOUND = 2;
    const int ERROR_ACCESS_DENIED = 5;

    const uint ATTR_DIRECTORY = 0x10;
    const uint ATTR_REPARSE_POINT = 0x400;
    const uint ATTR_SPARSE = 0x200;
    const uint ATTR_COMPRESSED = 0x800;

    [StructLayout(LayoutKind.Sequential)]
    struct FILE_FULL_DIR_INFO
    {
        public uint NextEntryOffset;
        public uint FileIndex;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public long EndOfFile;
        public long AllocationSize;
        public uint FileAttributes;
        public uint FileNameLength; // en octets
        public uint EaSize;
        public char FileName;       // premier caractère du nom (tableau de longueur variable)
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern unsafe bool GetFileInformationByHandleEx(SafeFileHandle h, int infoClass, byte* buffer, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetCompressedFileSizeW(string name, out uint high);

    static string LongPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path[2..];
        return @"\\?\" + path;
    }

    /// <summary>Retourne false si le système de fichiers ne supporte pas cette lecture (repli).</summary>
    static unsafe bool EnumerateNative(FsNode dir, string path, List<FsNode> kids)
    {
        using var h = CreateFileW(LongPath(path), FILE_LIST_DIRECTORY, FILE_SHARE_ALL, IntPtr.Zero,
            OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (h.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_ACCESS_DENIED || err == ERROR_FILE_NOT_FOUND || err == 3)
            {
                dir.Flags |= NodeFlags.AccessDenied;
                return true;
            }
            return false;
        }

        var buffer = t_buffer ??= new byte[BufferSize];
        int cls = FileFullDirectoryRestartInfo;
        bool any = false;
        fixed (byte* buf = buffer)
        {
            while (true)
            {
                if (!GetFileInformationByHandleEx(h, cls, buf, BufferSize))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_NO_MORE_FILES) return true;
                    if (!any) return err == ERROR_ACCESS_DENIED ? MarkDenied(dir) : false;
                    dir.Flags |= NodeFlags.AccessDenied; // lecture interrompue : on garde ce qu'on a
                    return true;
                }
                any = true;
                cls = FileFullDirectoryInfo;

                byte* p = buf;
                while (true)
                {
                    var e = (FILE_FULL_DIR_INFO*)p;
                    var name = new ReadOnlySpan<char>(&e->FileName, (int)(e->FileNameLength / 2));
                    if (!(name.Length == 1 && name[0] == '.') && !(name.Length == 2 && name[0] == '.' && name[1] == '.'))
                        kids.Add(MakeNode(e, name, path));
                    if (e->NextEntryOffset == 0) break;
                    p += e->NextEntryOffset;
                }
            }
        }
    }

    static bool MarkDenied(FsNode dir)
    {
        dir.Flags |= NodeFlags.AccessDenied;
        return true;
    }

    static unsafe FsNode MakeNode(FILE_FULL_DIR_INFO* e, ReadOnlySpan<char> name, string dirPath)
    {
        uint attr = e->FileAttributes;
        var n = new FsNode { Name = name.ToString(), LastWriteUtc = FromFileTime(e->LastWriteTime) };
        if ((attr & ATTR_DIRECTORY) != 0)
        {
            n.Flags = NodeFlags.Directory;
            if ((attr & ATTR_REPARSE_POINT) != 0) n.Flags |= NodeFlags.ReparsePoint;
            return n;
        }

        n.Size = e->EndOfFile;
        n.Allocated = e->AllocationSize;
        n.Files = 1;
        n.Ext = ExtPool.Get(name);

        // Fichiers fragmentés, compressés (NTFS ou WOF/CompactOS) ou dédupliqués :
        // l'entrée de répertoire peut être approximative, on demande la valeur exacte.
        if ((attr & (ATTR_SPARSE | ATTR_COMPRESSED | ATTR_REPARSE_POINT)) != 0)
        {
            uint low = GetCompressedFileSizeW(LongPath(Join(dirPath, n.Name)), out uint high);
            if (low != uint.MaxValue || Marshal.GetLastWin32Error() == 0)
                n.Allocated = ((long)high << 32) | low;
        }
        return n;
    }

    static readonly long MaxFileTime = DateTime.MaxValue.ToFileTimeUtc();

    static DateTime FromFileTime(long ft) =>
        ft > 0 && ft < MaxFileTime ? DateTime.FromFileTimeUtc(ft) : default;

    // ───────────── Repli (systèmes de fichiers exotiques) ─────────────

    static void EnumerateFallback(FsNode dir, string path, List<FsNode> kids)
    {
        try
        {
            var en = new FileSystemEnumerable<FsNode>(path, static (ref FileSystemEntry e) =>
            {
                var name = e.FileName;
                var n = new FsNode { Name = name.ToString() };
                try { n.LastWriteUtc = e.LastWriteTimeUtc.UtcDateTime; } catch { }
                if (e.IsDirectory)
                {
                    n.Flags = NodeFlags.Directory;
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) n.Flags |= NodeFlags.ReparsePoint;
                }
                else
                {
                    n.Size = e.Length;
                    n.Allocated = e.Length; // taille allouée inconnue ici
                    n.Files = 1;
                    n.Ext = ExtPool.Get(name);
                }
                return n;
            }, FallbackOptions);
            foreach (var n in en) kids.Add(n);
        }
        catch (Exception)
        {
            dir.Flags |= NodeFlags.AccessDenied;
        }
    }

    // ───────────── Agrégation ─────────────

    /// <summary>Dates au-delà de demain : horodatages corrompus, ignorés pour la date des dossiers.</summary>
    static DateTime MaxPlausibleDate => DateTime.UtcNow.AddDays(1);

    /// <summary>Calcule les tailles, le nombre de fichiers, la date et trie les enfants.</summary>
    public static void Aggregate(FsNode dir, FsNode[] kids)
    {
        long size = 0, alloc = 0, files = 0, folders = 0;
        var last = dir.LastWriteUtc;
        var max = MaxPlausibleDate;
        foreach (var k in kids)
        {
            size += k.Size;
            alloc += k.Allocated;
            files += k.Files;
            if (k.IsDirectory) folders += k.Folders + 1;
            if (k.LastWriteUtc > last && k.LastWriteUtc < max) last = k.LastWriteUtc;
        }
        dir.Size = size;
        dir.Allocated = alloc;
        dir.Files = files;
        dir.Folders = folders;
        dir.LastWriteUtc = last;
        Array.Sort(kids, BySizeDesc);
        dir.Children = kids;
    }
}

/// <summary>Opérations de modification de l'arbre après analyse (suppression, ré-analyse, changement de mesure).</summary>
public static class FsTree
{
    public static void Propagate(FsNode? from, long dSize, long dAllocated, long dFiles, long dFolders)
    {
        for (var p = from; p != null; p = p.Parent)
        {
            p.Size += dSize;
            p.Allocated += dAllocated;
            p.Files += dFiles;
            p.Folders += dFolders;
            if (p.Children is { Length: > 1 }) Array.Sort(p.Children, Scanner.BySizeDesc);
        }
    }

    public static void Remove(FsNode node)
    {
        var parent = node.Parent;
        if (parent?.Children == null) return;
        var list = new List<FsNode>(parent.Children.Length);
        foreach (var c in parent.Children) if (c != node) list.Add(c);
        parent.Children = list.ToArray();
        Propagate(parent, -node.Size, -node.Allocated, -node.Files, node.IsDirectory ? -(node.Folders + 1) : 0);
        node.Parent = null; // détaché
    }

    /// <summary>Re-trie tout l'arbre après un changement de mesure (physique ↔ logique).</summary>
    public static void ResortAll(FsNode root)
    {
        var dirs = new List<FsNode>();
        var stack = new Stack<FsNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n.Children is not { Length: > 0 } kids) continue;
            dirs.Add(n);
            foreach (var c in kids) if (c.IsDirectory) stack.Push(c);
        }
        Parallel.ForEach(dirs, d => { if (d.Children!.Length > 1) Array.Sort(d.Children, Scanner.BySizeDesc); });
    }

    public static bool IsAttached(FsNode? node, FsNode? root)
    {
        if (root == null) return false;
        for (var p = node; p != null; p = p.Parent)
            if (p == root) return true;
        return false;
    }
}

/// <summary>Pool d'extensions internées : une seule instance de ".dll" pour des millions de fichiers.</summary>
public static class ExtPool
{
    static readonly ConcurrentDictionary<string, string> Pool = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> Lookup =
        Pool.GetAlternateLookup<ReadOnlySpan<char>>();

    public static string Get(ReadOnlySpan<char> fileName)
    {
        int dot = fileName.LastIndexOf('.');
        if (dot < 0 || dot == fileName.Length - 1 || fileName.Length - dot > 32) return "";
        var ext = fileName[dot..];
        Span<char> buf = stackalloc char[ext.Length];
        ext.ToLowerInvariant(buf);
        if (Lookup.TryGetValue(buf, out var s)) return s;
        var str = new string(buf);
        return Pool.GetOrAdd(str, str);
    }
}

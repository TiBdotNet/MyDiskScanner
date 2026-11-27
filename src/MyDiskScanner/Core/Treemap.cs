using System;
using System.Collections.Generic;
using System.Threading;

namespace MyDiskScanner.Core;

public readonly record struct RectI(int X1, int Y1, int X2, int Y2)
{
    public int W => X2 - X1;
    public int H => Y2 - Y1;
    public bool Contains(int x, int y) => x >= X1 && x < X2 && y >= Y1 && y < Y2;
}

public sealed class TreemapResult
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int[] Pixels { get; init; }
    public required List<(RectI Rect, FsNode Node)> Leaves { get; init; }
    public required Dictionary<FsNode, RectI> Rects { get; init; }

    public FsNode? HitTest(int x, int y)
    {
        var leaves = Leaves;
        for (int i = 0; i < leaves.Count; i++)
            if (leaves[i].Rect.Contains(x, y)) return leaves[i].Node;
        return null;
    }
}

/// <summary>
/// Treemap « squarified » avec ombrage en coussin (cushion treemap, van Wijk &amp; van de Wetering),
/// rendu directement dans un tampon de pixels, sur un thread de fond.
/// Les éléments plus petits qu'un pixel ne sont jamais parcourus : le coût est borné par la taille
/// de l'écran, pas par le nombre de fichiers.
/// </summary>
public static class TreemapRenderer
{
    const double InitialHeight = 0.38;
    const double ScaleFactor = 0.91;
    const double Ambient = 0.15;
    const double Diffuse = 1.0 - Ambient;
    const double Brightness = 1.12;

    static readonly double Lx, Ly, Lz;

    static TreemapRenderer()
    {
        double x = -1, y = -1, z = 10;
        double len = Math.Sqrt(x * x + y * y + z * z);
        Lx = x / len; Ly = y / len; Lz = z / len;
    }

    struct Surface { public double A, B, C, D; }

    sealed class Ctx
    {
        public required int W, H;
        public required int[] Pixels;
        public required Func<FsNode, int> Color;
        public required CancellationToken Ct;
        public readonly List<(RectI, FsNode)> Leaves = new();
        public readonly Dictionary<FsNode, RectI> Rects = new();
        public int Counter;
    }

    public static TreemapResult Render(FsNode root, int width, int height, Func<FsNode, int> color, int background, CancellationToken ct)
    {
        var pixels = new int[width * height];
        Array.Fill(pixels, background | unchecked((int)0xFF000000));
        var c = new Ctx { W = width, H = height, Pixels = pixels, Color = color, Ct = ct };
        if (root.Weight > 0) RenderNode(c, root, 0, 0, width, height, default, InitialHeight);
        return new TreemapResult { Width = width, Height = height, Pixels = pixels, Leaves = c.Leaves, Rects = c.Rects };
    }

    static void RenderNode(Ctx c, FsNode node, double x, double y, double w, double h, Surface s, double hh)
    {
        if ((++c.Counter & 1023) == 0) c.Ct.ThrowIfCancellationRequested();

        int ix1 = Clamp((int)Math.Round(x), c.W), iy1 = Clamp((int)Math.Round(y), c.H);
        int ix2 = Clamp((int)Math.Round(x + w), c.W), iy2 = Clamp((int)Math.Round(y + h), c.H);
        if (ix2 <= ix1 || iy2 <= iy1) return;

        var r = new RectI(ix1, iy1, ix2, iy2);
        c.Rects[node] = r;
        AddRidge(ref s, x, y, x + w, y + h, hh);

        var kids = node.Children;
        if (kids != null && kids.Length > 0 && node.Weight > 0 && r.W * r.H > 2)
        {
            // S'il y a des enfants plus petits qu'un pixel, on peint d'abord le dossier en fond
            // pour ne pas laisser de trous.
            double scale = w * h / node.Weight;
            var smallest = kids[^1];
            bool hasDust = smallest.Weight * scale < 2.0;
            if (hasDust) Paint(c, r, s, c.Color(DustColorSource(kids)));
            Squarify(c, node, kids, x, y, w, h, s, hh * ScaleFactor);
            if (hasDust) c.Leaves.Add((r, node)); // ajouté après : les enfants sont prioritaires au clic
        }
        else
        {
            Paint(c, r, s, c.Color(node));
            c.Leaves.Add((r, node));
        }
    }

    static FsNode DustColorSource(FsNode[] kids)
    {
        // Couleur du fond = celle du dernier fichier (les poussières sont en fin de tableau trié)
        for (int i = kids.Length - 1; i >= 0 && i >= kids.Length - 64; i--)
            if (!kids[i].IsDirectory) return kids[i];
        return kids[^1];
    }

    static void Squarify(Ctx c, FsNode parent, FsNode[] kids, double x, double y, double w, double h, Surface s, double hh)
    {
        double total = parent.Weight;
        double scale = w * h / total;
        int n = kids.Length;
        int i = 0;
        while (i < n)
        {
            if (kids[i].Weight <= 0) break;
            if (w < 0.5 || h < 0.5) break; // le reste est invisible

            bool vertical = w >= h; // la rangée est une colonne collée à gauche
            double side = vertical ? h : w;
            double side2 = side * side;
            double maxA = kids[i].Weight * scale;
            double sum = 0, worst = double.MaxValue;
            int j = i;
            while (j < n && kids[j].Weight > 0)
            {
                double a = kids[j].Weight * scale;
                double ns = sum + a;
                double ns2 = ns * ns;
                double ratio = Math.Max(side2 * maxA / ns2, ns2 / (side2 * a));
                if (j > i && ratio > worst) break;
                worst = ratio;
                sum = ns;
                j++;
            }

            double thick = sum / side;
            bool last = j >= n || kids[j].Weight <= 0;
            if (last) thick = vertical ? w : h; // absorbe les erreurs d'arrondi
            double off = 0;
            for (int k = i; k < j; k++)
            {
                double len = k == j - 1 ? side - off : kids[k].Weight * scale / thick;
                if (vertical) RenderNode(c, kids[k], x, y + off, thick, len, s, hh);
                else RenderNode(c, kids[k], x + off, y, len, thick, s, hh);
                off += len;
            }

            if (vertical) { x += thick; w -= thick; }
            else { y += thick; h -= thick; }
            i = j;
        }
    }

    static int Clamp(int v, int max) => v < 0 ? 0 : v > max ? max : v;

    static void AddRidge(ref Surface s, double x1, double y1, double x2, double y2, double h)
    {
        double h4 = 4 * h;
        double wf = h4 / (x2 - x1);
        s.C += wf * (x2 + x1);
        s.A -= wf;
        double hf = h4 / (y2 - y1);
        s.D += hf * (y2 + y1);
        s.B -= hf;
    }

    static void Paint(Ctx c, RectI r, Surface s, int rgb)
    {
        double cr = (rgb >> 16) & 255, cg = (rgb >> 8) & 255, cb = rgb & 255;
        var px = c.Pixels;
        for (int iy = r.Y1; iy < r.Y2; iy++)
        {
            double ny = -(2 * s.B * (iy + 0.5) + s.D);
            double nyl = ny * Ly + Lz;
            double ny2 = ny * ny + 1.0;
            int row = iy * c.W;
            for (int ix = r.X1; ix < r.X2; ix++)
            {
                double nx = -(2 * s.A * (ix + 0.5) + s.C);
                double cos = (nx * Lx + nyl) / Math.Sqrt(nx * nx + ny2);
                if (cos > 1) cos = 1;
                double p = Diffuse * cos;
                if (p < 0) p = 0;
                p = (p + Ambient) * Brightness;
                int R = (int)(cr * p), G = (int)(cg * p), B = (int)(cb * p);
                if (R > 255) R = 255;
                if (G > 255) G = 255;
                if (B > 255) B = 255;
                px[row + ix] = unchecked((int)0xFF000000) | (R << 16) | (G << 8) | B;
            }
        }
    }
}

public static class Palette
{
    // Palette vive d'origine.
    public static readonly int[] Colors =
    [
        0x3B82F6, 0xEF4444, 0x22C55E, 0xEAB308, 0x06B6D4, 0xD946EF, 0xF97316,
        0x8B5CF6, 0x84CC16, 0xEC4899, 0x14B8A6, 0x6366F1, 0xF59E0B, 0x0EA5E9,
    ];

    public const int Directory = 0x6B7280;
    public const int Other = 0x9CA3AF;
    public const int FreeSpace = 0xCBD5E1;

    /// <summary>Atténue une couleur en la fondant dans le fond (mise en évidence d'une extension).</summary>
    public static int Dim(int c, int background)
    {
        const double k = 0.78;
        int r = Mix((c >> 16) & 255, (background >> 16) & 255, k);
        int g = Mix((c >> 8) & 255, (background >> 8) & 255, k);
        int b = Mix(c & 255, background & 255, k);
        return (r << 16) | (g << 8) | b;
    }

    static int Mix(int a, int b, double k) => (int)(a + (b - a) * k);

    public static Dictionary<string, int> Assign(IReadOnlyList<ExtStat> stats)
    {
        var map = new Dictionary<string, int>();
        for (int i = 0; i < stats.Count && i < Colors.Length; i++) map[stats[i].Ext] = Colors[i];
        return map;
    }
}

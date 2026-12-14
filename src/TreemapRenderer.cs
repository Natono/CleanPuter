using System.Windows;
using CleanPuter.Core;

namespace CleanPuter;

public sealed record TreemapLabel(Int32Rect Rect, string Text, Node Node);
public sealed record TreemapImage(int Width, int Height, int[] Pixels, int[] Owner, List<Node> Tiles, Dictionary<Node, Int32Rect> Rects, List<TreemapLabel> Labels);

/// <summary>Squarified layout drawn pixel by pixel on a transparent background: named folders holding rounded file tiles.</summary>
public sealed class TreemapRenderer(int width, int height, string? highlight, double dpi = 1)
{
    readonly int[] _pixels = new int[width * height], _owner = new int[width * height];
    readonly List<Node> _tiles = [];
    readonly Dictionary<Node, Int32Rect> _rects = [];
    readonly List<TreemapLabel> _labels = [];
    const int Header = 20, Grey = 0x808890;

    public TreemapImage Render(Node root)
    {
        Array.Fill(_owner, -1);
        Place(root, 0, 0, width, height, 0);
        return new(width, height, _pixels, _owner, _tiles, _rects, _labels);
    }

    void Place(Node n, double x, double y, double w, double h, int depth)
    {
        int x0 = (int)Math.Round(x), y0 = (int)Math.Round(y), x1 = (int)Math.Round(x + w), y1 = (int)Math.Round(y + h);
        if (x1 <= x0 || y1 <= y0) return;
        var rect = _rects[n] = new(x0, y0, x1 - x0, y1 - y0);
        if (!n.IsDir)
        {
            Fill(n, rect, Palette.Of(n.Ext), 1, highlight == null || n.Ext == highlight);
            if (rect.Width >= 72 * dpi && rect.Height >= 28 * dpi) _labels.Add(new(rect, n.Name, n));
            return;
        }
        // Folders that only hold one another are drawn as a single one.
        var label = n.Name;
        while (depth > 0 && n.Size > 0 && n.Children![0] is { IsDir: true } only && only.Size >= n.Size * 0.99)
        {
            n = only; label += "\\" + n.Name; _rects[n] = rect;
        }
        if (n.Size == 0) return;
        if (rect.Width < 4 || rect.Height < 4) { Fill(n, rect, Grey, 0.45, highlight == null); return; }
        if (depth > 0)
        {
            Fill(n, rect, Grey, Math.Min(0.3, 0.1 + 0.04 * depth), true);
            if (rect.Width >= 60 * dpi && rect.Height >= 48 * dpi)
            {
                _labels.Add(new(rect, label, n));
                double pad = 3 * dpi, top = Header * dpi;
                x += pad; y += top; w -= 2 * pad; h -= top + pad;
            }
            else if (rect.Width >= 14 && rect.Height >= 14) { x++; y++; w -= 2; h -= 2; }
        }

        var kids = n.Children!;
        double scale = w * h / n.Size;
        for (int i = 0; i < kids.Length && kids[i].Size > 0 && w > 0.3 && h > 0.3;)
        {
            double side = Math.Min(w, h), area = 0, worst = double.MaxValue;
            int j = i;
            while (j < kids.Length && kids[j].Size > 0)
            {
                double next = area + kids[j].Size * scale, biggest = kids[i].Size * scale, smallest = kids[j].Size * scale;
                double ratio = Math.Max(side * side * biggest / (next * next), next * next / (side * side * smallest));
                if (ratio > worst) break;
                worst = ratio; area = next; j++;
            }
            double thick = area / side, pos = 0;
            for (; i < j; i++)
            {
                double len = kids[i].Size * scale / thick;
                if (w >= h) Place(kids[i], x, y + pos, thick, len, depth + 1);
                else Place(kids[i], x + pos, y, len, thick, depth + 1);
                pos += len;
            }
            if (w >= h) { x += thick; w -= thick; } else { y += thick; h -= thick; }
        }
    }

    void Fill(Node n, Int32Rect r, int color, double alpha, bool bright)
    {
        int id = _tiles.Count; _tiles.Add(n);
        int w = r.Width >= 4 ? r.Width - 1 : r.Width, h = r.Height >= 4 ? r.Height - 1 : r.Height; // leaves a hairline between tiles
        double radius = Math.Min(4 * dpi, Math.Min(w, h) / 4.0);
        if (!bright) alpha *= 0.18;
        for (int y = 0; y < r.Height; y++)
        {
            int p = (r.Y + y) * width + r.X;
            Array.Fill(_owner, id, p, r.Width);
            if (y >= h) continue;
            double light = n.IsDir ? 1 : 1.05 - 0.1 * y / h;
            int full = Pixel(color, light, alpha);
            double dy = Math.Max(0, Math.Max(radius - y - 0.5, y + 0.5 - (h - radius)));
            for (int x = 0; x < w; x++)
            {
                double dx = dy == 0 ? 0 : Math.Max(0, Math.Max(radius - x - 0.5, x + 0.5 - (w - radius)));
                if (dx == 0) { _pixels[p + x] = full; continue; }
                double cover = Math.Clamp(radius + 0.5 - Math.Sqrt(dx * dx + dy * dy), 0, 1);
                if (cover > 0) _pixels[p + x] = Pixel(color, light, alpha * cover);
            }
        }
    }

    /// <summary>Premultiplied BGRA. A tile replaces what is under it, so a folder never tints its files.</summary>
    static int Pixel(int color, double light, double alpha)
    {
        int Channel(int shift) => (int)(Math.Min(255, (color >> shift & 255) * light) * alpha);
        return (int)(255 * alpha) << 24 | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
    }
}

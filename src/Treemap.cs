using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CleanPuter.Core;

namespace CleanPuter;

/// <summary>One color per file type: the 12 that weigh the most get their own, the rest is grey. All dark enough for white text.</summary>
public static class Palette
{
    static readonly int[] Colors = [0x3F6FB5, 0xA8502F, 0x2F7A57, 0x866310, 0x7E55A8, 0xA84470, 0x21727A, 0x626B28, 0x5660B8, 0x86573A, 0x2A739C, 0xA13F44];
    const int Other = 0x5E6670;
    static Dictionary<string, int> _map = [];

    public static void Assign(IEnumerable<string> extensionsBySize) => _map = extensionsBySize.Take(Colors.Length).Select((e, i) => (e, i)).ToDictionary(x => x.e, x => Colors[x.i]);
    public static int Of(string ext) => _map.GetValueOrDefault(ext, Other);
    public static Brush BrushOf(string ext)
    {
        int c = Of(ext);
        var b = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));
        b.Freeze();
        return b;
    }
}

public sealed class Treemap : FrameworkElement
{
    Node? _root, _selected, _hover; string? _highlight; TreemapImage? _image; BitmapSource? _bitmap; DrawingGroup? _text; int _version;
    public event Action<Node>? Picked, Opened, MenuAsked;
    public event Action<Node?>? Hovered;

    public Node? Root { get => _root; set { _root = value; Render(); } }
    public Node? Selected { get => _selected; set { _selected = value; InvalidateVisual(); } }
    public string? Highlight { get => _highlight; set { _highlight = value; Render(); } }

    public Treemap() { ClipToBounds = true; Cursor = Cursors.Hand; SizeChanged += (_, _) => Render(); }

    public async void Render()
    {
        int version = ++_version;
        await Task.Delay(40); // groups the bursts of a window resize
        if (version != _version) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)(ActualWidth * dpi.DpiScaleX), h = (int)(ActualHeight * dpi.DpiScaleY);
        var (root, highlight) = (_root, _highlight);
        if (root == null || w < 2 || h < 2) { _image = null; _bitmap = null; InvalidateVisual(); return; }
        var image = await Task.Run(() => new TreemapRenderer(w, h, highlight, dpi.DpiScaleX).Render(root));
        if (version != _version) return;
        _image = image;
        _bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, image.Pixels, w * 4);
        _bitmap.Freeze();
        _text = Write(image, highlight, dpi.PixelsPerDip);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (_image == null || _bitmap == null) return;
        dc.DrawImage(_bitmap, new Rect(RenderSize));
        dc.DrawDrawing(_text);
        Outline(dc, _hover, 1);
        Outline(dc, _selected, 2);
    }

    void Outline(DrawingContext dc, Node? n, double thickness)
    {
        if (n == null || !_image!.Rects.TryGetValue(n, out var r)) return;
        double sx = ActualWidth / _image.Width, sy = ActualHeight / _image.Height;
        var rect = new Rect(r.X * sx, r.Y * sy, r.Width * sx, r.Height * sy);
        if (rect.Width > 6 && rect.Height > 6) rect = new(rect.X + 1, rect.Y + 1, rect.Width - 3, rect.Height - 3);
        dc.DrawRoundedRectangle(null, new Pen((Brush)FindResource("SolidBackgroundFillColorBaseBrush"), thickness + 2), rect, 4, 4);
        dc.DrawRoundedRectangle(null, new Pen((Brush)FindResource("TextFillColorPrimaryBrush"), thickness), rect, 4, 4);
    }

    static readonly Typeface Font = new("Segoe UI Variable Text, Segoe UI");

    DrawingGroup Write(TreemapImage image, string? highlight, double dip)
    {
        var group = new DrawingGroup();
        using var dc = group.Open();
        double sx = ActualWidth / image.Width, sy = ActualHeight / image.Height;
        var folder = (Brush)FindResource("TextFillColorPrimaryBrush");
        void Line(string text, Brush brush, double x, double y, double width) => dc.DrawText(
            new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 11, brush, dip)
            { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis }, new Point(x, y));
        foreach (var l in image.Labels)
        {
            if (!l.Node.IsDir && highlight != null && l.Node.Ext != highlight) continue;
            double x = l.Rect.X * sx + 6, y = l.Rect.Y * sy, w = l.Rect.Width * sx - 12, h = l.Rect.Height * sy;
            if (l.Node.IsDir) { Line(w > 150 ? $"{l.Text}  {Fmt.Size(l.Node.Size)}" : l.Text, folder, x, y + 2, w); continue; }
            Line(l.Text, Brushes.White, x, y + 5, w);
            if (h >= 44) Line(Fmt.Size(l.Node.Size), Brushes.White, x, y + 20, w);
        }
        return group;
    }

    Node? At(Point p)
    {
        if (_image == null) return null;
        int x = (int)(p.X * _image.Width / ActualWidth), y = (int)(p.Y * _image.Height / ActualHeight);
        if (x < 0 || y < 0 || x >= _image.Width || y >= _image.Height) return null;
        int id = _image.Owner[y * _image.Width + x];
        return id < 0 ? null : _image.Tiles[id];
    }

    void Hover(Node? n) { if (n == _hover) return; _hover = n; Hovered?.Invoke(n); InvalidateVisual(); }
    protected override void OnMouseMove(MouseEventArgs e) => Hover(At(e.GetPosition(this)));
    protected override void OnMouseLeave(MouseEventArgs e) => Hover(null);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (At(e.GetPosition(this)) is not { } n) return;
        if (e.ClickCount == 2) Opened?.Invoke(n); else Picked?.Invoke(n);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (At(e.GetPosition(this)) is not { } n) return;
        Picked?.Invoke(n);
        MenuAsked?.Invoke(n);
    }
}

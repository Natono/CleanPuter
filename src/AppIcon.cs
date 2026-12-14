using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CleanPuter;

/// <summary>The icon of a program, read in the background. A neutral symbol stands in until then, or when there is none.</summary>
public sealed class AppIcon : FrameworkElement
{
    static readonly ConcurrentDictionary<string, Task<ImageSource?>> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Typeface Symbols = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(nameof(Path), typeof(string), typeof(AppIcon), new(null, (d, _) => ((AppIcon)d).Load()));
    /// <summary>An image, or a program with an optional icon number as in the registry: C:\x.exe,2</summary>
    public string? Path { get => (string?)GetValue(PathProperty); set => SetValue(PathProperty, value); }

    ImageSource? _image;

    public AppIcon() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

    async void Load()
    {
        var path = Path;
        _image = null;
        InvalidateVisual();
        if (string.IsNullOrWhiteSpace(path)) return;
        var image = await Cache.GetOrAdd(path, p => Task.Run(() => Read(p)));
        if (path != Path) return; // the row was recycled for another program meanwhile
        _image = image;
        InvalidateVisual();
    }

    public static ImageSource? Read(string source)
    {
        var (file, index) = Split(source);
        if (file.StartsWith(@"\\") || !File.Exists(file)) return null; // a network path could hang
        try
        {
            if (System.IO.Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".gif" or ".bmp")
            {
                var b = new BitmapImage();
                b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = 48; b.UriSource = new(file); b.EndInit();
                b.Freeze();
                return b;
            }
            if (SHDefExtractIconW(file, index, 0, out nint icon, 0, 48) != 0 || icon == 0) return null;
            try
            {
                var s = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                s.Freeze();
                return s;
            }
            finally { DestroyIcon(icon); }
        }
        catch (Exception) { return null; } // any program can ship a damaged icon: the neutral symbol is enough
    }

    public static (string File, int Index) Split(string source)
    {
        var s = Environment.ExpandEnvironmentVariables(source).Trim();
        int comma = s.LastIndexOf(',');
        return comma > 0 && int.TryParse(s[(comma + 1)..], NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out int index) ? (s[..comma].Trim().Trim('"'), index) : (s.Trim('"'), 0);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double side = Math.Min(ActualWidth, ActualHeight);
        if (_image != null) { dc.DrawImage(_image, new(0, 0, side, side)); return; }
        var symbol = new FormattedText("\uECAA", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Symbols, side * 0.85, (Brush)FindResource("TextFillColorSecondaryBrush"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(symbol, new((side - symbol.Width) / 2, (side - symbol.Height) / 2));
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHDefExtractIconW(string file, int index, uint flags, out nint large, nint small, uint size);
    [DllImport("user32")] static extern bool DestroyIcon(nint icon);
}

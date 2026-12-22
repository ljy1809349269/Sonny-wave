using System.Windows.Media.Effects;
using System.Windows.Controls;
namespace SonnyWave;

// Analytic angular highlights are evaluated once, separately from the spinning artwork.
internal static class Disc
{
    // Generate only the mounted material at startup. Share a small row buffer
    // and store the finished frozen surface once in WPF. Produce the other
    // material as soon as the user asks to switch.
    static readonly Lazy<BitmapSource> vinyl = new(() => Make(false));
    static readonly Lazy<BitmapSource> silver = new(() => Make(true));
    public static BitmapSource Vinyl => vinyl.Value;
    public static BitmapSource Silver => silver.Value;
    internal static Task<BitmapSource> Prepare(bool cd)
    {
        var next = cd ? silver : vinyl;
        return next.IsValueCreated ? Task.FromResult(next.Value) : Task.Run(() => next.Value);
    }
    static BitmapSource Make(bool cd)
    {
        const int N = 768;
        var pixels = new byte[N * 16 * 4];
        var surface = new WriteableBitmap(N, N, 96, 96, PixelFormats.Bgra32, null);
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                double u = x - N * .5 + .5, v = y - N * .5 + .5, r = Sqrt(u * u + v * v) / (N * .5), a = Atan2(v, u);
                double b, g, h;
                if (!cd)
                {
                    double shine = Pow(Abs(Cos(a + .87)), 9) * 31 + Pow(Abs(Cos(a - .55)), 13) * 9;
                    double groove = Sin(590 * r) * 1.9 + Sin(1240 * r) * 1.5;
                    double runout = Pow(Max(0, Cos(65 * r)), 46) * 9;
                    double level = 26 + shine + groove - runout + 8 * (1 - r) + Max(0, 1 - Abs(r - .986) * 140) * 14;
                    h = level; g = level + 1; b = level + 5;
                }
                else
                {
                    double f = 5 * a + 2.5 * r + Sin(a * 3) + .3;
                    double flash = Pow(Abs(Sin(a * 3)), 8) * 13;
                    h = 219 + 27 * Sin(f) + flash; g = 224 + 24 * Sin(f + 2.1) + flash; b = 236 + 18 * Sin(f + 4.2) + flash;
                }
                int k = 4 * (y % 16 * N + x);
                pixels[k] = (byte)Clamp(b, 0, 255); pixels[k + 1] = (byte)Clamp(g, 0, 255); pixels[k + 2] = (byte)Clamp(h, 0, 255);
                pixels[k + 3] = (byte)Clamp(255 * (1 - r) * N * .5, 0, 255);
            }
            if (y % 16 == 15) surface.WritePixels(new Int32Rect(0, y - 15, N, 16), pixels, N * 4, 0);
        }
        surface.Freeze(); return surface;
    }
    public static ImageBrush Sleeve(BitmapSource src)
    {
        double w = src.PixelWidth, h = src.PixelHeight, l = Min(w, h);
        var brush = new ImageBrush(src) { Viewbox = new Rect((1 - l / w) / 2, (1 - l / h) / 2, l / w, l / h), ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Stretch = Stretch.Fill };
        brush.Freeze(); return brush;
    }
    public static readonly BitmapSource Default = Load();
    static BitmapSource Load()
    {
        using var f = Application.GetResourceStream(new Uri("pack://application:,,,/Sonny%20wave;component/SeaGlass.png"))!.Stream;
        return Artwork.Decode(f);
    }
    // Blur the user's wallpaper once, never capture open applications.
    public static BitmapSource? Wallpaper()
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            using var stream = File.OpenRead(file);
            var b = Artwork.Decode(stream);
            var img = new Image { Source = b, Stretch = Stretch.UniformToFill, Effect = new BlurEffect { Radius = 12, KernelType = KernelType.Gaussian } };
            int w = 480, h = (int)(w * SystemParameters.PrimaryScreenHeight / SystemParameters.PrimaryScreenWidth);
            img.Measure(new Size(w, h)); img.Arrange(new Rect(0, 0, w, h));
            var map = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            map.Render(img); map.Freeze(); return map;
        }
        catch { return null; }
    }
}

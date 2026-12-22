namespace SonnyWave;

// Use the same compiled icon for the menus and About page as for Explorer.
// Keep album artwork and the default Sea Glass sleeve independent.
internal static class BrandIcon
{
    public static BitmapSource Menu { get; }
    public static BitmapSource About { get; }

    static BrandIcon()
    {
        using var icon = typeof(BrandIcon).Assembly.GetManifestResourceStream("SonnyWave.AppIcon")
            ?? throw new InvalidDataException("Missing app icon");
        var images = new IconBitmapDecoder(icon, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource Frame(int size)
        {
            var frame = images.Frames.Single(i => i.PixelWidth == size && i.PixelHeight == size);
            frame.Freeze();
            return frame;
        }
        Menu = Frame(48);
        About = Frame(192);
    }
}

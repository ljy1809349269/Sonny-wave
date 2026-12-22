namespace SonnyWave;

// Pick a representative hue from the center crop of the sleeve. Separate nearby
// hue families to avoid averaging a blue sky and a warm foreground into gray.
internal static class AlbumPalette
{
    internal const uint Orange = 0xff7026;
    internal static uint Pick(BitmapSource? source)
    {
        if (source == null) return Orange;
        try
        {
            var thumbnail = new TransformedBitmap(source, new ScaleTransform(32d / source.PixelWidth, 32d / source.PixelHeight));
            var sample = new FormatConvertedBitmap(thumbnail, PixelFormats.Bgra32, null, 0);
            int width = sample.PixelWidth, height = sample.PixelHeight;
            var pixels = new byte[width * height * 4];
            sample.CopyPixels(pixels, 4 * width, 0);
            return Choose(pixels);
        }
        catch { return Orange; }
    }

    internal static uint Choose(ReadOnlySpan<byte> pixels)
    {
        Span<double> weights = stackalloc double[12];
        Span<double> red = stackalloc double[12], green = stackalloc double[12], blue = stackalloc double[12];
        weights.Clear(); red.Clear(); green.Clear(); blue.Clear();
        for (int i = 0; i + 3 < pixels.Length; i += 4)
        {
            if (pixels[i + 3] < 180) continue;
            double r = pixels[i + 2], g = pixels[i + 1], b = pixels[i];
            double hi = Max(r, Max(g, b)), lo = Min(r, Min(g, b)), chroma = hi - lo;
            if (hi < 44 || lo > 218 || chroma < 23) continue;
            double angle = hi == r ? (g - b) / chroma : hi == g ? 2 + (b - r) / chroma : 4 + (r - g) / chroma;
            int slot = ((int)Round(angle * 2) + 12) % 12;
            double weight = chroma * (.4 + (255 - Abs(hi + lo - 255)) / 255);
            weights[slot] += weight;
            red[slot] += weight * r; green[slot] += weight * g; blue[slot] += weight * b;
        }
        int winner = 0;
        for (int i = 1; i < 12; i++) if (weights[i] > weights[winner]) winner = i;
        if (weights[winner] < pixels.Length * .45) return 0x8192a7;
        var w = weights[winner];
        double high = Max(red[winner], Max(green[winner], blue[winner])) / w;
        uint Component(double sum) => (uint)Clamp(Round(39 + sum / w * 190 / Max(1, high)), 35, 239);
        return Component(red[winner]) << 16 | Component(green[winner]) << 8 | Component(blue[winner]);
    }
    internal static uint Blend(uint a, uint b, double t)
    {
        uint Channel(int shift) => (uint)Round(((a >> shift) & 255) * (1 - t) + ((b >> shift) & 255) * t) << shift;
        return Channel(16) | Channel(8) | Channel(0);
    }
}

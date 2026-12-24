using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SonnyWave;

// Render the production Face against a neutral background. No desktop capture.
internal static class VinylPreview
{
    static Rect Area(VinylSide side) => side switch
    {
        VinylSide.Left => new(-1640,-380,1920,1040),
        VinylSide.Up => new(-836,-774,1920,1040),
        VinylSide.Down => new(-836,-30,1920,1040),
        _ => new(-30,-380,1920,1040)
    };
    static void Paint(DrawingContext dc, Face f, Point center)
    {
        var b = f.Dock.Bounds;
        var size = b.Size;
        f.Measure(size); f.Arrange(new Rect(size)); f.InvalidateVisual(); f.UpdateLayout();
        var frame = new RenderTargetBitmap((int)Math.Ceiling(b.Width), (int)Math.Ceiling(b.Height), 96,96,PixelFormats.Pbgra32);
        frame.Render(f);
        dc.DrawImage(frame,new Rect(center.X-124+b.X,center.Y-124+b.Y,frame.PixelWidth,frame.PixelHeight));
    }
    static BitmapSource Bitmap(DrawingVisual scene,int width,int height)
    {
        var bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(scene);
        bitmap.Freeze();
        return bitmap;
    }
    static void Save(DrawingVisual scene,int width,int height,string name)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(Bitmap(scene,width,height)));
        using var output = File.Create(Path.Combine(".check",name+".png"));
        png.Save(output);
    }
    // Two builds can render the same physical pointer path for a side-by-side
    // review. Draw a synthetic cursor, never capture the desktop or send input.
    internal static System.Threading.Tasks.Task Response(Widget w)
    {
        const int hz = 60, width = 640, height = 448;
        string version = typeof(Widget).Assembly.GetName().Version!.ToString(3);
        var folder = Directory.CreateDirectory(Path.Combine(".check","hover",version)).FullName;
        var f = w.F;
        w.SetLayout(PlayerLayout.HoverVinyl);
        f.Dark = false;
        f.Motion.Static(false,false,false,0);
        f.NoticeLife = f.VolumeLife = 0;
        f.Dock.Reset(f.Shelf);
        f.Dock.Fit(Area(VinylSide.Right),f.Shelf);
        var times = new System.Collections.Generic.List<double>();
        Point start = new(120,-27), over = new(120,49), play = f.Dock.CardSlot!.Value.Place(f.Target(UiKey.Play).Center);
        (int Frame, Point P)[] path = [(0,start), (16,start), (26,over), (57,over),
            (64,new(217,124)), (69,new(239,124)), (82,play), (102,play), (115,new(580,-28)),
            (131,new(580,-28)), (145,start), (153,start), (159,over), (162,over),
            (167,start), (190,start), (195,over), (218,over), (224,start), (231,start),
            (236,over), (264,over), (270,start), (301,start)];
        var pointer = Geometry.Parse("M0,0 L0,21 L5,16 L9,25 L13,23 L9,14 L17,14 Z");
        var edge = new Pen(new SolidColorBrush(Color.FromRgb(18,30,47)),2.2){LineJoin=PenLineJoin.Round};
        var bg = new LinearGradientBrush(Color.FromRgb(22,37,62),Color.FromRgb(44,82,111),70);
        var light = new SolidColorBrush(Color.FromRgb(165,205,237));
        var font = new Typeface(new FontFamily("Microsoft YaHei UI"),FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
        FormattedText Label(string text, int size, Brush brush) => new(text,System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,font,size,brush,1);
        for(int frame = 0; frame < path[^1].Frame; frame++)
        {
            var i = Array.FindIndex(path, point => point.Frame > frame);
            var a = path[i-1]; var b = path[i];
            var p = a.P + (b.P - a.P) * SonnyWave.Motion.Smooth((double)(frame-a.Frame)/(b.Frame-a.Frame));
            HoverResponseChecks.Tick(w, p, 1d/hz);
            f.Hover = w.Hit(p);
            f.AdvanceFeedback(1d/hz,false);
            var scene = new DrawingVisual();
            using(var dc = scene.RenderOpen())
            {
                dc.DrawRectangle(bg,null,new Rect(0,0,width,height));
                dc.DrawText(Label("Sonny wave",19,light),new Point(28,24));
                var tag = Label("v"+version,22,Brushes.White);
                dc.DrawText(tag,new Point(610-tag.Width,21));
                var timestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                Paint(dc,f,new Point(141,228));
                if (frame > 10 && f.Dock.Amount is > 0 and < 1)
                    times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds);
                dc.PushTransform(new TranslateTransform(17+p.X,104+p.Y));
                dc.DrawGeometry(Brushes.White,edge,pointer);
                dc.Pop();
                var caption = Label(frame < 144 ? "移入、跨过间隙、移开" : frame < 185 ? "展开途中移开" : "移开后快速折返",18,Brushes.White);
                dc.DrawText(caption,new Point(28,382));
                dc.DrawLine(new Pen(light,2),new Point(29,422),new Point(611,422));
                dc.DrawEllipse(Brushes.White,null,new Point(29+582d*frame/300,422),4,4);
            }
            Save(scene,width,height,Path.Combine(folder,$"{frame:D3}"));
        }
        times.Sort();
        Console.WriteLine($"Offscreen WPF render only: n={times.Count}, median={times[times.Count/2]:F2} ms p95={times[(int)(times.Count*.95)]:F2} ms");
        return System.Threading.Tasks.Task.CompletedTask;
    }
    internal static async System.Threading.Tasks.Task Motion(Widget w)
    {
        const int width = 640, height = 280, frames = 180;
        Directory.CreateDirectory(".check");
        var f = w.F;
        w.S.AutoConnect = false;
        w.P.SetMuted(true); w.P.SetVolume(0);
        w.SetLayout(PlayerLayout.HoverVinyl);
        await w.P.Open(0,true,17);
        w.Sync();
        f.Motion.Static(false,false,true,.35);
        f.Motion.Speed = 200;
        f.NoticeLife = f.VolumeLife = 0;
        var path = Path.Combine(".check","hover-vinyl.gif");
        using var stream = new MemoryStream();
        using var output = new BinaryWriter(stream);
        output.Write("GIF89a"u8);
        output.Write((ushort)width); output.Write((ushort)height);
        output.Write(new byte[]{ 0x70,0,0,0x21,0xff,11 });
        output.Write("NETSCAPE2.0"u8);
        output.Write(new byte[]{ 3,1,0,0,0 });
        var before = new int[width*height];
        var current = new int[width*height];
        var back = new SolidColorBrush(Color.FromRgb(136,185,225));
        double last = 0;
        try
        {
            for (int i = 0; i < frames; i++)
            {
                bool hovered = i is >= 21 and < 113;
                f.Dock.Step(.02,hovered,false,false);
                if (f.Dock.Info == null && f.Dock.Open || f.Dock.Info != null && f.Dock.Amount == 0)
                    f.Dock.Fit(Area(VinylSide.Right),f.Shelf);
                f.Hover = hovered ? UiKey.Disc : UiKey.Outside;
                f.AdvanceFeedback(.02,false);
                f.Motion.Step(.02,false,false,true,w.P.Bands,(17+i*.02)/48);
                if (!w.P.Muted || !w.P.Playing || w.P.Volume != 0 ||
                    Math.Abs((f.Motion.Angle-last+360)%360 - 4) > .001)
                    throw new InvalidOperationException("playback or motor continuity");
                last=f.Motion.Angle;
                f.Player.Sample(w.P);
                var scene = new DrawingVisual();
                using (var dc = scene.RenderOpen())
                {
                    dc.DrawRectangle(back,null,new Rect(0,0,width,height));
                    Paint(dc,f,new Point(141,140));
                }
                var image = Bitmap(scene,width,height);
                // Encode just the changed rectangle to keep the preview small when
                // only the record is spinning. WIC encodes the palette and LZW data.
                image.CopyPixels(current,width*4,0);
                int left=width, top=height, right=0, bottom=0;
                for(int y=0,n=0;y<height;y++)
                for(int x=0;x<width;x++,n++)
                {
                    if (current[n] == before[n]) continue;
                    left=Math.Min(x,left); right=Math.Max(x,right);
                    top=Math.Min(y,top); bottom=Math.Max(y,bottom);
                }
                (before,current) = (current,before);
                if (left>right || top>bottom) throw new InvalidOperationException("dropped frame");
                var crop = new CroppedBitmap(image,new Int32Rect(left,top,right-left+1,bottom-top+1));
                // Retain a uniform matte and leave unchanged pixels untouched.
                // Otherwise per-frame palette dithering makes the background flicker.
                var colors = new BitmapPalette(crop,254).Colors.ToList();
                while (colors.Count < 254) colors.Add(colors[0]);
                colors.Add(back.Color);
                var pixels = new byte[crop.PixelWidth*crop.PixelHeight];
                new FormatConvertedBitmap(crop,PixelFormats.Indexed8,new BitmapPalette(colors),0)
                    .CopyPixels(pixels,crop.PixelWidth,0);
                for(int y=top,n=0;y<=bottom;y++)
                for(int x=left;x<=right;x++,n++)
                {
                    int j=y*width+x;
                    if (before[j] == current[j]) pixels[n] = 255;
                    else if (before[j] == before[0]) pixels[n] = 254;
                }
                colors.Add(Colors.Black);
                var indexed = BitmapSource.Create(crop.PixelWidth,crop.PixelHeight,96,96,PixelFormats.Indexed8,
                    new BitmapPalette(colors),pixels,crop.PixelWidth);
                var encoder = new GifBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(indexed));
                using var block = new MemoryStream();
                encoder.Save(block);
                var data = block.GetBuffer();
                if ((data[10]&128)!=0 || data[13]!=0x2c || (data[22]&128)==0)
                    throw new InvalidOperationException("WIC palette format");
                output.Write(new byte[]{ 0x21,0xf9,4,5,2,0,255,0,0x2c });
                output.Write((ushort)left); output.Write((ushort)top);
                output.Write(data,18,(int)block.Length-19);
            }
        }
        finally { if (w.P.Playing) await w.P.Toggle(); }

        if (f.Dock.Info != null || f.Dock.Amount != 0 || w.IsVisible || w.DesktopHandle != 0)
            throw new InvalidOperationException("resting state");
        output.Write((byte)0x3b);
        output.Flush();
        using (var file = File.Create(path)) stream.WriteTo(file);
        using var check = File.OpenRead(path);
        var reader = new GifBitmapDecoder(check,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnDemand);
        if (reader.Frames.Count != frames || (reader.Frames[0].Metadata as BitmapMetadata)?.GetQuery("/grctlext/Delay") is not ushort delay || delay != 2)
            throw new InvalidOperationException("animation timing");
        Console.WriteLine($"OK {frames} frames at 50 fps, 2 rotations, {check.Length} bytes, hidden muted preview");
    }

    internal static void Stills(Widget w)
    {
        Directory.CreateDirectory(".check");
        var f=w.F;
        f.Player.Sample(w.P);
        f.NoticeLife=f.VolumeLife=0;
        f.Motion.Static(false,false,false,f.Player.Progress);
        f.Motion.Angle=0;
        var poses = new DrawingVisual();
        using (var dc = poses.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(159,208,249),Color.FromRgb(55,99,165),58),
                null,new Rect(0,0,1280,792));
            var shots = new (VinylSide Side,Point At,bool Dark)[]
            {
                (VinylSide.Right,new(147,148),false), (VinylSide.Left,new(1133,148),true),
                (VinylSide.Down,new(320,408),false), (VinylSide.Up,new(960,648),true)
            };
            foreach (var (side,at,dark) in shots)
            {
                f.Dark=dark;
                f.Motion.Snap(false,dark);
                f.Dock.Step(.2,true,false,true);
                f.Dock.Fit(Area(side),f.Shelf);
                if (f.Dock.Info?.Side != side) throw new InvalidOperationException("wrong direction");
                Paint(dc,f,at);
            }
        }
        Save(poses,1280,792,"hover-directions");
        f.Dock.Reset(f.Shelf);
        f.Dark=false; f.Motion.Snap(false,false);
        var transition = new DrawingVisual();
        using (var dc = transition.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(156,211,247),Color.FromRgb(68,116,178),60),
                null,new Rect(0,0,1000,280));
            Paint(dc,f,new Point(155,140));
            f.Dock.Step(.2,true,false,true);
            f.Dock.Fit(Area(VinylSide.Right),f.Shelf);
            Paint(dc,f,new Point(474,140));
        }
        Save(transition,1000,280,"hover-vinyl");
        f.Dock.Reset(f.Shelf);
        Console.WriteLine("OK four directional renders and resting vinyl");
    }
}

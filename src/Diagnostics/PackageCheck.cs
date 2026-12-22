using Microsoft.Data.Sqlite;

namespace SonnyWave;

// Run the published executable itself, including WPF pack resources and the OS SQLite
// provider. No desktop registration, network, user preferences or databases are opened.
internal static class PackageCheck
{
    internal static int Verify()
    {
        int stage = 11;
        try
        {
            using (var db = LibraryDatabase.Open(":memory:", SqliteOpenMode.ReadWriteCreate))
            using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = "CREATE TABLE probe (i INTEGER); INSERT INTO probe VALUES (42); SELECT i FROM probe";
                if (Convert.ToInt32(cmd.ExecuteScalar()) != 42) return stage;
            }
            stage = 12;
            using (var audio = new SeaGlass())
            {
                var data = new byte[8192];
                if (audio.Read(data, 0, data.Length) != data.Length || data.All(x => x == 0)) return stage;
            }
            stage = 13;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var player = new Player(action => action());
            var face = new Face(player);
            face.Measure(new Size(570, 290));
            face.Arrange(new Rect(0, 0, 570, 290));
            foreach (bool cd in new[] { false, true })
            foreach (bool dark in new[] { false, true })
            {
                face.Cd = cd; face.Dark = dark;
                face.Motion.Snap(cd, dark);
                face.InvalidateVisual(); face.UpdateLayout();
                var bitmap = new RenderTargetBitmap(570, 290, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(face);
                var pixel = new byte[4];
                bitmap.CopyPixels(new Int32Rect(130, 115, 1, 1), pixel, 4, 0);
                if (pixel[3] == 0) return stage;
            }
            stage = 14;
            face.Shelf.Open = true; face.Shelf.Settle();
            face.Measure(new Size(570, 750));
            face.Arrange(new Rect(0, 0, 570, 750));
            face.InvalidateVisual(); face.UpdateLayout();
            var surface = new RenderTargetBitmap(570, 750, 96, 96, PixelFormats.Pbgra32);
            surface.Render(face);
            var button = new Point(423, 314);
            if (VisualTreeHelper.HitTest(face, button)?.VisualHit != face || face.Shelf.Hit(button) != 12 ||
                face.ContainsSurface(new Point(0, 0))) return stage;
            foreach (bool dark in new[] { false, true })
            {
                var menu = new GlassMenu(dark, MotionQuality.Smooth, "独立播放", 750);
                menu.Add(menu, "播放队列", () => { }, "Q");
                var parent = menu.Add(menu, "播放顺序");
                menu.Add(parent, "随机播放", () => { }, check: true);
                menu.ApplyTemplate();
                menu.Measure(new Size(350, 400));
                menu.Arrange(new Rect(menu.DesiredSize));
                menu.UpdateLayout();
                if (menu.DesiredSize.Width < 220 || parent.ActualHeight < 30 ||
                    parent.Template.FindName("PART_Popup", parent) == null || menu.IsOpen) return stage;
            }
            stage = 15;
            if (BrandIcon.Menu.PixelWidth != 48 || BrandIcon.About.PixelWidth != 192 ||
                !BrandIcon.Menu.IsFrozen || !BrandIcon.About.IsFrozen) return stage;
            stage = 16;
            if (Distribution.LocalUpdate.Helper().Length < 10000 ||
                Distribution.ReleaseNotes.Credits.Any(c => Distribution.ReleaseNotes.Read(c.File).Length < 200)) return stage;
            app.Shutdown();
            return 0;
        }
        catch (Exception) { return stage; }
    }
}

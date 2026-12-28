using System;
using System.Linq;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using SonnyWave;
using NAudio.Wave;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Media.Playback;
using MediaPlayer = Windows.Media.Playback.MediaPlayer;
using Windows.Media.Core;

class Program
{
    static string folder = "";
    static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
        Console.WriteLine("OK " + what);
    }
    static BitmapSource Shot(Widget w, string name)
    {
        w.F.InvalidateVisual(); w.UpdateLayout();
        var bmp = new RenderTargetBitmap(570, 290, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(w.F);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp));
        using var stream = File.Create(Path.Combine(folder, name + ".png")); png.Save(stream);
        return bmp;
    }
    static async Task Formats(Widget w, bool includeMediaSession = true)
    {
        string source = Path.Combine(folder, "pcm.wav");
        using (var music = new SeaGlass())
        using (var writer = new WaveFileWriter(source, new WaveFormat(44100, 16, 1)))
        {
            byte[] raw = new byte[44100 * 4 * 12]; music.ReadExactly(raw);
            var floats = new float[raw.Length / 4]; Buffer.BlockCopy(raw, 0, floats, 0, raw.Length);
            writer.WriteSamples(floats, 0, floats.Length);
        }
        var input = await StorageFile.GetFileFromPathAsync(source);
        var destination = await StorageFolder.GetFolderFromPathAsync(folder);
        foreach (string ext in new[] { "mp3", "m4a", "flac" })
        {
            var profile = ext switch
            {
                "mp3" => MediaEncodingProfile.CreateMp3(AudioEncodingQuality.Medium),
                "m4a" => MediaEncodingProfile.CreateM4a(AudioEncodingQuality.Medium),
                _ => MediaEncodingProfile.CreateFlac(AudioEncodingQuality.High)
            };
            var target = await destination.CreateFileAsync("encoded." + ext, CreationCollisionOption.ReplaceExisting);
            var prep = await new MediaTranscoder().PrepareFileTranscodeAsync(input, target, profile);
            if (!prep.CanTranscode) { Console.WriteLine("no encoder " + ext); continue; }
            await prep.TranscodeAsync();
            await w.Import([target.Path]); await Task.Delay(450);
            Check(w.P.Playing && w.P.Seconds > .1 && w.P.Duration > 10, ext + " playback");
            await w.P.Toggle();
        }
        if (!includeMediaSession) return;
        using var other = new MediaPlayer { IsMuted = true, IsLoopingEnabled = true };
        var item = new MediaPlaybackItem(MediaSource.CreateFromStorageFile(input));
        var props = item.GetDisplayProperties();
        props.Type = Windows.Media.MediaPlaybackType.Music;
        props.MusicProperties.Title = "Sonny fixture";
        props.MusicProperties.Artist = "Test";
        item.ApplyDisplayProperties(props);
        other.Source = item;
        other.Play();
        for (int i = 0; i < 8; i++)
        {
            await Task.Delay(350);
            foreach (var session in await w.P.Sessions())
            {
                var meta = await session.TryGetMediaPropertiesAsync();
                if (meta.Title != "Sonny fixture") continue;
                w.S.AutoConnect = false;
                w.SelectMode(true);
                w.S.AutoConnect = true;
                w.S.LockPlayer = true;
                var fixtureSource = new MediaSourceInfo(session.SourceAppUserModelId, MusicApp.NetEase, true);
                w.ApplySessions([(fixtureSource, session)]);
                await Task.Delay(500);
                Check(w.P.Title == "Sonny fixture" && w.P.Playing, "Windows music link");
                await w.P.Toggle(); await Task.Delay(500); await w.P.Refresh();
                Check(!w.P.Playing, "remote pause");
                w.ApplySessions([]);
                w.ApplySessions([]);
                Check(w.P.Remote == null && w.P.Linked, "disconnect goes to waiting");
                w.ApplySessions([(fixtureSource with { App = MusicApp.QQ }, session)]);
                Check(w.P.Remote == null, "do not steal other app while locked");
                w.ApplySessions([(fixtureSource, session)]);
                await Task.Delay(450);
                Check(w.P.Remote != null && w.P.Title == "Sonny fixture", "reconnect after session returns");
                w.SelectMode(false);
                Check(!w.P.Playing && !w.P.Linked, "restore independent paused");
                await w.P.Open(0, false); return;
            }
        }
        throw new Exception("fixture is not exposing a media session");
    }
    static async Task Run(Widget w)
    {
        await ImportChecks.Offline();
        var p = w.P; var m = w.F.Motion;
        Console.WriteLine("tier " + (RenderCapability.Tier >> 16) + " backdrop " + (w.F.Wallpaper != null));
        p.Feedback = s => Console.WriteLine("feedback " + s);
        p.SetVolume(0);
        await p.Open(0, true); await Task.Delay(550);
        Check(p.Playing && p.Seconds > .2, "silent demo plays");
        await Task.Run(() =>
        {
            // This process is playing a zero-gain fixture. Never touch another application's mixer.
            Level? Mixer(Level? target = null) => AppMixer.SessionLevel(pid => pid == Environment.ProcessId, target, default);
            var original = Mixer() ?? throw new Exception("missing test audio session");
            try
            {
                var adjusted = Mixer(new Level(.27, true));
                Check(adjusted?.Muted == true && Math.Abs(adjusted.Value.Value - .27) < .01, "test-process volume and mute");
            }
            finally { Mixer(original); }
        });
        Check(p.Bands!.Any(x => x > 0), "audio bins");
        var times = new List<double>();
        var clock = Stopwatch.StartNew();
        void Tick(object? sender, EventArgs e) => times.Add(clock.Elapsed.TotalMilliseconds);
        CompositionTarget.Rendering += Tick;
        await Task.Delay(950);
        w.Switch(); await Task.Delay(130); w.Switch(); await Task.Delay(170); w.Switch(); w.Theme(); await Task.Delay(900);
        CompositionTarget.Rendering -= Tick;
        var deltas = times.Zip(times.Skip(1), (a, b) => b - a).Where(t => t > 1).OrderBy(t => t).ToArray();
        Console.WriteLine("frames " + deltas.Length + " median " + deltas[deltas.Length / 2] + " p95 " + deltas[(int)(deltas.Length * .95)] + " max " + deltas.Last());
        Check(m.Mode == 1 && m.Theme == 1 && p.Playing && p.Seconds > 2, "rapid switching and continuity");
        await p.Toggle();
        var a = m.Angle; await Task.Delay(400); Check(!p.Playing && m.Angle != a && m.Speed < 20, "coasting");
        await p.Seek(.5); Check(Math.Abs(p.Seconds - 24) < .12, "seek");
        await p.Toggle(); await Task.Delay(250);
        // Use a plain background for the public preview; keep the user's wallpaper private.
        w.F.Wallpaper = null;
        var grid = new DrawingVisual();
        using (var dc = grid.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(164, 209, 248), Color.FromRgb(76, 148, 221), 70), null, new Rect(0, 0, 1180, 624));
            int slot = 0;
            foreach (var x in new[] { (false, false, "01"), (false, true, "02"), (true, false, "03"), (true, true, "04") })
            {
                w.F.Cd = x.Item1; w.F.Dark = x.Item2;
                m.Snap(w.F.Cd, w.F.Dark); m.Angle = 0; m.Arm = m.Lift = w.F.Cd ? 0 : 1;
                dc.DrawImage(Shot(w, x.Item3), new Rect(14 + 582 * (slot % 2), 14 + 304 * (slot / 2), 570, 290));
                slot++;
                for (int j = 0; j < 3; j++) Check(w.Hit(new Point(w.F.ButtonX(j), w.F.ButtonY)) == j, "button " + x.Item3 + " " + j);
            }
        }
        var preview = new RenderTargetBitmap(1180, 624, 96, 96, PixelFormats.Pbgra32);
        preview.Render(grid);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(preview));
        using (var fileOut = File.Create(Path.Combine(folder, "preview.png"))) encoder.Save(fileOut);
        m.Snap(false, false); m.Angle = 0;
        m.Arm = m.Lift = m.Speed = 0;
        for (int i = 0; i < 165; i++)
        {
            m.Step(1d / 60, false, false, i < 65, null, .4);
            if (i is 0 or 12 or 60 or 73 or 94 or 164) Shot(w, "cue" + i);
        }
        m.Angle = 0;
        double lastAngle = 0;
        for (int i = 0; i <= 36; i++)
        {
            if (i % 6 == 0) Shot(w, "f" + i);
            double prev = m.Mode;
            m.Step(1d / 60, true, true, true, p.Bands);
            if (m.Mode < prev || m.Angle < lastAngle || m.Angle - lastAngle > 200d / 60 + .001 || m.Mode - prev > .05) throw new Exception("motion");
            lastAngle = m.Angle;
        }
        Check(m.Mode == 1, "36-frame transition");
        await p.Toggle();
        string wave = Path.Combine(folder, "test.wav");
        using (var music = new SeaGlass())
        using (var writer = new WaveFileWriter(wave, music.WaveFormat))
        {
            byte[] samples = new byte[44100 * 4 * 3]; music.ReadExactly(samples); writer.Write(samples, 0, samples.Length);
        }
        File.Copy(wave, Path.Combine(folder, "second.wav"), true);
        using (var file = TagLib.File.Create(wave))
        {
            file.Tag.Title = "山海之间 · 这是一首超长中文歌名的封面与播放测试";
            file.Tag.Performers = ["演唱者"];
            file.Tag.Pictures = [new TagLib.Picture(Path.Combine(folder, "03.png"))];
            file.Save();
        }
        await w.Import([wave, Path.Combine(folder, "second.wav")]); await Task.Delay(600);
        Check(p.Playing && p.Cover != null && p.Title.StartsWith("山海") && p.Artist == "演唱者", "import, embedded art and Chinese tags");
        Shot(w, "long"); await p.Skip(1);
        Check(p.Playing && p.Index == 1 && p.Cover == null, "skip and missing cover");
        await p.Seek(.94); await Task.Delay(650);
        Check(p.Index == 0 && p.Playing, "advance");
        await ImportChecks.MatchLocal(w);
        await p.Toggle();
        var sessions = await p.Sessions(); Console.WriteLine("media session count " + sessions.Length);
        await Task.Delay(2700);
        Check(m.Speed == 0 && !m.Active && !w.Frames.Running, "idle animation subscription released");
        await Formats(w);
        Check(w.P.Remote == null, "return to local");
        w.P.Files.Clear();
        await w.P.Open(0, false);
        w.P.SetVolume(.31);
        Check(Math.Abs(w.P.Volume - .31) < .001, "volume");
        w.P.SetVolume(0);
        var wip = w.P.Open(0, false);
        await w.P.Open(0, false); await wip;
        Check(!w.P.Busy && w.P.Title == "Sea Glass", "superseded track");
        w.F.Motion.Snap(true, false);
        w.F.Cd = true; w.F.Dark = false;
        w.F.NoticeLife = 0;
        await w.P.Open(0, false);
        await Task.Delay(600);
        Shot(w, "rest");
    }
    static Task Visual(Widget w)
    {
        folder = Path.GetFullPath(".check");
        Directory.CreateDirectory(folder);
        var f = w.F;
        f.Wallpaper = null;
        f.Measure(new Size(570, 290));
        f.Arrange(new Rect(0, 0, 570, 290));
        foreach (bool cd in new[] { false, true })
        foreach (bool dark in new[] { false, true })
        {
            f.Cd = cd; f.Dark = dark; f.Motion.Snap(cd, dark);
            var name = $"fixed-{(cd ? "cd" : "vinyl")}-{(dark ? "dark" : "light")}";
            var bitmap = Shot(w, name);
            var raw = new byte[570 * 290 * 4];
            bitmap.CopyPixels(raw, 570 * 4, 0);
            Check(raw.Any(b => b != 0), name + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)));
        }
        return Task.CompletedTask;
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--restart-probe" && Guid.TryParseExact(args[1], "N", out var marker))
            return RestartChecks.InterruptFixture(marker);
        if (args.Length == 2 && args[0] == "--package-cycle")
            return ReleaseGates.PackageCycle(args[1]);
        if (args.SequenceEqual(["--restore-copy"])) return DesktopChecks.Run(check: ReleaseGates.RestorePrivateCopy);
        if (args.SequenceEqual(["--release-backup"])) return MigrationChecks.ReleaseBackup();
        if (args.Contains("--restart")) return DesktopChecks.Run(check: RestartChecks.Reopen);
        if (args.SequenceEqual(["--quiet-audio"])) return DesktopChecks.Run(check: async w =>
        {
            folder = Path.GetFullPath(".check");
            Directory.CreateDirectory(folder);
            w.S.Desktop = w.S.AutoConnect = false;
            w.P.SetVolume(0); w.P.SetMuted(true);
            await ImportChecks.Offline();
            await Formats(w, includeMediaSession: false);
            Check(w.P.Muted && w.P.Volume == 0 && !w.IsVisible && w.DesktopHandle == IntPtr.Zero,
                "format checks stay muted without creating a desktop player or Windows media session");
        });
        if (args.SequenceEqual(["--output"])) return DesktopChecks.Run(check: OutputChecks.Run);
        if (args.SequenceEqual(["--local-art"])) return DesktopChecks.Run(check: LocalArtworkChecks.Run);
        if (args.SequenceEqual(["--vinyl-motion"])) return DesktopChecks.Run(check: VinylPreview.Motion);
        if (args.SequenceEqual(["--motion"])) return DesktopChecks.Run(check: TransitionChecks.Run);
        if (args.FirstOrDefault() == "--motion-load")
        {
            if (args.Length != 2 || !int.TryParse(args[1], out int rounds) || rounds is < 1 or > 3000) return 2;
            return DesktopChecks.Run(check: w => new MotionLoadChecks(w).Run(rounds));
        }
        if (args.SequenceEqual(["--ui"])) return DesktopChecks.Run(check: UiChecks.Run);
        if (args.SequenceEqual(["--release-gates"])) return DesktopChecks.Run(check: ReleaseGates.Run);
        if (args.SequenceEqual(["--drag"])) return DesktopChecks.Run(check: DragChecks.Run);
        if (args.SequenceEqual(["--vinyl"])) return DesktopChecks.Run(check: VinylChecks.Run);
        if (args.SequenceEqual(["--hover-response"])) return DesktopChecks.Run(check: HoverResponseChecks.Run);
        if (args.SequenceEqual(["--startup-checks"])) return DesktopChecks.Run(check: StartupChecks.Run);
        if (args.SequenceEqual(["--hover-samples"])) return DesktopChecks.Run(check: VinylPreview.Response);
        if (args.SequenceEqual(["--daily-site"])) return DesktopChecks.Run(check: RecommendationChecks.PublicSite);
        if (args.SequenceEqual(["--hearts"])) return DesktopChecks.Run(check: HeartChecks.Run);
        if (args.SequenceEqual(["--recommendations"])) return DesktopChecks.Run(check: RecommendationChecks.Run);
        if (args.SequenceEqual(["--qq-playback"])) return DesktopChecks.Run(check: QQPlaybackChecks.Run);
        if (args.SequenceEqual(["--quiet-webaudio"])) return DesktopChecks.Run(check: WebAudioChecks.Run);
        if (args.SequenceEqual(["--qq-site"])) return DesktopChecks.Run(check: QQSiteChecks.Run);
        if (args.SequenceEqual(["--quiet-import"])) return DesktopChecks.Run(check: QQImportChecks.Run);
        if (args.SequenceEqual(["--quiet-qq-share"])) return DesktopChecks.Run(check: QQImportChecks.Share);
        if (args.SequenceEqual(["--quiet-panel"])) return DesktopChecks.Run(check: ImportChecks.QuietPanel);
        if (args.SequenceEqual(["--quiet-settings"])) return DesktopChecks.Run(check: QuietChecks.Settings);
        if (args.SequenceEqual(["--setup-storage"])) return DesktopChecks.Run(check: SetupStorageChecks.Run);
        if (args.SequenceEqual(["--media-buttons"])) return DesktopChecks.Run(check: MediaButtonChecks.Local);
        if (args.SequenceEqual(["--media-session"])) return DesktopChecks.Run(check: MediaButtonChecks.WindowsSession);
        if (args.SequenceEqual(["--quiet-visual"])) return DesktopChecks.Run(check: w =>
        {
            ExperienceChecks.RenderOnly();
            return Visual(w);
        });
        if (args.SequenceEqual(["--quiet-cloud"])) return DesktopChecks.Run(check: QuietChecks.Stream);
        if (args.Contains("--prepare-performance")) { PerformanceChecks.Prepare(); return 0; }
        if (args.Contains("--performance")) return PerformanceChecks.Measure();
        if (args.Length == 2 && args[0] == "--rc-soak" && int.TryParse(args[1], out var duration) && duration is >= 1 and <= 86400)
            return DesktopChecks.Run(check: _ => ReleaseChecks.Run(TimeSpan.FromSeconds(duration)));
        if (args.Contains("--stress")) return DesktopChecks.Run(check: w => EnduranceChecks.Run(w, TimeSpan.Zero));
        if (args.Length == 2 && args[0] == "--soak" && int.TryParse(args[1], out var seconds) && seconds is >= 1 and <= 86400)
            return DesktopChecks.Run(check: w => EnduranceChecks.Run(w, TimeSpan.FromSeconds(seconds)));
        if (args.Contains("--recovery")) return DesktopChecks.Run(check: MigrationChecks.Recovery);
        if (args.Contains("--preferences")) return DesktopChecks.Run(check: WorkspaceChecks.Settings);
        if (args.Contains("--screens")) return DesktopChecks.Run(check: DesktopChecks.Displays);
        if (args.Contains("--experience")) return DesktopChecks.Run(check: ExperienceChecks.Run);
        if (args.SequenceEqual(["--interactions"])) return DesktopChecks.Run(check: InteractionChecks.Run);
        if (args.Contains("--library")) return DesktopChecks.Run(check: LibraryChecks.Run);
        if (args.Contains("--network")) return DesktopChecks.Run(check: NetworkChecks.Run);
        if (args.Contains("--workspace")) return DesktopChecks.Run(check: MigrationChecks.Workspace);
        if (args.Contains("--migration") || args.Contains("--storage")) return MigrationChecks.Run(args.Contains("--migration"));
        if (args.Contains("--state")) return DesktopChecks.Run(check: StateChecks.Verify);
        if (args.Contains("--visual")) return DesktopChecks.Run(check: Visual);
        if (args.Contains("--shell")) return DesktopChecks.Run(check: DesktopChecks.Shell);
        if (args.SequenceEqual(["--quiet-website"])) return DesktopChecks.Run(check: AccountChecks.QuietWebsite);
        if (args.Contains("--website")) return DesktopChecks.Run(check: AccountChecks.Website);
        if (args.Length == 2 && args[0] == "--reconnect-client" && args[1] is "netease" or "qq")
            return DesktopChecks.Run(check: w => ClientChecks.Reconnect(w, args[1] == "netease" ? MusicApp.NetEase : MusicApp.QQ));
        if (args.SequenceEqual(["--observe-both"])) return DesktopChecks.Run(check: ClientChecks.Dual);
        if (args.SequenceEqual(["--inspect-media"])) return DesktopChecks.Run(check: ClientChecks.Inspect);
        if (args.Length == 2 && args[0] is "--listen-client" or "--exercise-client" && args[1] is "netease" or "qq")
            return DesktopChecks.Run(check: w => ClientChecks.Verify(w, args[1] == "netease" ? MusicApp.NetEase : MusicApp.QQ, args[0] == "--exercise-client"));
        if (args.Contains("--link")) return DesktopChecks.Run(check: WorkspaceChecks.Modes);
        if (args.Contains("--tools")) return DesktopChecks.Run(check: WorkspaceChecks.Tools);
        if (args.Contains("--cache")) return DesktopChecks.Run(check: WorkspaceChecks.Cache);
        if (args.Contains("--account")) return DesktopChecks.Run(check: AccountChecks.Run);
        if (args.Contains("--cloud")) return DesktopChecks.Run(check: CloudChecks.Player);
        if (args.Contains("--geometry")) return DesktopChecks.Run(check: CloudChecks.Layout);
        if (args.Contains("--check-import")) return CloudChecks.Repair(args.Contains("--save-complete")).GetAwaiter().GetResult();
        if (args.Contains("--panel")) return DesktopChecks.Run(true);
        if (args.Contains("--links")) return ImportChecks.Live().GetAwaiter().GetResult();
        if (args.Contains("--desktop")) return DesktopChecks.Run();
        if (args.Contains("--cover")) return DesktopChecks.Cover();
        if (args.Length != 0) { Console.Error.WriteLine("Invalid test mode or arguments"); return 64; }
        folder = Path.GetFullPath(".check");
        Directory.CreateDirectory(folder);
        var app = new Application();
        int code = 0;
        var w = new Widget(true) { ShowActivated = false, Opacity = .01, Width = 570, Height = 290 };
        w.Loaded += async (_, _) =>
        {
            try { await Run(w); }
            catch (Exception ex) { Console.WriteLine(ex); code = 1; }
            finally { w.Close(); }
        };
        app.Run(w); return code;
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using NAudio.Wave;
using SonnyWave;

internal static class PerformanceChecks
{
    static string Dir => Path.GetFullPath(Path.Combine(".check", "performance-profile"));
    internal static void Prepare()
    {
        Directory.CreateDirectory(Dir);
        string path = Path.Combine(Dir, "meter.wav");
        if (!File.Exists(path))
        {
            using var study = new SeaGlass();
            WaveFileWriter.CreateWaveFile(path, study);
            File.Copy("assets/SeaGlass.png", Path.Combine(Dir, "cover.png"));
        }
        var list = new MixList(MusicServices.Net, "888", "3564 songs", 3564, Enumerable.Range(1, 3564)
            .Select(i => new Song("Sea Glass  /  " + i, "Sonny wave", "Study", i.ToString(), path, Cloud: true)).ToList());
        var store = new LibraryStore(Dir);
        var state = store.Load();
        state.Lists = [list]; state.Queue.Clear();
        store.Save(state);
        var settings = new SettingsStore(Dir);
        settings.Load();
        if (!settings.Save(new Settings { Muted = true, Zoom = .8, Left = 38, Top = 80 })) throw new Exception("profile not writable");
    }
    internal static int Measure()
    {
        using var proc = Process.GetCurrentProcess();
        var started = proc.StartTime.ToUniversalTime();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int result = 0;
        var w = new Widget(true, Dir);
        app.MainWindow = w;
        static double MB(long bytes) => bytes / 1048576d;
        async Task Phase(string name, int seconds)
        {
            await Task.Delay(1700);
            long frames = w.Frames.Count;
            var watch = Stopwatch.StartNew();
            proc.Refresh();
            var begin = proc.TotalProcessorTime;
            await Task.Delay(seconds * 1000);
            proc.Refresh();
            double elapsed = watch.Elapsed.TotalSeconds;
            double load = (proc.TotalProcessorTime - begin).TotalSeconds / elapsed * 100;
            Console.WriteLine($"{name}: seconds={elapsed:F1} CPU={load / Environment.ProcessorCount:F3}% (one-core={load:F2}%, n={Environment.ProcessorCount}) privateMiB={MB(proc.PrivateMemorySize64):F2} workingMiB={MB(proc.WorkingSet64):F2} frames/s={(w.Frames.Count - frames) / elapsed:F2} handles={proc.HandleCount}");
        }
        app.Startup += async (_, _) =>
        {
            try
            {
                w.P.SetMuted(true);
                w.StartWidget();
                await w.Initialize();
                await w.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                Console.WriteLine($"pid={Environment.ProcessId} Start={ (DateTime.UtcNow - started).TotalMilliseconds:F1}ms, desktop={w.DesktopHandle != IntPtr.Zero}, queue={w.P.CloudQueue?.Count}, profile=3564, no WebView2");
                if (!w.P.Muted || w.P.CloudQueue?.Count != 3564 || w.P.Playing) throw new Exception("bad startup");
                await Phase("Idle", 10);
                await w.P.Toggle();
                for (int n = 0; n < 50 && w.P.Cover == null; n++) await Task.Delay(40);
                if (!w.P.Playing || !w.P.Muted || w.P.Cover == null) throw new Exception("muted playback not running");
                await Phase("Play", 15);
                w.S.Motion = MotionQuality.Economy; w.Wake();
                await Phase("Economy", 8);
                await w.P.Toggle();
                await Task.Delay(1700);
                await Phase("Paused", 6);
                if (w.Frames.Running) throw new Exception("idle frames");
            }
            catch (Exception e) { Console.WriteLine(e); result = 1; }
            finally { w.Close(); app.Shutdown(); }
        };
        app.Run();
        return result;
    }
}

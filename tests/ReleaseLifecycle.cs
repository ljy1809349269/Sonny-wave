using System;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using SonnyWave;

internal static partial class ReleaseGates
{
    // Drive only the local notification delegates. Never subscribe to SystemEvents,
    // initiate a session change, create a desktop window or synthesize pointer input.
    static async Task Lifecycle()
    {
        var w = new Widget(true);
        Require(new WindowInteropHelper(w).Handle == IntPtr.Zero && !w.IsVisible, "hidden event host");
        try
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var power = typeof(Widget).GetMethod("Power",flags)!.CreateDelegate<PowerModeChangedEventHandler>(w);
            var session = typeof(Widget).GetMethod("Session",flags)!.CreateDelegate<SessionSwitchEventHandler>(w);
            async Task Drain() => await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Background);
            async Task Energy(PowerModes mode)
            {
                await Task.Run(()=>power(w,new PowerModeChangedEventArgs(mode)));
                await Drain();
            }
            async Task Lock(bool locked)
            {
                var reason = locked ? SessionSwitchReason.SessionLock : SessionSwitchReason.SessionUnlock;
                await Task.Run(()=>session(w,new SessionSwitchEventArgs(reason)));
                await Drain();
            }
            w.S.AutoConnect = w.S.SnapEdges = w.S.LockPosition = w.S.Desktop = false;
            w.P.SetMuted(true);
            w.P.SetVolume(0);
            w.Home();
            await w.P.Open(0,true,3.25);
            await Task.Delay(240);
            Require(w.P.Playing && w.P.Seconds > 3 && w.P.Muted, "silent power fixture");
            w.SetLayout(PlayerLayout.HoverVinyl);
            var origin = w.PlayerOrigin;
            double scale = DesktopLayer.Scale;
            Point Pointer(int offset) => new((origin.X+60-offset)*scale,(origin.Y+77)*scale);
            w.BeginWindowDrag(Pointer(0));
            w.ApplyDragSample(Pointer(36),true,true);
            Require(w.Interaction.OwnsWindow && w.Frames.Direct, "drag not acquired");
            var queued = w.PendingDoubleClick(UiKey.Disc);
            await Lock(true);
            Require(w.Interaction.Phase==InteractionPhase.Inactive && !w.Frames.Direct &&
                !w.Frames.Running && !w.Interaction.AcceptsPress,"stale grip after lock");
            var anchor = w.PlayerOrigin;
            w.BeginWindowDrag(Pointer(36));
            w.ApplyDragSample(Pointer(128),true,true);
            await Energy(PowerModes.Suspend);
            await Lock(false);
            Require(w.Interaction.Phase==InteractionPhase.Inactive && w.PlayerOrigin==anchor,
                "unlock resumed display during sleep");
            double at = w.P.Seconds;
            await Energy(PowerModes.Resume);
            await Task.Delay(230);
            queued();
            Require(w.F.VinylMode && !w.Interaction.OwnsWindow && w.Interaction.AcceptsPress &&
                w.PlayerOrigin==anchor && w.P.Playing && w.P.Muted && w.P.Seconds>at && w.P.Seconds<at+3,
                "wake resumed a gesture or lost playback");
            await w.P.Toggle();
            w.SetLayout(PlayerLayout.Full);
            w.StartControl(UiKey.Seek,new Point(212,w.F.ProgressY));
            Require(w.F.Down==UiKey.Seek && w.F.Seeking.HasValue,"pending seek");
            double paused = w.P.Seconds;
            await Energy(PowerModes.Suspend);
            Require(w.F.Down==UiKey.Outside && w.F.Seeking==null && !w.Interaction.AcceptsPress,"seek survived suspend");
            await Lock(true);
            await Energy(PowerModes.Resume);
            Require(!w.Interaction.AcceptsPress && !w.P.Playing && w.P.Muted,"wake unlocked session state");
            await Lock(false);
            await w.FinishControl(new Point(419,w.F.ProgressY));
            Require(!w.P.Playing && w.Interaction.AcceptsPress && Math.Abs(w.P.Seconds-paused)<.1 &&
                w.P.DeviceUsage.Stalls==0 && !w.IsVisible && w.DesktopHandle==IntPtr.Zero &&
                new WindowInteropHelper(w).Handle==IntPtr.Zero,"late seek or popup after resume");
            Console.WriteLine("OK simulated lock, suspend, unlock, resume in both orders, interrupted drag / seek and muted pause");
        }
        finally { w.Close(); }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using SonnyWave;

internal static partial class ReleaseGates
{
    static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }
    static void Interaction(Widget w)
    {
        w.S.AutoConnect = w.S.SnapEdges = false;
        w.SetLayout(PlayerLayout.HoverVinyl);
        w.Home();
        var f = w.F;
        var diag = w.Diagnostics;
        Require(!diag.Enabled && w.Interaction.Phase == InteractionPhase.Idle, "diagnostics must be opt-in");
        var center = new Widget.SettingsCenter(w);
        try
        {
            center.Select(SettingsPage.About);
            var root = (FrameworkElement)center.Win.Content;
            root.Measure(new Size(center.Win.Width,center.Win.Height));
            root.Arrange(new Rect(0,0,center.Win.Width,center.Win.Height));
            root.UpdateLayout();
            var toggle = QuietChecks.Walk<CheckBox>(root).Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == "运行诊断");
            var peer = new System.Windows.Automation.Peers.CheckBoxAutomationPeer(toggle);
            ((System.Windows.Automation.Provider.IToggleProvider)peer).Toggle();
            Require(diag.Enabled && w.S.DiagnosticsEnabled, "diagnostics setting action");
        }
        finally { center.Win.Close(); }

        void Step(int frames, bool over)
        {
            for (int i=0;i<frames;i++) w.AdvancePanels(1d/120,over);
        }
        Step(6,true);
        Require(w.Interaction.Phase == InteractionPhase.Revealing, "start reveal");
        Step(70,true);
        Require(w.Interaction.Phase == InteractionPhase.Card, "card state");
        var deferred = w.PendingDoubleClick(UiKey.Disc);
        w.StartControl(UiKey.Seek,f.Card!.Value.Place(new Point(120,f.ProgressY)));
        Step(80,false);
        Require(w.Interaction.Phase == InteractionPhase.Control && f.CardAmount == 1, "control interrupted");
        w.CancelPress();
        deferred();
        Require(f.VinylMode, "old double-click dispatched after new gesture");
        w.OpenQueue(); Step(80,true);
        Require(w.Interaction.Phase == InteractionPhase.Drawer && !w.Interaction.SampleHover, "drawer priority");
        w.ToggleLibrary(); Step(90,false);
        Require(w.Interaction.Phase == InteractionPhase.Idle && f.CardAmount == 0, "drawer exit");
        var p = w.PlayerOrigin;
        double dpi = DesktopLayer.Scale;
        Point At(int offset) => new((p.X+85-offset)*dpi,(p.Y+74)*dpi);
        w.BeginWindowDrag(At(0));
        Require(w.Interaction.Phase == InteractionPhase.Grip, "down is not yet dragging");
        w.ApplyDragSample(At(45),true,true);
        Require(w.Interaction.Phase == InteractionPhase.Dragging && w.Interaction.OwnsWindow, "drag ownership");
        w.ApplyDragSample(null,false,false);
        Require(!w.Interaction.OwnsWindow && !w.Frames.Direct, "released window still following");
        var menu = new InteractionState(InteractionPhase.Menu);
        Require(!menu.AcceptsPress && !menu.SampleHover && menu.HoldingCard(true) && !menu.HoldingCard(false),
            "menu must hold only a previously open card");
        diag.Reset();
        var area = new Rect(123456,987654,248,248);
        for (int i=0;i<2048;i++)
        {
            diag.OnFrame(i%2==0?.064:.008);
            diag.Observe(i%2==0?InteractionPhase.Card:InteractionPhase.Idle,i%2==0,area,i+1);
        }
        diag.CaptureInterrupted(); diag.PlaybackFailed(); diag.OutputChanged();
        var export = new StringBuilder();
        diag.AppendTo(export);
        var data = export.ToString();
        Require(data.Length < 1500 && data.Contains("opens=1024 quickReopens=1023") && data.Contains("over50ms=1024")
            && data.Contains("playbackFailures=1 outputChanges=1") && !data.Contains("123456") && !data.Contains("987654"),
            "diagnostic counters or redaction");
        w.ConfigureDiagnostics(false);
        export.Clear(); diag.AppendTo(export);
        Require(export.Length == 0 && w.Frames.MeasureAnimation == null && !w.S.DiagnosticsEnabled,"disabled diagnostic persistence");
        w.ConfigureDiagnostics(true);
        diag.AppendTo(export);
        Require(export.ToString().Contains("animatedFrames=0") && export.ToString().Contains("lastTransitions="+Environment.NewLine),
            "session reset retained data");
        w.ConfigureDiagnostics(false);
        w.SetLayout(PlayerLayout.Full);
        Console.WriteLine("OK interaction priority, captured input, delayed click cancellation, 2048 bounded diagnostic events and opt-out");
    }
    internal static async Task Run(Widget w)
    {
        Interaction(w);
        Require(!w.IsVisible && new WindowInteropHelper(w).Handle == IntPtr.Zero && w.DesktopHandle == IntPtr.Zero,
            "release checks must be detached");
        await Playback(w);
        Recovery(w);
        await Lifecycle();
        Releases();
    }
}

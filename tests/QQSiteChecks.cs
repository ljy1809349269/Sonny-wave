using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SonnyWave;

internal static class QQSiteChecks
{
    static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException(name);
        Console.WriteLine("OK " + name);
    }

    // Opt-in online check, exclusively an isolated visitor profile. It never asks
    // for a login, allows sound, saves a shared link or controls another app.
    public static async Task Run(Widget w)
    {
        var mid = Environment.GetEnvironmentVariable("SONNYWAVE_TEST_QQ");
        Environment.SetEnvironmentVariable("SONNYWAVE_TEST_QQ", null);
        if (mid == null || !MusicServices.QQMid(mid)) throw new InvalidDataException("missing public song MID");
        string folder = Path.GetFullPath(Path.Combine(".check","qq-playback-lab"));
        var page = new QQSite(null, folder, () => false, save => { if (save) throw new InvalidOperationException(); });
        using var transport = new QQWebPlayback(page);
        transport.Level(0, true);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var ct = stop.Token;
        var state = await transport.Start(mid, 0, false, ct);
        Check(state == QQStart.NeedsLogin && !transport.Playing && !transport.SignedIn,
            "official player requires login on guest selection, no false playback");
        await page.Navigate(QQControls.Detail(mid), ct);
        await Task.Delay(800, ct);
        var details = await page.Read("select");
        Check(details.Guest && details.Detail && details.Done, "public detail, official play action");
        QQPageState snapshot = new();
        for (int i=0; i<50; i++)
        {
            await Task.Delay(280, ct);
            snapshot = await page.Read();
            if (snapshot.Player && snapshot.Mid == mid && snapshot.Duration > 0 && snapshot.Login) break;
        }
        Check(snapshot.Player && snapshot.Guest && snapshot.Mid == mid && snapshot.Duration > 0 && !snapshot.Playing && snapshot.Login,
            "requested track, duration and guest prompt match");
        if (snapshot.Trial) Check(snapshot.Blocked, "official membership preview is identified and rejected");
        await page.Read("volume", .27);
        await Task.Delay(220, ct);
        var applied = await page.Read();
        Check(Math.Abs(applied.Volume - .27) < .025, "muted in-page level control");
        page.Reset();
        await page.Navigate(QQControls.Home, ct);
        await Task.Delay(900, ct);
        Check((await page.Read("login")).Done, "official QQ Music sign-in control");
        for (int i=0; i<25; i++)
        {
            await Task.Delay(200, ct);
            if ((await page.Read()).Login) break;
        }
        var modal = await page.Read();
        Check(modal.Login && !modal.Signed && modal.Guest && !w.IsVisible && !page.Visible && w.DesktopHandle == IntPtr.Zero,
            "guest login dialog detected in an invisible app-owned view, no account collected");
        await page.Logout();
        Check(!page.Created, "temporary guest profile released");
    }
}

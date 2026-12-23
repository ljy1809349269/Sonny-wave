using System.Windows.Interop;
using System.Windows.Threading;
using Windows.Media;
using Windows.Foundation;
using Button = Windows.Media.SystemMediaTransportControlsButton;
using Controls = Windows.Media.SystemMediaTransportControls;

namespace SonnyWave;

// The WPF owner HWND survives both hiding to the tray and rebuilding the
// child surface under Explorer. The latter is not a valid SMTC owner.
internal sealed class MediaButtons(nint window, Dispatcher dispatcher, Player player,
    Action cancelPending, Action unavailable) : IDisposable
{
    Controls? controls;
    TypedEventHandler<Controls,SystemMediaTransportControlsButtonPressedEventArgs>? handler;
    string? title, artist;
    bool active, disposed, reported, loading;
    int generation;
    volatile int selection;
    long retryAt;
    Task lastButton = Task.CompletedTask;
    internal bool Active => active;
    internal bool Published => controls != null;
    bool HasQueue => (player.CloudQueue?.Count ?? player.Files.Count) > 1;
    // Windows can replace the containing directory with a known-folder ID.
    internal static bool IsThisPlayer(string source) => !string.IsNullOrEmpty(source) &&
        string.Equals(Path.GetFileName(source),Path.GetFileName(Environment.ProcessPath),StringComparison.OrdinalIgnoreCase);

    // Do not claim system media keys on startup, queue restore or when
    // observing another application. Keep the same session through a pause.
    internal void Refresh()
    {
        if (disposed) return;
        var state = player.Status;
        if (state.Linked || !(state.Playing || active && state.State is TransportState.Paused or TransportState.Loading))
        {
            Release();
            return;
        }
        active = true;
        if (state.Busy && !loading)
        {
            // A slow website acknowledgement for the old track cannot
            // resume or pause a later selection.
            selection++;
            lastButton = Task.CompletedTask;
        }
        loading = state.Busy;
        if (window == 0 || Environment.TickCount64 < retryAt) return;
        try
        {
            if (controls == null)
            {
                var session = SystemMediaTransportControlsInterop.GetForWindow(window);
                controls = session;
                int ticket = ++generation;
                handler = (_,args) =>
                {
                    // WinRT callbacks can arrive on a worker thread. Copy the
                    // value now, then check that this session still owns it.
                    try
                    {
                        int song = selection;
                        var button = args.Button;
                        if (!dispatcher.HasShutdownStarted)
                            dispatcher.InvokeAsync(() =>
                            {
                                if (song == selection || button is Button.Next or Button.Previous) Receive(ticket,button);
                            }, DispatcherPriority.Input);
                    }
                    catch (Exception) { /* Windows may already be closing this session. */ }
                };
                session.ButtonPressed += handler;
                session.IsPlayEnabled = session.IsPauseEnabled = true;
                session.IsStopEnabled = true;
            }
            if (!controls.IsEnabled) controls.IsEnabled = true;
            bool skip = HasQueue;
            if (controls.IsNextEnabled != skip) controls.IsNextEnabled = skip;
            if (controls.IsPreviousEnabled != skip) controls.IsPreviousEnabled = skip;
            if (!state.Busy && (title != player.Title || artist != player.Artist))
            {
                var display = controls.DisplayUpdater;
                display.Type = MediaPlaybackType.Music;
                display.MusicProperties.Title = player.Title;
                display.MusicProperties.Artist = player.Artist;
                display.Update();
                title = player.Title;
                artist = player.Artist;
            }
            var status = state.Busy ? MediaPlaybackStatus.Changing :
                state.Playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            if (controls.PlaybackStatus != status) controls.PlaybackStatus = status;
            reported = false;
            retryAt = 0;
        }
        catch (Exception)
        {
            // Audio playback and directly delivered WM_APPCOMMAND messages
            // must keep working if the optional Windows broker is unavailable.
            Disconnect();
            retryAt = Environment.TickCount64 + (reported ? 60000 : 3000);
            if (!reported) { reported = true; unavailable(); }
        }
    }

    internal void RetryIfNeeded()
    {
        if (active && retryAt != 0 && Environment.TickCount64 >= retryAt) Refresh();
    }

    internal void Reconnect()
    {
        if (!active || disposed) return;
        retryAt = 0;
        Refresh();
    }

    // A foreground device can send WM_APPCOMMAND directly instead of
    // asking Windows to route the key. Leave volume and other apps alone.
    internal bool AppCommand(nint data)
    {
        if (!active || disposed || player.Linked) return false;
        var command = (data.ToInt64() >> 16) & 0xfff;
        if (command == 14) { Receive(generation,null); return true; }
        Button? button = command switch
        {
            11 when HasQueue => Button.Next,
            12 when HasQueue => Button.Previous,
            13 or 47 => Button.Pause,
            46 => Button.Play,
            _ => null
        };
        if (button == null) return false;
        Receive(generation,button.Value);
        return true;
    }

    void Receive(int ticket, Button? button)
    {
        if (!active || disposed || ticket != generation || player.Linked) return;
        // QQ acknowledges play and pause asynchronously. Serialize transport
        // intents, but never make a pause wait behind network track loading.
        if (button is null or Button.Play or Button.Pause or Button.Stop)
            lastButton = Execute(ticket,selection,button,lastButton);
        else if (button is Button.Next or Button.Previous)
            _ = Execute(ticket,selection,button,Task.CompletedTask);
    }

    async Task Execute(int ticket, int track, Button? button, Task previous)
    {
        try
        {
            await previous;
            if (!active || disposed || ticket != generation || track != selection || player.Linked) return;
            // Resolve a toggle after any outstanding web command completes.
            button ??= player.Playing || player.Busy ? Button.Pause : Button.Play;
            if (button is Button.Next or Button.Previous)
            {
                if (!HasQueue) return;
                cancelPending();
                await player.SkipFromDevice(button == Button.Next ? 1 : -1);
                return;
            }
            // Windows supplies explicit play/pause requests. A repeated
            // pause must never start a paused track or open a login dialog.
            if (button == Button.Play)
            {
                if (player.Status.State != TransportState.Paused) return;
            }
            else if (!player.Playing && !player.Busy)
            {
                player.CancelRecovery();
                return;
            }
            cancelPending();
            await player.Toggle();
        }
        catch (Exception) { if (!disposed && ticket == generation) unavailable(); }
    }

    void Disconnect()
    {
        generation++;
        var old = controls;
        var subscription = handler;
        controls = null;
        handler = null;
        title = artist = null;
        lastButton = Task.CompletedTask;
        if (old == null) return;
        try { if (subscription != null) old.ButtonPressed -= subscription; } catch { }
        try { old.PlaybackStatus = MediaPlaybackStatus.Closed; } catch { }
        try { old.IsEnabled = false; } catch { }
        try { old.DisplayUpdater.ClearAll(); old.DisplayUpdater.Update(); } catch { }
    }
    void Release()
    {
        if (!active) return;
        active = false;
        loading = false;
        retryAt = 0;
        Disconnect();
    }
    public void Dispose()
    {
        disposed = true;
        Release();
    }
}

internal sealed partial class Widget
{
    MediaButtons? mediaButtons;
    internal MediaButtons EnableMediaButtons()
    {
        mediaButtons ??= new MediaButtons(new WindowInteropHelper(this).EnsureHandle(), Dispatcher, P,
            CancelRecommendations, () => events.Record(AppEvent.MediaControlsUnavailable));
        mediaButtons.Refresh();
        return mediaButtons;
    }
}

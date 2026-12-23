using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using System.Net.NetworkInformation;
using System.Windows.Threading;

namespace SonnyWave;

// Never touch a WPF or playback object on a Core Audio or power notification thread.
internal sealed class OutputMonitor(Action notify) : IMMNotificationClient, IDisposable
{
    MMDeviceEnumerator? devices;
    internal void Start()
    {
        try
        {
            devices = new MMDeviceEnumerator();
            devices.RegisterEndpointNotificationCallback(this);
        }
        catch { Dispose(); }
    }
    public void OnDeviceStateChanged(string id, DeviceState state) { }
    public void OnDeviceAdded(string id) { }
    public void OnDeviceRemoved(string id) { }
    public void OnPropertyValueChanged(string id, PropertyKey key) { }
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id)
    {
        if (flow == DataFlow.Render && role != Role.Communications) notify();
    }
    public void Dispose()
    {
        try { devices?.UnregisterEndpointNotificationCallback(this); } catch { }
        devices?.Dispose(); devices = null;
    }
}

internal sealed partial class Widget
{
    bool sessionLocked, suspended;
    OutputMonitor? outputChanges;
    readonly DispatcherTimer outputSettle = new() { Interval = TimeSpan.FromMilliseconds(630) };
    void RuntimeStart()
    {
        EnableMediaButtons();
        maintenance.Tick += (_, _) => _ = MaintainCache();
        maintenance.Start();
        outputChanges = new(() => PostToUi(ScheduleOutput));
        outputChanges.Start();
        outputSettle.Tick += (_, _) => { outputSettle.Stop(); RecoverMedia(false); };
        SystemEvents.UserPreferenceChanged += PreferenceChanged;
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
        SystemEvents.PowerModeChanged += Power;
        SystemEvents.SessionSwitch += Session;
        NetworkChange.NetworkAvailabilityChanged += Network;
        events.Record(AppEvent.AppStarted);
    }
    void RuntimeStop()
    {
        maintenance.Stop();
        outputSettle.Stop();
        outputChanges?.Dispose();
        SystemEvents.UserPreferenceChanged -= PreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        SystemEvents.PowerModeChanged -= Power;
        SystemEvents.SessionSwitch -= Session;
        NetworkChange.NetworkAvailabilityChanged -= Network;
        events.Record(AppEvent.AppClosed);
    }
    void PostToUi(Action task)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.InvokeAsync(() => { if (!closed) task(); });
    }
    void ScheduleOutput()
    {
        if (suspended) return;
        outputSettle.Stop();
        outputSettle.Start();
    }
    internal void RecoverMedia(bool wake)
    {
        if (closed || suspended) return;
        if (wake)
        {
            if (!test) events.Record(AppEvent.SessionResumed);
            mediaButtons?.Reconnect();
            hostRecovery.Reset();
            CheckHost();
            CheckAccount(reconnect: true);
        }
        Diagnostics.OutputChanged();
        bool ready = P.RecoverOutput();
        if (!test) events.Record(ready ? AppEvent.OutputChanged : AppEvent.OutputUnavailable);
        if (P.Linked)
        {
            ResetMixer();
            if (wake) connection.Restart(connection.ManualOther);
            nextScan = 0;
            MonitorMedia();
        }
        Wake();
    }
    void Power(object sender, PowerModeChangedEventArgs e) => PostToUi(() =>
    {
        if (e.Mode == PowerModes.Suspend)
        {
            suspended = true;
            ++gestureRevision;
            P.CancelRecovery();
            if (drag != null || F.Down != -1) CancelPress();
            outputSettle.Stop();
            Frames.Stop();
            Save();
        }
        if (e.Mode == PowerModes.Resume)
        {
            suspended = false;
            RecoverMedia(true);
        }
    });
    void Session(object sender, SessionSwitchEventArgs e) => PostToUi(() =>
    {
        if (e.Reason == SessionSwitchReason.SessionLock) {
            sessionLocked = true;
            ++gestureRevision;
            P.CancelRecovery();
            if (drag != null || F.Down != -1) CancelPress();
            Frames.Stop();
        }
        if (e.Reason == SessionSwitchReason.SessionUnlock) { sessionLocked = false; hostRecovery.Reset(); CheckHost(); Wake(); }
    });
    void Network(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (!e.IsAvailable) return;
        PostToUi(() =>
        {
            if (!suspended && !sessionLocked) _ = P.Reconnect();
            CheckAccount(reconnect: true);
            if (S.AutoSync) _ = SyncLists(false);
            if (P.Linked && S.AutoConnect) _ = Scan();
        });
    }
}

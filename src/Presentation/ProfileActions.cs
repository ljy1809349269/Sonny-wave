namespace SonnyWave;

internal sealed partial class Widget
{
    bool restoringSnapshot;

    internal async Task RestoreBackup(BackupArchive.Snapshot snapshot)
    {
        if (restoringSnapshot || closed || libraryReadOnly || settingsStore.ReadOnly || writer == null ||
            backupJob is { IsCompleted: false } || importer != null || Drawer.Busy) throw new InvalidOperationException();
        restoringSnapshot = true;
        F.IsEnabled = false;
        synchronizing?.Cancel();
        refresh?.Cancel();
        try
        {
            ++importRevision;
            var old = await writer.Snapshot();
            var backup = Path.Combine(storage.Root, "Recovery", "before-restore-" + Guid.NewGuid().ToString("N") + ".zip");
            await Backup(backup);
            var prefs = snapshot.Preferences;
            // Local account state, visibility of personal information and unknown
            // extension fields are never replaced by an imported archive.
            prefs.RememberNetEase = S.RememberNetEase;
            prefs.NetEaseSignInRequired = S.NetEaseSignInRequired;
            prefs.RememberQQ = S.RememberQQ;
            prefs.ShowAccountInfo = S.ShowAccountInfo;
            prefs.DiagnosticsEnabled = S.DiagnosticsEnabled;
            prefs.Additional = S.Additional;
            prefs.Guided = true;
            var incoming = snapshot.Library;
            var commit = await writer.Edit(library => library.Publish(incoming.Copy()));
            if (!settingsStore.Save(prefs))
            {
                await writer.Edit(library => library.Publish(old));
                throw new IOException("无法保存设置，已撤回音乐库变更");
            }
            published = commit.Sequence;
            Drawer.Library.Publish(commit.Snapshot);
            Drawer.Covers.Clear(); listPositions.Clear(); firstCover = -1;
            Drawer.Select();
            heartTitles?.Cancel();
            P.Access.Hearts.ResetTitles();
            if (P.Access.Hearts.Connected) PublishHearts();
            P.PauseOnReturn = false;
            P.Independent(false);
            P.ClearQueue();
            lastQueue = null; lastDeferred = null; lastSelection = lastQueueVersion = -1;
            lastSong = null;
            ApplyPreferences(prefs);
            if (!RestoreSelection() && P.Files.Count > 0) await P.Open(P.Index, false, S.Time);
            if (prefs.Linked) SelectMode(true, true);
            if (P.Access.SignedIn) _ = RefreshAccount(incremental: true, quiet: true);
        }
        finally
        {
            F.IsEnabled = true;
            restoringSnapshot = false;
            Wake();
        }
    }

    internal void ResetPreferences()
    {
        if (libraryReadOnly || settingsStore.ReadOnly || restoringSnapshot) return;
        CaptureSettings();
        var defaults = new Settings
        {
            Files = S.Files, Index = S.Index, Time = S.Time, CloudSong = S.CloudSong, QueueIndex = S.QueueIndex,
            QueueTime = S.QueueTime, QueueCleared = S.QueueCleared, RememberNetEase = S.RememberNetEase,
            NetEaseSignInRequired = S.NetEaseSignInRequired, RememberQQ = S.RememberQQ,
            Guided = true, Additional = S.Additional
        };
        // Never unmute a currently muted track or make it louder during a reset.
        if (P.Playing || P.Muted) { defaults.Muted = P.Muted; defaults.Volume = Min(S.Volume, defaults.Volume); }
        P.PauseOnReturn = false;
        if (P.Linked) SelectMode(false);
        ApplyPreferences(defaults);
        Home(); Save();
    }

    void ApplyPreferences(Settings settings)
    {
        bool embed = settings.Desktop;
        bool oldDesktop = S.Desktop;
        S = settings;
        ConfigureDiagnostics(S.DiagnosticsEnabled);
        S.Desktop = oldDesktop;
        options = new SettingsViewModel(S, P);
        options.Restore();
        P.PauseOnReturn = S.PauseLinkedOnReturn;
        F.Dark = S.FollowSystem ? WindowsTheme.Dark : S.Dark;
        F.Cd = S.Cd; F.TintFromArt = S.TintFromArt;
        F.UpdateColor(); F.OpacityPreference = S.GlassOpacity;
        Drawer.Positions = S.ScrollPositions;
        if (Drawer.Open) { Drawer.Open = false; Drawer.Settle(); CollapseSize(); }
        ResizeLayout(S.Layout);
        SetDesktop(embed);
        Topmost = !S.Desktop && S.Pinned;
        Zoom(S.Zoom);
        RestoreScreen();
        if (!S.AutoSync) synchronizing?.Cancel();
        autoUpdate.IsEnabled = S.AutoSync && !test;
        F.VolumeLevel = CurrentLevel;
        Sync();
    }
}

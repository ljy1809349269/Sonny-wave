using System.Windows.Controls;
using System.Windows.Input;
using System.Threading;
namespace SonnyWave;

internal sealed partial class Widget
{
    Window? accountWindow;
    CancellationTokenSource? refresh;
    string accountMessage = "";
    Action? accountUpdate;
    MusicAccount? webAccount;
    CancellationTokenSource? loginAttempt;
    bool ending;
    sealed record PendingSong(Song[] Songs, int Index, MixList? Source, int Revision, SongQueue? Queue, Song? Active,
        long Command, bool Resume = false);
    PendingSong? pendingNetEase;
    void RequestNetEaseSong(IReadOnlyList<Song> tracks, int index)
    {
        if (test || closed) return;
        var source = Drawer.List ?? Drawer.Library.Lists.Find(x => ReferenceEquals(x.Songs, tracks));
        pendingNetEase = new(tracks.ToArray(), index, source, ++importRevision, P.Queue, P.CurrentCloud, P.CommandVersion);
        ShowAccount();
    }
    async Task RequestCurrentSong()
    {
        if (closed || ending || P.Linked) return;
        var saved = P.WaitingForRights ? P.Deferred : null;
        var songs = saved?.Songs ?? P.Queue?.Original;
        if (songs == null) return;
        int index = saved?.Index ?? P.Queue!.SourceIndex;
        var request = pendingNetEase = new(songs.ToArray(), index, null, ++importRevision, P.Queue, P.CurrentCloud,
            P.CommandVersion, Resume: true);
        if (!P.Access.SignedIn) { ShowAccount(); return; }
        await RefreshAccount();
        if (pendingNetEase == request) await ResumeRequestedSong();
    }
    async Task ResumeRequestedSong()
    {
        var request = pendingNetEase;
        pendingNetEase = null;
        if (closed || request == null || request.Revision != importRevision ||
            request.Command != P.CommandVersion || !P.Access.SignedIn) return;
        if (!request.Resume && (request.Queue != P.Queue || request.Active != P.CurrentCloud)) return;
        if (!P.CanPlay(request.Songs[request.Index]))
        {
            Hint("当前网易云账号暂时不能播放这首歌", 5);
            return;
        }
        if (request.Resume)
        {
            // Reconciliation can have replaced a deferred queue after sign-in.
            // Never start another occurrence, another mode or a newer selection.
            if (P.Linked || P.Busy || P.Playing || P.Queue?.SourceIndex != request.Index ||
                P.CurrentCloud != request.Songs[request.Index]) return;
            await P.Toggle();
        }
        else await PlaySelection(request.Songs, request.Index, request.Source);
    }
    bool checkMemberAudio;
    int failedRestores;
    internal string AccountSummary => !P.Access.SignedIn ? "尚未登录" :
        S.ShowAccountInfo && P.Access.Session?.Nickname is { Length: > 0 } alias
            ? alias + "  ·  " + P.Access.Caption : P.Access.Caption;
    internal string AccountDetail => P.Access.SignedIn ? accountMessage :
        S.RememberNetEase && S.NetEaseSignInRequired ? "已保留「记住登录」的选择，请扫码登录网易云音乐。" :
        failedRestores > 0 && S.RememberNetEase ? "暂时无法确认上次登录。已保留登录偏好，可重新核对。" :
        "通过网易云官网验证，授权以每首歌的实际返回为准。";
    internal Action? AccountUI;
    readonly System.Windows.Threading.DispatcherTimer accountCheck = new() { Interval = TimeSpan.FromMinutes(10) };
    void UpdateAccountUI()
    {
        accountUpdate?.Invoke();
        AccountUI?.Invoke();
    }
    void CheckAccount(bool reconnect = false)
    {
        if (closed || ending || test || refresh != null || !NetworkRecovery.Online) return;
        if (P.Access.SignedIn) _ = RefreshAccount(incremental: true, quiet: true);
        else if (accountWindow == null && S.CanRestoreNetEase && !settingsStore.ReadOnly)
        {
            if (reconnect) failedRestores = 0;
            ShowAccount(true);
        }
    }
    async Task VerifyOne(Song? sample, MusicAccount account, CancellationToken ct)
    {
        if (sample == null) return;
        try
        {
            var audio = await MusicSources.Shared.NetEase.Audio(sample, ct, account);
            if (audio == null) return;
            bool decoded = await Task.Run(() =>
            {
                using var stream = new MemoryStream(audio, false);
                using var reader = new NAudio.Wave.Mp3FileReader(stream);
                var buffer = new byte[16384];
                return reader.TotalTime.TotalSeconds > 30 && reader.Read(buffer, 0, buffer.Length) > 0;
            }, ct);
            if (decoded && !ct.IsCancellationRequested && P.Access.Session == account)
                accountMessage += "\n已静音验证 1 首新增歌曲的音频解码";
        }
        catch {/* A failed sample must not discard rights for other songs. */}
    }
    void SessionChanged()
    {
        RecommendationAccountChanged();
        PublishHearts();
        if (P.Access.Hearts.Due) _ = RefreshHearts();
        Drawer.Revision++; Drawer.Refilter();
        P.ClearPreparation();
        P.ReconcileQueue();
        if (Drawer.IsQueue) RefreshQueue();
        failedRestores = 0;
        accountCheck.Interval = TimeSpan.FromMinutes(10);
        accountCheck.IsEnabled = !test && !closed && P.Access.SignedIn;
        UpdateAccountUI();
        Wake();
    }
    async Task RefreshAccount(bool justVerified = false, bool incremental = false, bool quiet = false)
    {
        if (P.Access.Session is not MusicAccount session || closed) return;
        refresh?.Cancel();
        using var job = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        refresh = job;
        job.CancelAfter(TimeSpan.FromMinutes(3));
        if (!quiet) accountMessage = "正在向网易云核对歌曲权限…";
        UpdateAccountUI();
        try
        {
            var progress = new Progress<(int, int)>(p =>
            {
                if (!quiet && refresh == job && !closed && !accountMessage.StartsWith("已核对"))
                {
                    accountMessage = $"正在核对歌曲权限   {p.Item1:N0} / {p.Item2:N0}";
                    UpdateAccountUI();
                }
            });
            var update = await P.Access.Refresh(MusicSources.Shared.NetEase, Drawer.Library, justVerified, progress, job.Token, incremental);
            if (closed || refresh != job || job.IsCancellationRequested) return;
            if (update.Expired) { _ = SignOut("登录已失效，请重新扫码", expired: true); return; }
            accountMessage = update.Count == 0 ? "登录成功，可前往音乐库导入网易云歌单" :
                $"已核对 {update.Count:N0} 首  ·  新增可播 {update.Extra:N0} 首";
            SessionChanged();
            if (!quiet) Hint(accountMessage, 4);
            if (checkMemberAudio && update.Extra > 0) { checkMemberAudio = false; await VerifyOne(update.Sample, session, job.Token); }
        }
        catch
        {
            if (refresh == job && !closed)
            {
                events.Record(AppEvent.AccountRefreshFailed);
                accountMessage = "权限核对未完成，请稍后刷新";
            }
        }
        finally
        {
            if (refresh == job) { refresh = null; UpdateAccountUI(); }
        }
    }
    async Task SignOut(string message = "已清除本机网易云登录", bool expired = false)
    {
        if (ending) return;
        ending = true;
        P.CancelRecovery();
        pendingNetEase = null;
        refresh?.Cancel(); refresh = null;
        loginAttempt?.Cancel();
        var old = P.Access.Set(null) ?? webAccount;
        webAccount = null;
        S.EndNetEaseSession(expired);
        Save();
        SessionChanged();
        try { if (expired) old?.Dispose(); else if (old != null) await old.Logout(); }
        catch { message = "登录已停用，网站数据清除失败"; }
        accountWindow?.Close(); ending = false;
        Hint(message, 4);
    }
    internal void ShowAccount(bool restore = false)
    {
        if (closed || ending) return;
        if (restore && (test || accountWindow != null || !S.CanRestoreNetEase || settingsStore.ReadOnly ||
            P.Access.SignedIn || !NetworkRecovery.Online)) return;
        if (accountWindow != null) { accountWindow.Show(); accountWindow.Activate(); return; }
        accountCheck.Stop();
        if (!restore) failedRestores = 0;
        var toolbar = new AccountToolbar(MusicServices.Net, F.Dark, S.RememberNetEase);
        var root = new DockPanel { Background = toolbar.Background };
        DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
        var box = new Window
        {
            Title = "Sonny wave · 网易云音乐",
            Owner = this,
            Content = root,
            ShowActivated = !restore,
            ShowInTaskbar = false,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 14
        };
        AccountToolbar.Position(box, test ? SystemParameters.WorkArea : ToolsArea, new(1020, 775), new(430, 310));
        if (test)
        {
            box.WindowStartupLocation = WindowStartupLocation.Manual; box.Left = -29000; box.Top = -29000;
            box.ShowActivated = false;
        }
        accountWindow = box;
        var status = toolbar.Status;
        var remember = toolbar.Remember;
        var panel = new Grid(); root.Children.Add(panel);
        bool compact = false;
        string reviewMessage = "";
        bool probing = false;
        var retry = new SemaphoreSlim(0, 1);
        remember.ToolTip = "请在扫码前选择，切换会重新打开官网";
        string phase = "正在连接网易云官网…";
        void Update()
        {
            if (accountWindow != box) return;
            bool signed = P.Access.SignedIn;
            if (signed && reviewingHeartPage)
            {
                status.Text = reviewMessage;
                toolbar.ShowHeartReview(!ending);
                return;
            }
            status.Text = signed ? AccountSummary + "   ·   " + accountMessage : phase;
            toolbar.ShowState(signed, signed ? "刷新权限" : probing ? "核对登录" : "重新加载", !ending && refresh == null);
            if (signed && !compact)
            {
                compact = true;
                panel.Visibility = Visibility.Collapsed;
                if (test) { box.MinHeight = 132; box.Height = 180; }
                else
                {
                    var area = ToolsArea;
                    AccountToolbar.Position(box, area, new(690, 180), new(430, 160));
                    box.MaxHeight = Max(box.MinHeight, area.Height - 24);
                    box.SizeToContent = SizeToContent.Height;
                }
            }
        }
        accountUpdate = Update;
        // An explicit review shows the same signed-in site inside this app.
        // Navigating here never presses a favorite or confirmation control.
        ReviewHeartPage = async (song, liked) =>
        {
            if (closed || ending || webAccount is not { Ready:true, Verified:true } current ||
                current != P.Access.Session || !P.Access.Hearts.For(song) || P.Access.Hearts.Writing) return;
            if (reviewingHeartPage) { box.Activate(); return; }
            var list = current.ReviewList;
            bool exactList = liked && NetEaseProvider.ValidId(list);
            reviewingHeartPage = true;
            string title = song.Title.Length > 42 ? song.Title[..42] + "…" : song.Title;
            reviewMessage = liked ? $"《{title}》 · 请在「我喜欢的音乐」中核对这首歌。" :
                $"《{title}》 · 可在下方点「收藏」并选「我喜欢的音乐」。";
            toolbar.ResetConfirmation();
            box.SizeToContent = SizeToContent.Manual;
            box.MaxHeight = double.PositiveInfinity;
            panel.Visibility = Visibility.Visible;
            AccountToolbar.Position(box, ToolsArea, new(1080, 800), new(430, 310));
            Update();
            box.Show(); box.Activate();
            try
            {
                if (!MusicAccount.Trusted(current.Browser.CoreWebView2.Source)) throw new InvalidOperationException();
                var route = liked ? exactList ? "/my/m/music/playlist?id=" + list : "/my/" : "/song?id=" + song.Id;
                if (await current.Browser.ExecuteScriptAsync(MusicAccount.HeartReviewCommand(route)) != "true")
                    throw new InvalidOperationException();
            }
            catch
            {
                if (reviewingHeartPage && current == P.Access.Session)
                {
                    reviewMessage = "官网暂时无法打开。可用网易云手机端核对，再返回刷新。";
                    Update();
                }
            }
        };
        void EndRestore(LoginVerdict verdict)
        {
            if (closed || ending || accountWindow != box || box.IsVisible || P.Access.SignedIn) return;
            box.Close();
            if (verdict == LoginVerdict.Expired)
            {
                failedRestores = 0;
                S.EndNetEaseSession(expired: true);
                Save();
                Hint("网易云登录已失效，请重新扫码", 5);
            }
            else if (S.CanRestoreNetEase)
            {
                if (!test) events.Record(AppEvent.AccountRefreshFailed);
                if (LoginProbe.RetryDelay(++failedRestores) is { } delay && !test)
                {
                    accountCheck.Interval = delay;
                    accountCheck.Start();
                }
            }
            UpdateAccountUI();
        }
        async Task Load(bool silent)
        {
            probing = false;
            if (P.Access.SignedIn || closed || ending) return;
            loginAttempt?.Cancel();
            using var job = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            loginAttempt = job;
            var ct = job.Token;
            panel.Children.Clear(); webAccount?.Dispose();
            var account = new MusicAccount(webFolder: storage.Web);
            webAccount = account; panel.Children.Add(account.Browser);
            bool persist = remember.IsChecked == true;
            phase = "正在连接 https://music.163.com …"; Update();
            try
            {
                await account.Navigate(persist, ct);
                if (job != loginAttempt) return;
                probing = true;
                var probe = new LoginProbe();
                bool opened = false;
                int tick = 0;
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        if (await account.Verify(ct))
                        {
                            if (ct.IsCancellationRequested || webAccount != account) return;
                            S.SetNetEasePreference(persist, verified: true);
                            P.Access.Set(account);
                            Save();
                            accountMessage = "网站登录已确认";
                            SessionChanged();
                            if (!silent) Hint(P.Access.Caption + " · 正在核对歌曲", 3);
                            if (box.IsVisible) box.Hide();
                            // Do not make a requested daily list wait for thousands
                            // of existing playlist tracks to be checked first.
                            var resume = ContinueRecommendations();
                            await RefreshAccount(true, quiet: silent);
                            await resume;
                            await ResumeRequestedSong();
                            return;
                        }
                        ct.ThrowIfCancellationRequested();
                        if (silent && !box.IsVisible)
                        {
                            var verdict = probe.Observe(confirmedGuest: true);
                            if (verdict != LoginVerdict.Pending) { EndRestore(verdict); return; }
                        }
                        else
                        {
                            if (!opened) opened = await account.OpenLogin();
                            ct.ThrowIfCancellationRequested();
                            var prompt = await account.Prompt();
                            ct.ThrowIfCancellationRequested();
                            probe.Observe(confirmedGuest: true);
                            phase = prompt;
                            Update();
                        }
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested)
                    {
                        if (job != loginAttempt) return;
                        var verdict = probe.Observe(confirmedGuest: false);
                        phase = probe.Failures == 1 ? "正在重新连接网易云官网…" :
                            "官网核对暂未完成（" + e.GetType().Name + "），可点击「核对登录」重试";
                        Update();
                        if (silent && !box.IsVisible && verdict == LoginVerdict.RetryLater) { EndRestore(verdict); return; }
                    }
                    ct.ThrowIfCancellationRequested();
                    bool manual = await retry.WaitAsync(probe.Failures > 2 ? 8000 : tick++ < 8 ? 1200 : 2500, ct);
                    if (manual) tick = 0;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception e)
            {
                if (webAccount == account && !ct.IsCancellationRequested)
                {
                    if (silent && !box.IsVisible) { EndRestore(LoginVerdict.RetryLater); return; }
                    phase = "官网加载失败 · " + (e is System.Net.Http.HttpRequestException ? e.Message : e.GetType().Name);
                    Update();
                }
            }
            finally { if (loginAttempt == job) { loginAttempt = null; probing = false; Update(); } }
        }
        toolbar.ReloadRequested += () => { if (reviewingHeartPage) box.Close(); else if (P.Access.SignedIn) _ = RefreshAccount(); else if (probing) { phase = "正在核对官网登录状态…"; Update(); if (retry.CurrentCount == 0) retry.Release(); } else _ = Load(false); };
        toolbar.ConfirmedSignOut += () => _ = SignOut();
        box.Deactivated += (_, _) => toolbar.ResetConfirmation();
        toolbar.RememberChanged += () =>
        {
            bool selected = remember.IsChecked == true;
            if (S.RememberNetEase != selected)
            {
                S.SetNetEasePreference(selected, verified: false);
                failedRestores = 0;
                Save();
                UpdateAccountUI();
            }
            _ = Load(false);
        };
        box.Closing += (_, args) =>
        {
            toolbar.ResetConfirmation();
            if (!closed && !ending && P.Access.SignedIn)
            {
                args.Cancel = true;
                box.Hide();
                if (reviewingHeartPage)
                {
                    reviewingHeartPage = false;
                    compact = false;
                    Update();
                    _ = ManualHeartRefresh();
                }
                return;
            }
            loginAttempt?.Cancel(); loginAttempt = null;
        };
        box.Closed += (_, _) =>
        {
            reviewingHeartPage = false; ReviewHeartPage = null;
            accountWindow = null; accountUpdate = null;
            if (!closed && afterLogin != null)
            {
                CancelRecommendations();
                Drawer.Status = ""; Wake();
            }
            pendingNetEase = null;
            webAccount?.Dispose(); webAccount = null;
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (toolbar.Confirming) toolbar.ResetConfirmation(); else box.Close();
            e.Handled = true;
        };
        Update();
        void OnInitialLoad(object sender, RoutedEventArgs e)
        {
            box.Loaded -= OnInitialLoad;
            if (restore)
            {
                box.Hide();
                AccountToolbar.Position(box, ToolsArea, new(1020, 775), new(430, 310));
                box.Opacity = 1;
            }
            _ = Load(restore);
        }
        box.Loaded += OnInitialLoad;
        if (restore)
        {
            box.WindowStartupLocation = WindowStartupLocation.Manual;
            box.Left = -32000; box.Top = -32000;
            box.Opacity = 0;
        }
        box.Show(); if (!restore && !test) box.Activate();
    }
}

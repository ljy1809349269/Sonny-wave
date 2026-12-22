namespace SonnyWave;

internal sealed partial class Widget
{
    readonly QQSite? qqSite;
    QQWebPlayback? qqPlayer;
    string qqMessage = "";
    bool qqSigningOut;

    internal void ConfigureQQ(IQQSite site)
    {
        qqPlayer = new QQWebPlayback(site);
        qqPlayer.AccountChanged = () =>
        {
            qqMessage = "";
            if (!closed) AccountUI?.Invoke();
        };
        P.UseQQ(qqPlayer);
    }

    async Task SignInQQ()
    {
        if (closed || qqPlayer == null || qqSigningOut) return;
        if (qqPlayer.SigningIn) { qqSite?.ActivateLogin(); return; }
        if (P.PlayingQQ) { qqMessage = "正在核对当前歌曲，请稍候"; AccountUI?.Invoke(); return; }
        try
        {
            qqMessage = "";
            if (await qqPlayer.SignIn()) Hint("QQ 音乐已登录");
        }
        catch (Exception)
        {
            qqMessage = "暂时无法连接 QQ 音乐，请重新登录";
        }
        finally { if (!closed) AccountUI?.Invoke(); }
    }

    async Task SignOutQQ()
    {
        if (closed || qqPlayer == null || qqSigningOut) return;
        qqSigningOut = true;
        P.PauseForQQLogout();
        try { await qqPlayer.SignOut(); qqMessage = "已退出 QQ 音乐"; }
        catch
        {
            qqMessage = "未能清除 QQ 音乐登录，请稍后重试";
            throw;
        }
        finally { qqSigningOut = false; if (!closed) AccountUI?.Invoke(); }
    }
}

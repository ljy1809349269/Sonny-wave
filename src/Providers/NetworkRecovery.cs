using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading;

namespace SonnyWave;

internal static class NetworkRecovery
{
    internal static bool Online
    {
        get { try { return NetworkInterface.GetIsNetworkAvailable(); } catch { return true; } }
    }

    // Wait for a restored route within the caller's original deadline. User cancellation,
    // changing tracks and mode changes all cancel the wait and its event subscription.
    internal static async Task Connected(CancellationToken ct)
    {
        if (Online) return;
        var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChange(object? sender, NetworkAvailabilityEventArgs e) { if (e.IsAvailable) restored.TrySetResult(); }
        NetworkChange.NetworkAvailabilityChanged += OnChange;
        try { if (!Online) await restored.Task.WaitAsync(ct).ConfigureAwait(false); }
        finally { NetworkChange.NetworkAvailabilityChanged -= OnChange; }
    }

    internal static bool Transient(Exception error) => error is HttpRequestException
        { StatusCode: null or HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout } or TimeoutException or EndOfStreamException;

    // Refresh a media URL once only after the CDN rejects a stale link. The platform has
    // to grant full playback again. Denied and preview-only results are never retried.
    internal static async Task<byte[]?> Download(Func<Task<Uri?>> grant,
        Func<Uri, Task<byte[]>> read, CancellationToken ct, Uri? prepared = null)
    {
        for (int pass = 0; ; pass++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await Connected(ct).ConfigureAwait(false);
                var address = pass == 0 && prepared != null ? prepared : await grant().ConfigureAwait(false);
                if (address == null) return null;
                ct.ThrowIfCancellationRequested();
                try { return await read(address).ConfigureAwait(false); }
                catch (HttpRequestException e) when (pass == 0 && e.StatusCode is HttpStatusCode.Forbidden
                    or HttpStatusCode.Gone or HttpStatusCode.NotFound or HttpStatusCode.Unauthorized) { }
            }
            catch (Exception e) when (pass == 0 && !ct.IsCancellationRequested && Transient(e))
            {
                await Task.Delay(400, ct).ConfigureAwait(false);
            }
        }
    }

    // Never retry an explicit refusal, a rate limit, bad audio or a device error.
    internal static bool CanResume(Exception error) => error is HttpRequestException
        { StatusCode: null or HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout }
        or TimeoutException || error is OperationCanceledException && !Online;

    internal static string Describe(Exception error) => error switch
    {
        OperationCanceledException or TimeoutException => Online ? "缓冲超时 · 点击播放重试" : "网络已断开 · 联网后重试",
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "平台请求过于频繁 · 请稍后重试",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } => "播放授权无效 · 请核对登录",
        HttpRequestException => Online ? "网络连接失败 · 点击播放重试" : "网络已断开 · 联网后重试",
        InvalidDataException or EndOfStreamException => "音频不完整或格式不支持",
        FileNotFoundException or DirectoryNotFoundException => "本地文件已移动 · 请重新匹配",
        NAudio.MmException => "音频设备不可用 · 请检查输出",
        _ => "无法播放 · 请检查文件或音频设备"
    };
}

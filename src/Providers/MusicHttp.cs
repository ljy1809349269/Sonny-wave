using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace SonnyWave;

internal static class MusicHttp
{
    internal static readonly HttpClient Client = CreateClient(true), Direct = CreateClient(false);
    static HttpClient CreateClient(bool proxy) => new(new HttpClientHandler
    {
        UseProxy = proxy,
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All
    })
    { MaxResponseContentBufferSize = 32 * 1024 * 1024 };
    internal static HttpRequestMessage Get(Uri uri, string service)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Referrer = new Uri(service == MusicServices.Net ? "https://music.163.com/" : "https://y.qq.com/");
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return request;
    }
    internal static bool LoopbackProxy(string service)
    {
        var target = new Uri(service == MusicServices.Net ? "https://music.163.com/" : "https://c.y.qq.com/");
        return HttpClient.DefaultProxy.GetProxy(target)?.IsLoopback == true;
    }

    internal static async Task<T> Public<T>(string service, Func<HttpClient, Task<T>> request)
    {
        try { return await request(Client).ConfigureAwait(false); }
        catch (HttpRequestException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused }
            && LoopbackProxy(service))
        {
            return await request(Direct).ConfigureAwait(false);
        }
    }
}

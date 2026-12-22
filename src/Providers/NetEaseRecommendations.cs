using System.Net.Http;
using System.Text.Json;
using System.Threading;

namespace SonnyWave;

// These calls use the same signed-in, same-origin browser session as playback.
// The daily endpoint can also return a generic list to anonymous clients.
// Check the account first, and never publish an anonymous or superseded result.
internal sealed partial class NetEaseProvider
{
    internal const string DailyPath = "/api/v3/discovery/recommend/songs";
    internal const string PicksPath = "/api/discovery/recommend/resource";
    internal static bool RecommendationPath(string path) => path is DailyPath or PicksPath;

    async Task<JsonDocument> Recommendations(MusicAccount account, string path, CancellationToken ct)
    {
        if (!RecommendationPath(path) || !account.Verified || account.Disposed || account.ProfileKey.Length == 0)
            throw new UnauthorizedAccessException();
        string profile = account.ProfileKey;
        if (!await account.Verify(ct) || account.ProfileKey != profile) throw new UnauthorizedAccessException();
        var uri = new Uri("https://music.163.com" + path + "?timestamp=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var bytes = await account.Send(c => scheduler.ReadJson(c, uri, Net, RequestType.AccountCheck, ct));
        ct.ThrowIfCancellationRequested();
        if (!account.Verified || account.Disposed || account.ProfileKey != profile) throw new UnauthorizedAccessException();
        if (bytes.Length > 4 * 1024 * 1024) throw new InvalidDataException("推荐数据过大，请稍后刷新");
        var doc = JsonDocument.Parse(bytes);
        string code = doc.RootElement.Str("code");
        if (code == "200") return doc;
        doc.Dispose();
        if (code is "301" or "401") throw new UnauthorizedAccessException();
        throw new InvalidDataException("网易云暂时无法提供推荐，请重试");
    }

    internal static MixList ParseDaily(JsonElement root, DateOnly day)
    {
        var songs = root.Field("data").Rows("dailySongs").Take(200)
            .Where(x => ValidId(x.Str("id")) && x.Str("name").Length > 0)
            .Select(x => ReadSong(x, true)).ToList();
        if (songs.Count == 0) throw new InvalidDataException("今天还没有推荐歌曲，稍后重试");
        return new(Net, "daily:" + day.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture),
            "每日推荐", songs.Count, songs, Cover: songs[0].Art);
    }

    internal static List<MixList> ParsePicks(JsonElement root)
    {
        var lists = new List<MixList>();
        var ids = new HashSet<string>();
        foreach (var item in root.Rows("recommend").Take(100))
        {
            string id = item.Str("id"), name = item.Str("name");
            if (!ValidId(id) || name == "" || !ids.Add(id)) continue;
            int.TryParse(item.Str("trackCount"), out var count);
            var cover = item.Str("picUrl");
            if (cover.Length == 0) cover = item.Str("coverImgUrl");
            lists.Add(new(Net, id, name, Max(0, count), [], Cover: cover));
        }
        if (lists.Count == 0) throw new InvalidDataException("暂无推荐歌单，稍后重试");
        return lists;
    }

    internal async Task<MixList> Daily(MusicAccount account, DateOnly day, CancellationToken ct)
    {
        using var data = await Recommendations(account, DailyPath, ct);
        return ParseDaily(data.RootElement, day);
    }

    internal async Task<List<MixList>> Picks(MusicAccount account, CancellationToken ct)
    {
        using var data = await Recommendations(account, PicksPath, ct);
        return ParsePicks(data.RootElement);
    }
}

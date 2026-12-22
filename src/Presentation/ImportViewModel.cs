using System.Threading;

namespace SonnyWave;

internal sealed class ImportViewModel(Func<string, CancellationToken, IProgress<ImportProgress>?, Task<ImportReview>> review)
{
    readonly Dictionary<string, ImportReview> completed = new();
    internal IReadOnlyList<ImportLink> Links { get; private set; } = [];
    internal int Valid => Links.Count(x => x.Error == null);
    int Albums => Links.Count(x => x.Id?.StartsWith(MusicServices.AlbumPrefix, StringComparison.Ordinal) == true);
    bool HasShortLinks => Links.Any(x => x.Error == null && x.Id == null);
    internal string PreviewCaption => HasShortLinks || Albums > 0 && Albums < Valid ? "预览链接" : Albums > 0 ? "预览专辑" : "预览歌单";
    internal bool CanRetry => Links.Any(x => x.Error == null && !completed.ContainsKey(x.Url));

    internal string Inspect(string text)
    {
        completed.Clear();
        Links = [];
        if (string.IsNullOrWhiteSpace(text)) return "可一次粘贴多个歌单或专辑链接";
        try { Links = PlaylistLinks.Inspect(text); }
        catch (InvalidDataException e) { return e.Message; }
        if (Valid == 0) return Links[0].Error!;
        string platforms = string.Join("  /  ", Links.Where(x => x.Error == null).Select(x => x.Service).Distinct());
        string type = HasShortLinks ? "个分享链接，预览后确认类型" : Albums == Valid ? "张专辑" : Albums > 0 ? "项" : "个歌单";
        return $"{platforms}   ·   {Valid} {type}" + (Links.Count > Valid ? $"   ·   {Links.Count - Valid} 个无效链接" : "");
    }

    internal async Task<ImportReview> Read(ImportLink link, CancellationToken ct, IProgress<ImportProgress>? progress)
    {
        ct.ThrowIfCancellationRequested();
        if (completed.TryGetValue(link.Url, out var row)) return row;
        row = await review(link.Url, ct, progress);
        ct.ThrowIfCancellationRequested();
        if (!row.Partial) completed[link.Url] = row;
        return row;
    }
}

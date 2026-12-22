using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Windows.Globalization.Collation;

namespace SonnyWave;

// The OS provides the Simplified Chinese phonetic index, including uncommon characters.
// Cache the index per song, never the search input. Old playlists can be collected.
internal sealed class TrackSearch
{
    sealed record Terms(string[] Keys);
    readonly ConditionalWeakTable<Song, Terms> terms = new();
    readonly Dictionary<char, char> initials = [];
    readonly Lazy<CharacterGroupings?> groups = new(CreateIndex);
    readonly Lazy<CompareInfo> collation = new(() => CultureInfo.GetCultureInfo("zh-CN").CompareInfo);
    const string Starts = "阿芭擦搭蛾发噶哈击喀垃妈拿哦啪期然撒塌挖昔压匝";
    static readonly Encoding chinese = CodePagesEncodingProvider.Instance.GetEncoding(936)!;
    // GB2312 level-one cells are grouped alphabetically by pronunciation.
    static readonly int[] first = [1601, 1637, 1833, 2078, 2274, 2302, 2433, 2594, 2787, 3106, 3212,
        3472, 3635, 3722, 3730, 3858, 4027, 4086, 4390, 4558, 4684, 4925, 5249];
    const string Names = "ABCDEFGHJKLMNOPQRSTWXYZ";

    static CharacterGroupings? CreateIndex()
    {
        try
        {
            var index = new CharacterGroupings("zh-CN");
            if (index.Lookup("周")?.ToUpperInvariant() == "Z") return index;
        }
        catch { }
        return null;
    }
    char Initial(char c)
    {
        if (initials.TryGetValue(c, out char found)) return found;
        Span<byte> gb = stackalloc byte[2];
        if (chinese.TryGetBytes([c], gb, out int count) && count == 2 && gb[1] >= 161)
        {
            int cell = (gb[0] - 160) * 100 + gb[1] - 160;
            if (cell is >= 1601 and <= 5589)
                for (int i = first.Length - 1; i >= 0; i--)
                    if (cell >= first[i]) return initials[c] = Names[i];
        }
        var key = groups.Value?.Lookup(c.ToString());
        if (key is { Length: 1 } && char.IsAsciiLetter(key[0])) return initials[c] = char.ToUpperInvariant(key[0]);
        // Fallback for systems without the optional Chinese language index.
        for (int i = Starts.Length - 1; i >= 0; i--)
            if (collation.Value.Compare(c.ToString(), Starts[i].ToString()) >= 0) return initials[c] = Names[i];
        return initials[c] = 'A';
    }

    string Key(string value)
    {
        var buffer = new StringBuilder();
        foreach (var c in value)
        {
            if (c is >= '\u3400' and <= '\u9fff') buffer.Append(Initial(c));
            else if (char.IsAsciiLetterOrDigit(c)) buffer.Append(char.ToUpperInvariant(c));
        }
        return buffer.ToString();
    }

    IEnumerable<string> Variants(string value)
    {
        yield return Key(value);
        if (value.Contains('乐') || value.Contains('重') || value.Contains('长') || value.Contains('行'))
        {
            yield return Key(value.Replace("音乐", "音Y").Replace("乐队", "Y队").Replace("乐团", "Y团")
                .Replace("重庆", "C庆").Replace("长大", "Z大").Replace("行走", "X走").Replace("银行", "银H"));
        }
    }
    internal bool Matches(Song song, string value)
    {
        if (value.Length == 0 || song.Title.Contains(value, StringComparison.OrdinalIgnoreCase) ||
            song.Artist.Contains(value, StringComparison.OrdinalIgnoreCase) || song.Album.Contains(value, StringComparison.OrdinalIgnoreCase)) return true;
        if (!value.All(char.IsAsciiLetterOrDigit)) return false;
        return terms.GetValue(song, item => new Terms(Variants(item.Title).Concat(Variants(item.Artist))
            .Concat(Variants(item.Album)).ToArray())).Keys.Any(k => k.Contains(value, StringComparison.OrdinalIgnoreCase));
    }
}

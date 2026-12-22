using System.Net;
using System.Text.Json;

namespace SonnyWave;

internal static class JsonFields
{
    internal static JsonElement Field(this JsonElement json, string key) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(key, out var x) ? x : default;
    internal static string Str(this JsonElement json, string key)
    {
        var v = json.Field(key);
        if (v.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return "";
        var s = WebUtility.HtmlDecode(v.ToString()).ReplaceLineEndings(" ").Trim();
        return s.Length > 350 ? s[..(char.IsHighSurrogate(s[349]) ? 349 : 350)] : s;
    }
    internal static IEnumerable<JsonElement> Rows(this JsonElement json, string key) =>
        json.Field(key).ValueKind == JsonValueKind.Array ? json.Field(key).EnumerateArray() : [];
}

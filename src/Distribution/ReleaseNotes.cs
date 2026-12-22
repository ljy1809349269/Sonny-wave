using System.Text;

namespace SonnyWave.Distribution;

internal static class ReleaseNotes
{
    internal static readonly (string Label, string File)[] Credits =
    [
        ("NAudio 2.2.1", "NAudio-LICENSE"),
        ("TagLibSharp 2.3.0", "TagLibSharp-LICENSE"),
        ("SQLite 与 .NET 数据组件", "SQLite-NOTICE"),
        ("WebView2 SDK", "WebView2-LICENSE"),
        ("WebView2 第三方声明", "WebView2-NOTICE"),
        (".NET 运行时", "Dotnet-LICENSE"),
        ("Windows Desktop", "WindowsDesktop-LICENSE"),
        (".NET 第三方声明", "Dotnet-NOTICE")
    ];

    internal static string Read(string name)
    {
        using var stream = typeof(ReleaseNotes).Assembly.GetManifestResourceStream($"Notices.{name}.txt")
            ?? throw new InvalidDataException();
        using var reader = new StreamReader(stream,Encoding.UTF8,detectEncodingFromByteOrderMarks:true);
        return reader.ReadToEnd();
    }
}

using System.Reflection;

namespace SonnyWave;

internal static class ReleaseInfo
{
    internal static readonly string Version = typeof(ReleaseInfo).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "dev";
}

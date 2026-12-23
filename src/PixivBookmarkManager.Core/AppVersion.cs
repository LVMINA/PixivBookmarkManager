using System.Reflection;

namespace PixivBookmarkManager.Core;

public static class AppVersion
{
    public static string Current { get; } = ResolveVersion();
    public static string Display => $"v{Current}";

    private static string ResolveVersion()
    {
        var attr = typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        var raw = attr?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var plusIdx = raw.IndexOf('+');
            return plusIdx > 0 ? raw[..plusIdx] : raw.Trim();
        }

        var v = typeof(AppVersion).Assembly.GetName().Version;
        return v is not null ? $"{v.Major}.{v.Minor}" : "1.2";
    }
}

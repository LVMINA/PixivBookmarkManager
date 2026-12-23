namespace PixivBookmarkManager.Core.Services;

public record StoragePaths(
    string DbPath,
    string ThumbCacheDir,
    string? PageCacheDir = null,
    string? DataDirectory = null)
{
    public string EffectivePageCacheDir =>
        !string.IsNullOrWhiteSpace(PageCacheDir)
            ? PageCacheDir
            : Path.Combine(ThumbCacheDir, "_pages");

    public string EffectiveDataDirectory =>
        !string.IsNullOrWhiteSpace(DataDirectory)
            ? DataDirectory
            : Path.GetDirectoryName(Path.GetFullPath(DbPath)) ?? AppContext.BaseDirectory;
}

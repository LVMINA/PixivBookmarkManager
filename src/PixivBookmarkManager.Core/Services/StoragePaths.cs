namespace PixivBookmarkManager.Core.Services;

public record StoragePaths(string DbPath, string ThumbCacheDir, string? PageCacheDir = null)
{
    public string EffectivePageCacheDir =>
        !string.IsNullOrWhiteSpace(PageCacheDir)
            ? PageCacheDir
            : Path.Combine(ThumbCacheDir, "_pages");
}

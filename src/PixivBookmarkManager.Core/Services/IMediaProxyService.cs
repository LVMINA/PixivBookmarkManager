using PixivBookmarkManager.Core.Models;

namespace PixivBookmarkManager.Core.Services;

public record MediaProxyResult(string FilePath, string ContentType, string ETag);

public interface IMediaProxyService
{
    Task<MediaProxyResult?> GetThumbnailAsync(long illustId, CancellationToken ct = default);
    Task<IllustMediaDetailDto?> GetIllustMediaDetailAsync(long illustId, CancellationToken ct = default);
    Task<MediaProxyResult?> GetLocalMediaAsync(long illustId, int pageIndex, CancellationToken ct = default);
    Task<MediaProxyResult?> GetRemotePageImageAsync(long illustId, int pageIndex, CancellationToken ct = default);
    Task<CacheStatsDto> GetCacheStatsAsync(CancellationToken ct = default);
    Task<ClearCacheResultDto> ClearAllCacheAsync(CancellationToken ct = default);
}

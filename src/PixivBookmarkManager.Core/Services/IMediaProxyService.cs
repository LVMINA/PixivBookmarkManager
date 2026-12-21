namespace PixivBookmarkManager.Core.Services;

public record MediaProxyResult(string FilePath, string ContentType, string ETag);

public interface IMediaProxyService
{
    Task<MediaProxyResult?> GetThumbnailAsync(long illustId, CancellationToken ct = default);
}

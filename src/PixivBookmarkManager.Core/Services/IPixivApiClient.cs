using PixivBookmarkManager.Core.Models;

namespace PixivBookmarkManager.Core.Services;

public record PixivBookmarkWork(
    long IllustId,
    long UserId,
    string UserName,
    string Title,
    int IllustType,
    int PageCount,
    int XRestrict,
    long BookmarkId,
    string ThumbUrl,
    int Width,
    int Height,
    bool IsAvailable,
    DateTime CreateDate,
    List<string> Tags);

public record PixivTagTranslation(string? Zh, string? En);

public record PixivBookmarksPage(
    List<PixivBookmarkWork> Works,
    int Total,
    Dictionary<string, PixivTagTranslation> TagTranslations);

public record PixivUgoiraFrame(string File, int Delay);

public record PixivUgoiraMeta(string OriginalSrc, List<PixivUgoiraFrame> Frames);

public interface IPixivApiClient
{
    Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default);
    Task<ConnectionTestResult> TestConnectionAsync(string phpSessId, string proxyUrl, CancellationToken ct = default);
    Task<PixivBookmarksPage> GetBookmarksPageAsync(long userId, string rest, int offset, int limit, CancellationToken ct = default);
    Task<List<string>> GetIllustPagesAsync(long illustId, CancellationToken ct = default);
    Task<PixivUgoiraMeta> GetUgoiraMetaAsync(long illustId, CancellationToken ct = default);
    Task<byte[]> DownloadBytesAsync(string url, CancellationToken ct = default);
    Task<long> DownloadToFileAsync(string url, string destinationPath, CancellationToken ct = default);
}

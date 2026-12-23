namespace PixivBookmarkManager.Core.Models;

public class IllustQueryRequest
{
    public string? Visibility { get; set; }
    public int? XRestrict { get; set; }
    public bool? IsDownloaded { get; set; }
    public string Availability { get; set; } = "available"; // "available" | "all" | "unavailable"
    public long? ArtistId { get; set; }
    public string? Search { get; set; }
    public string TagMode { get; set; } = "AND";
    public List<string> IncludeTags { get; set; } = new();
    public List<string> ExcludeTags { get; set; } = new();
    public string SortBy { get; set; } = "bookmark_desc";
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 60;
}

public record IllustTagDto(
    int TagId,
    string Name,
    string? NameZh,
    string? NameEn);

public record IllustDto(
    long IllustId,
    long UserId,
    string UserName,
    string Title,
    int IllustType,
    int PageCount,
    int XRestrict,
    string Visibility,
    long BookmarkId,
    string ThumbUrl,
    int Width,
    int Height,
    bool IsAvailable,
    bool IsDownloaded,
    DateTime CreateDate,
    List<IllustTagDto> Tags);

public record PagedResult<T>(
    List<T> Items,
    int TotalCount,
    int Page,
    int PageSize);

public record ArtistGroupDto(
    long UserId,
    string UserName,
    string? FolderName,
    int MatchedCount,
    int TotalCount,
    int DownloadedCount,
    List<IllustDto> Illusts);

public record ArtistGroupsResponse(
    List<ArtistGroupDto> Groups,
    int TotalArtists,
    int TotalIllusts,
    int Page = 1,
    int PageSize = 60);

public record TagFacetItemDto(
    int TagId,
    string Name,
    string? NameZh,
    string? NameEn,
    int Count,
    bool Selected,
    bool Excluded);

public record TagFacetsResponse(
    List<TagFacetItemDto> Tags,
    int MatchedIllustCount,
    int TotalDistinctTags);

public class SettingsDto
{
    public string PhpSessId { get; set; } = string.Empty;
    public string ProxyUrl { get; set; } = string.Empty;
    public string DownloadRoot { get; set; } = string.Empty;
    public string FolderTemplate { get; set; } = "{UserId}_{UserName}";
    public string FileTemplate { get; set; } = "{IllustId}_p{PageIndex}";
    public string FfmpegPath { get; set; } = "ffmpeg";
    public string UgoiraFormat { get; set; } = "mp4";
    public int DownloadConcurrency { get; set; } = 2;
    public int SyncDelayMinMs { get; set; } = 800;
    public int SyncDelayMaxMs { get; set; } = 1600;
    public int ListenPort { get; set; } = 18765;
    public bool HasCookie { get; set; }
    public bool ClearCookie { get; set; }
}

public record ConnectionTestResult(
    bool Success,
    long? UserId,
    string? UserName,
    string Message);

public record SyncRequest(
    bool Incremental = true,
    bool IncludePublic = true,
    bool IncludePrivate = true);

public record SyncStatusDto(
    bool IsRunning,
    string Phase,
    int ProcessedCount,
    int? TotalEstimated,
    int NewCount,
    int UpdatedCount,
    string? LastError,
    DateTime? LastCompletedAt);

public record BatchDownloadRequest(
    List<long> IllustIds,
    bool SkipExisting = true);

public record DownloadStatusDto(
    bool IsRunning,
    int TotalIllusts,
    int CompletedIllusts,
    int SkippedIllusts,
    int FailedIllusts,
    long? CurrentIllustId,
    string? CurrentFileName,
    List<string> RecentErrors,
    string? DownloadRoot = null);

public record ReconcileResultDto(
    int ScannedFiles,
    int MatchedIllusts,
    int NewlyMarkedDownloaded,
    int MarkedMissing);

public record IllustPageMediaDto(
    int PageIndex,
    string MediaUrl,
    string Source,
    string MediaKind,
    string? ContentType);

public record IllustMediaDetailDto(
    long IllustId,
    int IllustType,
    int PageCount,
    bool IsAvailable,
    bool IsDownloaded,
    List<IllustPageMediaDto> Pages,
    string? Note = null);

public record InteractiveLoginRequest(
    string? ProxyUrl = null);

public record AuthCapabilitiesDto(
    bool InteractiveLoginSupported);

public record CacheStatsDto(
    string DataDirectory,
    string ThumbCacheDir,
    int ThumbFileCount,
    long ThumbTotalBytes,
    string PageCacheDir,
    int PageFileCount,
    long PageTotalBytes,
    int TotalFileCount,
    long TotalBytes);

public record ClearCacheResultDto(
    int DeletedFiles,
    long FreedBytes,
    int FailedFiles,
    CacheStatsDto Remaining);

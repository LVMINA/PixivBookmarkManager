using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PixivBookmarkManager.Core.Data;
using PixivBookmarkManager.Core.Models;

namespace PixivBookmarkManager.Core.Services;

public class MediaProxyService : IMediaProxyService, IDisposable
{
    private const int LockStripeCount = 64;
    private const long MaxThumbCacheBytes = 512L * 1024 * 1024; // 512 MB
    private const int MaxThumbCacheFiles = 10_000;
    private const long MaxPageCacheBytes = 1024L * 1024 * 1024; // 1 GB
    private const int MaxPageCacheFiles = 2_000;
    private const int ThumbEvictionInterval = 100;
    private const int PageEvictionInterval = 40;
    private const int MaxCachedPageUrlEntries = 1_000;
    private static readonly TimeSpan PageUrlCacheTtl = TimeSpan.FromMinutes(30);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly StoragePaths _paths;
    private readonly SemaphoreSlim[] _stripedLocks;
    private readonly SemaphoreSlim _thumbEvictionLock = new(1, 1);
    private readonly SemaphoreSlim _pageEvictionLock = new(1, 1);
    private readonly ConcurrentDictionary<long, (List<string> Urls, DateTime CachedAtUtc)> _remotePageUrlCache = new();
    private int _thumbWriteCount;
    private int _pageWriteCount;

    public MediaProxyService(IServiceScopeFactory scopeFactory, StoragePaths paths)
    {
        _scopeFactory = scopeFactory;
        _paths = paths;
        _stripedLocks = Enumerable.Range(0, LockStripeCount)
            .Select(_ => new SemaphoreSlim(1, 1))
            .ToArray();

        Directory.CreateDirectory(_paths.ThumbCacheDir);
        Directory.CreateDirectory(_paths.EffectivePageCacheDir);
    }

    public async Task<MediaProxyResult?> GetThumbnailAsync(long illustId, CancellationToken ct = default)
    {
        var cachePath = Path.Combine(_paths.ThumbCacheDir, $"{illustId}.img");

        var cached = await TryBuildResultFromDiskAsync($"thumb-{illustId}", cachePath, null, ct);
        if (cached is not null)
        {
            return cached;
        }

        var stripe = GetStripeLock(illustId);
        await stripe.WaitAsync(ct);
        try
        {
            cached = await TryBuildResultFromDiskAsync($"thumb-{illustId}", cachePath, null, ct);
            if (cached is not null)
            {
                return cached;
            }

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var apiClient = scope.ServiceProvider.GetRequiredService<IPixivApiClient>();

            var thumbUrl = await db.Illusts
                .AsNoTracking()
                .Where(i => i.IllustId == illustId)
                .Select(i => i.ThumbUrl)
                .FirstOrDefaultAsync(ct);

            if (string.IsNullOrWhiteSpace(thumbUrl))
            {
                return null;
            }

            Directory.CreateDirectory(_paths.ThumbCacheDir);
            var tmpPath = cachePath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                var length = await apiClient.DownloadToFileAsync(thumbUrl, tmpPath, ct);
                if (length <= 0)
                {
                    TryDeleteFile(tmpPath);
                    return null;
                }

                File.Move(tmpPath, cachePath, overwrite: true);
            }
            catch
            {
                TryDeleteFile(tmpPath);
                throw;
            }

            var writes = Interlocked.Increment(ref _thumbWriteCount);
            if (writes % ThumbEvictionInterval == 0)
            {
                _ = Task.Run(() => EnforceCacheBudgetAsync(), CancellationToken.None);
            }

            return await TryBuildResultFromDiskAsync($"thumb-{illustId}", cachePath, thumbUrl, ct);
        }
        finally
        {
            stripe.Release();
        }
    }

    public async Task<IllustMediaDetailDto?> GetIllustMediaDetailAsync(long illustId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();

        var illust = await db.Illusts
            .AsNoTracking()
            .Include(i => i.DownloadedFiles)
            .FirstOrDefaultAsync(i => i.IllustId == illustId, ct);

        if (illust is null)
        {
            return null;
        }

        var settings = await settingsService.GetSettingsAsync(ct);
        var effectiveRoot = SettingsService.ResolveEffectiveDownloadRoot(settings.DownloadRoot);

        // Map verified local files on disk by PageIndex (zero path traversal).
        var localByPage = new Dictionary<int, (string FullPath, string ContentType, string MediaKind)>();
        foreach (var group in illust.DownloadedFiles.GroupBy(df => df.PageIndex))
        {
            foreach (var df in group)
            {
                if (TryResolveSafeLocalPath(effectiveRoot, df.RelativePath, out var fullPath))
                {
                    var (ctType, kind) = await SniffMediaFileAsync(fullPath, null, ct);
                    localByPage[group.Key] = (fullPath, ctType, kind);
                    break;
                }
            }
        }

        // Ugoira (animated artwork): play local transcoded mp4/webm/gif directly when present.
        if (illust.IllustType == 2)
        {
            if (localByPage.TryGetValue(0, out var localUgoira) ||
                (localByPage.Count > 0 && localByPage.TryGetValue(localByPage.Keys.Min(), out localUgoira)))
            {
                var pageIdx = localByPage.ContainsKey(0) ? 0 : localByPage.Keys.Min();
                return new IllustMediaDetailDto(
                    IllustId: illust.IllustId,
                    IllustType: illust.IllustType,
                    PageCount: 1,
                    IsAvailable: illust.IsAvailable,
                    IsDownloaded: true,
                    Pages: new List<IllustPageMediaDto>
                    {
                        new(
                            PageIndex: pageIdx,
                            MediaUrl: $"/api/media/local/{illust.IllustId}/{pageIdx}",
                            Source: "local",
                            MediaKind: localUgoira.MediaKind,
                            ContentType: localUgoira.ContentType)
                    });
            }

            return new IllustMediaDetailDto(
                IllustId: illust.IllustId,
                IllustType: illust.IllustType,
                PageCount: 1,
                IsAvailable: illust.IsAvailable,
                IsDownloaded: false,
                Pages: new List<IllustPageMediaDto>(),
                Note: "动图需下载转码后播放，点击「下载原图」即可自动转码并在赏图器内直接播放。");
        }

        var expectedPages = Math.Max(1, illust.PageCount);
        var allExpectedLocal = Enumerable.Range(0, expectedPages).All(localByPage.ContainsKey);

        if (allExpectedLocal)
        {
            var localList = Enumerable.Range(0, expectedPages)
                .Select(idx =>
                {
                    var item = localByPage[idx];
                    return new IllustPageMediaDto(
                        PageIndex: idx,
                        MediaUrl: $"/api/media/local/{illust.IllustId}/{idx}",
                        Source: "local",
                        MediaKind: item.MediaKind,
                        ContentType: item.ContentType);
                })
                .ToList();

            return new IllustMediaDetailDto(
                IllustId: illust.IllustId,
                IllustType: illust.IllustType,
                PageCount: localList.Count,
                IsAvailable: illust.IsAvailable,
                IsDownloaded: true,
                Pages: localList);
        }

        // Not all pages exist locally: fetch & cache remote original page URLs when artwork is available.
        var remoteUrls = new List<string>();
        string? note = null;
        if (illust.IsAvailable && illust.UserId > 0 && !string.Equals(illust.Title, "-----", StringComparison.Ordinal))
        {
            var apiClient = scope.ServiceProvider.GetRequiredService<IPixivApiClient>();
            remoteUrls = await GetOrFetchRemotePageUrlsAsync(illust.IllustId, apiClient, ct);
        }
        else if (localByPage.Count == 0)
        {
            note = "该作品在 Pixiv 上已删除或设为非公开，且本地未下载缓存。";
        }

        var maxLocalIndex = localByPage.Count > 0 ? localByPage.Keys.Max() + 1 : 0;
        var totalPages = Math.Max(remoteUrls.Count, maxLocalIndex);
        var pages = new List<IllustPageMediaDto>(totalPages);

        for (var idx = 0; idx < totalPages; idx++)
        {
            if (localByPage.TryGetValue(idx, out var local))
            {
                pages.Add(new IllustPageMediaDto(
                    PageIndex: idx,
                    MediaUrl: $"/api/media/local/{illust.IllustId}/{idx}",
                    Source: "local",
                    MediaKind: local.MediaKind,
                    ContentType: local.ContentType));
            }
            else if (idx < remoteUrls.Count)
            {
                pages.Add(new IllustPageMediaDto(
                    PageIndex: idx,
                    MediaUrl: $"/api/media/page/{illust.IllustId}/{idx}",
                    Source: "remote",
                    MediaKind: "image",
                    ContentType: GuessContentTypeFromUrl(remoteUrls[idx])));
            }
        }

        return new IllustMediaDetailDto(
            IllustId: illust.IllustId,
            IllustType: illust.IllustType,
            PageCount: Math.Max(expectedPages, pages.Count),
            IsAvailable: illust.IsAvailable,
            IsDownloaded: illust.IsDownloaded,
            Pages: pages,
            Note: note);
    }

    public async Task<MediaProxyResult?> GetLocalMediaAsync(long illustId, int pageIndex, CancellationToken ct = default)
    {
        if (pageIndex < 0)
        {
            return null;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();

        var files = await db.DownloadedFiles
            .AsNoTracking()
            .Where(df => df.IllustId == illustId && df.PageIndex == pageIndex)
            .ToListAsync(ct);

        if (files.Count == 0)
        {
            return null;
        }

        var settings = await settingsService.GetSettingsAsync(ct);
        var effectiveRoot = SettingsService.ResolveEffectiveDownloadRoot(settings.DownloadRoot);

        foreach (var df in files)
        {
            if (TryResolveSafeLocalPath(effectiveRoot, df.RelativePath, out var fullPath))
            {
                return await TryBuildResultFromDiskAsync($"local-{illustId}-p{pageIndex}", fullPath, fullPath, ct);
            }
        }

        return null;
    }

    public async Task<MediaProxyResult?> GetRemotePageImageAsync(long illustId, int pageIndex, CancellationToken ct = default)
    {
        if (pageIndex < 0)
        {
            return null;
        }

        // Prefer local downloaded copy whenever available (zero upstream traffic).
        var local = await GetLocalMediaAsync(illustId, pageIndex, ct);
        if (local is not null)
        {
            return local;
        }

        var pageCacheDir = _paths.EffectivePageCacheDir;
        var cachePath = Path.Combine(pageCacheDir, $"{illustId}_p{pageIndex}.img");

        var cached = await TryBuildResultFromDiskAsync($"page-{illustId}-p{pageIndex}", cachePath, null, ct);
        if (cached is not null)
        {
            return cached;
        }

        var stripe = GetStripeLock(HashCode.Combine(illustId, pageIndex));
        await stripe.WaitAsync(ct);
        try
        {
            cached = await TryBuildResultFromDiskAsync($"page-{illustId}-p{pageIndex}", cachePath, null, ct);
            if (cached is not null)
            {
                return cached;
            }

            using var scope = _scopeFactory.CreateScope();
            var apiClient = scope.ServiceProvider.GetRequiredService<IPixivApiClient>();

            var urls = await GetOrFetchRemotePageUrlsAsync(illustId, apiClient, ct);
            if (pageIndex >= urls.Count || string.IsNullOrWhiteSpace(urls[pageIndex]))
            {
                return null;
            }

            var pageUrl = urls[pageIndex];
            Directory.CreateDirectory(pageCacheDir);
            var tmpPath = cachePath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                var length = await apiClient.DownloadToFileAsync(pageUrl, tmpPath, ct);
                if (length <= 0)
                {
                    TryDeleteFile(tmpPath);
                    return null;
                }

                File.Move(tmpPath, cachePath, overwrite: true);
            }
            catch
            {
                TryDeleteFile(tmpPath);
                throw;
            }

            var writes = Interlocked.Increment(ref _pageWriteCount);
            if (writes % PageEvictionInterval == 0)
            {
                _ = Task.Run(() => EnforcePageCacheBudgetAsync(), CancellationToken.None);
            }

            return await TryBuildResultFromDiskAsync($"page-{illustId}-p{pageIndex}", cachePath, pageUrl, ct);
        }
        finally
        {
            stripe.Release();
        }
    }

    internal Task EnforceCacheBudgetAsync(long maxBytes = MaxThumbCacheBytes, int maxFiles = MaxThumbCacheFiles) =>
        EnforceDirectoryBudgetAsync(_paths.ThumbCacheDir, _thumbEvictionLock, maxBytes, maxFiles);

    internal Task EnforcePageCacheBudgetAsync(long maxBytes = MaxPageCacheBytes, int maxFiles = MaxPageCacheFiles) =>
        EnforceDirectoryBudgetAsync(_paths.EffectivePageCacheDir, _pageEvictionLock, maxBytes, maxFiles);

    public Task<CacheStatsDto> GetCacheStatsAsync(CancellationToken ct = default)
    {
        return Task.Run(() => ComputeCacheStats(ct), ct);
    }

    public async Task<ClearCacheResultDto> ClearAllCacheAsync(CancellationToken ct = default)
    {
        await _thumbEvictionLock.WaitAsync(ct);
        try
        {
            await _pageEvictionLock.WaitAsync(ct);
            try
            {
                // Clear in-memory remote page URL cache as well.
                _remotePageUrlCache.Clear();

                var (thumbDeleted, thumbFreed, thumbFailed) = ClearCacheDirectory(_paths.ThumbCacheDir, ct);
                var (pageDeleted, pageFreed, pageFailed) = ClearCacheDirectory(_paths.EffectivePageCacheDir, ct);

                var remaining = ComputeCacheStats(ct);
                return new ClearCacheResultDto(
                    DeletedFiles: thumbDeleted + pageDeleted,
                    FreedBytes: thumbFreed + pageFreed,
                    FailedFiles: thumbFailed + pageFailed,
                    Remaining: remaining);
            }
            finally
            {
                _pageEvictionLock.Release();
            }
        }
        finally
        {
            _thumbEvictionLock.Release();
        }
    }

    private CacheStatsDto ComputeCacheStats(CancellationToken ct)
    {
        var (thumbCount, thumbBytes) = MeasureCacheDirectory(_paths.ThumbCacheDir, ct);
        var (pageCount, pageBytes) = MeasureCacheDirectory(_paths.EffectivePageCacheDir, ct);

        return new CacheStatsDto(
            DataDirectory: _paths.EffectiveDataDirectory,
            ThumbCacheDir: _paths.ThumbCacheDir,
            ThumbFileCount: thumbCount,
            ThumbTotalBytes: thumbBytes,
            PageCacheDir: _paths.EffectivePageCacheDir,
            PageFileCount: pageCount,
            PageTotalBytes: pageBytes,
            TotalFileCount: thumbCount + pageCount,
            TotalBytes: thumbBytes + pageBytes);
    }

    private static (int FileCount, long TotalBytes) MeasureCacheDirectory(string directory, CancellationToken ct)
    {
        if (!Directory.Exists(directory))
        {
            return (0, 0);
        }

        var count = 0;
        long bytes = 0;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.TopDirectoryOnly))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsCacheFile(file.Name))
            {
                continue;
            }
            count++;
            bytes += file.Length;
        }
        return (count, bytes);
    }

    private static (int Deleted, long FreedBytes, int Failed) ClearCacheDirectory(string directory, CancellationToken ct)
    {
        if (!Directory.Exists(directory))
        {
            return (0, 0, 0);
        }

        var deleted = 0;
        long freed = 0;
        var failed = 0;

        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.TopDirectoryOnly))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsCacheFile(file.Name))
            {
                continue;
            }

            var len = file.Length;
            try
            {
                file.Delete();
                deleted++;
                freed += len;
            }
            catch
            {
                failed++;
            }
        }

        return (deleted, freed, failed);
    }

    private static bool IsCacheFile(string fileName) =>
        fileName.EndsWith(".img", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    private static async Task EnforceDirectoryBudgetAsync(
        string directory,
        SemaphoreSlim evictionLock,
        long maxBytes,
        int maxFiles)
    {
        if (!await evictionLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            var files = new DirectoryInfo(directory)
                .EnumerateFiles("*.img", SearchOption.TopDirectoryOnly)
                .ToList();

            var totalBytes = files.Sum(f => f.Length);
            if (totalBytes <= maxBytes && files.Count <= maxFiles)
            {
                return;
            }

            var targetBytes = (long)(maxBytes * 0.8);
            var targetFiles = (int)(maxFiles * 0.8);

            var ordered = files
                .OrderBy(f => f.LastWriteTimeUtc)
                .ToList();

            var remainingCount = files.Count;
            foreach (var file in ordered)
            {
                if (totalBytes <= targetBytes && remainingCount <= targetFiles)
                {
                    break;
                }

                var len = file.Length;
                try
                {
                    file.Delete();
                    totalBytes -= len;
                    remainingCount--;
                }
                catch
                {
                    // Skip files currently being streamed to a client.
                }
            }
        }
        finally
        {
            evictionLock.Release();
        }
    }

    private async Task<List<string>> GetOrFetchRemotePageUrlsAsync(
        long illustId,
        IPixivApiClient apiClient,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        if (_remotePageUrlCache.TryGetValue(illustId, out var entry) &&
            now - entry.CachedAtUtc < PageUrlCacheTtl)
        {
            return entry.Urls;
        }

        var urls = await apiClient.GetIllustPagesAsync(illustId, ct);
        if (_remotePageUrlCache.Count >= MaxCachedPageUrlEntries)
        {
            var expiredOrOldest = _remotePageUrlCache
                .OrderBy(kv => kv.Value.CachedAtUtc)
                .Take(MaxCachedPageUrlEntries / 4)
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in expiredOrOldest)
            {
                _remotePageUrlCache.TryRemove(key, out _);
            }
        }

        if (urls.Count > 0)
        {
            _remotePageUrlCache[illustId] = (urls, now);
        }

        return urls;
    }

    internal static bool TryResolveSafeLocalPath(string downloadRoot, string? relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(downloadRoot) ||
            string.IsNullOrWhiteSpace(relativePath) ||
            Path.IsPathRooted(relativePath))
        {
            return false;
        }

        try
        {
            var rootWithSep = Path.GetFullPath(downloadRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var candidate = Path.GetFullPath(Path.Combine(downloadRoot, relativePath));
            if (!candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var info = new FileInfo(candidate);
            if (!info.Exists || info.Length <= 0)
            {
                return false;
            }

            fullPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        foreach (var sem in _stripedLocks)
        {
            sem.Dispose();
        }
        _thumbEvictionLock.Dispose();
        _pageEvictionLock.Dispose();
    }

    private SemaphoreSlim GetStripeLock(long key)
    {
        var index = (int)((ulong)key % LockStripeCount);
        return _stripedLocks[index];
    }

    private static async Task<MediaProxyResult?> TryBuildResultFromDiskAsync(
        string etagPrefix,
        string filePath,
        string? urlOrPathHint,
        CancellationToken ct)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length <= 0)
            {
                return null;
            }

            var (contentType, _) = await SniffMediaFileAsync(filePath, urlOrPathHint, ct);
            var etag = $"\"{etagPrefix}-{info.Length}-{info.LastWriteTimeUtc.Ticks}\"";
            return new MediaProxyResult(filePath, contentType, etag);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static async Task<(string ContentType, string MediaKind)> SniffMediaFileAsync(
        string filePath,
        string? urlOrPathHint,
        CancellationToken ct)
    {
        var header = new byte[16];
        int read;
        await using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true))
        {
            read = await fs.ReadAsync(header.AsMemory(0, header.Length), ct);
        }

        return DetectContentTypeAndKind(header.AsSpan(0, read), urlOrPathHint ?? filePath);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore temp cleanup failure.
        }
    }

    private static string? GuessContentTypeFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (url.Contains(".png", StringComparison.OrdinalIgnoreCase)) return "image/png";
        if (url.Contains(".webp", StringComparison.OrdinalIgnoreCase)) return "image/webp";
        if (url.Contains(".gif", StringComparison.OrdinalIgnoreCase)) return "image/gif";
        if (url.Contains(".mp4", StringComparison.OrdinalIgnoreCase)) return "video/mp4";
        if (url.Contains(".webm", StringComparison.OrdinalIgnoreCase)) return "video/webm";
        return "image/jpeg";
    }

    private static (string ContentType, string MediaKind) DetectContentTypeAndKind(ReadOnlySpan<byte> bytes, string? hint)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            return ("image/png", "image");
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return ("image/jpeg", "image");
        }

        if (bytes.Length >= 12 &&
            bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            return ("image/webp", "image");
        }

        if (bytes.Length >= 6 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46)
        {
            return ("image/gif", "image");
        }

        // MP4 ISO BMFF header ("ftyp" at byte offset 4..8)
        if (bytes.Length >= 8 &&
            bytes[4] == 0x66 && bytes[5] == 0x74 && bytes[6] == 0x79 && bytes[7] == 0x70)
        {
            return ("video/mp4", "video");
        }

        // WebM / Matroska EBML header
        if (bytes.Length >= 4 &&
            bytes[0] == 0x1A && bytes[1] == 0x45 && bytes[2] == 0xDF && bytes[3] == 0xA3)
        {
            return ("video/webm", "video");
        }

        if (!string.IsNullOrWhiteSpace(hint))
        {
            if (hint.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) return ("video/mp4", "video");
            if (hint.EndsWith(".webm", StringComparison.OrdinalIgnoreCase)) return ("video/webm", "video");
            if (hint.Contains(".png", StringComparison.OrdinalIgnoreCase)) return ("image/png", "image");
            if (hint.Contains(".webp", StringComparison.OrdinalIgnoreCase)) return ("image/webp", "image");
            if (hint.Contains(".gif", StringComparison.OrdinalIgnoreCase)) return ("image/gif", "image");
        }

        return ("image/jpeg", "image");
    }
}

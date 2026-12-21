using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PixivBookmarkManager.Core.Data;

namespace PixivBookmarkManager.Core.Services;

public class MediaProxyService : IMediaProxyService, IDisposable
{
    private const int LockStripeCount = 64;
    private const long MaxCacheBytes = 512L * 1024 * 1024; // 512 MB
    private const int MaxCacheFiles = 10_000;
    private const int EvictionCheckInterval = 100;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly StoragePaths _paths;
    private readonly SemaphoreSlim[] _stripedLocks;
    private readonly SemaphoreSlim _evictionLock = new(1, 1);
    private int _writeCount;

    public MediaProxyService(IServiceScopeFactory scopeFactory, StoragePaths paths)
    {
        _scopeFactory = scopeFactory;
        _paths = paths;
        _stripedLocks = Enumerable.Range(0, LockStripeCount)
            .Select(_ => new SemaphoreSlim(1, 1))
            .ToArray();

        Directory.CreateDirectory(_paths.ThumbCacheDir);
    }

    public async Task<MediaProxyResult?> GetThumbnailAsync(long illustId, CancellationToken ct = default)
    {
        var cachePath = Path.Combine(_paths.ThumbCacheDir, $"{illustId}.img");

        // Fast path: already cached on disk
        var cached = await TryBuildResultFromDiskAsync(illustId, cachePath, null, ct);
        if (cached is not null)
        {
            return cached;
        }

        // Single-flight per illustId stripe to prevent thundering herd & concurrent File.Move conflicts on Windows
        var stripe = _stripedLocks[(int)(Math.Abs(illustId) % LockStripeCount)];
        await stripe.WaitAsync(ct);
        try
        {
            // Double-check after acquiring lock
            cached = await TryBuildResultFromDiskAsync(illustId, cachePath, null, ct);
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

            var writes = Interlocked.Increment(ref _writeCount);
            if (writes % EvictionCheckInterval == 0)
            {
                _ = Task.Run(() => EnforceCacheBudgetAsync(), CancellationToken.None);
            }

            return await TryBuildResultFromDiskAsync(illustId, cachePath, thumbUrl, ct);
        }
        finally
        {
            stripe.Release();
        }
    }

    internal async Task EnforceCacheBudgetAsync(long maxBytes = MaxCacheBytes, int maxFiles = MaxCacheFiles)
    {
        if (!await _evictionLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            if (!Directory.Exists(_paths.ThumbCacheDir))
            {
                return;
            }

            var files = new DirectoryInfo(_paths.ThumbCacheDir)
                .EnumerateFiles("*.img", SearchOption.TopDirectoryOnly)
                .ToList();

            var totalBytes = files.Sum(f => f.Length);
            if (totalBytes <= maxBytes && files.Count <= maxFiles)
            {
                return;
            }

            var targetBytes = (long)(maxBytes * 0.8);
            var targetFiles = (int)(maxFiles * 0.8);

            // Evict oldest-written files first until within 80% watermark.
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
            _evictionLock.Release();
        }
    }

    public void Dispose()
    {
        foreach (var sem in _stripedLocks)
        {
            sem.Dispose();
        }
        _evictionLock.Dispose();
    }

    private static async Task<MediaProxyResult?> TryBuildResultFromDiskAsync(
        long illustId,
        string cachePath,
        string? urlHint,
        CancellationToken ct)
    {
        if (!File.Exists(cachePath))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(cachePath);
            if (!info.Exists || info.Length <= 0)
            {
                return null;
            }

            var header = new byte[12];
            int read;
            await using (var fs = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true))
            {
                read = await fs.ReadAsync(header.AsMemory(0, header.Length), ct);
            }

            var contentType = DetectContentType(header.AsSpan(0, read), urlHint);
            var etag = $"\"thumb-{illustId}-{info.Length}-{info.LastWriteTimeUtc.Ticks}\"";
            return new MediaProxyResult(cachePath, contentType, etag);
        }
        catch (IOException)
        {
            return null;
        }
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

    private static string DetectContentType(ReadOnlySpan<byte> bytes, string? url)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            return "image/png";
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (bytes.Length >= 12 &&
            bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            return "image/webp";
        }

        if (bytes.Length >= 6 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46)
        {
            return "image/gif";
        }

        if (!string.IsNullOrWhiteSpace(url))
        {
            if (url.Contains(".png", StringComparison.OrdinalIgnoreCase)) return "image/png";
            if (url.Contains(".webp", StringComparison.OrdinalIgnoreCase)) return "image/webp";
            if (url.Contains(".gif", StringComparison.OrdinalIgnoreCase)) return "image/gif";
        }

        return "image/jpeg";
    }
}

using Microsoft.EntityFrameworkCore;
using PixivBookmarkManager.Core.Data;
using PixivBookmarkManager.Core.Entities;
using PixivBookmarkManager.Core.Models;
using PixivBookmarkManager.Core.Services.Helpers;

namespace PixivBookmarkManager.Core.Services;

public class SettingsService : ISettingsService
{
    private static readonly char[] ForbiddenCommandChars = { '&', '|', ';', '>', '<', '`', '\r', '\n', '"' };

    private readonly AppDbContext _db;
    private readonly ISqliteWriteLock _writeLock;

    public SettingsService(AppDbContext db, ISqliteWriteLock? writeLock = null)
    {
        _db = db;
        _writeLock = writeLock ?? FallbackWriteLock.Instance;
    }

    public async Task<SettingsDto> GetSettingsAsync(CancellationToken ct = default)
    {
        var config = await EnsureConfigAsync(ct);
        return ToDto(config);
    }

    public async Task<SettingsDto> UpdateSettingsAsync(SettingsDto dto, CancellationToken ct = default)
    {
        var proxyUrl = (dto.ProxyUrl ?? string.Empty).Trim();
        // Validate proxy URL upfront so invalid schemes/hosts fail fast instead of silently degrading.
        PixivHttpClientPool.ValidateAndParseProxyUrl(proxyUrl);

        var downloadRoot = (dto.DownloadRoot ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(downloadRoot))
        {
            ValidateDownloadRoot(downloadRoot);
        }

        var ffmpegPath = string.IsNullOrWhiteSpace(dto.FfmpegPath)
            ? "ffmpeg"
            : ValidateFfmpegPath(dto.FfmpegPath.Trim());

        var ugoiraFormat = string.IsNullOrWhiteSpace(dto.UgoiraFormat)
            ? "mp4"
            : dto.UgoiraFormat.Trim().ToLowerInvariant();
        if (ugoiraFormat is not ("mp4" or "gif" or "webm"))
        {
            ugoiraFormat = "mp4";
        }

        using (await _writeLock.AcquireAsync(ct))
        {
            var config = await EnsureConfigLockedAsync(ct);

            if (dto.ClearCookie)
            {
                config.PhpSessId = string.Empty;
            }
            else if (!string.IsNullOrWhiteSpace(dto.PhpSessId))
            {
                var normalized = PixivApiClient.NormalizePhpSessId(dto.PhpSessId);
                config.PhpSessId = SecretProtector.Protect(normalized);
            }

            config.ProxyUrl = proxyUrl;
            config.DownloadRoot = downloadRoot;
            config.FolderTemplate = string.IsNullOrWhiteSpace(dto.FolderTemplate)
                ? "{UserId}_{UserName}"
                : dto.FolderTemplate.Trim();
            config.FileTemplate = string.IsNullOrWhiteSpace(dto.FileTemplate)
                ? "{IllustId}_p{PageIndex}"
                : dto.FileTemplate.Trim();
            config.FfmpegPath = ffmpegPath;
            config.UgoiraFormat = ugoiraFormat;
            config.DownloadConcurrency = Math.Clamp(dto.DownloadConcurrency, 1, 10);
            config.SyncDelayMinMs = Math.Max(0, dto.SyncDelayMinMs);
            config.SyncDelayMaxMs = Math.Max(config.SyncDelayMinMs, dto.SyncDelayMaxMs);
            config.ListenPort = dto.ListenPort is >= 1024 and <= 65535 ? dto.ListenPort : 18765;
            config.UpdatedAt = DateTime.UtcNow;

            await _db.SaveChangesAsync(ct);
            return ToDto(config);
        }
    }

    public async Task<(string PhpSessId, string ProxyUrl)> GetCredentialsAsync(CancellationToken ct = default)
    {
        var config = await EnsureConfigAsync(ct);
        var plainCookie = SecretProtector.Unprotect(config.PhpSessId);
        return (plainCookie, config.ProxyUrl);
    }

    private async Task<AppConfig> EnsureConfigAsync(CancellationToken ct)
    {
        var config = await _db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct);
        if (config is not null)
        {
            return config;
        }

        using (await _writeLock.AcquireAsync(ct))
        {
            return await EnsureConfigLockedAsync(ct);
        }
    }

    private async Task<AppConfig> EnsureConfigLockedAsync(CancellationToken ct)
    {
        var config = await _db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct);
        if (config is not null)
        {
            return config;
        }

        config = new AppConfig
        {
            Id = 1,
            UpdatedAt = DateTime.UtcNow
        };
        _db.AppConfigs.Add(config);
        await _db.SaveChangesAsync(ct);
        return config;
    }

    public static string ResolveEffectiveDownloadRoot(string? configuredRoot)
    {
        if (!string.IsNullOrWhiteSpace(configuredRoot))
        {
            return Path.GetFullPath(configuredRoot.Trim());
        }

        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        var baseDir = !string.IsNullOrWhiteSpace(pictures) ? pictures : AppContext.BaseDirectory;
        return Path.GetFullPath(Path.Combine(baseDir, "PixivBookmarks"));
    }

    internal static void ValidateDownloadRoot(string root)
    {
        if (root.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            throw new ArgumentException("DownloadRoot contains invalid path characters.", nameof(root));
        }

        try
        {
            _ = Path.GetFullPath(root);
        }
        catch (Exception ex)
        {
            throw new ArgumentException($"Invalid DownloadRoot path: {ex.Message}", nameof(root), ex);
        }
    }

    internal static string ValidateFfmpegPath(string ffmpegPath)
    {
        if (ffmpegPath.IndexOfAny(ForbiddenCommandChars) >= 0)
        {
            throw new ArgumentException("FFmpeg path contains forbidden characters.", nameof(ffmpegPath));
        }

        var stem = Path.GetFileNameWithoutExtension(ffmpegPath);
        if (string.IsNullOrWhiteSpace(stem) ||
            (!stem.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase) &&
             !stem.Contains("avconv", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(
                "FFmpeg path must point to an ffmpeg executable (filename must contain 'ffmpeg').",
                nameof(ffmpegPath));
        }

        return ffmpegPath;
    }

    private static SettingsDto ToDto(AppConfig config)
    {
        var hasCookie = !string.IsNullOrWhiteSpace(SecretProtector.Unprotect(config.PhpSessId));
        return new SettingsDto
        {
            // Never expose raw PHPSESSID plaintext over GET/PUT HTTP responses.
            PhpSessId = string.Empty,
            ProxyUrl = config.ProxyUrl,
            DownloadRoot = ResolveEffectiveDownloadRoot(config.DownloadRoot),
            FolderTemplate = config.FolderTemplate,
            FileTemplate = config.FileTemplate,
            FfmpegPath = config.FfmpegPath,
            UgoiraFormat = config.UgoiraFormat,
            DownloadConcurrency = config.DownloadConcurrency,
            SyncDelayMinMs = config.SyncDelayMinMs,
            SyncDelayMaxMs = config.SyncDelayMaxMs,
            ListenPort = config.ListenPort,
            HasCookie = hasCookie,
            ClearCookie = false
        };
    }

    private sealed class FallbackWriteLock : ISqliteWriteLock
    {
        public static readonly FallbackWriteLock Instance = new();
        private readonly SemaphoreSlim _sem = new(1, 1);

        public async Task<IDisposable> AcquireAsync(CancellationToken ct = default)
        {
            await _sem.WaitAsync(ct);
            return new Releaser(_sem);
        }

        private sealed class Releaser(SemaphoreSlim sem) : IDisposable
        {
            private SemaphoreSlim? _s = sem;
            public void Dispose() => Interlocked.Exchange(ref _s, null)?.Release();
        }
    }
}

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PixivBookmarkManager.Core.Data;
using PixivBookmarkManager.Core.Entities;
using PixivBookmarkManager.Core.Models;
using PixivBookmarkManager.Core.Services;
using Xunit;

namespace PixivBookmarkManager.Core.Tests;

public class MediaProxyServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly string _cacheDir;
    private readonly ServiceProvider _provider;
    private readonly CountingApiClient _apiClient;
    private readonly MediaProxyService _service;

    public MediaProxyServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _cacheDir = Path.Combine(Path.GetTempPath(), $"pbm_thumb_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_cacheDir);

        _apiClient = new CountingApiClient();

        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(opt => opt.UseSqlite(_connection));
        services.AddScoped<ISettingsService, SettingsService>();
        services.AddSingleton<IPixivApiClient>(_apiClient);

        _provider = services.BuildServiceProvider();

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
            var now = DateTime.UtcNow;
            db.Artists.Add(new Artist { UserId = 1, UserName = "A", UpdatedAt = now });
            db.Illusts.Add(new Illust
            {
                IllustId = 888001,
                UserId = 1,
                Title = "Thumb",
                ThumbUrl = "https://i.pximg.net/c/250x250/888001_p0.png",
                CreateDate = now,
                SyncedAt = now
            });
            db.SaveChanges();
        }

        _service = new MediaProxyService(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            new StoragePaths(":memory:", _cacheDir));
    }

    public void Dispose()
    {
        _service.Dispose();
        _provider.Dispose();
        _connection.Dispose();
        if (Directory.Exists(_cacheDir))
        {
            Directory.Delete(_cacheDir, recursive: true);
        }
    }

    [Fact]
    public async Task GetThumbnailAsync_DeduplicatesConcurrentRequestsAndDetectsContentType()
    {
        var tasks = Enumerable.Range(0, 10)
            .Select(_ => _service.GetThumbnailAsync(888001))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, _apiClient.DownloadCallCount);
        Assert.All(results, r =>
        {
            Assert.NotNull(r);
            Assert.Equal("image/png", r!.ContentType);
            Assert.True(File.Exists(r.FilePath));
            Assert.False(string.IsNullOrEmpty(r.ETag));
        });
    }

    [Fact]
    public async Task EnforceCacheBudgetAsync_EvictsOldestFilesWhenBudgetExceeded()
    {
        var f1 = Path.Combine(_cacheDir, "1.img");
        var f2 = Path.Combine(_cacheDir, "2.img");
        var f3 = Path.Combine(_cacheDir, "3.img");
        await File.WriteAllBytesAsync(f1, new byte[100]);
        await File.WriteAllBytesAsync(f2, new byte[100]);
        await File.WriteAllBytesAsync(f3, new byte[100]);

        var baseTime = DateTime.UtcNow.AddHours(-3);
        File.SetLastWriteTimeUtc(f1, baseTime);
        File.SetLastWriteTimeUtc(f2, baseTime.AddHours(1));
        File.SetLastWriteTimeUtc(f3, baseTime.AddHours(2));

        await _service.EnforceCacheBudgetAsync(maxBytes: 250, maxFiles: 10);

        Assert.False(File.Exists(f1));
        Assert.True(File.Exists(f2));
        Assert.True(File.Exists(f3));
    }

    [Fact]
    public async Task GetIllustMediaDetail_PrefersLocalDownloadedFilesWithZeroRemoteCalls()
    {
        var downloadRoot = Path.Combine(_cacheDir, "downloads");
        var artistDir = Path.Combine(downloadRoot, "1_A");
        Directory.CreateDirectory(artistDir);
        var localImg = Path.Combine(artistDir, "901_p0.png");
        await File.WriteAllBytesAsync(localImg, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            db.AppConfigs.First(c => c.Id == 1).DownloadRoot = downloadRoot;
            db.Illusts.Add(new Illust
            {
                IllustId = 901,
                UserId = 1,
                Title = "LocalArt",
                PageCount = 1,
                IsAvailable = true,
                IsDownloaded = true,
                CreateDate = now,
                SyncedAt = now
            });
            db.DownloadedFiles.Add(new DownloadedFile
            {
                IllustId = 901,
                PageIndex = 0,
                RelativePath = Path.Combine("1_A", "901_p0.png"),
                FileSize = 8,
                DownloadedAt = now
            });
            await db.SaveChangesAsync();
        }

        var detail = await _service.GetIllustMediaDetailAsync(901);
        Assert.NotNull(detail);
        Assert.Equal(0, _apiClient.PagesCallCount);
        var page = Assert.Single(detail!.Pages);
        Assert.Equal("local", page.Source);
        Assert.Equal("image", page.MediaKind);
        Assert.Equal("/api/media/local/901/0", page.MediaUrl);

        var localMedia = await _service.GetLocalMediaAsync(901, 0);
        Assert.NotNull(localMedia);
        Assert.Equal("image/png", localMedia!.ContentType);
    }

    [Fact]
    public async Task GetIllustMediaDetail_HandlesUgoiraLocalVideoAndRemoteFallback()
    {
        var downloadRoot = Path.Combine(_cacheDir, "downloads_ugoira");
        var artistDir = Path.Combine(downloadRoot, "1_A");
        Directory.CreateDirectory(artistDir);
        var mp4Path = Path.Combine(artistDir, "902_p0.mp4");
        // Minimal ISO BMFF ftyp header
        await File.WriteAllBytesAsync(mp4Path, new byte[] { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6F, 0x6D });

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            db.AppConfigs.First(c => c.Id == 1).DownloadRoot = downloadRoot;
            db.Illusts.AddRange(
                new Illust { IllustId = 902, UserId = 1, Title = "LocalUgoira", IllustType = 2, PageCount = 1, IsAvailable = true, IsDownloaded = true, CreateDate = now, SyncedAt = now },
                new Illust { IllustId = 903, UserId = 1, Title = "RemoteUgoira", IllustType = 2, PageCount = 1, IsAvailable = true, IsDownloaded = false, CreateDate = now, SyncedAt = now });
            db.DownloadedFiles.Add(new DownloadedFile { IllustId = 902, PageIndex = 0, RelativePath = Path.Combine("1_A", "902_p0.mp4"), FileSize = 12, DownloadedAt = now });
            await db.SaveChangesAsync();
        }

        var localDetail = await _service.GetIllustMediaDetailAsync(902);
        Assert.NotNull(localDetail);
        var uPage = Assert.Single(localDetail!.Pages);
        Assert.Equal("video", uPage.MediaKind);
        Assert.Equal("video/mp4", uPage.ContentType);

        var remoteDetail = await _service.GetIllustMediaDetailAsync(903);
        Assert.NotNull(remoteDetail);
        Assert.Empty(remoteDetail!.Pages);
        Assert.False(string.IsNullOrWhiteSpace(remoteDetail.Note));
    }

    [Fact]
    public async Task GetRemotePageImageAsync_CachesPageAndDeduplicatesConcurrentRequests()
    {
        _apiClient.RemotePages[888001] = new List<string>
        {
            "https://i.pximg.net/img-original/img/888001_p0.png",
            "https://i.pximg.net/img-original/img/888001_p1.png"
        };

        var detail = await _service.GetIllustMediaDetailAsync(888001);
        Assert.NotNull(detail);
        Assert.Equal(2, detail!.Pages.Count);
        Assert.All(detail.Pages, p => Assert.Equal("remote", p.Source));

        // Second detail call uses cached remote URL list without another GetIllustPagesAsync call
        await _service.GetIllustMediaDetailAsync(888001);
        Assert.Equal(1, _apiClient.PagesCallCount);

        var tasks = Enumerable.Range(0, 6).Select(_ => _service.GetRemotePageImageAsync(888001, 1)).ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.Equal(1, _apiClient.DownloadCallCount);
        Assert.All(results, r =>
        {
            Assert.NotNull(r);
            Assert.Equal("image/png", r!.ContentType);
        });
    }

    [Fact]
    public void TryResolveSafeLocalPath_RejectsPathTraversal()
    {
        var root = Path.Combine(_cacheDir, "safe_root");
        Directory.CreateDirectory(root);
        var outside = Path.Combine(_cacheDir, "outside.png");
        File.WriteAllBytes(outside, new byte[] { 1, 2, 3 });

        Assert.False(MediaProxyService.TryResolveSafeLocalPath(root, "..\\outside.png", out _));
        Assert.False(MediaProxyService.TryResolveSafeLocalPath(root, outside, out _));
    }

    [Fact]
    public async Task ClearAllCacheAsync_RemovesOnlyPreviewCachesAndPreservesDownloadedFiles()
    {
        var downloadRoot = Path.Combine(_cacheDir, "real_downloads");
        Directory.CreateDirectory(downloadRoot);
        var downloadedArt = Path.Combine(downloadRoot, "keep_me.jpg");
        await File.WriteAllBytesAsync(downloadedArt, new byte[64]);

        var thumbCache = Path.Combine(_cacheDir, "100.img");
        var pageCache = Path.Combine(_cacheDir, "_pages", "100_p0.img");
        Directory.CreateDirectory(Path.GetDirectoryName(pageCache)!);
        await File.WriteAllBytesAsync(thumbCache, new byte[120]);
        await File.WriteAllBytesAsync(pageCache, new byte[240]);

        var before = await _service.GetCacheStatsAsync();
        Assert.Equal(1, before.ThumbFileCount);
        Assert.Equal(1, before.PageFileCount);
        Assert.Equal(360, before.TotalBytes);

        var cleared = await _service.ClearAllCacheAsync();
        Assert.Equal(2, cleared.DeletedFiles);
        Assert.Equal(360, cleared.FreedBytes);
        Assert.Equal(0, cleared.FailedFiles);
        Assert.Equal(0, cleared.Remaining.TotalFileCount);

        Assert.False(File.Exists(thumbCache));
        Assert.False(File.Exists(pageCache));
        // Real downloaded artwork must NEVER be touched
        Assert.True(File.Exists(downloadedArt));
    }

    private sealed class CountingApiClient : IPixivApiClient
    {
        private int _calls;
        private int _pagesCalls;
        public int DownloadCallCount => _calls;
        public int PagesCallCount => _pagesCalls;
        public Dictionary<long, List<string>> RemotePages { get; } = new();

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default) =>
            Task.FromResult(new ConnectionTestResult(true, 1, "u", "ok"));

        public Task<ConnectionTestResult> TestConnectionAsync(string phpSessId, string proxyUrl, CancellationToken ct = default) =>
            Task.FromResult(new ConnectionTestResult(true, 1, "u", "ok"));

        public Task<PixivBookmarksPage> GetBookmarksPageAsync(long userId, string rest, int offset, int limit, CancellationToken ct = default) =>
            Task.FromResult(new PixivBookmarksPage(new List<PixivBookmarkWork>(), 0, new Dictionary<string, PixivTagTranslation>()));

        public Task<List<string>> GetIllustPagesAsync(long illustId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _pagesCalls);
            return Task.FromResult(RemotePages.TryGetValue(illustId, out var list) ? list : new List<string>());
        }

        public Task<PixivUgoiraMeta> GetUgoiraMetaAsync(long illustId, CancellationToken ct = default) =>
            Task.FromResult(new PixivUgoiraMeta(string.Empty, new List<PixivUgoiraFrame>()));

        public Task<byte[]> DownloadBytesAsync(string url, CancellationToken ct = default) =>
            Task.FromResult(Array.Empty<byte>());

        public async Task<long> DownloadToFileAsync(string url, string destinationPath, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            await Task.Delay(40, ct);
            var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D };
            await File.WriteAllBytesAsync(destinationPath, pngBytes, ct);
            return pngBytes.Length;
        }
    }
}

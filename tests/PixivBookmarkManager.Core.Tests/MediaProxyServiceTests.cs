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

    private sealed class CountingApiClient : IPixivApiClient
    {
        private int _calls;
        public int DownloadCallCount => _calls;

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default) =>
            Task.FromResult(new ConnectionTestResult(true, 1, "u", "ok"));

        public Task<ConnectionTestResult> TestConnectionAsync(string phpSessId, string proxyUrl, CancellationToken ct = default) =>
            Task.FromResult(new ConnectionTestResult(true, 1, "u", "ok"));

        public Task<PixivBookmarksPage> GetBookmarksPageAsync(long userId, string rest, int offset, int limit, CancellationToken ct = default) =>
            Task.FromResult(new PixivBookmarksPage(new List<PixivBookmarkWork>(), 0, new Dictionary<string, PixivTagTranslation>()));

        public Task<List<string>> GetIllustPagesAsync(long illustId, CancellationToken ct = default) =>
            Task.FromResult(new List<string>());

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

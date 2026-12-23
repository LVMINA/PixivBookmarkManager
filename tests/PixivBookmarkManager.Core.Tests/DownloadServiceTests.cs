using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PixivBookmarkManager.Core.Data;
using PixivBookmarkManager.Core.Entities;
using PixivBookmarkManager.Core.Models;
using PixivBookmarkManager.Core.Services;
using Xunit;

namespace PixivBookmarkManager.Core.Tests;

public class DownloadServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly string _downloadRoot;
    private readonly FakeDownloadApiClient _fakeApi;
    private readonly DownloadService _downloadService;

    public DownloadServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _downloadRoot = Path.Combine(Path.GetTempPath(), $"pbm_dl_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_downloadRoot);

        _fakeApi = new FakeDownloadApiClient();

        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(opt => opt.UseSqlite(_connection));
        services.AddScoped<ISettingsService, SettingsService>();
        services.AddSingleton<IPixivApiClient>(_fakeApi);

        _provider = services.BuildServiceProvider();

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
            var cfg = db.AppConfigs.First(c => c.Id == 1);
            cfg.DownloadRoot = _downloadRoot;
            cfg.DownloadConcurrency = 2;
            db.SaveChanges();
        }

        _downloadService = new DownloadService(_provider.GetRequiredService<IServiceScopeFactory>());
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
        if (Directory.Exists(_downloadRoot))
        {
            Directory.Delete(_downloadRoot, recursive: true);
        }
    }

    private async Task WaitForDownloadCompletionAsync()
    {
        for (var i = 0; i < 200; i++)
        {
            if (!_downloadService.GetStatus().IsRunning)
            {
                return;
            }
            await Task.Delay(15);
        }
        throw new TimeoutException("Download did not finish in time.");
    }

    [Fact]
    public void BuildFfconcatContent_UsesInvariantCultureEscapesQuotesAndRejectsTraversal()
    {
        var tempDir = Path.Combine(_downloadRoot, "O'Connor_temp");
        Directory.CreateDirectory(tempDir);

        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var content = DownloadService.BuildFfconcatContent(tempDir, new List<PixivUgoiraFrame>
            {
                new("000'000.jpg", 125),
                new("000001.jpg", 50)
            });

            Assert.Contains("duration 0.1250", content);
            Assert.Contains("duration 0.0500", content);
            Assert.DoesNotContain("0,1250", content);
            Assert.Contains("file '000'\\''000.jpg'", content);
            Assert.EndsWith("file '000001.jpg'" + Environment.NewLine, content);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }

        Assert.Throws<InvalidOperationException>(() =>
            DownloadService.BuildFfconcatContent(tempDir, new List<PixivUgoiraFrame>
            {
                new("../outside.jpg", 100)
            }));
    }

    [Fact]
    public async Task BatchDownload_HandlesDuplicatePageIndexRowsWithoutCrashing()
    {
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            db.Artists.Add(new Artist { UserId = 42, UserName = "Artist", FolderName = "42_Artist", UpdatedAt = now });
            db.Illusts.Add(new Illust
            {
                IllustId = 555555,
                UserId = 42,
                Title = "DupPageTest",
                PageCount = 1,
                IsAvailable = true,
                IsDownloaded = false,
                CreateDate = now,
                SyncedAt = now
            });
            // Pre-existing duplicate PageIndex = 0 rows
            db.DownloadedFiles.AddRange(
                new DownloadedFile { IllustId = 555555, PageIndex = 0, RelativePath = "42_Artist\\555555_p0.jpg", FileSize = 10, DownloadedAt = now },
                new DownloadedFile { IllustId = 555555, PageIndex = 0, RelativePath = "42_Artist\\555555_p0.png", FileSize = 10, DownloadedAt = now });
            await db.SaveChangesAsync();
        }

        _fakeApi.Pages[555555] = new List<string> { "https://i.pximg.net/img-original/555555_p0.jpg" };

        await _downloadService.StartBatchDownloadAsync(new BatchDownloadRequest(new List<long> { 555555 }, SkipExisting: false));
        await WaitForDownloadCompletionAsync();

        var status = _downloadService.GetStatus();
        Assert.Equal(1, status.CompletedIllusts);
        Assert.Equal(0, status.FailedIllusts);
        Assert.Empty(status.RecentErrors);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rows = await db.DownloadedFiles.Where(f => f.IllustId == 555555).ToListAsync();
            Assert.Single(rows);
        }
    }

    [Fact]
    public async Task BatchDownload_UgoiraSkipExistingPersistsIsDownloadedState()
    {
        var artistDir = Path.Combine(_downloadRoot, "88_UgoiraArtist");
        Directory.CreateDirectory(artistDir);
        var existingMp4 = Path.Combine(artistDir, "777777_p0.mp4");
        await File.WriteAllBytesAsync(existingMp4, new byte[] { 1, 2, 3, 4 });

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            db.Artists.Add(new Artist { UserId = 88, UserName = "UgoiraArtist", UpdatedAt = now });
            db.Illusts.Add(new Illust
            {
                IllustId = 777777,
                UserId = 88,
                Title = "Anim",
                IllustType = 2,
                PageCount = 1,
                IsAvailable = true,
                IsDownloaded = false,
                CreateDate = now,
                SyncedAt = now
            });
            await db.SaveChangesAsync();
        }

        await _downloadService.StartBatchDownloadAsync(new BatchDownloadRequest(new List<long> { 777777 }, SkipExisting: true));
        await WaitForDownloadCompletionAsync();

        var status = _downloadService.GetStatus();
        Assert.Equal(1, status.SkippedIllusts);
        Assert.Equal(0, status.FailedIllusts);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var ill = await db.Illusts.Include(i => i.DownloadedFiles).SingleAsync(i => i.IllustId == 777777);
            Assert.True(ill.IsDownloaded);
            Assert.Single(ill.DownloadedFiles);
        }
    }

    [Fact]
    public async Task Reconcile_IgnoresNonMediaAndRequiresAllMangaPagesAndMatchesTemplateIds()
    {
        var artistDir = Path.Combine(_downloadRoot, "12345_Painter");
        Directory.CreateDirectory(artistDir);

        // .part and .txt must be ignored
        await File.WriteAllBytesAsync(Path.Combine(artistDir, "900001_p0.jpg.part"), new byte[] { 1, 2, 3 });
        await File.WriteAllTextAsync(Path.Combine(artistDir, "900001_notes.txt"), "hello");

        // Multi-page manga (2 pages): only page 0 exists -> must NOT be marked IsDownloaded = true
        await File.WriteAllBytesAsync(Path.Combine(artistDir, "900002_p0.jpg"), new byte[] { 1, 2, 3 });

        // Custom template with leading UserId and year before IllustId
        await File.WriteAllBytesAsync(Path.Combine(artistDir, "12345_2025年贺图_900003_p0.png"), new byte[] { 1, 2, 3 });

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            db.Artists.Add(new Artist { UserId = 12345, UserName = "Painter", UpdatedAt = now });
            db.Illusts.AddRange(
                new Illust { IllustId = 900001, UserId = 12345, Title = "PartOnly", PageCount = 1, IsDownloaded = false, CreateDate = now, SyncedAt = now },
                new Illust { IllustId = 900002, UserId = 12345, Title = "HalfManga", PageCount = 2, IsDownloaded = true, CreateDate = now, SyncedAt = now },
                new Illust { IllustId = 900003, UserId = 12345, Title = "CustomName", PageCount = 1, IsDownloaded = false, CreateDate = now, SyncedAt = now },
                new Illust { IllustId = 12345, UserId = 12345, Title = "IdCollidingWithUserId", PageCount = 1, IsDownloaded = false, CreateDate = now, SyncedAt = now });
            await db.SaveChangesAsync();
        }

        var result = await _downloadService.ReconcileLocalFilesAsync();

        Assert.Equal(2, result.ScannedFiles); // Only 900002_p0.jpg and 12345_2025年贺图_900003_p0.png
        Assert.Equal(1, result.MatchedIllusts); // Only 900003 is complete
        Assert.Equal(1, result.NewlyMarkedDownloaded); // 900003
        Assert.Equal(1, result.MarkedMissing); // 900002 incomplete -> marked false

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False((await db.Illusts.FindAsync(900001L))!.IsDownloaded);
            Assert.False((await db.Illusts.FindAsync(900002L))!.IsDownloaded);
            Assert.True((await db.Illusts.FindAsync(900003L))!.IsDownloaded);
            Assert.False((await db.Illusts.FindAsync(12345L))!.IsDownloaded);
        }
    }

    [Fact]
    public async Task Reconcile_MarksPreviouslyDownloadedMissingWhenRootDoesNotExist()
    {
        var missingRoot = Path.Combine(_downloadRoot, "non_existent_subdir");
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            db.AppConfigs.First(c => c.Id == 1).DownloadRoot = missingRoot;
            db.Artists.Add(new Artist { UserId = 1, UserName = "A", UpdatedAt = now });
            db.Illusts.Add(new Illust { IllustId = 111111, UserId = 1, Title = "Gone", PageCount = 1, IsDownloaded = true, CreateDate = now, SyncedAt = now });
            db.DownloadedFiles.Add(new DownloadedFile { IllustId = 111111, PageIndex = 0, RelativePath = "1_A\\111111_p0.jpg", FileSize = 10, DownloadedAt = now });
            await db.SaveChangesAsync();
        }

        var result = await _downloadService.ReconcileLocalFilesAsync();
        Assert.Equal(1, result.MarkedMissing);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False((await db.Illusts.FindAsync(111111L))!.IsDownloaded);
            Assert.Empty(await db.DownloadedFiles.ToListAsync());
        }
    }

    [Fact]
    public async Task BatchDownload_RejectsConcurrentStartAndPropagatesCancellation()
    {
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            db.Artists.Add(new Artist { UserId = 5, UserName = "Slow", UpdatedAt = now });
            db.Illusts.Add(new Illust { IllustId = 600001, UserId = 5, Title = "SlowWork", PageCount = 1, IsAvailable = true, CreateDate = now, SyncedAt = now });
            await db.SaveChangesAsync();
        }

        _fakeApi.Pages[600001] = new List<string> { "https://i.pximg.net/img-original/600001_p0.jpg" };
        _fakeApi.DownloadDelayMs = 5000;

        var startedFirst = await _downloadService.StartBatchDownloadAsync(new BatchDownloadRequest(new List<long> { 600001 }));
        var startedSecond = await _downloadService.StartBatchDownloadAsync(new BatchDownloadRequest(new List<long> { 600001 }));
        Assert.True(startedFirst);
        Assert.False(startedSecond);

        await Task.Delay(50);
        _downloadService.CancelDownload();
        await WaitForDownloadCompletionAsync();

        var status = _downloadService.GetStatus();
        Assert.Contains("下载任务已取消。", status.RecentErrors);
    }

    [Fact]
    public async Task BatchDownload_SkipExistingUsesTrackedLocalFilesWithoutCallingPixivApiEvenIfTemplateChanged()
    {
        var artistDir = Path.Combine(_downloadRoot, "55_OldArtist");
        Directory.CreateDirectory(artistDir);
        var existingPath = Path.Combine(artistDir, "old_name_700001_p0.jpg");
        await File.WriteAllBytesAsync(existingPath, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 });

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            // Change file template so new formatted name would NOT match existing filename
            db.AppConfigs.First(c => c.Id == 1).FileTemplate = "{UserId}_{IllustId}_p{PageIndex}_{Title}";
            db.Artists.Add(new Artist { UserId = 55, UserName = "OldArtist", FolderName = "55_OldArtist", UpdatedAt = now });
            db.Illusts.Add(new Illust
            {
                IllustId = 700001,
                UserId = 55,
                Title = "RenamedTitle",
                PageCount = 1,
                IsAvailable = true,
                IsDownloaded = true,
                CreateDate = now,
                SyncedAt = now
            });
            db.DownloadedFiles.Add(new DownloadedFile
            {
                IllustId = 700001,
                PageIndex = 0,
                RelativePath = Path.Combine("55_OldArtist", "old_name_700001_p0.jpg"),
                FileSize = 4,
                DownloadedAt = now
            });
            await db.SaveChangesAsync();
        }

        await _downloadService.StartBatchDownloadAsync(new BatchDownloadRequest(new List<long> { 700001 }, SkipExisting: true));
        await WaitForDownloadCompletionAsync();

        var status = _downloadService.GetStatus();
        Assert.Equal(1, status.SkippedIllusts);
        Assert.Equal(0, status.CompletedIllusts);
        Assert.Equal(0, _fakeApi.GetPagesCallCount);
        Assert.Equal(0, _fakeApi.DownloadCallCount);
    }

    private sealed class FakeDownloadApiClient : IPixivApiClient
    {
        public Dictionary<long, List<string>> Pages { get; } = new();
        public int DownloadDelayMs { get; set; }
        public int GetPagesCallCount { get; private set; }
        public int DownloadCallCount { get; private set; }

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default) =>
            Task.FromResult(new ConnectionTestResult(true, 1, "u", "ok"));

        public Task<ConnectionTestResult> TestConnectionAsync(string phpSessId, string proxyUrl, CancellationToken ct = default) =>
            Task.FromResult(new ConnectionTestResult(true, 1, "u", "ok"));

        public Task<PixivBookmarksPage> GetBookmarksPageAsync(long userId, string rest, int offset, int limit, CancellationToken ct = default) =>
            Task.FromResult(new PixivBookmarksPage(new List<PixivBookmarkWork>(), 0, new Dictionary<string, PixivTagTranslation>()));

        public Task<List<string>> GetIllustPagesAsync(long illustId, CancellationToken ct = default)
        {
            GetPagesCallCount++;
            return Task.FromResult(Pages.TryGetValue(illustId, out var list) ? list : new List<string>());
        }

        public Task<PixivUgoiraMeta> GetUgoiraMetaAsync(long illustId, CancellationToken ct = default) =>
            Task.FromResult(new PixivUgoiraMeta(string.Empty, new List<PixivUgoiraFrame>()));

        public Task<byte[]> DownloadBytesAsync(string url, CancellationToken ct = default) =>
            Task.FromResult(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 });

        public async Task<long> DownloadToFileAsync(string url, string destinationPath, CancellationToken ct = default)
        {
            DownloadCallCount++;
            if (DownloadDelayMs > 0)
            {
                await Task.Delay(DownloadDelayMs, ct);
            }
            var data = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
            await File.WriteAllBytesAsync(destinationPath, data, ct);
            return data.Length;
        }
    }
}

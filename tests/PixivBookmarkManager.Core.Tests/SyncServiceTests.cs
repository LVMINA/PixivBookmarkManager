using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PixivBookmarkManager.Core.Data;
using PixivBookmarkManager.Core.Models;
using PixivBookmarkManager.Core.Services;
using Xunit;

namespace PixivBookmarkManager.Core.Tests;

public class SyncServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly FakePixivApiClient _fakeApi;
    private readonly SyncService _syncService;

    public SyncServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _fakeApi = new FakePixivApiClient();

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
            cfg.PhpSessId = "12345_validtoken";
            cfg.SyncDelayMinMs = 0;
            cfg.SyncDelayMaxMs = 0;
            db.SaveChanges();
        }

        _syncService = new SyncService(_provider.GetRequiredService<IServiceScopeFactory>());
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private async Task WaitForSyncCompletionAsync()
    {
        for (var i = 0; i < 200; i++)
        {
            if (!_syncService.GetStatus().IsRunning)
            {
                return;
            }
            await Task.Delay(15);
        }
        throw new TimeoutException("Sync did not finish in time.");
    }

    [Fact]
    public async Task Sync_HandlesDuplicateIllustIdInSamePageWithoutCrash()
    {
        var work = MakeWork(1001, 50, "ArtistA", "TitleA", new List<string> { "tag1", "tag2" });
        _fakeApi.PagesByRest["show"] = new List<PixivBookmarksPage>
        {
            new(new List<PixivBookmarkWork> { work, work }, 2, new Dictionary<string, PixivTagTranslation>())
        };

        await _syncService.StartSyncAsync(new SyncRequest(Incremental: false, IncludePublic: true, IncludePrivate: false));
        await WaitForSyncCompletionAsync();

        var status = _syncService.GetStatus();
        Assert.Equal("completed", status.Phase);
        Assert.Null(status.LastError);

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ill = await db.Illusts.Include(i => i.IllustTags).SingleAsync(i => i.IllustId == 1001);
        Assert.Equal(2, ill.IllustTags.Count);
    }

    [Fact]
    public async Task Sync_PreservesHistoricalMetadataWhenSyncedWorkBecomesDeleted()
    {
        var initial = MakeWork(2001, 77, "OriginalArtist", "OriginalTitle", new List<string> { "cat", "girl" });
        _fakeApi.PagesByRest["show"] = new List<PixivBookmarksPage>
        {
            new(new List<PixivBookmarkWork> { initial }, 1, new Dictionary<string, PixivTagTranslation>())
        };

        await _syncService.StartSyncAsync(new SyncRequest(Incremental: false, IncludePublic: true, IncludePrivate: false));
        await WaitForSyncCompletionAsync();

        var masked = new PixivBookmarkWork(
            IllustId: 2001,
            UserId: 0,
            UserName: "unknown",
            Title: "-----",
            IllustType: 0,
            PageCount: 1,
            XRestrict: 0,
            BookmarkId: 900,
            ThumbUrl: string.Empty,
            Width: 0,
            Height: 0,
            IsAvailable: false,
            CreateDate: DateTime.UtcNow,
            Tags: new List<string>());

        _fakeApi.PagesByRest["show"] = new List<PixivBookmarksPage>
        {
            new(new List<PixivBookmarkWork> { masked }, 1, new Dictionary<string, PixivTagTranslation>())
        };

        await _syncService.StartSyncAsync(new SyncRequest(Incremental: false, IncludePublic: true, IncludePrivate: false));
        await WaitForSyncCompletionAsync();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ill = await db.Illusts
            .Include(i => i.Artist)
            .Include(i => i.IllustTags)
            .SingleAsync(i => i.IllustId == 2001);

        Assert.False(ill.IsAvailable);
        Assert.Equal(77, ill.UserId);
        Assert.Equal("OriginalArtist", ill.Artist.UserName);
        Assert.Equal("OriginalTitle", ill.Title);
        Assert.Equal(2, ill.IllustTags.Count);
    }

    [Fact]
    public async Task FullSync_PrunesUnbookmarkedWorksWhilePreservingVisibilityMoves()
    {
        var w1 = MakeWork(3001, 10, "A", "KeepPublic", new List<string> { "t1" });
        var w2 = MakeWork(3002, 10, "A", "MoveToPrivate", new List<string> { "t1" });
        var w3 = MakeWork(3003, 10, "A", "WillUnbookmark", new List<string> { "t1" });

        _fakeApi.PagesByRest["show"] = new List<PixivBookmarksPage>
        {
            new(new List<PixivBookmarkWork> { w1, w2, w3 }, 3, new Dictionary<string, PixivTagTranslation>())
        };
        _fakeApi.PagesByRest["hide"] = new List<PixivBookmarksPage>
        {
            new(new List<PixivBookmarkWork>(), 0, new Dictionary<string, PixivTagTranslation>())
        };

        await _syncService.StartSyncAsync(new SyncRequest(Incremental: false, IncludePublic: true, IncludePrivate: true));
        await WaitForSyncCompletionAsync();

        // Next full sync: w3 removed, w2 moved from show -> hide
        _fakeApi.PagesByRest["show"] = new List<PixivBookmarksPage>
        {
            new(new List<PixivBookmarkWork> { w1 }, 1, new Dictionary<string, PixivTagTranslation>())
        };
        _fakeApi.PagesByRest["hide"] = new List<PixivBookmarksPage>
        {
            new(new List<PixivBookmarkWork> { w2 }, 1, new Dictionary<string, PixivTagTranslation>())
        };

        await _syncService.StartSyncAsync(new SyncRequest(Incremental: false, IncludePublic: true, IncludePrivate: true));
        await WaitForSyncCompletionAsync();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var remaining = await db.Illusts.OrderBy(i => i.IllustId).ToListAsync();

        Assert.Equal(new long[] { 3001, 3002 }, remaining.Select(i => i.IllustId).ToArray());
        Assert.Equal("show", remaining[0].Visibility);
        Assert.Equal("hide", remaining[1].Visibility);
    }

    [Fact]
    public async Task StartSyncAsync_ReturnsFalseWhenAlreadyRunning()
    {
        _fakeApi.PageDelayMs = 500;
        _fakeApi.PagesByRest["show"] = new List<PixivBookmarksPage>
        {
            new(new List<PixivBookmarkWork> { MakeWork(4001, 1, "A", "T", new List<string>()) }, 1, new Dictionary<string, PixivTagTranslation>())
        };

        var first = await _syncService.StartSyncAsync(new SyncRequest(Incremental: true, IncludePublic: true, IncludePrivate: false));
        var second = await _syncService.StartSyncAsync(new SyncRequest(Incremental: true, IncludePublic: true, IncludePrivate: false));

        Assert.True(first);
        Assert.False(second);

        _syncService.CancelSync();
        await WaitForSyncCompletionAsync();
    }

    private static PixivBookmarkWork MakeWork(long id, long uid, string artist, string title, List<string> tags) => new(
        IllustId: id,
        UserId: uid,
        UserName: artist,
        Title: title,
        IllustType: 0,
        PageCount: 1,
        XRestrict: 0,
        BookmarkId: id * 10,
        ThumbUrl: $"https://i.pximg.net/c/250x250/{id}_p0.jpg",
        Width: 800,
        Height: 1000,
        IsAvailable: true,
        CreateDate: DateTime.UtcNow.AddDays(-1),
        Tags: tags);

    private sealed class FakePixivApiClient : IPixivApiClient
    {
        public Dictionary<string, List<PixivBookmarksPage>> PagesByRest { get; } = new();
        public int PageDelayMs { get; set; }

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default) =>
            Task.FromResult(new ConnectionTestResult(true, 12345, "Test", "ok"));

        public Task<ConnectionTestResult> TestConnectionAsync(string phpSessId, string proxyUrl, CancellationToken ct = default) =>
            Task.FromResult(new ConnectionTestResult(true, 12345, "Test", "ok"));

        public async Task<PixivBookmarksPage> GetBookmarksPageAsync(long userId, string rest, int offset, int limit, CancellationToken ct = default)
        {
            if (PageDelayMs > 0)
            {
                await Task.Delay(PageDelayMs, ct);
            }
            if (PagesByRest.TryGetValue(rest, out var pages) && pages.Count > 0)
            {
                var idx = offset / Math.Max(1, limit);
                if (idx < pages.Count)
                {
                    return pages[idx];
                }
            }
            return new PixivBookmarksPage(new List<PixivBookmarkWork>(), 0, new Dictionary<string, PixivTagTranslation>());
        }

        public Task<List<string>> GetIllustPagesAsync(long illustId, CancellationToken ct = default) =>
            Task.FromResult(new List<string>());

        public Task<PixivUgoiraMeta> GetUgoiraMetaAsync(long illustId, CancellationToken ct = default) =>
            Task.FromResult(new PixivUgoiraMeta(string.Empty, new List<PixivUgoiraFrame>()));

        public Task<byte[]> DownloadBytesAsync(string url, CancellationToken ct = default) =>
            Task.FromResult(Array.Empty<byte>());

        public Task<long> DownloadToFileAsync(string url, string destinationPath, CancellationToken ct = default) =>
            Task.FromResult(0L);
    }
}

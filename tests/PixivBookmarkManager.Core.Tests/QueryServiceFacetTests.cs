using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PixivBookmarkManager.Core.Data;
using PixivBookmarkManager.Core.Entities;
using PixivBookmarkManager.Core.Models;
using PixivBookmarkManager.Core.Services;
using Xunit;

namespace PixivBookmarkManager.Core.Tests;

public class QueryServiceFacetTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly QueryService _queryService;

    public QueryServiceFacetTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new AppDbContext(options);
        DatabaseInitializer.InitializeAsync(_db).GetAwaiter().GetResult();
        SeedData();

        _queryService = new QueryService(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private void SeedData()
    {
        var now = DateTime.UtcNow;

        var artist1 = new Artist { UserId = 1, UserName = "Alpha", FolderName = "1_Alpha", UpdatedAt = now };
        var artist2 = new Artist { UserId = 2, UserName = "Beta", FolderName = null, UpdatedAt = now };
        _db.Artists.AddRange(artist1, artist2);

        var tagCat = new Tag { Name = "猫", NameZh = "猫", NameEn = "cat", SearchText = "猫 cat" };
        var tagBlue = new Tag { Name = "青い目", NameZh = "蓝眼", NameEn = "blue eyes", SearchText = "青い目 蓝眼 blue eyes" };
        var tagLandscape = new Tag { Name = "風景", NameZh = "风景", NameEn = "landscape", SearchText = "風景 风景 landscape" };
        var tagR18 = new Tag { Name = "R-18", NameZh = "R-18", NameEn = "R-18", SearchText = "r-18" };
        var tagGirl = new Tag { Name = "女の子", NameZh = "女孩子", NameEn = "girl", SearchText = "女の子 女孩子 girl" };
        _db.Tags.AddRange(tagCat, tagBlue, tagLandscape, tagR18, tagGirl);

        var i1 = new Illust
        {
            IllustId = 101,
            UserId = 1,
            Title = "Cat Portrait",
            Visibility = "show",
            XRestrict = 0,
            IsDownloaded = true,
            BookmarkId = 400,
            CreateDate = now.AddDays(-1),
            SyncedAt = now
        };
        var i2 = new Illust
        {
            IllustId = 102,
            UserId = 1,
            Title = "Night Alley",
            Visibility = "hide",
            XRestrict = 1,
            IsDownloaded = false,
            BookmarkId = 300,
            CreateDate = now.AddDays(-2),
            SyncedAt = now
        };
        var i3 = new Illust
        {
            IllustId = 201,
            UserId = 2,
            Title = "Sunset Lake",
            Visibility = "show",
            XRestrict = 0,
            IsDownloaded = false,
            BookmarkId = 200,
            CreateDate = now.AddDays(-3),
            SyncedAt = now
        };
        var i4 = new Illust
        {
            IllustId = 202,
            UserId = 2,
            Title = "Blue Eyed Girl",
            Visibility = "show",
            XRestrict = 0,
            IsDownloaded = true,
            BookmarkId = 100,
            CreateDate = now.AddDays(-4),
            SyncedAt = now
        };
        _db.Illusts.AddRange(i1, i2, i3, i4);
        _db.SaveChanges();

        _db.IllustTags.AddRange(
            // 101: 猫, 青い目, 女の子
            new IllustTag { IllustId = 101, TagId = tagCat.TagId },
            new IllustTag { IllustId = 101, TagId = tagBlue.TagId },
            new IllustTag { IllustId = 101, TagId = tagGirl.TagId },
            // 102: 猫, R-18, 女の子
            new IllustTag { IllustId = 102, TagId = tagCat.TagId },
            new IllustTag { IllustId = 102, TagId = tagR18.TagId },
            new IllustTag { IllustId = 102, TagId = tagGirl.TagId },
            // 201: 風景
            new IllustTag { IllustId = 201, TagId = tagLandscape.TagId },
            // 202: 青い目, 女の子
            new IllustTag { IllustId = 202, TagId = tagBlue.TagId },
            new IllustTag { IllustId = 202, TagId = tagGirl.TagId }
        );
        _db.SaveChanges();
    }

    [Fact]
    public async Task QueryIllusts_FiltersByVisibilityXRestrictDownloadedAndSearch()
    {
        var showOnly = await _queryService.QueryIllustsAsync(new IllustQueryRequest { Visibility = "show" });
        Assert.Equal(3, showOnly.TotalCount);

        var r18Only = await _queryService.QueryIllustsAsync(new IllustQueryRequest { XRestrict = 1 });
        Assert.Single(r18Only.Items);
        Assert.Equal(102, r18Only.Items[0].IllustId);

        var downloadedOnly = await _queryService.QueryIllustsAsync(new IllustQueryRequest { IsDownloaded = true });
        Assert.Equal(2, downloadedOnly.TotalCount);

        var searchZh = await _queryService.QueryIllustsAsync(new IllustQueryRequest { Search = "风景" });
        Assert.Single(searchZh.Items);
        Assert.Equal(201, searchZh.Items[0].IllustId);
    }

    [Fact]
    public async Task QueryArtistGroups_ReturnsAccurateCounts()
    {
        var response = await _queryService.QueryArtistGroupsAsync(new IllustQueryRequest
        {
            IsDownloaded = true
        });

        Assert.Equal(2, response.TotalArtists);
        Assert.Equal(2, response.TotalIllusts);

        var alpha = response.Groups.Single(g => g.UserId == 1);
        Assert.Equal(1, alpha.MatchedCount);
        Assert.Equal(2, alpha.TotalCount);
        Assert.Equal(1, alpha.DownloadedCount);

        var beta = response.Groups.Single(g => g.UserId == 2);
        Assert.Equal(1, beta.MatchedCount);
        Assert.Equal(2, beta.TotalCount);
        Assert.Equal(1, beta.DownloadedCount);
    }

    [Fact]
    public async Task QueryTagFacets_AndModeComputesExactIntersectionCounts()
    {
        var facets = await _queryService.QueryTagFacetsAsync(new IllustQueryRequest
        {
            TagMode = "AND",
            IncludeTags = new List<string> { "猫" }
        });

        Assert.Equal(2, facets.MatchedIllustCount); // 101 and 102

        var cat = facets.Tags.Single(t => t.Name == "猫");
        Assert.True(cat.Selected);
        Assert.Equal(2, cat.Count);

        var girl = facets.Tags.Single(t => t.Name == "女の子");
        Assert.Equal(2, girl.Count);

        var blue = facets.Tags.Single(t => t.Name == "青い目");
        Assert.Equal(1, blue.Count); // only 101

        Assert.DoesNotContain(facets.Tags, t => t.Name == "風景");
    }

    [Fact]
    public async Task QueryTagFacets_OrModeKeepsCoverageCountsWhileMatchedCountReflectsUnion()
    {
        var facets = await _queryService.QueryTagFacetsAsync(new IllustQueryRequest
        {
            TagMode = "OR",
            IncludeTags = new List<string> { "風景" }
        });

        Assert.Equal(1, facets.MatchedIllustCount); // only 201 matches IncludeTags

        // In OR mode, other tags still show full base-set counts so users can toggle them
        var girl = facets.Tags.Single(t => t.Name == "女の子");
        Assert.Equal(3, girl.Count);

        var cat = facets.Tags.Single(t => t.Name == "猫");
        Assert.Equal(2, cat.Count);

        var landscape = facets.Tags.Single(t => t.Name == "風景");
        Assert.True(landscape.Selected);
        Assert.Equal(1, landscape.Count);
    }

    [Fact]
    public async Task QueryTagFacets_ExcludeTagsFiltersOutMatchingIllusts()
    {
        var facets = await _queryService.QueryTagFacetsAsync(new IllustQueryRequest
        {
            ExcludeTags = new List<string> { "R-18" }
        });

        Assert.Equal(3, facets.MatchedIllustCount); // excludes 102

        var cat = facets.Tags.Single(t => t.Name == "猫");
        Assert.Equal(1, cat.Count); // only 101 remains

        Assert.DoesNotContain(facets.Tags, t => t.Name == "R-18");
    }

    [Fact]
    public async Task QueryTagFacets_BilingualTagSearchMatchesJapaneseTagViaChinese()
    {
        var facets = await _queryService.QueryTagFacetsAsync(
            new IllustQueryRequest(),
            tagSearch: "蓝眼");

        var blue = Assert.Single(facets.Tags);
        Assert.Equal("青い目", blue.Name);
        Assert.Equal("蓝眼", blue.NameZh);
        Assert.Equal(2, blue.Count);
    }

    [Fact]
    public async Task QueryIllusts_SupportsFrontendSortByValues()
    {
        var byCreateDesc = await _queryService.QueryIllustsAsync(new IllustQueryRequest { SortBy = "create_desc" });
        Assert.Equal(new long[] { 101, 102, 201, 202 }, byCreateDesc.Items.Select(i => i.IllustId).ToArray());

        var byCreateAsc = await _queryService.QueryIllustsAsync(new IllustQueryRequest { SortBy = "create_asc" });
        Assert.Equal(new long[] { 202, 201, 102, 101 }, byCreateAsc.Items.Select(i => i.IllustId).ToArray());

        var byArtistAsc = await _queryService.QueryIllustsAsync(new IllustQueryRequest { SortBy = "artist_asc" });
        Assert.Equal(new long[] { 101, 102, 201, 202 }, byArtistAsc.Items.Select(i => i.IllustId).ToArray());

        var byArtistDesc = await _queryService.QueryIllustsAsync(new IllustQueryRequest { SortBy = "artist_desc" });
        Assert.Equal(new long[] { 201, 202, 101, 102 }, byArtistDesc.Items.Select(i => i.IllustId).ToArray());

        var groupsArtistDesc = await _queryService.QueryArtistGroupsAsync(new IllustQueryRequest { SortBy = "artist_desc" });
        Assert.Equal(new long[] { 2, 1 }, groupsArtistDesc.Groups.Select(g => g.UserId).ToArray());
    }

    [Fact]
    public async Task QueryIllusts_SearchMatchesIllustIdAndArtistUserId()
    {
        var byIllustId = await _queryService.QueryIllustsAsync(new IllustQueryRequest { Search = "102" });
        var single = Assert.Single(byIllustId.Items);
        Assert.Equal(102, single.IllustId);

        var byUserId = await _queryService.QueryIllustsAsync(new IllustQueryRequest { Search = "2" });
        Assert.Equal(2, byUserId.TotalCount);
        Assert.All(byUserId.Items, i => Assert.Equal(2, i.UserId));
    }

    [Fact]
    public async Task QueryArtistGroups_PaginatesArtistsAccurately()
    {
        var page1 = await _queryService.QueryArtistGroupsAsync(new IllustQueryRequest { Page = 1, PageSize = 1, SortBy = "artist_asc" });
        Assert.Equal(2, page1.TotalArtists);
        Assert.Equal(1, page1.Page);
        Assert.Equal(1, page1.PageSize);
        Assert.Single(page1.Groups);
        Assert.Equal(1, page1.Groups[0].UserId);

        var page2 = await _queryService.QueryArtistGroupsAsync(new IllustQueryRequest { Page = 2, PageSize = 1, SortBy = "artist_asc" });
        Assert.Equal(2, page2.TotalArtists);
        Assert.Equal(2, page2.Page);
        Assert.Single(page2.Groups);
        Assert.Equal(2, page2.Groups[0].UserId);
    }

    [Fact]
    public async Task QueryServices_AvailabilityFilterHidesAndShowsDeletedPlaceholders()
    {
        var now = DateTime.UtcNow;
        var unknownArtist = new Artist { UserId = 0, UserName = "-----", UpdatedAt = now };
        _db.Artists.Add(unknownArtist);
        var deletedPlaceholder = new Illust
        {
            IllustId = 999,
            UserId = 0,
            Title = "-----",
            Visibility = "hide",
            IsAvailable = false,
            BookmarkId = 500,
            CreateDate = now,
            SyncedAt = now
        };
        var deletedButWithArtist = new Illust
        {
            IllustId = 998,
            UserId = 1,
            Title = "Preserved Title",
            Visibility = "show",
            IsAvailable = false,
            BookmarkId = 499,
            CreateDate = now,
            SyncedAt = now
        };
        _db.Illusts.AddRange(deletedPlaceholder, deletedButWithArtist);
        await _db.SaveChangesAsync();

        // Default ("available") hides both unavailable items & UID 0 artist group
        var defaultFlat = await _queryService.QueryIllustsAsync(new IllustQueryRequest());
        Assert.Equal(4, defaultFlat.TotalCount);
        Assert.DoesNotContain(defaultFlat.Items, i => i.IllustId is 998 or 999);

        var defaultGroups = await _queryService.QueryArtistGroupsAsync(new IllustQueryRequest());
        Assert.Equal(2, defaultGroups.TotalArtists);
        Assert.DoesNotContain(defaultGroups.Groups, g => g.UserId == 0);

        var defaultFacets = await _queryService.QueryTagFacetsAsync(new IllustQueryRequest());
        Assert.Equal(4, defaultFacets.MatchedIllustCount);

        // "unavailable" shows only unavailable placeholders
        var unavailableOnly = await _queryService.QueryIllustsAsync(new IllustQueryRequest { Availability = "unavailable" });
        Assert.Equal(2, unavailableOnly.TotalCount);
        Assert.Equal(new long[] { 999, 998 }, unavailableOnly.Items.Select(i => i.IllustId).ToArray());

        // "all" shows everything including placeholders
        var allItems = await _queryService.QueryIllustsAsync(new IllustQueryRequest { Availability = "all" });
        Assert.Equal(6, allItems.TotalCount);
    }
}

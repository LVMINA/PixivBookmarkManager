using Microsoft.EntityFrameworkCore;
using PixivBookmarkManager.Core.Data;
using PixivBookmarkManager.Core.Entities;
using PixivBookmarkManager.Core.Models;

namespace PixivBookmarkManager.Core.Services;

public class QueryService : IQueryService
{
    private readonly AppDbContext _db;

    public QueryService(AppDbContext db)
    {
        _db = db;
    }

    public async Task<PagedResult<IllustDto>> QueryIllustsAsync(
        IllustQueryRequest request,
        CancellationToken ct = default)
    {
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 200);

        var query = ApplyFilters(_db.Illusts.AsNoTracking(), request, includeTagFilters: true);
        var totalCount = await query.CountAsync(ct);

        query = ApplySort(query, request.SortBy);

        var items = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Include(i => i.Artist)
            .Include(i => i.IllustTags)
                .ThenInclude(it => it.Tag)
            .AsSplitQuery()
            .ToListAsync(ct);

        var dtos = items.Select(ToDto).ToList();
        return new PagedResult<IllustDto>(dtos, totalCount, page, pageSize);
    }

    public async Task<ArtistGroupsResponse> QueryArtistGroupsAsync(
        IllustQueryRequest request,
        CancellationToken ct = default)
    {
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 200);

        var filteredQuery = ApplyFilters(_db.Illusts.AsNoTracking(), request, includeTagFilters: true);

        var totalIllusts = await filteredQuery.CountAsync(ct);
        var sortedArtistsQuery = (request.SortBy ?? "bookmark_desc").Trim().ToLowerInvariant() switch
        {
            "artist_asc" => filteredQuery
                .GroupBy(i => new { i.UserId, i.Artist.UserName })
                .Select(g => new { g.Key.UserId, g.Key.UserName, MatchedCount = g.Count() })
                .OrderBy(g => g.UserName)
                .ThenBy(g => g.UserId)
                .Select(g => new { g.UserId, g.MatchedCount }),
            "artist_desc" => filteredQuery
                .GroupBy(i => new { i.UserId, i.Artist.UserName })
                .Select(g => new { g.Key.UserId, g.Key.UserName, MatchedCount = g.Count() })
                .OrderByDescending(g => g.UserName)
                .ThenByDescending(g => g.UserId)
                .Select(g => new { g.UserId, g.MatchedCount }),
            _ => filteredQuery
                .GroupBy(i => i.UserId)
                .Select(g => new { UserId = g.Key, MatchedCount = g.Count() })
                .OrderByDescending(g => g.MatchedCount)
                .ThenBy(g => g.UserId)
        };

        var totalArtists = await sortedArtistsQuery.CountAsync(ct);
        var pagedArtists = await sortedArtistsQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var targetIds = pagedArtists.Select(a => a.UserId).ToList();
        if (targetIds.Count == 0)
        {
            return new ArtistGroupsResponse(new List<ArtistGroupDto>(), totalArtists, totalIllusts, page, pageSize);
        }

        var artists = await _db.Artists.AsNoTracking()
            .Where(a => targetIds.Contains(a.UserId))
            .ToDictionaryAsync(a => a.UserId, ct);

        var totalsBase = _db.Illusts.AsNoTracking()
            .Where(i => targetIds.Contains(i.UserId));
        totalsBase = ApplyAvailabilityFilter(totalsBase, request.Availability);

        var artistTotals = await totalsBase
            .GroupBy(i => i.UserId)
            .Select(g => new
            {
                UserId = g.Key,
                TotalCount = g.Count(),
                DownloadedCount = g.Count(i => i.IsDownloaded)
            })
            .ToDictionaryAsync(x => x.UserId, ct);

        var matchedIllusts = await ApplySort(
                filteredQuery.Where(i => targetIds.Contains(i.UserId)),
                request.SortBy)
            .Include(i => i.Artist)
            .Include(i => i.IllustTags)
                .ThenInclude(it => it.Tag)
            .AsSplitQuery()
            .ToListAsync(ct);

        var illustsByArtist = matchedIllusts
            .GroupBy(i => i.UserId)
            .ToDictionary(g => g.Key, g => g.Select(ToDto).ToList());

        var groups = new List<ArtistGroupDto>(pagedArtists.Count);
        foreach (var entry in pagedArtists)
        {
            artists.TryGetValue(entry.UserId, out var artist);
            artistTotals.TryGetValue(entry.UserId, out var stats);
            illustsByArtist.TryGetValue(entry.UserId, out var illusts);

            groups.Add(new ArtistGroupDto(
                UserId: entry.UserId,
                UserName: artist?.UserName ?? "unknown",
                FolderName: artist?.FolderName,
                MatchedCount: entry.MatchedCount,
                TotalCount: stats?.TotalCount ?? entry.MatchedCount,
                DownloadedCount: stats?.DownloadedCount ?? 0,
                Illusts: illusts ?? new List<IllustDto>()));
        }

        return new ArtistGroupsResponse(groups, totalArtists, totalIllusts, page, pageSize);
    }

    public async Task<TagFacetsResponse> QueryTagFacetsAsync(
        IllustQueryRequest request,
        string? tagSearch = null,
        int limit = 100,
        CancellationToken ct = default)
    {
        var effectiveLimit = Math.Clamp(limit, 1, 500);
        var isOrMode = string.Equals(request.TagMode, "OR", StringComparison.OrdinalIgnoreCase);

        var includeSet = NormalizeTagList(request.IncludeTags);

        var fullMatchedQuery = ApplyFilters(_db.Illusts.AsNoTracking(), request, includeTagFilters: true);
        var matchedIllustCount = await fullMatchedQuery.CountAsync(ct);

        // In AND mode, facets reflect exact intersection within fullMatchedQuery.
        // In OR mode, facets reflect coverage across base-filtered set (excluding IncludeTags)
        // so users can toggle multiple OR options without others vanishing to 0.
        var facetSourceIllusts = isOrMode
            ? ApplyFilters(_db.Illusts.AsNoTracking(), request, includeTagFilters: false)
            : fullMatchedQuery;

        var facetQuery = _db.IllustTags.AsNoTracking()
            .Where(it => facetSourceIllusts.Select(i => i.IllustId).Contains(it.IllustId))
            .Join(
                _db.Tags.AsNoTracking(),
                it => it.TagId,
                t => t.TagId,
                (it, t) => new { it.IllustId, t });

        if (!string.IsNullOrWhiteSpace(tagSearch))
        {
            var term = tagSearch.Trim().ToLowerInvariant();
            facetQuery = facetQuery.Where(x => x.t.SearchText.Contains(term));
        }

        var grouped = await facetQuery
            .GroupBy(x => new { x.t.TagId, x.t.Name, x.t.NameZh, x.t.NameEn })
            .Select(g => new
            {
                g.Key.TagId,
                g.Key.Name,
                g.Key.NameZh,
                g.Key.NameEn,
                Count = g.Count()
            })
            .ToListAsync(ct);

        var totalDistinctTags = grouped.Count;

        var items = grouped
            .Select(g => new TagFacetItemDto(
                TagId: g.TagId,
                Name: g.Name,
                NameZh: g.NameZh,
                NameEn: g.NameEn,
                Count: g.Count,
                Selected: includeSet.Contains(g.Name),
                Excluded: false))
            .OrderByDescending(t => t.Selected)
            .ThenByDescending(t => t.Count)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Take(effectiveLimit)
            .ToList();

        return new TagFacetsResponse(items, matchedIllustCount, totalDistinctTags);
    }

    private IQueryable<Illust> ApplyFilters(
        IQueryable<Illust> query,
        IllustQueryRequest request,
        bool includeTagFilters)
    {
        query = ApplyAvailabilityFilter(query, request.Availability);

        if (!string.IsNullOrWhiteSpace(request.Visibility))
        {
            var vis = request.Visibility.Trim().ToLowerInvariant();
            if (vis is "show" or "hide")
            {
                query = query.Where(i => i.Visibility == vis);
            }
        }

        if (request.XRestrict.HasValue)
        {
            query = query.Where(i => i.XRestrict == request.XRestrict.Value);
        }

        if (request.IsDownloaded.HasValue)
        {
            query = query.Where(i => i.IsDownloaded == request.IsDownloaded.Value);
        }

        if (request.ArtistId.HasValue)
        {
            query = query.Where(i => i.UserId == request.ArtistId.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var trimmed = request.Search.Trim();
            var term = trimmed.ToLowerInvariant();
            var hasNumericId = long.TryParse(trimmed, out var numericId);

            query = hasNumericId
                ? query.Where(i =>
                    i.IllustId == numericId ||
                    i.UserId == numericId ||
                    i.Title.ToLower().Contains(term) ||
                    i.Artist.UserName.ToLower().Contains(term) ||
                    i.IllustTags.Any(it => it.Tag.SearchText.Contains(term)))
                : query.Where(i =>
                    i.Title.ToLower().Contains(term) ||
                    i.Artist.UserName.ToLower().Contains(term) ||
                    i.IllustTags.Any(it => it.Tag.SearchText.Contains(term)));
        }

        // Always apply ExcludeTags (NOT)
        var excludeTags = NormalizeTagList(request.ExcludeTags);
        if (excludeTags.Count > 0)
        {
            foreach (var excluded in excludeTags)
            {
                var tag = excluded;
                query = query.Where(i => !i.IllustTags.Any(it => it.Tag.Name == tag));
            }
        }

        // Apply IncludeTags (AND / OR) only when requested
        if (includeTagFilters)
        {
            var includeTags = NormalizeTagList(request.IncludeTags);
            if (includeTags.Count > 0)
            {
                var isOr = string.Equals(request.TagMode, "OR", StringComparison.OrdinalIgnoreCase);
                if (isOr)
                {
                    query = query.Where(i => i.IllustTags.Any(it => includeTags.Contains(it.Tag.Name)));
                }
                else
                {
                    foreach (var included in includeTags)
                    {
                        var tag = included;
                        query = query.Where(i => i.IllustTags.Any(it => it.Tag.Name == tag));
                    }
                }
            }
        }

        return query;
    }

    private static IQueryable<Illust> ApplyAvailabilityFilter(IQueryable<Illust> query, string? availability)
    {
        var mode = (availability ?? "available").Trim().ToLowerInvariant();
        return mode switch
        {
            "all" => query,
            "unavailable" => query.Where(i => !i.IsAvailable || i.UserId <= 0 || i.Title == "-----"),
            _ => query.Where(i => i.IsAvailable && i.UserId > 0 && i.Title != "-----")
        };
    }

    private static IQueryable<Illust> ApplySort(IQueryable<Illust> query, string? sortBy)
    {
        return (sortBy ?? "bookmark_desc").Trim().ToLowerInvariant() switch
        {
            "bookmark_asc" => query.OrderBy(i => i.BookmarkId).ThenBy(i => i.IllustId),
            "create_desc" or "date_desc" => query.OrderByDescending(i => i.CreateDate).ThenByDescending(i => i.IllustId),
            "create_asc" or "date_asc" => query.OrderBy(i => i.CreateDate).ThenBy(i => i.IllustId),
            "artist_asc" => query.OrderBy(i => i.Artist.UserName).ThenBy(i => i.UserId).ThenByDescending(i => i.BookmarkId),
            "artist_desc" => query.OrderByDescending(i => i.Artist.UserName).ThenByDescending(i => i.UserId).ThenByDescending(i => i.BookmarkId),
            "illust_desc" => query.OrderByDescending(i => i.IllustId),
            "illust_asc" => query.OrderBy(i => i.IllustId),
            _ => query.OrderByDescending(i => i.BookmarkId).ThenByDescending(i => i.IllustId)
        };
    }

    private static HashSet<string> NormalizeTagList(List<string>? tags)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (tags is null)
        {
            return result;
        }

        foreach (var tag in tags)
        {
            var trimmed = tag?.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }

    private static IllustDto ToDto(Illust i) => new(
        IllustId: i.IllustId,
        UserId: i.UserId,
        UserName: i.Artist?.UserName ?? string.Empty,
        Title: i.Title,
        IllustType: i.IllustType,
        PageCount: i.PageCount,
        XRestrict: i.XRestrict,
        Visibility: i.Visibility,
        BookmarkId: i.BookmarkId,
        ThumbUrl: i.ThumbUrl,
        Width: i.Width,
        Height: i.Height,
        IsAvailable: i.IsAvailable,
        IsDownloaded: i.IsDownloaded,
        CreateDate: i.CreateDate,
        Tags: i.IllustTags
            .Where(it => it.Tag is not null)
            .Select(it => new IllustTagDto(it.Tag.TagId, it.Tag.Name, it.Tag.NameZh, it.Tag.NameEn))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList());
}

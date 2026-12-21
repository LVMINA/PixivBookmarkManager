using PixivBookmarkManager.Core.Models;

namespace PixivBookmarkManager.Core.Services;

public interface IQueryService
{
    Task<PagedResult<IllustDto>> QueryIllustsAsync(IllustQueryRequest request, CancellationToken ct = default);
    Task<ArtistGroupsResponse> QueryArtistGroupsAsync(IllustQueryRequest request, CancellationToken ct = default);
    Task<TagFacetsResponse> QueryTagFacetsAsync(
        IllustQueryRequest request,
        string? tagSearch = null,
        int limit = 100,
        CancellationToken ct = default);
}

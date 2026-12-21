using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PixivBookmarkManager.Core.Data;
using PixivBookmarkManager.Core.Entities;
using PixivBookmarkManager.Core.Models;

namespace PixivBookmarkManager.Core.Services;

public class SyncService : ISyncService
{
    private const int PageSize = 100;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ISqliteWriteLock _writeLock;
    private readonly object _stateLock = new();
    private CancellationTokenSource? _cts;

    private bool _isRunning;
    private string _phase = "idle";
    private int _processedCount;
    private int? _totalEstimated;
    private int _newCount;
    private int _updatedCount;
    private string? _lastError;
    private DateTime? _lastCompletedAt;

    public SyncService(IServiceScopeFactory scopeFactory, ISqliteWriteLock? writeLock = null)
    {
        _scopeFactory = scopeFactory;
        _writeLock = writeLock ?? new SqliteWriteLock();
    }

    public SyncStatusDto GetStatus()
    {
        lock (_stateLock)
        {
            return new SyncStatusDto(
                _isRunning,
                _phase,
                _processedCount,
                _totalEstimated,
                _newCount,
                _updatedCount,
                _lastError,
                _lastCompletedAt);
        }
    }

    public void CancelSync()
    {
        lock (_stateLock)
        {
            _cts?.Cancel();
        }
    }

    public Task<bool> StartSyncAsync(SyncRequest request, CancellationToken ct = default)
    {
        CancellationTokenSource runCts;
        lock (_stateLock)
        {
            if (_isRunning)
            {
                return Task.FromResult(false);
            }

            _isRunning = true;
            _phase = "starting";
            _processedCount = 0;
            _totalEstimated = null;
            _newCount = 0;
            _updatedCount = 0;
            _lastError = null;
            // Background sync must not be cancelled when the triggering HTTP POST completes.
            _cts = new CancellationTokenSource();
            runCts = _cts;
        }

        _ = Task.Run(() => RunSyncInternalAsync(request, runCts), CancellationToken.None);
        return Task.FromResult(true);
    }

    private async Task RunSyncInternalAsync(SyncRequest request, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            var apiClient = scope.ServiceProvider.GetRequiredService<IPixivApiClient>();

            var settings = await settingsService.GetSettingsAsync(token);
            var (phpSessId, _) = await settingsService.GetCredentialsAsync(token);
            if (!PixivApiClient.TryParseUserIdFromCookie(phpSessId, out var myUserId))
            {
                throw new InvalidOperationException("Invalid or missing PHPSESSID cookie.");
            }

            var modes = new List<string>();
            if (request.IncludePublic) modes.Add("show");
            if (request.IncludePrivate) modes.Add("hide");

            var estimatedTotal = 0;
            var seenIllustIds = new HashSet<long>();
            var completedFullModes = new HashSet<string>(StringComparer.Ordinal);

            foreach (var rest in modes)
            {
                token.ThrowIfCancellationRequested();
                UpdateState(phase: rest == "show" ? "syncing_public" : "syncing_private");

                var offset = 0;
                var modeTotal = 0;
                var firstPage = true;
                var stopIncremental = false;
                var reachedEnd = false;

                while (!stopIncremental)
                {
                    token.ThrowIfCancellationRequested();

                    var page = await apiClient.GetBookmarksPageAsync(myUserId, rest, offset, PageSize, token);
                    if (firstPage)
                    {
                        modeTotal = page.Total;
                        estimatedTotal += modeTotal;
                        UpdateState(totalEstimated: estimatedTotal);
                        firstPage = false;
                    }

                    if (page.Works.Count == 0)
                    {
                        reachedEnd = true;
                        break;
                    }

                    var (allExistingUnchanged, seenOnPage) = await UpsertPageAsync(page, rest, token);
                    foreach (var id in seenOnPage)
                    {
                        seenIllustIds.Add(id);
                    }

                    offset += page.Works.Count;
                    AddProcessedCount(page.Works.Count);

                    if (request.Incremental && allExistingUnchanged && offset >= PageSize)
                    {
                        stopIncremental = true;
                        break;
                    }

                    if (offset >= modeTotal)
                    {
                        reachedEnd = true;
                        break;
                    }

                    var minDelay = Math.Max(0, settings.SyncDelayMinMs);
                    var maxDelay = Math.Max(minDelay, settings.SyncDelayMaxMs);
                    if (maxDelay > 0)
                    {
                        var jitter = Random.Shared.Next(minDelay, maxDelay + 1);
                        await Task.Delay(jitter, token);
                    }
                }

                if (!request.Incremental && !stopIncremental && reachedEnd)
                {
                    completedFullModes.Add(rest);
                }
            }

            if (!request.Incremental && completedFullModes.Count > 0)
            {
                await PruneUnbookmarkedAsync(completedFullModes, seenIllustIds, token);
            }

            lock (_stateLock)
            {
                _phase = "completed";
                _lastCompletedAt = DateTime.UtcNow;
                _lastError = null;
            }
        }
        catch (OperationCanceledException)
        {
            UpdateState(phase: "cancelled", lastError: "Sync was cancelled.");
        }
        catch (Exception ex)
        {
            UpdateState(phase: "error", lastError: ex.Message);
        }
        finally
        {
            lock (_stateLock)
            {
                _isRunning = false;
                _cts?.Dispose();
                _cts = null;
            }
        }
    }

    private async Task<(bool AllExistingUnchanged, List<long> SeenIds)> UpsertPageAsync(
        PixivBookmarksPage page,
        string visibility,
        CancellationToken ct)
    {
        using var writeGuard = await _writeLock.AcquireAsync(ct);
        using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var now = DateTime.UtcNow;
            var addedCount = 0;
            var updatedCount = 0;
            var anyChanged = false;

            // Deduplicate works within a single page (can occur when bookmarks shift during pagination).
            var uniqueWorks = page.Works
                .GroupBy(w => w.IllustId)
                .Select(g => g.First())
                .ToList();

            var illustIds = uniqueWorks.Select(w => w.IllustId).ToList();
            var existingIllusts = await db.Illusts
                .Include(i => i.IllustTags)
                .Where(i => illustIds.Contains(i.IllustId))
                .ToDictionaryAsync(i => i.IllustId, ct);

            // Only create/update artists for newly discovered works or currently available works
            // (do not overwrite existing artist info when a synced work is later deleted/masked).
            var worksWithMetadata = uniqueWorks
                .Where(w => w.IsAvailable || !existingIllusts.ContainsKey(w.IllustId))
                .ToList();

            var artistIds = worksWithMetadata.Select(w => w.UserId).Distinct().ToList();
            var artists = await db.Artists
                .Where(a => artistIds.Contains(a.UserId))
                .ToDictionaryAsync(a => a.UserId, ct);

            foreach (var work in worksWithMetadata)
            {
                if (!artists.TryGetValue(work.UserId, out var artist))
                {
                    artist = new Artist
                    {
                        UserId = work.UserId,
                        UserName = string.IsNullOrWhiteSpace(work.UserName) ? "unknown" : work.UserName,
                        UpdatedAt = now
                    };
                    db.Artists.Add(artist);
                    artists[work.UserId] = artist;
                }
                else if (work.IsAvailable &&
                         !string.IsNullOrWhiteSpace(work.UserName) &&
                         !string.Equals(artist.UserName, work.UserName, StringComparison.Ordinal))
                {
                    artist.UserName = work.UserName;
                    artist.UpdatedAt = now;
                }
            }

            // Load existing tags referenced in works whose tags will be applied
            var tagNames = worksWithMetadata
                .SelectMany(w => w.Tags)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var tags = await db.Tags
                .Where(t => tagNames.Contains(t.Name))
                .ToDictionaryAsync(t => t.Name, StringComparer.Ordinal, ct);

            foreach (var tagName in tagNames)
            {
                page.TagTranslations.TryGetValue(tagName, out var trans);
                if (!tags.TryGetValue(tagName, out var tag))
                {
                    tag = new Tag
                    {
                        Name = tagName,
                        NameZh = trans?.Zh,
                        NameEn = trans?.En,
                        SearchText = BuildSearchText(tagName, trans?.Zh, trans?.En)
                    };
                    db.Tags.Add(tag);
                    tags[tagName] = tag;
                }
                else
                {
                    var changed = false;
                    if (!string.IsNullOrWhiteSpace(trans?.Zh) && string.IsNullOrWhiteSpace(tag.NameZh))
                    {
                        tag.NameZh = trans.Zh;
                        changed = true;
                    }
                    if (!string.IsNullOrWhiteSpace(trans?.En) && string.IsNullOrWhiteSpace(tag.NameEn))
                    {
                        tag.NameEn = trans.En;
                        changed = true;
                    }
                    if (changed)
                    {
                        tag.SearchText = BuildSearchText(tag.Name, tag.NameZh, tag.NameEn);
                    }
                }
            }

            await db.SaveChangesAsync(ct);

            foreach (var work in uniqueWorks)
            {
                if (!existingIllusts.TryGetValue(work.IllustId, out var illust))
                {
                    anyChanged = true;
                    illust = new Illust
                    {
                        IllustId = work.IllustId,
                        UserId = work.UserId,
                        Title = work.Title ?? string.Empty,
                        IllustType = work.IllustType,
                        PageCount = Math.Max(1, work.PageCount),
                        XRestrict = work.XRestrict,
                        Visibility = visibility,
                        BookmarkId = work.BookmarkId,
                        ThumbUrl = work.ThumbUrl ?? string.Empty,
                        Width = work.Width,
                        Height = work.Height,
                        IsAvailable = work.IsAvailable,
                        IsDownloaded = false,
                        CreateDate = work.CreateDate,
                        SyncedAt = now
                    };
                    db.Illusts.Add(illust);
                    existingIllusts[work.IllustId] = illust;
                    addedCount++;

                    ApplyIllustTags(db, illust, work.Tags, tags);
                }
                else if (!work.IsAvailable)
                {
                    // Preserve historical artist, title, thumb, dimensions, and tags when a work becomes unavailable/deleted.
                    var workChanged = illust.IsAvailable ||
                                      !string.Equals(illust.Visibility, visibility, StringComparison.Ordinal) ||
                                      (work.BookmarkId > 0 && illust.BookmarkId != work.BookmarkId);

                    illust.IsAvailable = false;
                    illust.Visibility = visibility;
                    if (work.BookmarkId > 0)
                    {
                        illust.BookmarkId = work.BookmarkId;
                    }
                    illust.SyncedAt = now;
                    updatedCount++;

                    if (workChanged)
                    {
                        anyChanged = true;
                    }
                }
                else
                {
                    var nextTitle = work.Title ?? illust.Title;
                    var nextPageCount = Math.Max(1, work.PageCount);
                    var nextBookmarkId = work.BookmarkId > 0 ? work.BookmarkId : illust.BookmarkId;
                    var nextThumbUrl = !string.IsNullOrWhiteSpace(work.ThumbUrl) ? work.ThumbUrl : illust.ThumbUrl;

                    var workChanged =
                        illust.UserId != work.UserId ||
                        !string.Equals(illust.Title, nextTitle, StringComparison.Ordinal) ||
                        illust.IllustType != work.IllustType ||
                        illust.PageCount != nextPageCount ||
                        illust.XRestrict != work.XRestrict ||
                        !string.Equals(illust.Visibility, visibility, StringComparison.Ordinal) ||
                        illust.BookmarkId != nextBookmarkId ||
                        !string.Equals(illust.ThumbUrl, nextThumbUrl, StringComparison.Ordinal) ||
                        illust.Width != work.Width ||
                        illust.Height != work.Height ||
                        !illust.IsAvailable;

                    illust.UserId = work.UserId;
                    illust.Title = nextTitle;
                    illust.IllustType = work.IllustType;
                    illust.PageCount = nextPageCount;
                    illust.XRestrict = work.XRestrict;
                    illust.Visibility = visibility;
                    illust.BookmarkId = nextBookmarkId;
                    illust.ThumbUrl = nextThumbUrl;
                    illust.Width = work.Width;
                    illust.Height = work.Height;
                    illust.IsAvailable = true;
                    illust.SyncedAt = now;
                    updatedCount++;

                    if (ApplyIllustTags(db, illust, work.Tags, tags) || workChanged)
                    {
                        anyChanged = true;
                    }
                }
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            lock (_stateLock)
            {
                _newCount += addedCount;
                _updatedCount += updatedCount;
            }

            return (!anyChanged, illustIds);
    }

    private static bool ApplyIllustTags(
        AppDbContext db,
        Illust illust,
        List<string> workTags,
        Dictionary<string, Tag> tags)
    {
        var desiredTagIds = workTags
            .Where(t => !string.IsNullOrWhiteSpace(t) && tags.ContainsKey(t))
            .Select(t => tags[t].TagId)
            .Distinct()
            .ToHashSet();

        var currentTagIds = illust.IllustTags.Select(it => it.TagId).ToHashSet();
        var tagsChanged = false;

        foreach (var removeIt in illust.IllustTags.Where(it => !desiredTagIds.Contains(it.TagId)).ToList())
        {
            illust.IllustTags.Remove(removeIt);
            db.IllustTags.Remove(removeIt);
            tagsChanged = true;
        }

        foreach (var addTagId in desiredTagIds.Where(id => !currentTagIds.Contains(id)))
        {
            var link = new IllustTag
            {
                IllustId = illust.IllustId,
                TagId = addTagId
            };
            illust.IllustTags.Add(link);
            db.IllustTags.Add(link);
            tagsChanged = true;
        }

        return tagsChanged;
    }

    private async Task PruneUnbookmarkedAsync(
        HashSet<string> completedFullModes,
        HashSet<long> seenIllustIds,
        CancellationToken ct)
    {
        using var writeGuard = await _writeLock.AcquireAsync(ct);
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var candidates = await db.Illusts
            .Where(i => completedFullModes.Contains(i.Visibility))
            .ToListAsync(ct);

        var stale = candidates.Where(i => !seenIllustIds.Contains(i.IllustId)).ToList();
        if (stale.Count == 0)
        {
            return;
        }

        db.Illusts.RemoveRange(stale);
        await db.SaveChangesAsync(ct);
    }

    private void AddProcessedCount(int delta)
    {
        lock (_stateLock)
        {
            _processedCount += delta;
        }
    }

    private static string BuildSearchText(string name, string? zh, string? en)
    {
        var parts = new List<string>(3) { name };
        if (!string.IsNullOrWhiteSpace(zh)) parts.Add(zh);
        if (!string.IsNullOrWhiteSpace(en)) parts.Add(en);
        return string.Join(" ", parts).ToLowerInvariant();
    }

    private void UpdateState(
        string? phase = null,
        int? processedCount = null,
        int? totalEstimated = null,
        string? lastError = null)
    {
        lock (_stateLock)
        {
            if (phase is not null) _phase = phase;
            if (processedCount.HasValue) _processedCount = processedCount.Value;
            if (totalEstimated.HasValue) _totalEstimated = totalEstimated.Value;
            if (lastError is not null) _lastError = lastError;
        }
    }
}

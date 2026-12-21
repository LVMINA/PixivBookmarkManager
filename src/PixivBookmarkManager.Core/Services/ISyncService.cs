using PixivBookmarkManager.Core.Models;

namespace PixivBookmarkManager.Core.Services;

public interface ISyncService
{
    SyncStatusDto GetStatus();
    Task<bool> StartSyncAsync(SyncRequest request, CancellationToken ct = default);
    void CancelSync();
}

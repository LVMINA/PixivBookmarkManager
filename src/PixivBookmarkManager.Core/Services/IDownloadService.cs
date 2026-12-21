using PixivBookmarkManager.Core.Models;

namespace PixivBookmarkManager.Core.Services;

public interface IDownloadService
{
    DownloadStatusDto GetStatus();
    Task<bool> StartBatchDownloadAsync(BatchDownloadRequest request, CancellationToken ct = default);
    void CancelDownload();
    Task<ReconcileResultDto> ReconcileLocalFilesAsync(CancellationToken ct = default);
}

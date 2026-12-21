namespace PixivBookmarkManager.Core.Services;

/// <summary>
/// Shared process-wide write serialization lock for SQLite to prevent SQLITE_BUSY
/// collisions across SyncService, DownloadService, and SettingsService.
/// </summary>
public interface ISqliteWriteLock
{
    Task<IDisposable> AcquireAsync(CancellationToken ct = default);
}

public sealed class SqliteWriteLock : ISqliteWriteLock, IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task<IDisposable> AcquireAsync(CancellationToken ct = default)
    {
        await _semaphore.WaitAsync(ct);
        return new Releaser(_semaphore);
    }

    public void Dispose()
    {
        _semaphore.Dispose();
    }

    private sealed class Releaser : IDisposable
    {
        private SemaphoreSlim? _semaphore;

        public Releaser(SemaphoreSlim semaphore)
        {
            _semaphore = semaphore;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _semaphore, null)?.Release();
        }
    }
}

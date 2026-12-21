using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PixivBookmarkManager.Core.Entities;

namespace PixivBookmarkManager.Core.Data;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(AppDbContext db, CancellationToken ct = default)
    {
        await db.Database.EnsureCreatedAsync(ct);

        if (db.Database.IsSqlite())
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
            }
            catch (SqliteException)
            {
                // In-memory SQLite databases do not support WAL mode.
            }

            try
            {
                await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=NORMAL;", ct);
                await db.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=5000;", ct);
                await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys=ON;", ct);
                // Idempotent cleanup of redundant composite index duplicating PRIMARY KEY (IllustId, TagId).
                await db.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS \"IX_IllustTags_IllustId_TagId\";", ct);
            }
            catch (SqliteException)
            {
                // Ignore pragma/DDL errors on constrained connections.
            }
        }

        var existing = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct);
        if (existing is null)
        {
            db.AppConfigs.Add(new AppConfig
            {
                Id = 1,
                PhpSessId = string.Empty,
                ProxyUrl = string.Empty,
                DownloadRoot = string.Empty,
                FolderTemplate = "{UserId}_{UserName}",
                FileTemplate = "{IllustId}_p{PageIndex}",
                FfmpegPath = "ffmpeg",
                UgoiraFormat = "mp4",
                DownloadConcurrency = 2,
                SyncDelayMinMs = 800,
                SyncDelayMaxMs = 1600,
                ListenPort = 18765,
                UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync(ct);
        }
    }

    public static void ClearConnectionPools()
    {
        try
        {
            SqliteConnection.ClearAllPools();
        }
        catch
        {
            // Ignore cleanup errors during process shutdown.
        }
    }
}

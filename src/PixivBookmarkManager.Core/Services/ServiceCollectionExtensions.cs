using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PixivBookmarkManager.Core.Data;

namespace PixivBookmarkManager.Core.Services;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddPixivBookmarkCore(
        this IServiceCollection services,
        string dbPath,
        string cacheRoot,
        string? pageCacheDir = null,
        string? dataDirectory = null)
    {
        var dbDir = Path.GetDirectoryName(Path.GetFullPath(dbPath));
        if (!string.IsNullOrWhiteSpace(dbDir))
        {
            Directory.CreateDirectory(dbDir);
        }

        Directory.CreateDirectory(cacheRoot);
        if (!string.IsNullOrWhiteSpace(pageCacheDir))
        {
            Directory.CreateDirectory(pageCacheDir);
        }

        services.AddSingleton(new StoragePaths(dbPath, cacheRoot, pageCacheDir, dataDirectory));
        services.AddSingleton<ISqliteWriteLock, SqliteWriteLock>();
        services.AddSingleton<IPixivHttpClientPool, PixivHttpClientPool>();
        services.AddSingleton<SqlitePragmaConnectionInterceptor>();

        services.AddDbContext<AppDbContext>((sp, options) =>
            options.UseSqlite($"Data Source={dbPath}")
                .AddInterceptors(sp.GetRequiredService<SqlitePragmaConnectionInterceptor>()));

        services.AddScoped<ISettingsService, SettingsService>();
        services.AddScoped<IPixivApiClient, PixivApiClient>();
        services.AddScoped<IQueryService, QueryService>();
        services.AddScoped<IPixivLoginCoordinator, UnsupportedPixivLoginCoordinator>();

        services.AddSingleton<IMediaProxyService, MediaProxyService>();
        services.AddSingleton<ISyncService, SyncService>();
        services.AddSingleton<IDownloadService, DownloadService>();

        return services;
    }
}

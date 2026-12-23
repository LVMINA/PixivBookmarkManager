using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PixivBookmarkManager.Core;
using PixivBookmarkManager.Core.Models;
using PixivBookmarkManager.Core.Services;

namespace PixivBookmarkManager.Host.Hosting;

public static class ApiEndpoints
{
    public static void MapPixivApiEndpoints(this WebApplication app, string serverUrl)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/health", () => Results.Ok(new
        {
            status = "ok",
            app = "PixivBookmarkManager",
            version = AppVersion.Current,
            url = serverUrl
        }));

        // Auth (Safe Interactive WebView2 Login & Logout)
        api.MapGet("/auth/capabilities", (IPixivLoginCoordinator loginCoordinator) =>
            Results.Ok(new AuthCapabilitiesDto(loginCoordinator.IsInteractiveLoginSupported)));

        api.MapPost("/auth/login", async (
            [FromBody] InteractiveLoginRequest? request,
            IPixivLoginCoordinator loginCoordinator,
            CancellationToken ct) =>
            Results.Ok(await loginCoordinator.LoginAsync(request?.ProxyUrl, ct)));

        api.MapPost("/auth/logout", async (
            IPixivLoginCoordinator loginCoordinator,
            CancellationToken ct) =>
        {
            await loginCoordinator.LogoutAsync(ct);
            return Results.Ok(new { success = true });
        });

        // Settings
        api.MapGet("/settings", async (ISettingsService settings, CancellationToken ct) =>
            Results.Ok(await settings.GetSettingsAsync(ct)));

        api.MapPut("/settings", async (
            [FromBody] SettingsDto dto,
            ISettingsService settings,
            CancellationToken ct) =>
            Results.Ok(await settings.UpdateSettingsAsync(dto, ct)));

        api.MapPost("/settings/test", async (
            [FromBody] SettingsDto? draft,
            ISettingsService settings,
            IPixivApiClient pixivClient,
            CancellationToken ct) =>
        {
            var (savedCookie, savedProxy) = await settings.GetCredentialsAsync(ct);
            var effectiveCookie = draft?.ClearCookie == true
                ? string.Empty
                : !string.IsNullOrWhiteSpace(draft?.PhpSessId)
                    ? draft.PhpSessId.Trim()
                    : savedCookie;
            var effectiveProxy = draft is not null
                ? (draft.ProxyUrl ?? string.Empty).Trim()
                : savedProxy;

            return Results.Ok(await pixivClient.TestConnectionAsync(effectiveCookie, effectiveProxy, ct));
        });

        // Sync
        api.MapGet("/sync/status", (ISyncService syncService) =>
            Results.Ok(syncService.GetStatus()));

        api.MapPost("/sync/start", async (
            [FromBody] SyncRequest? request,
            ISyncService syncService) =>
        {
            var started = await syncService.StartSyncAsync(request ?? new SyncRequest(), CancellationToken.None);
            if (!started)
            {
                return Results.Conflict(new
                {
                    error = "Conflict",
                    message = "同步任务正在运行中，请等待完成或先停止当前任务。",
                    status = syncService.GetStatus()
                });
            }
            return Results.Ok(syncService.GetStatus());
        });

        api.MapPost("/sync/cancel", (ISyncService syncService) =>
        {
            syncService.CancelSync();
            return Results.Ok(syncService.GetStatus());
        });

        // Gallery & Faceted Tag Query
        api.MapPost("/illusts/query", async (
            [FromBody] IllustQueryRequest? request,
            IQueryService queryService,
            CancellationToken ct) =>
            Results.Ok(await queryService.QueryIllustsAsync(request ?? new IllustQueryRequest(), ct)));

        api.MapPost("/artists/groups", async (
            [FromBody] IllustQueryRequest? request,
            IQueryService queryService,
            CancellationToken ct) =>
            Results.Ok(await queryService.QueryArtistGroupsAsync(request ?? new IllustQueryRequest(), ct)));

        api.MapPost("/tags/facets", async (
            [FromBody] IllustQueryRequest? request,
            [FromQuery] string? tagSearch,
            [FromQuery] int? limit,
            IQueryService queryService,
            CancellationToken ct) =>
            Results.Ok(await queryService.QueryTagFacetsAsync(
                request ?? new IllustQueryRequest(),
                tagSearch,
                Math.Clamp(limit ?? 200, 1, 500),
                ct)));

        // Downloads & Local Reconcile
        api.MapGet("/downloads/status", (IDownloadService downloadService) =>
            Results.Ok(downloadService.GetStatus()));

        api.MapPost("/downloads/start", async (
            [FromBody] BatchDownloadRequest? request,
            IDownloadService downloadService) =>
        {
            if (request?.IllustIds is null || request.IllustIds.Count == 0)
            {
                return Results.BadRequest(new
                {
                    error = "BadRequest",
                    message = "请至少选择一张作品进行下载。"
                });
            }

            var started = await downloadService.StartBatchDownloadAsync(request, CancellationToken.None);
            if (!started)
            {
                return Results.Conflict(new
                {
                    error = "Conflict",
                    message = "已有下载任务正在运行中，请等待完成或先停止当前任务。",
                    status = downloadService.GetStatus()
                });
            }
            return Results.Ok(downloadService.GetStatus());
        });

        api.MapPost("/downloads/open-folder", async (
            ISettingsService settingsService,
            CancellationToken ct) =>
        {
            var settings = await settingsService.GetSettingsAsync(ct);
            var root = SettingsService.ResolveEffectiveDownloadRoot(settings.DownloadRoot);
            Directory.CreateDirectory(root);

            if (!ProcessJobObject.TryLaunchDetachedExplorerTarget(root))
            {
                var psi = new ProcessStartInfo("explorer.exe")
                {
                    UseShellExecute = false
                };
                psi.ArgumentList.Add(root);
                Process.Start(psi);
            }

            return Results.Ok(new { path = root });
        });

        api.MapPost("/downloads/cancel", (IDownloadService downloadService) =>
        {
            downloadService.CancelDownload();
            return Results.Ok(downloadService.GetStatus());
        });

        api.MapPost("/downloads/reconcile", async (IDownloadService downloadService, CancellationToken ct) =>
            Results.Ok(await downloadService.ReconcileLocalFilesAsync(ct)));

        // Cache Management & Data Directory
        api.MapGet("/cache/stats", async (IMediaProxyService mediaProxy, CancellationToken ct) =>
            Results.Ok(await mediaProxy.GetCacheStatsAsync(ct)));

        api.MapPost("/cache/clear", async (IMediaProxyService mediaProxy, CancellationToken ct) =>
            Results.Ok(await mediaProxy.ClearAllCacheAsync(ct)));

        api.MapPost("/cache/open-data-dir", (StoragePaths storagePaths) =>
        {
            var dataDir = storagePaths.EffectiveDataDirectory;
            Directory.CreateDirectory(dataDir);

            if (!ProcessJobObject.TryLaunchDetachedExplorerTarget(dataDir))
            {
                var psi = new ProcessStartInfo("explorer.exe")
                {
                    UseShellExecute = false
                };
                psi.ArgumentList.Add(dataDir);
                Process.Start(psi);
            }

            return Results.Ok(new { path = dataDir });
        });

        // Lightbox Full-Resolution Media Detail + Local/Remote Streaming Proxy
        api.MapGet("/illusts/{illustId:long}/media", async (
            long illustId,
            IMediaProxyService mediaProxy,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            try
            {
                var detail = await mediaProxy.GetIllustMediaDetailAsync(illustId, ct);
                return detail is null ? Results.NotFound() : Results.Ok(detail);
            }
            catch (HttpRequestException ex)
            {
                return ex.StatusCode == HttpStatusCode.NotFound
                    ? Results.NotFound()
                    : Results.StatusCode(StatusCodes.Status502BadGateway);
            }
            catch (TaskCanceledException) when (!httpContext.RequestAborted.IsCancellationRequested)
            {
                return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
            }
        });

        api.MapGet("/media/local/{illustId:long}/{pageIndex:int}", async (
            long illustId,
            int pageIndex,
            IMediaProxyService mediaProxy,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var result = await mediaProxy.GetLocalMediaAsync(illustId, pageIndex, ct);
            if (result is null)
            {
                return Results.NotFound();
            }

            var ifNoneMatch = httpContext.Request.Headers.IfNoneMatch.FirstOrDefault();
            if (!string.IsNullOrEmpty(ifNoneMatch) &&
                string.Equals(ifNoneMatch.Trim(), result.ETag, StringComparison.Ordinal))
            {
                httpContext.Response.Headers.ETag = result.ETag;
                httpContext.Response.Headers.CacheControl = "private, max-age=3600";
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }

            httpContext.Response.Headers.CacheControl = "private, max-age=3600";
            httpContext.Response.Headers.ETag = result.ETag;
            // Enable HTTP Range requests (206 Partial Content) for smooth HTML5 video seeking/looping.
            return Results.File(result.FilePath, result.ContentType, enableRangeProcessing: true);
        });

        api.MapGet("/media/page/{illustId:long}/{pageIndex:int}", async (
            long illustId,
            int pageIndex,
            IMediaProxyService mediaProxy,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            try
            {
                var result = await mediaProxy.GetRemotePageImageAsync(illustId, pageIndex, ct);
                if (result is null)
                {
                    return Results.NotFound();
                }

                var ifNoneMatch = httpContext.Request.Headers.IfNoneMatch.FirstOrDefault();
                if (!string.IsNullOrEmpty(ifNoneMatch) &&
                    string.Equals(ifNoneMatch.Trim(), result.ETag, StringComparison.Ordinal))
                {
                    httpContext.Response.Headers.ETag = result.ETag;
                    httpContext.Response.Headers.CacheControl = "public, max-age=86400";
                    return Results.StatusCode(StatusCodes.Status304NotModified);
                }

                httpContext.Response.Headers.CacheControl = "public, max-age=86400";
                httpContext.Response.Headers.ETag = result.ETag;
                return Results.File(result.FilePath, result.ContentType, enableRangeProcessing: true);
            }
            catch (HttpRequestException ex)
            {
                return ex.StatusCode == HttpStatusCode.NotFound
                    ? Results.NotFound()
                    : Results.StatusCode(StatusCodes.Status502BadGateway);
            }
            catch (TaskCanceledException) when (!httpContext.RequestAborted.IsCancellationRequested)
            {
                return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
            }
        });

        // Thumbnail Proxy + Disk Cache
        api.MapGet("/media/thumb/{illustId:long}", async (
            long illustId,
            IMediaProxyService mediaProxy,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            try
            {
                var result = await mediaProxy.GetThumbnailAsync(illustId, ct);
                if (result is null)
                {
                    return Results.NotFound();
                }

                var ifNoneMatch = httpContext.Request.Headers.IfNoneMatch.FirstOrDefault();
                if (!string.IsNullOrEmpty(ifNoneMatch) &&
                    string.Equals(ifNoneMatch.Trim(), result.ETag, StringComparison.Ordinal))
                {
                    httpContext.Response.Headers.ETag = result.ETag;
                    httpContext.Response.Headers.CacheControl = "public, max-age=86400";
                    return Results.StatusCode(StatusCodes.Status304NotModified);
                }

                httpContext.Response.Headers.CacheControl = "public, max-age=86400";
                httpContext.Response.Headers.ETag = result.ETag;
                return Results.File(result.FilePath, result.ContentType);
            }
            catch (HttpRequestException ex)
            {
                return ex.StatusCode == HttpStatusCode.NotFound
                    ? Results.NotFound()
                    : Results.StatusCode(StatusCodes.Status502BadGateway);
            }
            catch (TaskCanceledException) when (!httpContext.RequestAborted.IsCancellationRequested)
            {
                return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
            }
        });
    }
}

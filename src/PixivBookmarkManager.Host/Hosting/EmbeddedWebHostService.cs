using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using PixivBookmarkManager.Core.Data;
using PixivBookmarkManager.Core.Services;

namespace PixivBookmarkManager.Host.Hosting;

public sealed class EmbeddedWebHostService : IAsyncDisposable
{
    private const int DefaultListenPort = 18765;

    private WebApplication? _app;

    public string ServerUrl { get; private set; } = string.Empty;
    public string DataDirectory { get; private set; } = string.Empty;

    public async Task<string> StartAsync(
        int? preferredPortOverride = null,
        bool useLocalAppData = false,
        bool enableInteractiveLogin = false,
        CancellationToken ct = default)
    {
        DataDirectory = ResolveDataDirectory(useLocalAppData);

        var thumbCacheDir = Path.Combine(DataDirectory, "cache", "thumbs");
        var pageCacheDir = Path.Combine(DataDirectory, "cache", "pages");
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(thumbCacheDir);
        Directory.CreateDirectory(pageCacheDir);

        var dbPath = Path.Combine(DataDirectory, "pixiv_bookmarks.db");
        var preferredPort = preferredPortOverride ?? ReadConfiguredListenPort(dbPath, DefaultListenPort);
        var port = FindAvailableLoopbackPort(preferredPort);
        ServerUrl = $"http://127.0.0.1:{port}";

        var allowedOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            $"http://127.0.0.1:{port}",
            $"http://localhost:{port}",
            "http://localhost:5173",
            "http://127.0.0.1:5173"
        };

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory
        });

        builder.Logging.ClearProviders();
        builder.Logging.AddDebug();
        builder.Logging.AddConsole();

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, port);
        });

        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        });

        builder.Services.AddCors(options =>
        {
            options.AddDefaultPolicy(policy =>
            {
                policy.WithOrigins("http://localhost:5173", "http://127.0.0.1:5173")
                      .AllowAnyHeader()
                      .AllowAnyMethod();
            });
        });

        builder.Services.AddPixivBookmarkCore(dbPath, thumbCacheDir, pageCacheDir, DataDirectory);
        if (enableInteractiveLogin)
        {
            builder.Services.AddSingleton<IPixivLoginCoordinator>(sp =>
                new WpfPixivLoginCoordinator(sp.GetRequiredService<IServiceScopeFactory>(), DataDirectory));
        }

        _app = builder.Build();

        // Initialize SQLite schema + WAL mode
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await DatabaseInitializer.InitializeAsync(db, ct);
        }

        // Global JSON exception boundary for API calls
        _app.Use(async (context, next) =>
        {
            try
            {
                await next();
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // Client disconnected
            }
            catch (ArgumentException ex)
            {
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(new { error = "BadRequest", message = ex.Message });
                }
            }
            catch (Exception ex)
            {
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    await context.Response.WriteAsJsonAsync(new { error = "InternalServerError", message = ex.Message });
                }
            }
        });

        // Localhost DNS-rebinding and cross-site CSRF protection
        _app.Use(async (context, next) =>
        {
            var host = context.Request.Host.Host;
            if (!IsLoopbackHost(host))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "Forbidden", message = "Disallowed Host header." });
                return;
            }

            if (context.Request.Path.StartsWithSegments("/api") &&
                IsMutatingMethod(context.Request.Method))
            {
                var secFetchSite = context.Request.Headers["Sec-Fetch-Site"].FirstOrDefault();
                if (string.Equals(secFetchSite, "cross-site", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new { error = "Forbidden", message = "Cross-site API mutation blocked." });
                    return;
                }

                var origin = context.Request.Headers.Origin.FirstOrDefault();
                if (!string.IsNullOrEmpty(origin) && !allowedOrigins.Contains(origin))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new { error = "Forbidden", message = "Disallowed Origin header." });
                    return;
                }
            }

            await next();
        });

        _app.UseCors();

        var fileProvider = ResolveStaticFileProvider();
        if (fileProvider is not null)
        {
            _app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
            _app.UseStaticFiles(new StaticFileOptions { FileProvider = fileProvider });
        }

        _app.MapPixivApiEndpoints(ServerUrl);

        // SPA fallback for client-side routes (non-/api paths)
        _app.MapFallback(async context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var indexFile = fileProvider?.GetFileInfo("index.html");
            if (indexFile is not null && indexFile.Exists)
            {
                context.Response.ContentType = "text/html; charset=utf-8";
                await using var stream = indexFile.CreateReadStream();
                await stream.CopyToAsync(context.Response.Body);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsync("Frontend assets not found. Run 'npm run build' in src/frontend.");
        });

        await _app.StartAsync(ct);
        return ServerUrl;
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        var app = Interlocked.Exchange(ref _app, null);
        if (app is null)
        {
            return;
        }

        try
        {
            // Immediately cancel active background sync & download jobs (including ffmpeg)
            app.Services.GetService<ISyncService>()?.CancelSync();
            app.Services.GetService<IDownloadService>()?.CancelDownload();
        }
        catch
        {
            // Ignore cancellation errors during shutdown
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2.5));
            await app.StopAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Bounded shutdown timeout reached (e.g. external browser keep-alive socket)
        }
        catch
        {
            // Continue disposing host cleanly
        }
        finally
        {
            try
            {
                await app.DisposeAsync();
            }
            catch
            {
                // Ignore dispose errors during shutdown
            }

            DatabaseInitializer.ClearConnectionPools();
        }
    }

    public void ShutdownSynchronously(TimeSpan timeout)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            Task.Run(() => StopAsync(cts.Token)).Wait(timeout);
        }
        catch
        {
            // Ensure shutdown never throws or hangs the UI thread
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private static IFileProvider? ResolveStaticFileProvider()
    {
        // Prefer physical wwwroot beside the exe during development / unpacked runs
        var physicalRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(physicalRoot) && File.Exists(Path.Combine(physicalRoot, "index.html")))
        {
            return new PhysicalFileProvider(physicalRoot);
        }

        // Fall back to assembly-embedded wwwroot resources in single-file / release builds
        var embedded = new AssemblyEmbeddedFileProvider(typeof(EmbeddedWebHostService).Assembly, "wwwroot");
        return embedded.HasAnyFiles ? embedded : null;
    }

    private static string ResolveDataDirectory(bool useLocalAppData)
    {
        var envDataDir = Environment.GetEnvironmentVariable("PIXIV_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(envDataDir))
        {
            return Path.GetFullPath(envDataDir.Trim());
        }

        if (!useLocalAppData)
        {
            // Default: keep data & caches alongside the executable (<appDir>\data) so users can see and manage them easily.
            var portableDir = Path.Combine(AppContext.BaseDirectory, "data");
            if (IsDirectoryWritable(portableDir))
            {
                return portableDir;
            }
        }

        // Fallback when the app directory is read-only (e.g. Program Files) or --appdata was explicitly passed.
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            return Path.Combine(localAppData, "PixivBookmarkManager");
        }

        return Path.Combine(AppContext.BaseDirectory, "data");
    }

    private static bool IsDirectoryWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probeFile = Path.Combine(directory, $".write_probe_{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(probeFile, Array.Empty<byte>());
            File.Delete(probeFile);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int ReadConfiguredListenPort(string dbPath, int fallbackPort)
    {
        if (!File.Exists(dbPath))
        {
            return fallbackPort;
        }

        try
        {
            using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT ListenPort FROM AppConfigs WHERE Id = 1 LIMIT 1;";
            var result = cmd.ExecuteScalar();
            if (result is long longPort && longPort is >= 1024 and <= 65535)
            {
                return (int)longPort;
            }
            if (result is int intPort && intPort is >= 1024 and <= 65535)
            {
                return intPort;
            }
        }
        catch
        {
            // Fall back to default port if DB is newly initializing or locked.
        }

        return fallbackPort;
    }

    private static bool IsLoopbackHost(string? host) =>
        string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(host, "[::1]", StringComparison.OrdinalIgnoreCase);

    private static bool IsMutatingMethod(string method) =>
        HttpMethods.IsPost(method) ||
        HttpMethods.IsPut(method) ||
        HttpMethods.IsPatch(method) ||
        HttpMethods.IsDelete(method);

    private static int FindAvailableLoopbackPort(int preferredPort)
    {
        var start = Math.Clamp(preferredPort, 1024, 65535);
        var maxCandidate = Math.Min(65535, start + 50);
        for (var candidate = start; candidate <= maxCandidate; candidate++)
        {
            try
            {
                using var listener = new TcpListener(IPAddress.Loopback, candidate);
                listener.Start();
                listener.Stop();
                return candidate;
            }
            catch (SocketException)
            {
                // Port in use, try next
            }
        }

        using var fallback = new TcpListener(IPAddress.Loopback, 0);
        fallback.Start();
        var port = ((IPEndPoint)fallback.LocalEndpoint).Port;
        fallback.Stop();
        return port;
    }
}

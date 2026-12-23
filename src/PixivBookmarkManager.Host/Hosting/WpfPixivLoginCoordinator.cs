using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using PixivBookmarkManager.Core.Models;
using PixivBookmarkManager.Core.Services;

namespace PixivBookmarkManager.Host.Hosting;

/// <summary>
/// Desktop WPF implementation of IPixivLoginCoordinator: opens an isolated WebView2 official
/// Pixiv login dialog on the UI dispatcher, extracts the verified PHPSESSID cookie without
/// ever touching or storing passwords, and persists it via Windows DPAPI encryption.
/// </summary>
public sealed class WpfPixivLoginCoordinator : IPixivLoginCoordinator, IDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly string _dataDirectory;
    private readonly SemaphoreSlim _loginGate = new(1, 1);

    public WpfPixivLoginCoordinator(IServiceScopeFactory scopeFactory, string dataDirectory)
    {
        _scopeFactory = scopeFactory;
        _dataDirectory = dataDirectory;
    }

    public bool IsInteractiveLoginSupported => Application.Current is not null;

    public async Task<ConnectionTestResult> LoginAsync(string? proxyUrlOverride = null, CancellationToken ct = default)
    {
        var app = Application.Current;
        if (app is null)
        {
            return new ConnectionTestResult(false, null, null, "桌面 UI 未就绪，无法打开登录窗口。");
        }

        if (!await _loginGate.WaitAsync(0, ct))
        {
            return new ConnectionTestResult(false, null, null, "登录窗口已打开，请先完成当前登录操作。");
        }

        try
        {
            string effectiveProxy;
            using (var scope = _scopeFactory.CreateScope())
            {
                var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
                var (_, savedProxy) = await settingsService.GetCredentialsAsync(ct);
                effectiveProxy = proxyUrlOverride is not null ? proxyUrlOverride.Trim() : savedProxy;
            }

            // Validate proxy URL upfront before launching WebView2.
            PixivHttpClientPool.ValidateAndParseProxyUrl(effectiveProxy);

            var dialogOutcome = await app.Dispatcher.InvokeAsync(() =>
            {
                var window = new PixivLoginWindow(
                    _dataDirectory,
                    effectiveProxy,
                    VerifySessionOnScopeAsync);

                if (app.MainWindow is not null && app.MainWindow.IsVisible)
                {
                    window.Owner = app.MainWindow;
                }

                var ok = window.ShowDialog() == true;
                return (ok, window.CapturedPhpSessId, window.VerificationResult);
            }).Task;

            if (!dialogOutcome.ok || string.IsNullOrWhiteSpace(dialogOutcome.CapturedPhpSessId))
            {
                return new ConnectionTestResult(false, null, null, "已取消登录。");
            }

            // Persist ONLY the newly captured PHPSESSID (encrypted via DPAPI in SettingsService)
            // without overwriting any unrelated unsaved settings.
            using (var scope = _scopeFactory.CreateScope())
            {
                var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
                var current = await settingsService.GetSettingsAsync(ct);
                current.PhpSessId = dialogOutcome.CapturedPhpSessId;
                current.ClearCookie = false;
                await settingsService.UpdateSettingsAsync(current, ct);
            }

            return dialogOutcome.VerificationResult ??
                   new ConnectionTestResult(true, null, null, "登录成功并已安全保存会话。");
        }
        finally
        {
            _loginGate.Release();
        }
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        using (var scope = _scopeFactory.CreateScope())
        {
            var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            var current = await settingsService.GetSettingsAsync(ct);
            current.ClearCookie = true;
            current.PhpSessId = string.Empty;
            await settingsService.UpdateSettingsAsync(current, ct);
        }

        // Best-effort cleanup of isolated WebView2 auth profile directories so switching accounts starts fresh.
        try
        {
            if (Directory.Exists(_dataDirectory))
            {
                foreach (var dir in Directory.EnumerateDirectories(_dataDirectory, "webview2_auth*"))
                {
                    try
                    {
                        Directory.Delete(dir, recursive: true);
                    }
                    catch
                    {
                        // Ignore locked files if OS is still releasing WebView2 helper process.
                    }
                }
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    private async Task<ConnectionTestResult> VerifySessionOnScopeAsync(
        string cookieValue,
        string proxyUrl,
        CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var apiClient = scope.ServiceProvider.GetRequiredService<IPixivApiClient>();
        return await apiClient.TestConnectionAsync(cookieValue, proxyUrl, ct);
    }

    public void Dispose()
    {
        _loginGate.Dispose();
    }
}

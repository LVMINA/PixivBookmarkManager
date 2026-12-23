using PixivBookmarkManager.Core.Models;

namespace PixivBookmarkManager.Core.Services;

/// <summary>
/// Coordinates safe interactive Pixiv login (e.g. via an embedded WebView2 official login window)
/// without ever storing or programmatically submitting user passwords.
/// </summary>
public interface IPixivLoginCoordinator
{
    bool IsInteractiveLoginSupported { get; }
    Task<ConnectionTestResult> LoginAsync(string? proxyUrlOverride = null, CancellationToken ct = default);
    Task LogoutAsync(CancellationToken ct = default);
}

public sealed class UnsupportedPixivLoginCoordinator : IPixivLoginCoordinator
{
    private readonly ISettingsService _settingsService;

    public UnsupportedPixivLoginCoordinator(ISettingsService settingsService)
    {
        _settingsService = settingsService;
    }

    public bool IsInteractiveLoginSupported => false;

    public Task<ConnectionTestResult> LoginAsync(string? proxyUrlOverride = null, CancellationToken ct = default)
    {
        return Task.FromResult(new ConnectionTestResult(
            Success: false,
            UserId: null,
            UserName: null,
            Message: "交互式官方登录窗口仅在桌面客户端模式下可用。请启动桌面窗口登录，或在「高级选项」中手动填入 PHPSESSID。"));
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        var current = await _settingsService.GetSettingsAsync(ct);
        current.ClearCookie = true;
        current.PhpSessId = string.Empty;
        await _settingsService.UpdateSettingsAsync(current, ct);
    }
}

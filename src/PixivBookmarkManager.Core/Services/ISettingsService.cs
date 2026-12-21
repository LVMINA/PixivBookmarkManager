using PixivBookmarkManager.Core.Models;

namespace PixivBookmarkManager.Core.Services;

public interface ISettingsService
{
    Task<SettingsDto> GetSettingsAsync(CancellationToken ct = default);
    Task<SettingsDto> UpdateSettingsAsync(SettingsDto dto, CancellationToken ct = default);
    Task<(string PhpSessId, string ProxyUrl)> GetCredentialsAsync(CancellationToken ct = default);
}

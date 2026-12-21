using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PixivBookmarkManager.Core.Data;
using PixivBookmarkManager.Core.Models;
using PixivBookmarkManager.Core.Services;
using PixivBookmarkManager.Core.Services.Helpers;
using Xunit;

namespace PixivBookmarkManager.Core.Tests;

public class SettingsServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly SqliteWriteLock _writeLock;
    private readonly SettingsService _service;

    public SettingsServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(new SqlitePragmaConnectionInterceptor())
            .Options;

        _db = new AppDbContext(options);
        DatabaseInitializer.InitializeAsync(_db).GetAwaiter().GetResult();
        _writeLock = new SqliteWriteLock();
        _service = new SettingsService(_db, _writeLock);
    }

    public void Dispose()
    {
        _writeLock.Dispose();
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task UpdateSettings_EncryptsCookieMasksDtoAndSupportsClear()
    {
        var updated = await _service.UpdateSettingsAsync(new SettingsDto
        {
            PhpSessId = "PHPSESSID=12345_secretvalue",
            ProxyUrl = "http://127.0.0.1:7890",
            FfmpegPath = "ffmpeg",
            ListenPort = 19000
        });

        Assert.True(updated.HasCookie);
        Assert.Equal(string.Empty, updated.PhpSessId);
        Assert.Equal(19000, updated.ListenPort);

        var rawStored = (await _db.AppConfigs.AsNoTracking().SingleAsync(c => c.Id == 1)).PhpSessId;
        if (OperatingSystem.IsWindows())
        {
            Assert.True(SecretProtector.IsProtected(rawStored));
            Assert.DoesNotContain("secretvalue", rawStored);
        }

        var (decryptedCookie, proxyUrl) = await _service.GetCredentialsAsync();
        Assert.Equal("12345_secretvalue", decryptedCookie);
        Assert.Equal("http://127.0.0.1:7890", proxyUrl);

        // Updating other settings with empty PhpSessId preserves existing cookie
        var second = await _service.UpdateSettingsAsync(new SettingsDto
        {
            PhpSessId = string.Empty,
            ProxyUrl = string.Empty,
            FfmpegPath = "ffmpeg",
            ListenPort = 18765
        });
        Assert.True(second.HasCookie);
        Assert.Equal("12345_secretvalue", (await _service.GetCredentialsAsync()).PhpSessId);

        // Explicit ClearCookie wipes it
        var cleared = await _service.UpdateSettingsAsync(new SettingsDto
        {
            ClearCookie = true,
            FfmpegPath = "ffmpeg",
            ListenPort = 18765
        });
        Assert.False(cleared.HasCookie);
        Assert.Equal(string.Empty, (await _service.GetCredentialsAsync()).PhpSessId);
    }

    [Fact]
    public async Task UpdateSettings_RejectsInvalidProxyAndNonFfmpegExecutables()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.UpdateSettingsAsync(new SettingsDto
        {
            ProxyUrl = "127.0.0.1:7890"
        }));

        await Assert.ThrowsAsync<ArgumentException>(() => _service.UpdateSettingsAsync(new SettingsDto
        {
            FfmpegPath = "cmd.exe"
        }));

        await Assert.ThrowsAsync<ArgumentException>(() => _service.UpdateSettingsAsync(new SettingsDto
        {
            FfmpegPath = "C:\\Windows\\System32\\powershell.exe"
        }));
    }

    [Fact]
    public async Task LegacyPlaintextCookieIsTransparentlyReadable()
    {
        var row = await _db.AppConfigs.SingleAsync(c => c.Id == 1);
        row.PhpSessId = "99999_legacyplain";
        await _db.SaveChangesAsync();

        var dto = await _service.GetSettingsAsync();
        Assert.True(dto.HasCookie);
        Assert.Equal(string.Empty, dto.PhpSessId);

        var (cookie, _) = await _service.GetCredentialsAsync();
        Assert.Equal("99999_legacyplain", cookie);
    }
}

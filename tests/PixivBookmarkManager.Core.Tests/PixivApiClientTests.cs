using PixivBookmarkManager.Core.Services;
using Xunit;

namespace PixivBookmarkManager.Core.Tests;

public class PixivApiClientTests
{
    [Theory]
    [InlineData("123456_abcdef", true, 123456)]
    [InlineData("PHPSESSID=98765_token123; path=/", true, 98765)]
    [InlineData("  phpsessid=42_xyz  ", true, 42)]
    [InlineData("123456", false, 0)]
    [InlineData("123456_", false, 0)]
    [InlineData("_token", false, 0)]
    [InlineData("", false, 0)]
    public void TryParseUserIdFromCookie_ValidatesAndNormalizesCookie(string raw, bool expectedOk, long expectedUserId)
    {
        var ok = PixivApiClient.TryParseUserIdFromCookie(raw, out var uid);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(expectedUserId, uid);
        }
    }

    [Theory]
    [InlineData("https://www.pixiv.net/ajax/user/123", true)]
    [InlineData("https://pixiv.net/ajax/user/123", true)]
    [InlineData("https://i.pximg.net/img-original/img/123_p0.jpg", false)]
    [InlineData("http://www.pixiv.net/ajax/user/123", false)]
    [InlineData("https://evil-pixiv.net/ajax/user/123", false)]
    public void CreateRequest_SendsCookieOnlyToHttpsPixivDomains(string url, bool shouldAttachCookie)
    {
        using var req = PixivApiClient.CreateRequest(url, "12345_secret");
        var hasCookie = req.Headers.TryGetValues("Cookie", out var values) &&
                        values.Any(v => v.Contains("PHPSESSID=12345_secret", StringComparison.Ordinal));

        Assert.Equal(shouldAttachCookie, hasCookie);
    }

    [Fact]
    public void PixivHttpClientPool_ReusesClientAndRejectsInvalidProxyUrl()
    {
        using var pool = new PixivHttpClientPool();

        var direct1 = pool.GetClient(string.Empty);
        var direct2 = pool.GetClient(null);
        Assert.Same(direct1, direct2);

        var proxy1 = pool.GetClient("http://127.0.0.1:7890");
        var proxy2 = pool.GetClient("http://127.0.0.1:7890/");
        Assert.Same(proxy1, proxy2);
        Assert.NotSame(direct1, proxy1);

        Assert.Throws<ArgumentException>(() => pool.GetClient("127.0.0.1:7890"));
        Assert.Throws<ArgumentException>(() => pool.GetClient("ftp://127.0.0.1:21"));
    }
}

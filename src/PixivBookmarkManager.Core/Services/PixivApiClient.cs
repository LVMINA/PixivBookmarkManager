using System.Net;
using System.Text.Json;
using PixivBookmarkManager.Core.Models;

namespace PixivBookmarkManager.Core.Services;

public class PixivApiClient : IPixivApiClient
{
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly ISettingsService _settingsService;
    private readonly IPixivHttpClientPool _clientPool;

    public PixivApiClient(ISettingsService settingsService, IPixivHttpClientPool clientPool)
    {
        _settingsService = settingsService;
        _clientPool = clientPool;
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
    {
        var (phpSessId, proxyUrl) = await _settingsService.GetCredentialsAsync(ct);
        return await TestConnectionAsync(phpSessId, proxyUrl, ct);
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(
        string phpSessId,
        string proxyUrl,
        CancellationToken ct = default)
    {
        var normalizedCookie = NormalizePhpSessId(phpSessId);
        if (string.IsNullOrWhiteSpace(normalizedCookie))
        {
            return new ConnectionTestResult(false, null, null, "PHPSESSID is not configured.");
        }

        if (!TryParseUserIdFromCookie(normalizedCookie, out var userId))
        {
            return new ConnectionTestResult(false, null, null, "Invalid PHPSESSID format. Expected '{userId}_...'.");
        }

        try
        {
            var client = _clientPool.GetClient(proxyUrl);

            // Private bookmarks (rest=hide) require valid authentication for this userId,
            // unlike /ajax/user/{userId} which returns public profile data even with an invalid/expired cookie.
            var authUrl = $"https://www.pixiv.net/ajax/user/{userId}/illusts/bookmarks?tag=&offset=0&limit=1&rest=hide&lang=zh";
            using var authResponse = await SendWithRetryAsync(
                client,
                () => CreateRequest(authUrl, normalizedCookie),
                HttpCompletionOption.ResponseContentRead,
                ct);
            var authJson = await authResponse.Content.ReadAsStringAsync(ct);

            if (!authResponse.IsSuccessStatusCode)
            {
                return new ConnectionTestResult(
                    false,
                    userId,
                    null,
                    $"Pixiv authentication check failed (HTTP {(int)authResponse.StatusCode}). Please verify PHPSESSID.");
            }

            using (var authDoc = JsonDocument.Parse(authJson))
            {
                var authRoot = authDoc.RootElement;
                var authError = authRoot.TryGetProperty("error", out var errProp) && errProp.GetBoolean();
                if (authError)
                {
                    var msg = authRoot.TryGetProperty("message", out var msgProp) ? msgProp.GetString() : "Authentication failed.";
                    return new ConnectionTestResult(false, userId, null, msg ?? "Authentication failed.");
                }

                if (!authRoot.TryGetProperty("body", out var authBody) ||
                    authBody.ValueKind != JsonValueKind.Object ||
                    !authBody.TryGetProperty("works", out _))
                {
                    return new ConnectionTestResult(false, userId, null, "Pixiv returned unexpected response; PHPSESSID may be expired.");
                }
            }

            // Authenticated! Optionally fetch display name from profile endpoint.
            string? userName = null;
            try
            {
                var profileUrl = $"https://www.pixiv.net/ajax/user/{userId}?lang=zh";
                using var profileResponse = await SendWithRetryAsync(
                    client,
                    () => CreateRequest(profileUrl, normalizedCookie),
                    HttpCompletionOption.ResponseContentRead,
                    ct);
                if (profileResponse.IsSuccessStatusCode)
                {
                    var profileJson = await profileResponse.Content.ReadAsStringAsync(ct);
                    using var profileDoc = JsonDocument.Parse(profileJson);
                    var profileRoot = profileDoc.RootElement;
                    if (!(profileRoot.TryGetProperty("error", out var pErr) && pErr.GetBoolean()) &&
                        profileRoot.TryGetProperty("body", out var body) &&
                        body.TryGetProperty("name", out var nameProp))
                    {
                        userName = nameProp.GetString();
                    }
                }
            }
            catch
            {
                // Display name lookup is best-effort once authentication succeeds.
            }

            return new ConnectionTestResult(true, userId, userName, "Connection and authentication succeeded.");
        }
        catch (Exception ex)
        {
            return new ConnectionTestResult(false, userId, null, ex.Message);
        }
    }

    public async Task<PixivBookmarksPage> GetBookmarksPageAsync(
        long userId,
        string rest,
        int offset,
        int limit,
        CancellationToken ct = default)
    {
        var (phpSessId, proxyUrl) = await _settingsService.GetCredentialsAsync(ct);
        var client = _clientPool.GetClient(proxyUrl);

        var url = $"https://www.pixiv.net/ajax/user/{userId}/illusts/bookmarks?tag=&offset={offset}&limit={limit}&rest={Uri.EscapeDataString(rest)}&lang=zh";
        using var response = await SendWithRetryAsync(
            client,
            () => CreateRequest(url, phpSessId),
            HttpCompletionOption.ResponseContentRead,
            ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("error", out var errProp) && errProp.GetBoolean())
        {
            var msg = root.TryGetProperty("message", out var msgProp) ? msgProp.GetString() : "Pixiv API error.";
            throw new InvalidOperationException(msg ?? "Pixiv API error.");
        }

        if (!root.TryGetProperty("body", out var body))
        {
            return new PixivBookmarksPage(new List<PixivBookmarkWork>(), 0, new Dictionary<string, PixivTagTranslation>());
        }

        var total = body.TryGetProperty("total", out var totalProp) ? totalProp.GetInt32() : 0;
        var works = new List<PixivBookmarkWork>();

        if (body.TryGetProperty("works", out var worksProp) && worksProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in worksProp.EnumerateArray())
            {
                var illustId = ReadLong(item, "id");
                if (illustId <= 0)
                {
                    continue;
                }

                var isMasked = item.TryGetProperty("isMasked", out var maskedProp) && maskedProp.ValueKind == JsonValueKind.True;
                var title = ReadString(item, "title");
                var thumbUrl = ReadString(item, "url");
                var authorId = ReadLong(item, "userId");
                var authorName = ReadString(item, "userName");
                var isDeletedPlaceholder = IsPlaceholderWork(isMasked, authorId, title, thumbUrl);
                if (authorId <= 0)
                {
                    authorId = 0;
                    if (string.IsNullOrWhiteSpace(authorName))
                    {
                        authorName = "unknown";
                    }
                }

                var bookmarkId = 0L;
                if (item.TryGetProperty("bookmarkData", out var bmData) && bmData.ValueKind == JsonValueKind.Object)
                {
                    bookmarkId = ReadLong(bmData, "id");
                }

                var tags = new List<string>();
                if (item.TryGetProperty("tags", out var tagsProp) && tagsProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var t in tagsProp.EnumerateArray())
                    {
                        var tagName = t.GetString();
                        if (!string.IsNullOrWhiteSpace(tagName))
                        {
                            tags.Add(tagName);
                        }
                    }
                }

                var createDate = DateTime.UtcNow;
                var createDateStr = ReadString(item, "createDate");
                if (!string.IsNullOrWhiteSpace(createDateStr) && DateTimeOffset.TryParse(createDateStr, out var dto))
                {
                    createDate = dto.UtcDateTime;
                }

                works.Add(new PixivBookmarkWork(
                    IllustId: illustId,
                    UserId: authorId,
                    UserName: authorName,
                    Title: title,
                    IllustType: ReadInt(item, "illustType"),
                    PageCount: Math.Max(1, ReadInt(item, "pageCount", 1)),
                    XRestrict: ReadInt(item, "xRestrict"),
                    BookmarkId: bookmarkId,
                    ThumbUrl: thumbUrl,
                    Width: ReadInt(item, "width"),
                    Height: ReadInt(item, "height"),
                    IsAvailable: !isDeletedPlaceholder,
                    CreateDate: createDate,
                    Tags: tags));
            }
        }

        var tagTranslations = new Dictionary<string, PixivTagTranslation>(StringComparer.Ordinal);
        if (body.TryGetProperty("tagTranslation", out var transProp) && transProp.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in transProp.EnumerateObject())
            {
                string? zh = null;
                string? en = null;
                if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    if (prop.Value.TryGetProperty("zh", out var zhProp) && zhProp.ValueKind == JsonValueKind.String)
                    {
                        zh = zhProp.GetString();
                    }
                    if (prop.Value.TryGetProperty("en", out var enProp) && enProp.ValueKind == JsonValueKind.String)
                    {
                        en = enProp.GetString();
                    }
                }

                tagTranslations[prop.Name] = new PixivTagTranslation(zh, en);
            }
        }

        return new PixivBookmarksPage(works, total, tagTranslations);
    }

    public async Task<List<string>> GetIllustPagesAsync(long illustId, CancellationToken ct = default)
    {
        var (phpSessId, proxyUrl) = await _settingsService.GetCredentialsAsync(ct);
        var client = _clientPool.GetClient(proxyUrl);

        var url = $"https://www.pixiv.net/ajax/illust/{illustId}/pages";
        using var response = await SendWithRetryAsync(
            client,
            () => CreateRequest(url, phpSessId),
            HttpCompletionOption.ResponseContentRead,
            ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("error", out var errProp) && errProp.GetBoolean())
        {
            var msg = root.TryGetProperty("message", out var msgProp) ? msgProp.GetString() : "Pixiv API error.";
            throw new InvalidOperationException(msg ?? "Pixiv API error.");
        }

        var urls = new List<string>();
        if (root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Array)
        {
            foreach (var page in body.EnumerateArray())
            {
                if (page.TryGetProperty("urls", out var urlsProp) &&
                    urlsProp.TryGetProperty("original", out var origProp) &&
                    origProp.ValueKind == JsonValueKind.String)
                {
                    var orig = origProp.GetString();
                    if (!string.IsNullOrWhiteSpace(orig))
                    {
                        urls.Add(orig);
                    }
                }
            }
        }

        return urls;
    }

    public async Task<PixivUgoiraMeta> GetUgoiraMetaAsync(long illustId, CancellationToken ct = default)
    {
        var (phpSessId, proxyUrl) = await _settingsService.GetCredentialsAsync(ct);
        var client = _clientPool.GetClient(proxyUrl);

        var url = $"https://www.pixiv.net/ajax/illust/{illustId}/ugoira_meta";
        using var response = await SendWithRetryAsync(
            client,
            () => CreateRequest(url, phpSessId),
            HttpCompletionOption.ResponseContentRead,
            ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("error", out var errProp) && errProp.GetBoolean())
        {
            var msg = root.TryGetProperty("message", out var msgProp) ? msgProp.GetString() : "Pixiv API error.";
            throw new InvalidOperationException(msg ?? "Pixiv API error.");
        }

        if (!root.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException($"Missing ugoira metadata body for illust {illustId}.");
        }

        var originalSrc = ReadString(body, "originalSrc");
        if (string.IsNullOrWhiteSpace(originalSrc))
        {
            originalSrc = ReadString(body, "src");
        }

        var frames = new List<PixivUgoiraFrame>();
        if (body.TryGetProperty("frames", out var framesProp) && framesProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in framesProp.EnumerateArray())
            {
                var file = ReadString(f, "file");
                var delay = ReadInt(f, "delay", 100);
                if (!string.IsNullOrWhiteSpace(file))
                {
                    frames.Add(new PixivUgoiraFrame(file, delay));
                }
            }
        }

        return new PixivUgoiraMeta(originalSrc, frames);
    }

    public async Task<byte[]> DownloadBytesAsync(string url, CancellationToken ct = default)
    {
        var (phpSessId, proxyUrl) = await _settingsService.GetCredentialsAsync(ct);
        var client = _clientPool.GetClient(proxyUrl);
        using var response = await SendWithRetryAsync(
            client,
            () => CreateRequest(url, phpSessId),
            HttpCompletionOption.ResponseContentRead,
            ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<long> DownloadToFileAsync(string url, string destinationPath, CancellationToken ct = default)
    {
        var (phpSessId, proxyUrl) = await _settingsService.GetCredentialsAsync(ct);
        var client = _clientPool.GetClient(proxyUrl);

        using var response = await SendWithRetryAsync(
            client,
            () => CreateRequest(url, phpSessId),
            HttpCompletionOption.ResponseHeadersRead,
            ct);
        response.EnsureSuccessStatusCode();

        await using var sourceStream = await response.Content.ReadAsStreamAsync(ct);
        await using var fileStream = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);

        await sourceStream.CopyToAsync(fileStream, ct);
        await fileStream.FlushAsync(ct);
        return fileStream.Length;
    }

    internal static bool IsPlaceholderWork(bool isMasked, long userId, string? title, string? thumbUrl)
    {
        if (isMasked || userId <= 0)
        {
            return true;
        }

        if (string.Equals(title?.Trim(), "-----", StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(thumbUrl))
        {
            if (thumbUrl.Contains("limit_unknown", StringComparison.OrdinalIgnoreCase) ||
                thumbUrl.Contains("pic_deleted", StringComparison.OrdinalIgnoreCase) ||
                thumbUrl.Contains("/common/images/no_image", StringComparison.OrdinalIgnoreCase) ||
                thumbUrl.Contains("s.pximg.net/www/images/common/no_profile", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static string NormalizePhpSessId(string? phpSessId)
    {
        if (string.IsNullOrWhiteSpace(phpSessId))
        {
            return string.Empty;
        }

        var trimmed = phpSessId.Trim();
        const string prefix = "PHPSESSID=";
        if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[prefix.Length..].Trim();
        }

        var semiIndex = trimmed.IndexOf(';');
        if (semiIndex >= 0)
        {
            trimmed = trimmed[..semiIndex].Trim();
        }

        return trimmed;
    }

    public static bool TryParseUserIdFromCookie(string phpSessId, out long userId)
    {
        userId = 0;
        var trimmed = NormalizePhpSessId(phpSessId);
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        var underscoreIndex = trimmed.IndexOf('_');
        if (underscoreIndex <= 0 || underscoreIndex >= trimmed.Length - 1)
        {
            return false;
        }

        var idPart = trimmed[..underscoreIndex];
        return long.TryParse(idPart, out userId) && userId > 0;
    }

    internal static bool ShouldSendPixivCookie(Uri uri) =>
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        (string.Equals(uri.Host, "pixiv.net", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".pixiv.net", StringComparison.OrdinalIgnoreCase));

    internal static HttpRequestMessage CreateRequest(string url, string? phpSessId)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException($"Invalid request URL: '{url}'.", nameof(url));
        }

        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
        request.Headers.TryAddWithoutValidation("Referer", "https://www.pixiv.net/");

        var normalizedCookie = NormalizePhpSessId(phpSessId);
        if (!string.IsNullOrEmpty(normalizedCookie) && ShouldSendPixivCookie(uri))
        {
            request.Headers.TryAddWithoutValidation("Cookie", $"PHPSESSID={normalizedCookie}");
        }

        return request;
    }

    private static bool IsTransientStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private static TimeSpan? ParseRetryAfterDelay(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is null)
        {
            return null;
        }

        if (retryAfter.Delta.HasValue)
        {
            var delta = retryAfter.Delta.Value;
            return delta < TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Math.Min(delta.TotalMilliseconds, 60_000));
        }

        if (retryAfter.Date.HasValue)
        {
            var delta = retryAfter.Date.Value - DateTimeOffset.UtcNow;
            return delta < TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Math.Min(delta.TotalMilliseconds, 60_000));
        }

        return null;
    }

    private static async Task<HttpResponseMessage> SendWithRetryAsync(
        HttpClient client,
        Func<HttpRequestMessage> requestFactory,
        HttpCompletionOption completionOption,
        CancellationToken ct)
    {
        const int maxRetries = 3;
        var delayMs = 1000;

        for (var attempt = 0; ; attempt++)
        {
            using var request = requestFactory();
            var response = await client.SendAsync(request, completionOption, ct);
            if (!IsTransientStatus(response.StatusCode) || attempt >= maxRetries)
            {
                return response;
            }

            var retryAfter = ParseRetryAfterDelay(response);
            response.Dispose();

            var wait = retryAfter ?? TimeSpan.FromMilliseconds(delayMs);
            await Task.Delay(wait, ct);
            delayMs *= 2;
        }
    }

    private static string ReadString(JsonElement el, string prop)
    {
        if (el.TryGetProperty(prop, out var p))
        {
            if (p.ValueKind == JsonValueKind.String)
            {
                return p.GetString() ?? string.Empty;
            }
            if (p.ValueKind == JsonValueKind.Number)
            {
                return p.GetRawText();
            }
        }
        return string.Empty;
    }

    private static long ReadLong(JsonElement el, string prop)
    {
        if (el.TryGetProperty(prop, out var p))
        {
            if (p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var val))
            {
                return val;
            }
            if (p.ValueKind == JsonValueKind.String && long.TryParse(p.GetString(), out var parsed))
            {
                return parsed;
            }
        }
        return 0;
    }

    private static int ReadInt(JsonElement el, string prop, int defaultValue = 0)
    {
        if (el.TryGetProperty(prop, out var p))
        {
            if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var val))
            {
                return val;
            }
            if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out var parsed))
            {
                return parsed;
            }
        }
        return defaultValue;
    }
}

using System.Net;

namespace PixivBookmarkManager.Core.Services;

/// <summary>
/// Manages long-lived pooled HttpClient instances keyed by proxy configuration,
/// preventing socket exhaustion (TIME_WAIT) and repeated TLS handshakes.
/// </summary>
public interface IPixivHttpClientPool : IDisposable
{
    HttpClient GetClient(string? proxyUrl);
}

public sealed class PixivHttpClientPool : IPixivHttpClientPool
{
    private static readonly HashSet<string> SupportedProxySchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "http", "https", "socks4", "socks4a", "socks5"
    };

    private readonly object _lock = new();
    private readonly Dictionary<string, HttpClient> _clients = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public static Uri? ValidateAndParseProxyUrl(string? proxyUrl)
    {
        if (string.IsNullOrWhiteSpace(proxyUrl))
        {
            return null;
        }

        var normalized = proxyUrl.Trim();
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var proxyUri) ||
            !SupportedProxySchemes.Contains(proxyUri.Scheme) ||
            string.IsNullOrWhiteSpace(proxyUri.Host))
        {
            throw new ArgumentException(
                $"Invalid proxy URL '{proxyUrl}'. Expected an absolute http/https/socks5 URI such as 'http://127.0.0.1:7890'.",
                nameof(proxyUrl));
        }

        return proxyUri;
    }

    public HttpClient GetClient(string? proxyUrl)
    {
        var parsedProxy = ValidateAndParseProxyUrl(proxyUrl);
        var key = parsedProxy?.AbsoluteUri ?? string.Empty;

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_clients.TryGetValue(key, out var existing))
            {
                return existing;
            }

            // Cap cached proxy configurations to avoid unbounded accumulation when testing drafts.
            if (_clients.Count >= 8)
            {
                var oldestKey = _clients.Keys.First();
                var oldestClient = _clients[oldestKey];
                _clients.Remove(oldestKey);
                oldestClient.Dispose();
            }

            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
                MaxConnectionsPerServer = 8,
                UseCookies = false
            };

            if (parsedProxy is not null)
            {
                handler.UseProxy = true;
                handler.Proxy = new WebProxy(parsedProxy);
            }
            else
            {
                handler.UseProxy = false;
            }

            var client = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(45)
            };

            _clients[key] = client;
            return client;
        }
    }

    public void Dispose()
    {
        List<HttpClient> toDispose;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            toDispose = _clients.Values.ToList();
            _clients.Clear();
        }

        foreach (var client in toDispose)
        {
            client.Dispose();
        }
    }
}

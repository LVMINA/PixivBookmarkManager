using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using PixivBookmarkManager.Core.Models;
using PixivBookmarkManager.Core.Services;
using PixivBookmarkManager.Host.Hosting;

namespace PixivBookmarkManager.Host;

public partial class PixivLoginWindow : Window
{
    private const string OfficialLoginUrl = "https://accounts.pixiv.net/login";

    private readonly string _dataDirectory;
    private readonly string _proxyUrl;
    private readonly Func<string, string, CancellationToken, Task<ConnectionTestResult>> _verifySessionAsync;
    private readonly DispatcherTimer _cookiePollTimer;
    private readonly CancellationTokenSource _windowCts = new();
    private readonly HashSet<string> _rejectedCookies = new(StringComparer.Ordinal);

    private bool _checkingCookie;
    private bool _loginSucceeded;

    public string? CapturedPhpSessId { get; private set; }
    public ConnectionTestResult? VerificationResult { get; private set; }

    public PixivLoginWindow(
        string dataDirectory,
        string proxyUrl,
        Func<string, string, CancellationToken, Task<ConnectionTestResult>> verifySessionAsync)
    {
        InitializeComponent();
        WindowChromeHelper.AttachDarkFramelessChrome(this);

        _dataDirectory = dataDirectory;
        _proxyUrl = proxyUrl ?? string.Empty;
        _verifySessionAsync = verifySessionAsync;

        ProxyBadgeText.Text = string.IsNullOrWhiteSpace(_proxyUrl)
            ? "网络：直连（可在设置中先填写代理再登录）"
            : $"代理：{_proxyUrl}";

        _cookiePollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1200)
        };
        _cookiePollTimer.Tick += async (_, _) => await TryCaptureVerifiedSessionAsync(isManualTrigger: false);

        Loaded += OnWindowLoaded;
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var profileDir = ResolveAuthProfileDirectory(_dataDirectory, _proxyUrl);
            Directory.CreateDirectory(profileDir);

            CoreWebView2EnvironmentOptions? options = null;
            if (!string.IsNullOrWhiteSpace(_proxyUrl))
            {
                options = new CoreWebView2EnvironmentOptions(
                    additionalBrowserArguments: $"--proxy-server={_proxyUrl}");
            }

            var env = await CoreWebView2Environment.CreateAsync(
                userDataFolder: profileDir,
                options: options);

            await LoginWebView.EnsureCoreWebView2Async(env);

            // Match the exact User-Agent used by PixivApiClient for session consistency.
            LoginWebView.CoreWebView2.Settings.UserAgent = PixivApiClient.DefaultUserAgent;
            LoginWebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
            LoginWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;

            LoginWebView.CoreWebView2.NavigationCompleted += async (_, _) =>
            {
                await TryCaptureVerifiedSessionAsync(isManualTrigger: false);
            };
            LoginWebView.CoreWebView2.SourceChanged += async (_, _) =>
            {
                await TryCaptureVerifiedSessionAsync(isManualTrigger: false);
            };

            LoginWebView.Source = new Uri(OfficialLoginUrl);
            _cookiePollTimer.Start();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"初始化官方登录窗口失败：{ex.Message}";
            CheckNowButton.IsEnabled = false;
        }
    }

    private async void OnCheckNowClick(object sender, RoutedEventArgs e)
    {
        await TryCaptureVerifiedSessionAsync(isManualTrigger: true);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private async Task TryCaptureVerifiedSessionAsync(bool isManualTrigger)
    {
        if (_checkingCookie || _loginSucceeded || LoginWebView.CoreWebView2 is null)
        {
            return;
        }

        _checkingCookie = true;
        if (isManualTrigger)
        {
            CheckNowButton.IsEnabled = false;
            StatusText.Text = "正在检测并验证官方登录会话...";
        }

        try
        {
            var cookies = await LoginWebView.CoreWebView2.CookieManager.GetCookiesAsync("https://www.pixiv.net");
            var sessionCookie = cookies.FirstOrDefault(c =>
                string.Equals(c.Name, "PHPSESSID", StringComparison.OrdinalIgnoreCase));

            if (sessionCookie is null || !PixivApiClient.TryParseUserIdFromCookie(sessionCookie.Value, out _))
            {
                if (isManualTrigger)
                {
                    StatusText.Text = "尚未检测到已登录的 Pixiv 会话，请先在页面中完成登录与验证。";
                }
                return;
            }

            var cookieValue = PixivApiClient.NormalizePhpSessId(sessionCookie.Value);
            if (!isManualTrigger && _rejectedCookies.Contains(cookieValue))
            {
                return;
            }

            StatusText.Text = "已检测到登录会话，正在验证只读收藏权限...";
            var result = await _verifySessionAsync(cookieValue, _proxyUrl, _windowCts.Token);

            if (result.Success)
            {
                _loginSucceeded = true;
                _cookiePollTimer.Stop();
                CapturedPhpSessId = cookieValue;
                VerificationResult = result;
                StatusText.Text = $"登录验证成功（{result.UserName ?? "Pixiv 用户"} / UID {result.UserId}），正在安全保存...";
                DialogResult = true;
                Close();
                return;
            }

            // Stale or expired cookie in auth profile: discard it so user can sign in cleanly.
            _rejectedCookies.Add(cookieValue);
            LoginWebView.CoreWebView2.CookieManager.DeleteCookie(sessionCookie);
            StatusText.Text = isManualTrigger
                ? $"会话校验未通过（{result.Message}），请确认代理可用并在页面中重新登录。"
                : "检测到旧的已失效会话，已自动清理，请在下方重新输入账号密码登录。";
        }
        catch (OperationCanceledException)
        {
            // Window closed during check
        }
        catch (Exception ex)
        {
            if (isManualTrigger)
            {
                StatusText.Text = $"校验登录态时出错：{ex.Message}";
            }
        }
        finally
        {
            _checkingCookie = false;
            if (!_loginSucceeded)
            {
                CheckNowButton.IsEnabled = true;
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _cookiePollTimer.Stop();
        _windowCts.Cancel();
        _windowCts.Dispose();
        try
        {
            LoginWebView.Dispose();
        }
        catch
        {
            // Ignore dispose errors if WebView2 was not initialized.
        }
        base.OnClosed(e);
    }

    internal static string ResolveAuthProfileDirectory(string dataDirectory, string proxyUrl)
    {
        if (string.IsNullOrWhiteSpace(proxyUrl))
        {
            return Path.Combine(dataDirectory, "webview2_auth");
        }

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(proxyUrl.Trim().ToLowerInvariant()));
        var suffix = Convert.ToHexString(hashBytes)[..8].ToLowerInvariant();
        return Path.Combine(dataDirectory, $"webview2_auth_{suffix}");
    }
}

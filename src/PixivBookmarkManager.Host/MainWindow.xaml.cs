using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using PixivBookmarkManager.Host.Hosting;

namespace PixivBookmarkManager.Host;

public partial class MainWindow : Window
{
    private readonly string _uiUrl;
    private readonly string _serverUrl;
    private readonly string _dataDirectory;

    public MainWindow(string uiUrl, string serverUrl, string dataDirectory)
    {
        InitializeComponent();
        _uiUrl = uiUrl;
        _serverUrl = serverUrl;
        _dataDirectory = dataDirectory;

        ServerUrlText.Text = $"本地服务：{_serverUrl}";
        Loaded += OnWindowLoaded;
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var userDataFolder = Path.Combine(_dataDirectory, "webview2");
            Directory.CreateDirectory(userDataFolder);

            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
            await WebView.EnsureCoreWebView2Async(env);

            WebView.CoreWebView2.Settings.AreDevToolsEnabled = true;
            WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;

            // Open target=_blank links (e.g. Pixiv original artwork pages) in system browser
            WebView.CoreWebView2.NewWindowRequested += (_, args) =>
            {
                if (!string.IsNullOrWhiteSpace(args.Uri))
                {
                    args.Handled = true;
                    OpenUrlInSystemBrowser(args.Uri);
                }
            };

            WebView.Source = new Uri(_uiUrl);
        }
        catch (Exception ex)
        {
            WebView.Visibility = Visibility.Collapsed;
            FallbackPanel.Visibility = Visibility.Visible;
            FallbackMessageText.Text =
                $"无法加载内置 WebView2（{ex.Message}）。\n\n后台服务已正常启动于 {_serverUrl}，你可以直接点击下方按钮在外部浏览器中使用完整功能。";
        }
    }

    private void OnReloadClick(object sender, RoutedEventArgs e)
    {
        WebView.CoreWebView2?.Reload();
    }

    private void OnOpenExternalBrowserClick(object sender, RoutedEventArgs e)
    {
        OpenUrlInSystemBrowser(_uiUrl);
    }

    private void OnOpenDevToolsClick(object sender, RoutedEventArgs e)
    {
        WebView.CoreWebView2?.OpenDevToolsWindow();
    }

    protected override void OnClosed(EventArgs e)
    {
        try
        {
            WebView.Dispose();
        }
        catch
        {
            // Ignore if WebView2 was not initialized
        }

        base.OnClosed(e);
    }

    private static void OpenUrlInSystemBrowser(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        if (ProcessJobObject.TryLaunchDetachedExplorerTarget(uri.AbsoluteUri))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch errors
        }
    }
}

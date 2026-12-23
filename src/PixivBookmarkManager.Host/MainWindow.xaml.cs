using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using PixivBookmarkManager.Core;
using PixivBookmarkManager.Core.Services;
using PixivBookmarkManager.Host.Hosting;

namespace PixivBookmarkManager.Host;

public partial class MainWindow : Window
{
    private static readonly Geometry MaximizeGeometry = Geometry.Parse("M 0.5,0.5 L 9.5,0.5 L 9.5,9.5 L 0.5,9.5 Z");
    private static readonly Geometry RestoreGeometry = Geometry.Parse("M 0.5,2.5 L 7.5,2.5 L 7.5,9.5 L 0.5,9.5 Z M 2.5,2.5 L 2.5,0.5 L 9.5,0.5 L 9.5,7.5 L 7.5,7.5");

    private readonly string _uiUrl;
    private readonly string _serverUrl;
    private readonly string _dataDirectory;

    public MainWindow(string uiUrl, string serverUrl, string dataDirectory)
    {
        InitializeComponent();
        WindowChromeHelper.AttachDarkFramelessChrome(this);

        _uiUrl = uiUrl;
        _serverUrl = serverUrl;
        _dataDirectory = dataDirectory;

        Title = $"Pixiv Bookmark Manager {AppVersion.Display}";
        VersionBadgeText.Text = AppVersion.Display;
        ServerUrlText.Text = _serverUrl.Replace("http://", string.Empty, StringComparison.OrdinalIgnoreCase);
        Loaded += OnWindowLoaded;
        StateChanged += OnWindowStateChanged;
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
            WebView.CoreWebView2.Settings.UserAgent = PixivApiClient.DefaultUserAgent;

            // Mark desktop host context so the embedded SPA hides duplicate brand header.
            await WebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                "document.documentElement.dataset.desktopHost = '1';");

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

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowRootBorder.BorderThickness = new Thickness(0);
            MaxRestoreIcon.Data = RestoreGeometry;
            MaxRestoreButton.ToolTip = "还原";
        }
        else
        {
            WindowRootBorder.BorderThickness = new Thickness(1);
            MaxRestoreIcon.Data = MaximizeGeometry;
            MaxRestoreButton.ToolTip = "最大化";
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private async void OnCopyServerUrlClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_serverUrl);
            var original = ServerUrlText.Text;
            ServerUrlText.Text = "已复制地址";
            await Task.Delay(1200);
            if (ServerUrlText.Text == "已复制地址")
            {
                ServerUrlText.Text = original;
            }
        }
        catch
        {
            // Ignore clipboard contention errors.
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

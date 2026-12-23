using System.Windows;
using PixivBookmarkManager.Host.Hosting;

namespace PixivBookmarkManager.Host;

public partial class App : Application
{
    private EmbeddedWebHostService? _webHost;
    private ProcessJobObject? _jobObject;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _jobObject = ProcessJobObject.AttachCurrentProcess();
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;

        try
        {
            var isDevMode = e.Args.Any(a => a.Equals("--dev", StringComparison.OrdinalIgnoreCase));
            var isHeadless = e.Args.Any(a => a.Equals("--headless", StringComparison.OrdinalIgnoreCase));
            var useLocalAppData = e.Args.Any(a => a.Equals("--appdata", StringComparison.OrdinalIgnoreCase));
            var portOverride = ParsePortOverride(e.Args);

            _webHost = new EmbeddedWebHostService();
            var serverUrl = await _webHost.StartAsync(
                preferredPortOverride: portOverride,
                useLocalAppData: useLocalAppData,
                enableInteractiveLogin: !isHeadless);

            if (isHeadless)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Console.CancelKeyPress += (_, cancelArgs) =>
                {
                    cancelArgs.Cancel = true;
                    Dispatcher.BeginInvoke(() => Shutdown(0));
                };
                return;
            }

            var uiUrl = isDevMode ? "http://localhost:5173" : serverUrl;
            var window = new MainWindow(uiUrl, serverUrl, _webHost.DataDirectory);
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"启动本地服务失败：{ex.Message}",
                "Pixiv Bookmark Manager",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        _webHost?.ShutdownSynchronously(TimeSpan.FromSeconds(3));
        base.OnExit(e);
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        _webHost?.ShutdownSynchronously(TimeSpan.FromSeconds(2));
    }

    private static int? ParsePortOverride(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--port", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(args[i + 1], out var port) &&
                port is >= 1024 and <= 65535)
            {
                return port;
            }
        }
        return null;
    }
}

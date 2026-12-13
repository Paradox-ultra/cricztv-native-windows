using System.Diagnostics;
using System.Windows;
using CricZTV.App.Services;
using CricZTV.App.Views;
using CricZTV.Core.Models;
using CricZTV.Core.Services;
using CricZTV.Core.Storage;

namespace CricZTV.App;

public partial class App : Application
{
    public static App CurrentApp => (App)Current;

    public CricZDatabase Database { get; private set; } = null!;
    public FeedClient FeedClient { get; private set; } = null!;
    public XtreamClient XtreamClient { get; private set; } = null!;
    public PlayerEngineService PlayerEngine { get; private set; } = null!;
    public AppSettings Settings { get; set; } = new();
    public AppConfig Config { get; set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Database = new CricZDatabase();
        FeedClient = new FeedClient(timeout: TimeSpan.FromSeconds(12));
        XtreamClient = new XtreamClient(FeedClient);
        PlayerEngine = new PlayerEngineService();
        Settings = Database.LoadSettings();

        if (e.Args.Contains("--verify", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var libVlc = PlayerEngine.EnsureLibVlc();
                using var testPlayer = new LibVLCSharp.Shared.MediaPlayer(libVlc);
                Shutdown(0);
            }
            catch
            {
                Shutdown(1);
            }
            return;
        }

        Config = new AppConfig
        {
            ApiHost = Settings.ApiHost
        };

        var splash = new SplashWindow();
        MainWindow = splash;
        splash.Show();
    }

    public void OpenMainWindow()
    {
        var main = new MainWindow();
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();
    }

    public void LaunchPlayer(
        string title,
        string streamUrl,
        IReadOnlyList<string>? linkNames = null,
        LiveEventItem? eventContext = null,
        IReadOnlyList<ChannelItem>? relatedChannels = null,
        IReadOnlyList<StreamLinkItem>? linkItems = null)
    {
        if (Settings.FloatingPlayerEnabled)
        {
            PlayerEngine.OpenFloatingPlayer(title, streamUrl, Settings, relatedChannels);
            return;
        }

        var player = new PlayerWindow(title, streamUrl, linkNames, eventContext, relatedChannels, linkItems);
        player.Show();
    }

    public static void OpenExternalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch { /* ignore shell open failure */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Database.SaveSettings(Settings);
        PlayerEngine.Dispose();
        FeedClient.Dispose();
        base.OnExit(e);
    }
}

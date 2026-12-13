using System.Net.NetworkInformation;
using System.Windows;
using CricZTV.Core.Models;
using CricZTV.Core.Parsers;

namespace CricZTV.App.Views;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await ProbeBackendAsync();
    }

    private async Task ProbeBackendAsync()
    {
        LoadingLayout.Visibility = Visibility.Visible;
        ErrorLayout.Visibility = Visibility.Collapsed;

        if (!NetworkInterface.GetIsNetworkAvailable())
        {
            ShowError("No active internet connection detected. You can still use local M3U playlists or retry.");
            return;
        }

        var apiHost = App.CurrentApp.Settings.ApiHost;
        var targetUrl = !string.IsNullOrWhiteSpace(App.CurrentApp.Settings.CustomFeedUrl)
            ? App.CurrentApp.Settings.CustomFeedUrl.Trim()
            : apiHost.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || apiHost.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? apiHost
                : AppConfig.ResolveEndpointUrl(apiHost, "app.txt");

        StatusLabel.Text = $"Connecting to {targetUrl} ...";

        var result = await App.CurrentApp.FeedClient.GetTextAsync(targetUrl);
        if (result.IsSuccess && !string.IsNullOrWhiteSpace(result.Data))
        {
            try
            {
                var trimmed = result.Data.TrimStart();
                if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
                {
                    var cfg = JsonFeedParser.ParseAppConfig(result.Data, apiHost);
                    App.CurrentApp.Config = cfg;
                    LaunchMain();
                    return;
                }
            }
            catch
            {
                // Fall through to honest error display
            }
        }

        var reason = result.ErrorMessage ?? "Remote endpoint did not return valid CricZ configuration JSON.";
        ShowError($"Backend at {targetUrl} is unavailable ({reason}).\n\nYou can continue in Local / IPTV Mode to use Playlists, Xtream Codes, Favourites, and Network Streams.");
    }

    private void ShowError(string message)
    {
        LoadingLayout.Visibility = Visibility.Collapsed;
        ErrorLayout.Visibility = Visibility.Visible;
        ErrorDetailsText.Text = message;
    }

    private void LaunchMain()
    {
        App.CurrentApp.OpenMainWindow();
        Close();
    }

    private async void Retry_Click(object sender, RoutedEventArgs e) => await ProbeBackendAsync();

    private void ContinueLocal_Click(object sender, RoutedEventArgs e)
    {
        App.CurrentApp.Config.IsBackendConnected = false;
        App.CurrentApp.Config.BackendStatusMessage = ErrorDetailsText.Text;
        LaunchMain();
    }

    private void Website_Click(object sender, RoutedEventArgs e) =>
        App.OpenExternalUrl(App.CurrentApp.Config.WebUrl);

    private void Telegram_Click(object sender, RoutedEventArgs e) =>
        App.OpenExternalUrl(App.CurrentApp.Config.TelegramUrl);

    private void Exit_Click(object sender, RoutedEventArgs e) =>
        Application.Current.Shutdown();
}

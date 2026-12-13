using System.Windows;
using System.Windows.Controls;
using CricZTV.Core.Models;

namespace CricZTV.App.Views.Dialogs;

public enum SettingsDialogKind
{
    ForceLowQuality,
    FloatingPlayer,
    BackendFeed
}

public partial class SettingsDialogsWindow : Window
{
    private readonly SettingsDialogKind _kind;
    private readonly AppSettings _settings;

    public SettingsDialogsWindow(SettingsDialogKind kind, AppSettings settings)
    {
        InitializeComponent();
        _kind = kind;
        _settings = settings;

        switch (kind)
        {
            case SettingsDialogKind.ForceLowQuality:
                DialogTitle.Text = "Video Quality";
                Title = "Force Low Quality";
                DialogDescription.Text = "Restrict adaptive streams to lower resolution (<= 480p) to reduce bandwidth usage.";
                QualityPanel.Visibility = Visibility.Visible;
                ForceLowQualityCheck.IsChecked = settings.ForceLowQuality;
                break;

            case SettingsDialogKind.FloatingPlayer:
                DialogTitle.Text = "Floating Player";
                Title = "Floating Player";
                DialogDescription.Text = "Enable this option to directly play streams in a borderless always-on-top floating window.";
                FloatingPanel.Visibility = Visibility.Visible;
                FloatingEnabledCheck.IsChecked = settings.FloatingPlayerEnabled;
                MultiFloatingCombo.SelectedIndex = Math.Clamp(settings.MultiFloatingMax - 1, 0, 4);
                break;

            case SettingsDialogKind.BackendFeed:
                DialogTitle.Text = "Backend & Feed Configuration";
                Title = "Backend & Feed Settings";
                DialogDescription.Text = "Configure the CricZ-compatible API host or a custom JSON feed endpoint. Note: the original APK's default endpoint (hshshebegge.store) is currently offline and proprietary paths are encrypted inside libaarvik.so.";
                BackendPanel.Visibility = Visibility.Visible;
                ApiHostBox.Text = settings.ApiHost;
                CustomFeedBox.Text = settings.CustomFeedUrl ?? string.Empty;
                TvModeCheck.IsChecked = settings.TvNavigationMode;
                break;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        switch (_kind)
        {
            case SettingsDialogKind.ForceLowQuality:
                _settings.ForceLowQuality = ForceLowQualityCheck.IsChecked == true;
                break;
            case SettingsDialogKind.FloatingPlayer:
                _settings.FloatingPlayerEnabled = FloatingEnabledCheck.IsChecked == true;
                if (MultiFloatingCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out var max))
                    _settings.MultiFloatingMax = Math.Clamp(max, 1, 5);
                break;
            case SettingsDialogKind.BackendFeed:
                var host = ApiHostBox.Text.Trim();
                if (!string.IsNullOrWhiteSpace(host)) _settings.ApiHost = host;
                _settings.CustomFeedUrl = CustomFeedBox.Text.Trim();
                _settings.TvNavigationMode = TvModeCheck.IsChecked == true;
                break;
        }

        App.CurrentApp.Database.SaveSettings(_settings);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

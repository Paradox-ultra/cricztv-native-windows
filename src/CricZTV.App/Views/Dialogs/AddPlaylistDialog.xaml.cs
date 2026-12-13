using System.Windows;
using CricZTV.Core.Models;
using Microsoft.Win32;

namespace CricZTV.App.Views.Dialogs;

public partial class AddPlaylistDialog : Window
{
    private readonly bool _isXtream;
    private readonly bool _isFileMode;
    public PlaylistEntry ResultEntry { get; private set; } = new();

    public AddPlaylistDialog(string dialogTitle, PlaylistEntry? existing = null, bool isXtream = false, bool isFileMode = false)
    {
        InitializeComponent();
        _isXtream = existing?.IsXtream ?? isXtream;
        _isFileMode = existing?.IsLocalFile ?? isFileMode;
        HeaderText.Text = dialogTitle;
        Title = dialogTitle;

        if (_isXtream)
        {
            UrlLabel.Text = "Server URL (e.g. http://host:port)";
            XtreamPanel.Visibility = Visibility.Visible;
        }
        else if (_isFileMode)
        {
            UrlLabel.Text = "Local M3U / M3U8 File Path";
            BrowseBtn.Visibility = Visibility.Visible;
        }

        if (existing != null)
        {
            ResultEntry = new PlaylistEntry
            {
                Id = existing.Id,
                Title = existing.Title,
                UrlOrPath = existing.UrlOrPath,
                Username = existing.Username,
                Password = existing.Password
            };
            TitleBox.Text = existing.Title;
            UrlBox.Text = existing.UrlOrPath;
            UsernameBox.Text = existing.Username;
            PasswordBox.Text = existing.Password;
        }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select M3U / M3U8 Playlist",
            Filter = "Playlist files (*.m3u;*.m3u8;*.txt)|*.m3u;*.m3u8;*.txt|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
        {
            UrlBox.Text = dlg.FileName;
            if (string.IsNullOrWhiteSpace(TitleBox.Text))
                TitleBox.Text = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        var url = UrlBox.Text.Trim();
        var user = UsernameBox.Text.Trim();
        var pass = PasswordBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(title))
        {
            ErrorText.Text = "Enter playlist title.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        if (string.IsNullOrWhiteSpace(url))
        {
            ErrorText.Text = "Enter playlist URL or file path.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        if (_isXtream && (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(pass)))
        {
            ErrorText.Text = "Enter Xtream Codes username and password.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        ResultEntry.Title = title;
        ResultEntry.UrlOrPath = url;
        ResultEntry.Username = _isXtream ? user : string.Empty;
        ResultEntry.Password = _isXtream ? pass : string.Empty;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

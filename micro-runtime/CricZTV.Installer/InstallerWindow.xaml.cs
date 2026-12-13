using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using CricZTV.Installer.Services;
using CricZTV.RuntimeCore.Services;
using Microsoft.Win32;

namespace CricZTV.Installer;

public partial class InstallerWindow : Window
{
    public InstallerWindow()
    {
        InitializeComponent();
        InstallDirBox.Text = InstallerEngine.DefaultInstallDir;

        var localApk = InstallerEngine.LocateLocalApk();
        ApkPathBox.Text = localApk ?? "(Will download verified base.apk from GitHub Release if not selected)";

        Loaded += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            EnableDarkTitle(hwnd);

            var whpx = WhpxDetector.Inspect();
            if (whpx.IsWindows64Bit && whpx.WhpxDllPresent)
            {
                WhpxStatusText.Text = "✓ Windows Hypervisor Platform (WHPX) detected — ready for lag-free hardware execution.";
            }
            else
            {
                WhpxStatusText.Text = $"⚠ {whpx.Summary} Installation will proceed, and CricZ TV will guide you on enabling WHPX before launch.";
            }
        };
    }

    private void BrowseDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select CricZ TV Install Folder" };
        if (dlg.ShowDialog() == true)
        {
            InstallDirBox.Text = dlg.FolderName;
        }
    }

    private void BrowseApk_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select Original CricZ TV base.apk",
            Filter = "Android APK (*.apk)|*.apk"
        };
        if (dlg.ShowDialog() == true)
        {
            ApkPathBox.Text = dlg.FileName;
        }
    }

    private async void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        InstallButton.IsEnabled = false;
        var targetDir = InstallDirBox.Text.Trim();
        var apkPath = File.Exists(ApkPathBox.Text.Trim()) ? ApkPathBox.Text.Trim() : null;

        var progress = new Progress<(string Message, double Percent)>(p =>
        {
            ProgressLabel.Text = p.Message;
            InstallProgressBar.Value = p.Percent;
        });

        try
        {
            await InstallerEngine.InstallAsync(targetDir, apkPath, progress);
            if (LaunchAfterInstallCheck.IsChecked == true)
            {
                var hostExe = Path.Combine(targetDir, "CricZTV.exe");
                if (File.Exists(hostExe))
                {
                    Process.Start(new ProcessStartInfo(hostExe)
                    {
                        WorkingDirectory = targetDir,
                        UseShellExecute = true
                    });
                }
            }
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Installation failed:\n{ex.Message}", "CricZ TV Setup", MessageBoxButton.OK, MessageBoxImage.Error);
            InstallButton.IsEnabled = true;
        }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static void EnableDarkTitle(IntPtr hwnd)
    {
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }
}

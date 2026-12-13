using System.Windows;
using CricZTV.Installer.Services;

namespace CricZTV.Installer;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var args = e.Args;
        if (args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            var silent = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
            var targetDir = GetArgValue(args, "--install-dir") ?? InstallerEngine.DefaultInstallDir;
            try
            {
                InstallerEngine.Uninstall(targetDir);
                if (!silent)
                {
                    MessageBox.Show("CricZ TV MicroRuntime has been uninstalled cleanly.", "CricZ TV Uninstaller", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                Shutdown(0);
            }
            catch (Exception ex)
            {
                if (!silent)
                {
                    MessageBox.Show($"Uninstall failed: {ex.Message}", "CricZ TV Uninstaller", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                Shutdown(1);
            }
            return;
        }

        if (args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase)))
        {
            var targetDir = GetArgValue(args, "--install-dir") ?? InstallerEngine.DefaultInstallDir;
            var apkPath = GetArgValue(args, "--apk");
            try
            {
                await InstallerEngine.InstallAsync(targetDir, apkPath, progress: null);
                Shutdown(0);
            }
            catch
            {
                Shutdown(1);
            }
            return;
        }

        var win = new InstallerWindow();
        MainWindow = win;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        win.Show();
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }
}

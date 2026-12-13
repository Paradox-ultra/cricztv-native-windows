using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CricZTV.RuntimeCore.Models;
using Microsoft.Win32;

namespace CricZTV.RuntimeHost;

public partial class App : Application
{
    public static void WriteHostLog(string message)
    {
        try
        {
            var root = RuntimeConfig.ResolveDefaultRoot();
            var logsDir = Path.Combine(root, "Logs");
            Directory.CreateDirectory(logsDir);
            File.AppendAllText(
                Path.Combine(logsDir, "host.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            RunUninstall(e.Args);
            Shutdown(0);
            return;
        }

        WriteHostLog("App.OnStartup");
        DispatcherUnhandledException += App_DispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        base.OnStartup(e);
    }

    private static void RunUninstall(string[] args)
    {
        var silent = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        var installDir = RuntimeConfig.ResolveDefaultRoot();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--install-dir", StringComparison.OrdinalIgnoreCase))
            {
                installDir = Path.GetFullPath(args[i + 1]);
                break;
            }
        }

        if (!silent)
        {
            var confirm = MessageBox.Show(
                $"Uninstall CricZ TV MicroRuntime from:\n{installDir}?",
                "Uninstall CricZ TV",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
        }

        foreach (var procName in new[] { "adb", "scrcpy", "qemu-system-x86_64-headless", "emulator" })
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try
                {
                    var mod = p.MainModule?.FileName ?? string.Empty;
                    if (mod.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(4000);
                    }
                }
                catch { }
            }
        }

        var startMenuFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "CricZ TV");
        if (Directory.Exists(startMenuFolder)) Directory.Delete(startMenuFolder, true);

        var desktopShortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CricZ TV.lnk");
        if (File.Exists(desktopShortcut)) File.Delete(desktopShortcut);

        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\CricZTVMicroRuntime", throwOnMissingSubKey: false);

        if (Directory.Exists(installDir))
        {
            var cmd = $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{installDir}\"";
            Process.Start(new ProcessStartInfo("cmd.exe", cmd)
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteHostLog($"DispatcherUnhandledException: {e.Exception}");
    }

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        WriteHostLog($"UnhandledException: {e.ExceptionObject}");
    }
}

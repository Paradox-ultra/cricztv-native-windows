using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using CricZTV.RuntimeCore.Models;
using Microsoft.Win32;

namespace CricZTV.RuntimeHost;

public partial class App : Application
{
    private Mutex? _instanceMutex;

    public static bool IsSmokeTestMode { get; private set; }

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

        IsSmokeTestMode = e.Args.Any(a => a.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase));
        if (!IsSmokeTestMode)
        {
            _instanceMutex = new Mutex(true, @"Local\CricZTVMicroRuntime_SingleInstance", out var createdNew);
            if (!createdNew)
            {
                ActivateExistingWindow();
                _instanceMutex.Dispose();
                _instanceMutex = null;
                Shutdown(0);
                return;
            }
        }

        WriteHostLog("App.OnStartup");
        DispatcherUnhandledException += App_DispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        base.OnExit(e);
    }

    private static void ActivateExistingWindow()
    {
        var existing = FindWindow(null, "CricZ TV");
        if (existing != IntPtr.Zero)
        {
            ShowWindow(existing, 9 /* SW_RESTORE */);
            SetForegroundWindow(existing);
        }
    }

    private static void RunUninstall(string[] args)
    {
        var silent = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        var keepData = args.Any(a => a.Equals("--keep-data", StringComparison.OrdinalIgnoreCase));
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

        foreach (var procName in new[] { "CricZTV", "adb", "scrcpy", "qemu-system-x86_64-headless", "emulator" })
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                if (p.Id == Environment.ProcessId)
                {
                    p.Dispose();
                    continue;
                }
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
                finally { p.Dispose(); }
            }
        }

        var startMenuFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "CricZ TV");
        if (Directory.Exists(startMenuFolder)) Directory.Delete(startMenuFolder, true);

        var desktopShortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CricZ TV.lnk");
        if (File.Exists(desktopShortcut)) File.Delete(desktopShortcut);

        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\CricZTVMicroRuntime", throwOnMissingSubKey: false);

        if (Directory.Exists(installDir))
        {
            string cmd;
            if (!keepData)
            {
                cmd = $"/c ping 127.0.0.1 -n 5 > nul & rmdir /s /q \"{installDir}\"";
            }
            else
            {
                // Preserve user Data/, Config/, and Runtime/System/ when --keep-data is requested
                cmd = $"/c ping 127.0.0.1 -n 5 > nul & " +
                      $"rmdir /s /q \"{Path.Combine(installDir, "Runtime", "Engine")}\" 2>nul & " +
                      $"rmdir /s /q \"{Path.Combine(installDir, "Runtime", "Profile")}\" 2>nul & " +
                      $"rmdir /s /q \"{Path.Combine(installDir, "Application")}\" 2>nul & " +
                      $"del /f /q \"{Path.Combine(installDir, "CricZTV.exe")}\" 2>nul";
            }
            Process.Start(new ProcessStartInfo("cmd.exe", cmd)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = Path.GetTempPath()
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}

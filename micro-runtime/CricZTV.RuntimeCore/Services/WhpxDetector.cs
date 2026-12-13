using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

namespace CricZTV.RuntimeCore.Services;

public sealed record WhpxStatus(
    bool IsWindows64Bit,
    bool HypervisorPresent,
    bool WhpxDllPresent,
    bool EmulatorCheckOk,
    string Summary,
    string Guidance);

public static class WhpxDetector
{
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibrary(string lpFileName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr hModule);

    public static WhpxStatus Inspect(string? emulatorCheckPath = null)
    {
        var is64 = Environment.Is64BitOperatingSystem && RuntimeInformation.OSArchitecture == Architecture.X64;
        var hypervisorPresent = QueryHypervisorPresent();
        var whpxDll = CheckWinHvPlatform();
        var emuCheckOk = RunEmulatorHyperVCheck(emulatorCheckPath);

        if (is64 && (whpxDll || emuCheckOk))
        {
            return new WhpxStatus(
                is64,
                hypervisorPresent,
                whpxDll,
                emuCheckOk,
                "Windows Hypervisor Platform (WHPX) hardware acceleration is active.",
                string.Empty);
        }

        var guidance =
            "Windows Hypervisor Platform (WHPX) is required for lag-free Android execution.\n\n" +
            "To enable it with your consent:\n" +
            "1. Ensure CPU Virtualization (Intel VT-x / AMD SVM) is enabled in BIOS/UEFI.\n" +
            "2. Open PowerShell as Administrator and run:\n" +
            "   Enable-WindowsOptionalFeature -Online -FeatureName HypervisorPlatform -All\n" +
            "3. Reboot Windows and relaunch CricZ TV.";

        return new WhpxStatus(
            is64,
            hypervisorPresent,
            whpxDll,
            emuCheckOk,
            "WHPX hardware virtualization is not currently active.",
            guidance);
    }

    private static bool QueryHypervisorPresent()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT HypervisorPresent FROM Win32_ComputerSystem");
            foreach (var obj in searcher.Get())
            {
                if (obj["HypervisorPresent"] is bool b)
                {
                    return b;
                }
            }
        }
        catch
        {
            // Fallback to WinHvPlatform probe below.
        }
        return false;
    }

    private static bool CheckWinHvPlatform()
    {
        var handle = LoadLibrary("WinHvPlatform.dll");
        if (handle == IntPtr.Zero)
        {
            return false;
        }
        FreeLibrary(handle);
        return true;
    }

    private static bool RunEmulatorHyperVCheck(string? emulatorCheckPath)
    {
        if (string.IsNullOrWhiteSpace(emulatorCheckPath) || !File.Exists(emulatorCheckPath))
        {
            return false;
        }
        try
        {
            var psi = new ProcessStartInfo(emulatorCheckPath, "hyper-v")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(5000);
            return output.Contains("installed", StringComparison.OrdinalIgnoreCase)
                || output.Contains("WHPX", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}

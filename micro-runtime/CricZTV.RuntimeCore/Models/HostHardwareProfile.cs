using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

namespace CricZTV.RuntimeCore.Models;

public enum ResourcePreset
{
    Auto = 0,
    Low = 1,
    Balanced = 2,
    Performance = 3
}

public sealed record HostHardwareInfo(
    double TotalRamMb,
    int LogicalCores,
    double FreeDiskMb,
    string GpuAdapters,
    string OsBuild,
    ResourcePreset RecommendedPreset);

public sealed record PresetProfile(
    ResourcePreset Preset,
    int RamMb,
    int CpuCores,
    int VmHeapMb,
    string ResolutionTier,
    int DisplayWidth,
    int DisplayHeight,
    int DisplayDpi,
    int VideoBitrateMbps,
    int VideoMaxFps);

public static class HostHardwareDetector
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    public static HostHardwareInfo Inspect(string? targetPath = null)
    {
        var totalRamMb = QueryTotalPhysicalRamMb();
        var cores = Math.Max(1, Environment.ProcessorCount);
        var freeDiskMb = QueryFreeDiskMb(targetPath);
        var gpus = QueryGpuAdapters();
        var osBuild = Environment.OSVersion.Version.ToString();
        var recommended = RecommendPreset(totalRamMb, cores);

        return new HostHardwareInfo(totalRamMb, cores, freeDiskMb, gpus, osBuild, recommended);
    }

    public static ResourcePreset RecommendPreset(double totalRamMb, int logicalCores)
    {
        if (totalRamMb > 0 && (totalRamMb < 10_240 || logicalCores < 4))
        {
            return ResourcePreset.Low;
        }
        if (totalRamMb > 22_000 && logicalCores >= 8)
        {
            return ResourcePreset.Performance;
        }
        return ResourcePreset.Balanced;
    }

    public static PresetProfile ResolvePresetProfile(ResourcePreset requested, HostHardwareInfo? host = null)
    {
        var effective = requested == ResourcePreset.Auto
            ? (host?.RecommendedPreset ?? RecommendPreset(QueryTotalPhysicalRamMb(), Environment.ProcessorCount))
            : requested;

        return effective switch
        {
            ResourcePreset.Low => new PresetProfile(
                ResourcePreset.Low,
                RamMb: 1280,
                CpuCores: 2,
                VmHeapMb: 256,
                ResolutionTier: "1280x800@160",
                DisplayWidth: 1280,
                DisplayHeight: 800,
                DisplayDpi: 160,
                VideoBitrateMbps: 10,
                VideoMaxFps: 48),
            ResourcePreset.Performance => new PresetProfile(
                ResourcePreset.Performance,
                RamMb: 2048,
                CpuCores: 4,
                VmHeapMb: 384,
                ResolutionTier: "1920x1080@200",
                DisplayWidth: 1920,
                DisplayHeight: 1080,
                DisplayDpi: 200,
                VideoBitrateMbps: 16,
                VideoMaxFps: 60),
            _ => new PresetProfile(
                ResourcePreset.Balanced,
                RamMb: 1536,
                CpuCores: 3,
                VmHeapMb: 256,
                ResolutionTier: "1600x900@180",
                DisplayWidth: 1600,
                DisplayHeight: 900,
                DisplayDpi: 180,
                VideoBitrateMbps: 12,
                VideoMaxFps: 60)
        };
    }

    private static double QueryTotalPhysicalRamMb()
    {
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
            {
                return Math.Round(mem.ullTotalPhys / 1024.0 / 1024.0, 1);
            }
        }
        catch { }

        var info = GC.GetGCMemoryInfo();
        return Math.Round(info.TotalAvailableMemoryBytes / 1024.0 / 1024.0, 1);
    }

    private static double QueryFreeDiskMb(string? targetPath)
    {
        try
        {
            var path = string.IsNullOrWhiteSpace(targetPath)
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : targetPath;
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                return Math.Round(drive.AvailableFreeSpace / 1024.0 / 1024.0, 1);
            }
        }
        catch { }
        return 0;
    }

    private static string QueryGpuAdapters()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            var names = new List<string>();
            foreach (var obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name.Trim());
                }
            }
            if (names.Count > 0)
            {
                return string.Join(" + ", names);
            }
        }
        catch { }
        return "Unknown GPU";
    }
}

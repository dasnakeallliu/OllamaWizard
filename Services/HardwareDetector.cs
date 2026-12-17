using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using OllamaAutoSetup.Models;

namespace OllamaAutoSetup.Services;

public static class HardwareDetector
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
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    public static HardwareInfo Detect(string? targetPathForDisk = null)
    {
        var info = new HardwareInfo();

        DetectMemory(info);
        DetectCpu(info);
        DetectGpus(info);
        UpdateDiskSpace(info, targetPathForDisk);

        return info;
    }

    public static void UpdateDiskSpace(HardwareInfo info, string? targetPath)
    {
        try
        {
            var path = string.IsNullOrWhiteSpace(targetPath)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : targetPath;
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    info.FreeDiskGb = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                    info.DiskDriveLabel = drive.Name;
                }
            }
        }
        catch
        {
            // Ignore invalid/unmounted path while user is typing
        }
    }

    private static void DetectMemory(HardwareInfo info)
    {
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
            {
                info.TotalRamGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                info.AvailableRamGb = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
            }
        }
        catch
        {
            info.TotalRamGb = 8;
            info.AvailableRamGb = 4;
        }
    }

    private static void DetectCpu(HardwareInfo info)
    {
        info.CpuThreads = Environment.ProcessorCount;
        info.CpuCores = Math.Max(1, Environment.ProcessorCount / 2);

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
            foreach (ManagementObject obj in searcher.Get())
            {
                info.CpuName = (obj["Name"]?.ToString() ?? "Unknown CPU").Trim();
                if (obj["NumberOfCores"] != null)
                    info.CpuCores = Convert.ToInt32(obj["NumberOfCores"]);
                if (obj["NumberOfLogicalProcessors"] != null)
                    info.CpuThreads = Convert.ToInt32(obj["NumberOfLogicalProcessors"]);
                break;
            }
        }
        catch
        {
            // Keep defaults
        }
    }

    private static void DetectGpus(HardwareInfo info)
    {
        var gpus = new List<GpuInfo>();

        // 1. Try nvidia-smi for exact NVIDIA VRAM (handles >4GB reliably)
        TryReadNvidiaSmi(gpus);

        // 2. Read 64-bit VRAM from Windows Display Adapter Registry (handles >4GB for AMD/Intel/NVIDIA)
        var regGpus = ReadRegistryGpus();
        foreach (var rg in regGpus)
        {
            if (IsVirtualOrBasicAdapter(rg.Name)) continue;

            var existing = gpus.FirstOrDefault(g =>
                g.Name.Equals(rg.Name, StringComparison.OrdinalIgnoreCase) ||
                rg.Name.Contains(g.Name, StringComparison.OrdinalIgnoreCase) ||
                g.Name.Contains(rg.Name, StringComparison.OrdinalIgnoreCase));

            if (existing == null)
            {
                gpus.Add(rg);
            }
            else if (rg.VramGb > existing.VramGb)
            {
                existing.VramGb = rg.VramGb;
            }
        }

        // 3. Fallback to WMI Win32_VideoController if nothing found
        if (gpus.Count == 0)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController");
                foreach (ManagementObject obj in searcher.Get())
                {
                    var name = (obj["Name"]?.ToString() ?? "").Trim();
                    if (string.IsNullOrEmpty(name) || IsVirtualOrBasicAdapter(name)) continue;

                    double vramGb = 0;
                    if (obj["AdapterRAM"] != null)
                    {
                        var bytes = Convert.ToUInt64(obj["AdapterRAM"]);
                        vramGb = bytes / (1024.0 * 1024.0 * 1024.0);
                    }

                    gpus.Add(CreateGpuInfo(name, vramGb));
                }
            }
            catch
            {
                // Ignore WMI errors
            }
        }

        info.Gpus = gpus;
        info.PrimaryGpu = gpus
            .OrderByDescending(g => g.IsDedicated)
            .ThenByDescending(g => g.VramGb)
            .FirstOrDefault();
    }

    private static void TryReadNvidiaSmi(List<GpuInfo> gpus)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                Arguments = "--query-gpu=name,memory.total --format=csv,noheader,nounits",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return;

            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);

            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(output)) return;

            foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = rawLine.Split(',');
                if (parts.Length >= 2 && double.TryParse(parts[1].Trim(), out var mib))
                {
                    var name = parts[0].Trim();
                    gpus.Add(new GpuInfo
                    {
                        Name = name,
                        VramGb = Math.Round(mib / 1024.0, 1),
                        IsDedicated = true,
                        Vendor = "NVIDIA"
                    });
                }
            }
        }
        catch
        {
            // nvidia-smi not installed
        }
    }

    private static List<GpuInfo> ReadRegistryGpus()
    {
        var result = new List<GpuInfo>();
        const string displayClassPath = @"SYSTEM\ControlSet001\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

        try
        {
            using var classKey = Registry.LocalMachine.OpenSubKey(displayClassPath);
            if (classKey == null) return result;

            foreach (var subKeyName in classKey.GetSubKeyNames())
            {
                if (subKeyName.Length != 4 || !subKeyName.All(char.IsDigit)) continue;

                try
                {
                    using var subKey = classKey.OpenSubKey(subKeyName);
                    if (subKey == null) continue;

                    var desc = subKey.GetValue("DriverDesc")?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(desc)) continue;

                    double vramGb = 0;
                    var qwMem = subKey.GetValue("HardwareInformation.qwMemorySize");
                    if (qwMem is long lVal && lVal > 0)
                    {
                        vramGb = lVal / (1024.0 * 1024.0 * 1024.0);
                    }
                    else if (qwMem is byte[] bytes && bytes.Length >= 8)
                    {
                        var uVal = BitConverter.ToUInt64(bytes, 0);
                        vramGb = uVal / (1024.0 * 1024.0 * 1024.0);
                    }
                    else
                    {
                        var mem = subKey.GetValue("HardwareInformation.MemorySize");
                        if (mem is int iVal && iVal > 0)
                            vramGb = (uint)iVal / (1024.0 * 1024.0 * 1024.0);
                        else if (mem is byte[] b4 && b4.Length >= 4)
                            vramGb = BitConverter.ToUInt32(b4, 0) / (1024.0 * 1024.0 * 1024.0);
                    }

                    result.Add(CreateGpuInfo(desc, Math.Round(vramGb, 1)));
                }
                catch
                {
                    // Skip unreadable subkey
                }
            }
        }
        catch
        {
            // Ignore registry access error
        }

        return result;
    }

    private static GpuInfo CreateGpuInfo(string name, double vramGb)
    {
        var lower = name.ToLowerInvariant();
        string vendor = "Unknown";
        if (lower.Contains("nvidia") || lower.Contains("geforce") || lower.Contains("rtx") || lower.Contains("gtx") || lower.Contains("quadro"))
            vendor = "NVIDIA";
        else if (lower.Contains("amd") || lower.Contains("radeon"))
            vendor = "AMD";
        else if (lower.Contains("intel"))
            vendor = "Intel";

        bool isIntegrated =
            lower.Contains("uhd graphics") ||
            lower.Contains("hd graphics") ||
            lower.Contains("iris") ||
            (lower.Contains("radeon(tm) graphics") && vramGb <= 2.1) ||
            (lower.Contains("amd radeon graphics") && vramGb <= 2.1);

        bool isDedicated = !isIntegrated && (
            vendor == "NVIDIA" ||
            lower.Contains("radeon rx") ||
            lower.Contains("radeon pro") ||
            lower.Contains("arc ") ||
            vramGb >= 3.5);

        return new GpuInfo
        {
            Name = name,
            VramGb = vramGb,
            IsDedicated = isDedicated,
            Vendor = vendor
        };
    }

    private static bool IsVirtualOrBasicAdapter(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.Contains("microsoft basic") ||
               lower.Contains("remote display") ||
               lower.Contains("parsec") ||
               lower.Contains("virtual desktop") ||
               lower.Contains("citrix") ||
               lower.Contains("iddcx");
    }
}

namespace OllamaAutoSetup.Models;

public sealed class GpuInfo
{
    public string Name { get; set; } = "Unknown GPU";
    public double VramGb { get; set; }
    public bool IsDedicated { get; set; }
    public string Vendor { get; set; } = "Unknown";
}

public sealed class HardwareInfo
{
    public string CpuName { get; set; } = "Unknown CPU";
    public int CpuCores { get; set; }
    public int CpuThreads { get; set; }
    public double TotalRamGb { get; set; }
    public double AvailableRamGb { get; set; }
    public List<GpuInfo> Gpus { get; set; } = new();
    public GpuInfo? PrimaryGpu { get; set; }
    public double FreeDiskGb { get; set; }
    public string DiskDriveLabel { get; set; } = "C:\\";

    public double EffectiveVramGb => PrimaryGpu?.IsDedicated == true ? PrimaryGpu.VramGb : 0;

    public string TierSummary
    {
        get
        {
            if (EffectiveVramGb >= 24) return "Enthusiast GPU Tier (24GB+ VRAM)";
            if (EffectiveVramGb >= 16) return "High-End GPU Tier (16GB+ VRAM)";
            if (EffectiveVramGb >= 10) return "Upper Mid-Range GPU Tier (10-15GB VRAM)";
            if (EffectiveVramGb >= 7.5) return "Mid-Range GPU Tier (8GB VRAM)";
            if (EffectiveVramGb >= 3.5) return "Entry GPU Tier (4-6GB VRAM)";
            if (TotalRamGb >= 32) return "High-RAM CPU Tier (32GB+ RAM)";
            if (TotalRamGb >= 16) return "Standard CPU Tier (16GB RAM)";
            return "Lightweight CPU Tier (<16GB RAM)";
        }
    }
}

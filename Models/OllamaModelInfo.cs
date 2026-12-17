using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OllamaAutoSetup.Models;

public enum ModelFitLevel
{
    Recommended,
    Good,
    Slow,
    TooHeavy
}

public sealed class OllamaModelInfo : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isInstalled;

    public string Tag { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Family { get; init; } = "";
    public string Category { get; init; } = "General"; // General, Coding, Reasoning, Vision
    public string Parameters { get; init; } = "";
    public double DownloadSizeGb { get; init; }
    public double MinVramGb { get; init; }
    public double MinRamGb { get; init; }
    public string Description { get; init; } = "";

    public ModelFitLevel FitLevel { get; set; } = ModelFitLevel.Good;
    public string FitBadgeText { get; set; } = "Compatible";
    public string FitBadgeColor { get; set; } = "#3B82F6";
    public string FitReason { get; set; } = "";
    public bool IsTopPick { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsInstalled
    {
        get => _isInstalled;
        set
        {
            if (_isInstalled != value)
            {
                _isInstalled = value;
                OnPropertyChanged();
            }
        }
    }

    public string SizeText => $"{DownloadSizeGb:0.0} GB";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

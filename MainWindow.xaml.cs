using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using OllamaAutoSetup.Models;
using OllamaAutoSetup.Services;

namespace OllamaAutoSetup;

public partial class MainWindow : Window
{
    private HardwareInfo _hardware = new();
    private List<OllamaModelInfo> _allModels = new();
    private string _activeCategory = "All";
    private readonly OllamaManager _ollamaManager = new();
    private CancellationTokenSource? _cts;
    private bool _isRunning;

    public MainWindow()
    {
        InitializeComponent();

        InstallDirTextBox.Text = OllamaManager.DefaultInstallDir;
        ModelsDirTextBox.Text = OllamaManager.DefaultModelsDir;

        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await RefreshSystemAndModelsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Error initializing application:\n\n{ex.Message}",
                "Initialization Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task RefreshSystemAndModelsAsync()
    {
        HardwareTierText.Text = "Scanning hardware...";
        var modelsPath = ModelsDirTextBox.Text;
        var installPath = InstallDirTextBox.Text;
        _hardware = await Task.Run(() => HardwareDetector.Detect(modelsPath));

        UpdateHardwareUi();

        _allModels = ModelCatalog.GetEvaluatedModels(_hardware);

        // Check if Ollama is already installed & what models are already present
        var existingExe = OllamaManager.FindExistingOllamaExe(installPath);
        if (existingExe != null)
        {
            OllamaStatusText.Text = "Ollama Installed";
            OllamaStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x6E, 0xE7, 0xB7));
            OllamaStatusBadge.Background = new SolidColorBrush(Color.FromRgb(0x06, 0x4E, 0x3B));
            OllamaStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            InstallOllamaCheckBox.IsChecked = false;
            OpenTerminalBtn.Visibility = Visibility.Visible;

            var installedDir = Path.GetDirectoryName(existingExe);
            if (!string.IsNullOrEmpty(installedDir))
                InstallDirTextBox.Text = installedDir;

            var installedTags = await OllamaManager.GetInstalledModelsAsync();
            foreach (var m in _allModels)
            {
                if (installedTags.Contains(m.Tag))
                    m.IsInstalled = true;
            }
        }
        else
        {
            OllamaStatusText.Text = "Ollama Not Installed";
            OllamaStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFD, 0xE6, 0x8A));
            OllamaStatusBadge.Background = new SolidColorBrush(Color.FromRgb(0x45, 0x1A, 0x03));
            OllamaStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
            InstallOllamaCheckBox.IsChecked = true;
        }

        ApplyModelFilters();
        UpdateSelectionSummary();
    }

    private void UpdateHardwareUi()
    {
        HardwareTierText.Text = _hardware.TierSummary;

        if (_hardware.PrimaryGpu != null)
        {
            GpuNameText.Text = _hardware.PrimaryGpu.Name;
            GpuVramText.Text = _hardware.PrimaryGpu.IsDedicated
                ? $"{_hardware.PrimaryGpu.VramGb:0.#} GB Dedicated VRAM ({_hardware.PrimaryGpu.Vendor})"
                : $"{_hardware.PrimaryGpu.VramGb:0.#} GB Shared / Integrated GPU";
        }
        else
        {
            GpuNameText.Text = "No Dedicated GPU Detected";
            GpuVramText.Text = "CPU Inference Mode";
        }

        RamTotalText.Text = $"{_hardware.TotalRamGb:0.#} GB Total";
        RamAvailText.Text = $"{_hardware.AvailableRamGb:0.#} GB Available now";

        CpuNameText.Text = _hardware.CpuName;
        CpuCoresText.Text = $"{_hardware.CpuCores} Cores / {_hardware.CpuThreads} Threads";

        DiskFreeText.Text = $"{_hardware.FreeDiskGb:0.#} GB Free";
        DiskDriveText.Text = $"Drive {_hardware.DiskDriveLabel}";
    }

    private void ApplyModelFilters()
    {
        if (_allModels.Count == 0) return;

        var search = (SearchBox?.Text ?? "").Trim();
        IEnumerable<OllamaModelInfo> filtered = _allModels;

        if (_activeCategory == "Recommended")
        {
            filtered = filtered.Where(m => m.FitLevel == ModelFitLevel.Recommended);
        }
        else if (_activeCategory != "All")
        {
            filtered = filtered.Where(m => m.Category.Equals(_activeCategory, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrEmpty(search))
        {
            filtered = filtered.Where(m =>
                m.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                m.Tag.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                m.Family.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                m.Description.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        ModelsListBox.ItemsSource = filtered.ToList();
    }

    private List<string> GetSelectedModelTags()
    {
        var tags = _allModels.Where(m => m.IsSelected).Select(m => m.Tag).ToList();

        var customRaw = CustomModelsTextBox?.Text ?? "";
        if (!string.IsNullOrWhiteSpace(customRaw))
        {
            foreach (var part in customRaw.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = part.Trim();
                if (!string.IsNullOrEmpty(trimmed) && !tags.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                    tags.Add(trimmed);
            }
        }

        return tags;
    }

    private void UpdateSelectionSummary()
    {
        if (SelectionSummaryText == null) return;

        var selectedCatalog = _allModels.Where(m => m.IsSelected).ToList();
        var allTags = GetSelectedModelTags();
        double totalGb = selectedCatalog.Sum(m => m.DownloadSizeGb);

        string summary = allTags.Count == 0
            ? "No models selected (will install/configure Ollama only)"
            : $"{allTags.Count} model(s) selected (~{totalGb:0.0} GB est.)";

        if (totalGb > 0 && _hardware.FreeDiskGb > 0 && totalGb + 2.0 > _hardware.FreeDiskGb)
        {
            SelectionSummaryText.Text = $"{summary}  —  Low disk space on {_hardware.DiskDriveLabel}!";
            SelectionSummaryText.Foreground = (Brush)FindResource("WarningBrush");
        }
        else
        {
            SelectionSummaryText.Text = summary;
            SelectionSummaryText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        }

        bool installOllama = InstallOllamaCheckBox?.IsChecked == true;
        if (installOllama && allTags.Count > 0)
            StartSetupBtn.Content = $"Install Ollama & Pull {allTags.Count} Model(s)";
        else if (installOllama)
            StartSetupBtn.Content = "Install Ollama";
        else if (allTags.Count > 0)
            StartSetupBtn.Content = $"Pull {allTags.Count} Selected Model(s)";
        else
            StartSetupBtn.Content = "Apply Paths & Start Ollama";
    }

    private async void RefreshSpecs_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;
        await RefreshSystemAndModelsAsync();
    }

    private void BrowseInstallDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Ollama Installation Folder",
            InitialDirectory = Directory.Exists(InstallDirTextBox.Text) ? InstallDirTextBox.Text : null
        };

        if (dialog.ShowDialog() == true)
        {
            InstallDirTextBox.Text = dialog.FolderName;
        }
    }

    private void BrowseModelsDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Folder for Downloaded AI Models (OLLAMA_MODELS)",
            InitialDirectory = Directory.Exists(ModelsDirTextBox.Text) ? ModelsDirTextBox.Text : null
        };

        if (dialog.ShowDialog() == true)
        {
            ModelsDirTextBox.Text = dialog.FolderName;
        }
    }

    private void ModelsDirTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        HardwareDetector.UpdateDiskSpace(_hardware, ModelsDirTextBox.Text);
        if (DiskFreeText != null)
        {
            DiskFreeText.Text = $"{_hardware.FreeDiskGb:0.#} GB Free";
            DiskDriveText.Text = $"Drive {_hardware.DiskDriveLabel}";
        }
        UpdateSelectionSummary();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string cat)
        {
            _activeCategory = cat;
            ApplyModelFilters();
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyModelFilters();

    private void ModelSelection_Changed(object sender, RoutedEventArgs e) => UpdateSelectionSummary();

    private void CustomModelsTextBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateSelectionSummary();

    private void SelectRecommended_Click(object sender, RoutedEventArgs e)
    {
        foreach (var m in _allModels)
            m.IsSelected = m.IsTopPick;
        UpdateSelectionSummary();
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var m in _allModels)
            m.IsSelected = false;
        CustomModelsTextBox.Text = "";
        UpdateSelectionSummary();
    }

    private void ShowLogCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        LogTextBox.Visibility = ShowLogCheckBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetRunningState(bool running)
    {
        _isRunning = running;
        StartSetupBtn.IsEnabled = !running;
        CancelBtn.IsEnabled = running;
        InstallDirTextBox.IsEnabled = !running;
        ModelsDirTextBox.IsEnabled = !running;
        BrowseInstallBtn.IsEnabled = !running;
        BrowseModelsBtn.IsEnabled = !running;
        InstallOllamaCheckBox.IsEnabled = !running;
        ModelsListBox.IsEnabled = !running;
        CustomModelsTextBox.IsEnabled = !running;
    }

    private void AppendLog(string line)
    {
        LogTextBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
        LogTextBox.ScrollToEnd();
    }

    private async void StartSetup_Click(object sender, RoutedEventArgs e)
    {
        var installDir = InstallDirTextBox.Text.Trim();
        var modelsDir = ModelsDirTextBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(installDir) || string.IsNullOrWhiteSpace(modelsDir))
        {
            MessageBox.Show("Please choose valid folders for both Ollama installation and models storage.",
                "Invalid Path", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var selectedTags = GetSelectedModelTags();
        bool installOllama = InstallOllamaCheckBox.IsChecked == true;

        SetRunningState(true);
        LogTextBox.Clear();
        ShowLogCheckBox.IsChecked = true;
        _cts = new CancellationTokenSource();

        var progress = new Progress<SetupProgress>(p =>
        {
            ProgressStageText.Text = p.Stage;
            ProgressDetailText.Text = p.Detail;
            if (p.Percent < 0)
            {
                SetupProgressBar.IsIndeterminate = true;
            }
            else
            {
                SetupProgressBar.IsIndeterminate = false;
                SetupProgressBar.Value = p.Percent;
            }

            if (!string.IsNullOrEmpty(p.LogLine))
                AppendLog(p.LogLine);
        });

        try
        {
            await _ollamaManager.RunFullSetupAsync(installDir, modelsDir, installOllama, selectedTags, progress, _cts.Token);

            OpenTerminalBtn.Visibility = Visibility.Visible;
            await RefreshSystemAndModelsAsync();

            MessageBox.Show(
                "Ollama setup finished successfully!\n\nYou can now run your models in a new terminal using:\n  ollama run <model-name>",
                "Setup Complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            SetupProgressBar.IsIndeterminate = false;
            ProgressStageText.Text = "Cancelled";
            ProgressDetailText.Text = "Setup was cancelled by the user.";
            AppendLog("[Cancelled] Operation cancelled.");
        }
        catch (Exception ex)
        {
            SetupProgressBar.IsIndeterminate = false;
            ProgressStageText.Text = "Setup failed";
            ProgressDetailText.Text = ex.Message;
            AppendLog($"[Error] {ex.Message}");
            MessageBox.Show($"Setup encountered an error:\n\n{ex.Message}",
                "Setup Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            SetRunningState(false);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        CancelBtn.IsEnabled = false;
        ProgressStageText.Text = "Cancelling...";
    }

    private void OpenTerminal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var installDir = InstallDirTextBox.Text.Trim();
            var modelsDir = ModelsDirTextBox.Text.Trim();

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoExit -Command \"$env:Path = '{installDir};' + $env:Path; $env:OLLAMA_MODELS = '{modelsDir}'; Write-Host 'Ollama ready! Try: ollama list' -ForegroundColor Cyan; ollama list\"",
                UseShellExecute = true
            };
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open terminal: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

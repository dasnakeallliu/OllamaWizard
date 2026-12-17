using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace OllamaAutoSetup.Services;

public sealed class SetupProgress
{
    public string Stage { get; init; } = "";
    public string Detail { get; init; } = "";
    public double Percent { get; init; } // 0..100, or -1 for indeterminate
    public string? LogLine { get; init; }
}

public sealed class OllamaManager
{
    private const string OllamaInstallerUrl = "https://ollama.com/download/OllamaSetup.exe";
    private const string OllamaApiBase = "http://127.0.0.1:11434";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromHours(6)
    };

    private static readonly HttpClient QuickHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, UIntPtr wParam, string lParam,
        uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

    public static string DefaultInstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama");

    public static string DefaultModelsDir
    {
        get
        {
            var existing = Environment.GetEnvironmentVariable("OLLAMA_MODELS", EnvironmentVariableTarget.User)
                        ?? Environment.GetEnvironmentVariable("OLLAMA_MODELS", EnvironmentVariableTarget.Machine);
            if (!string.IsNullOrWhiteSpace(existing))
                return existing;

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models");
        }
    }

    public static string? FindExistingOllamaExe(string? preferredDir = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredDir))
        {
            var candidate = Path.Combine(preferredDir, "ollama.exe");
            if (File.Exists(candidate)) return candidate;
        }

        var defaultCandidate = Path.Combine(DefaultInstallDir, "ollama.exe");
        if (File.Exists(defaultCandidate)) return defaultCandidate;

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), "ollama.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }

        return null;
    }

    public static async Task<HashSet<string>> GetInstalledModelsAsync()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var resp = await QuickHttp.GetAsync($"{OllamaApiBase}/api/tags");
            if (!resp.IsSuccessStatusCode) return result;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("models", out var modelsArr))
            {
                foreach (var item in modelsArr.EnumerateArray())
                {
                    if (item.TryGetProperty("name", out var nameProp))
                    {
                        var name = nameProp.GetString();
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            result.Add(name);
                            if (name.EndsWith(":latest", StringComparison.OrdinalIgnoreCase))
                                result.Add(name[..^7]);
                        }
                    }
                }
            }
        }
        catch
        {
            // Ollama not running yet
        }

        return result;
    }

    public async Task RunFullSetupAsync(
        string installDir,
        string modelsDir,
        bool installOllama,
        IReadOnlyList<string> modelTags,
        IProgress<SetupProgress> progress,
        CancellationToken ct)
    {
        installDir = Path.GetFullPath(installDir.Trim());
        modelsDir = Path.GetFullPath(modelsDir.Trim());

        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(modelsDir);

        // 1. Configure Environment Variables (OLLAMA_MODELS & PATH)
        progress.Report(new SetupProgress
        {
            Stage = "Configuring environment...",
            Detail = $"Setting OLLAMA_MODELS = {modelsDir}",
            Percent = 5,
            LogLine = $"[Config] Setting OLLAMA_MODELS to: {modelsDir}"
        });

        ConfigureEnvironmentVariables(installDir, modelsDir, progress);

        string? ollamaExePath;

        // 2. Download & Install Ollama if requested or missing
        if (installOllama)
        {
            StopOllamaProcesses(progress);

            var installerPath = Path.Combine(Path.GetTempPath(), "OllamaSetup.exe");
            await DownloadFileAsync(OllamaInstallerUrl, installerPath, progress, ct);

            ct.ThrowIfCancellationRequested();

            progress.Report(new SetupProgress
            {
                Stage = "Installing Ollama...",
                Detail = $"Running silent installer into {installDir}",
                Percent = -1,
                LogLine = $"[Install] Running OllamaSetup.exe /VERYSILENT /DIR=\"{installDir}\""
            });

            await RunSilentInstallerAsync(installerPath, installDir, ct);

            try { File.Delete(installerPath); } catch { }

            ollamaExePath = FindExistingOllamaExe(installDir);
            if (ollamaExePath == null)
            {
                throw new InvalidOperationException(
                    $"Ollama installer finished, but ollama.exe was not found in '{installDir}' or PATH.");
            }

            progress.Report(new SetupProgress
            {
                Stage = "Ollama installed",
                Detail = ollamaExePath,
                Percent = 100,
                LogLine = $"[Install] Verified Ollama binary at: {ollamaExePath}"
            });
        }
        else
        {
            ollamaExePath = FindExistingOllamaExe(installDir);
            if (ollamaExePath == null)
            {
                throw new InvalidOperationException(
                    "Ollama is not installed yet. Please enable 'Install / Update Ollama' first.");
            }

            progress.Report(new SetupProgress
            {
                Stage = "Using existing Ollama",
                Detail = ollamaExePath,
                Percent = 10,
                LogLine = $"[Skip] Using existing Ollama at: {ollamaExePath}"
            });
        }

        // 3. Restart Ollama server with the configured OLLAMA_MODELS path
        if (modelTags.Count > 0)
        {
            await EnsureOllamaRunningWithModelsDirAsync(ollamaExePath, modelsDir, progress, ct);

            // 4. Pull each selected model via Ollama HTTP API with streaming progress
            for (int i = 0; i < modelTags.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var tag = modelTags[i].Trim();
                if (string.IsNullOrEmpty(tag)) continue;

                await PullModelAsync(tag, i + 1, modelTags.Count, progress, ct);
            }
        }
        else
        {
            // Still start Ollama so it's ready for the user
            await EnsureOllamaRunningWithModelsDirAsync(ollamaExePath, modelsDir, progress, ct);
        }

        progress.Report(new SetupProgress
        {
            Stage = "All done!",
            Detail = modelTags.Count > 0
                ? $"Ollama ready with {modelTags.Count} model(s) in {modelsDir}"
                : $"Ollama installed and ready at {installDir}",
            Percent = 100,
            LogLine = "[Done] Setup completed successfully."
        });
    }

    private static void ConfigureEnvironmentVariables(string installDir, string modelsDir, IProgress<SetupProgress> progress)
    {
        Environment.SetEnvironmentVariable("OLLAMA_MODELS", modelsDir, EnvironmentVariableTarget.Process);
        Environment.SetEnvironmentVariable("OLLAMA_MODELS", modelsDir, EnvironmentVariableTarget.User);

        var userPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "";
        var parts = userPath.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
        if (!parts.Any(p => p.Equals(installDir, StringComparison.OrdinalIgnoreCase)))
        {
            parts.Add(installDir);
            var newPath = string.Join(";", parts);
            Environment.SetEnvironmentVariable("PATH", newPath, EnvironmentVariableTarget.User);
            progress.Report(new SetupProgress
            {
                Stage = "Configuring environment...",
                Detail = "Added Ollama directory to user PATH",
                Percent = 8,
                LogLine = $"[Config] Added '{installDir}' to User PATH."
            });
        }

        // Notify Windows shell of environment variable update
        try
        {
            SendMessageTimeout(new IntPtr(0xffff), 0x001A, UIntPtr.Zero, "Environment", 0x0002, 2000, out _);
        }
        catch { }
    }

    private static void StopOllamaProcesses(IProgress<SetupProgress> progress)
    {
        var names = new[] { "ollama", "ollama app" };
        foreach (var procName in names)
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try
                {
                    progress.Report(new SetupProgress
                    {
                        Stage = "Stopping running Ollama...",
                        Detail = $"Closing {p.ProcessName} (PID {p.Id})",
                        Percent = 10,
                        LogLine = $"[Process] Stopping {p.ProcessName} (PID {p.Id})..."
                    });
                    p.Kill(true);
                    p.WaitForExit(3000);
                }
                catch { }
            }
        }
    }

    private static async Task DownloadFileAsync(string url, string destinationPath, IProgress<SetupProgress> progress, CancellationToken ct)
    {
        progress.Report(new SetupProgress
        {
            Stage = "Downloading Ollama installer...",
            Detail = url,
            Percent = 0,
            LogLine = $"[Download] Fetching {url}"
        });

        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
        await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

        var buffer = new byte[81920];
        long totalRead = 0;
        var sw = Stopwatch.StartNew();
        long lastReportMs = 0;

        while (true)
        {
            var bytesRead = await contentStream.ReadAsync(buffer, ct);
            if (bytesRead == 0) break;

            await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
            totalRead += bytesRead;

            if (sw.ElapsedMilliseconds - lastReportMs >= 150)
            {
                lastReportMs = sw.ElapsedMilliseconds;
                double mbRead = totalRead / (1024.0 * 1024.0);
                double speedMbps = mbRead / Math.Max(0.1, sw.Elapsed.TotalSeconds);

                if (totalBytes > 0)
                {
                    double mbTotal = totalBytes / (1024.0 * 1024.0);
                    double pct = Math.Clamp(totalRead * 100.0 / totalBytes, 0, 100);
                    progress.Report(new SetupProgress
                    {
                        Stage = "Downloading Ollama installer...",
                        Detail = $"{mbRead:0.0} MB / {mbTotal:0.0} MB ({speedMbps:0.0} MB/s)",
                        Percent = pct
                    });
                }
                else
                {
                    progress.Report(new SetupProgress
                    {
                        Stage = "Downloading Ollama installer...",
                        Detail = $"{mbRead:0.0} MB downloaded ({speedMbps:0.0} MB/s)",
                        Percent = -1
                    });
                }
            }
        }

        progress.Report(new SetupProgress
        {
            Stage = "Download complete",
            Detail = $"{totalRead / (1024.0 * 1024.0):0.0} MB downloaded",
            Percent = 100,
            LogLine = $"[Download] Saved OllamaSetup.exe ({totalRead / (1024.0 * 1024.0):0.1} MB)."
        });
    }

    private static async Task RunSilentInstallerAsync(string installerPath, string installDir, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=\"{installDir}\"",
            UseShellExecute = true
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start OllamaSetup.exe.");

        await proc.WaitForExitAsync(ct);

        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"OllamaSetup.exe exited with code {proc.ExitCode}.");
        }
    }

    private static async Task EnsureOllamaRunningWithModelsDirAsync(
        string ollamaExePath,
        string modelsDir,
        IProgress<SetupProgress> progress,
        CancellationToken ct)
    {
        // Restart Ollama so it definitely picks up the new OLLAMA_MODELS path
        StopOllamaProcesses(progress);

        progress.Report(new SetupProgress
        {
            Stage = "Starting Ollama service...",
            Detail = $"Using models folder: {modelsDir}",
            Percent = -1,
            LogLine = $"[Service] Launching '{ollamaExePath} serve' with OLLAMA_MODELS={modelsDir}"
        });

        var psi = new ProcessStartInfo
        {
            FileName = ollamaExePath,
            Arguments = "serve",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.Environment["OLLAMA_MODELS"] = modelsDir;

        Process.Start(psi);

        // Wait up to 25 seconds for local API to become reachable
        for (int attempt = 0; attempt < 50; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var resp = await QuickHttp.GetAsync($"{OllamaApiBase}/api/tags", ct);
                if (resp.IsSuccessStatusCode)
                {
                    progress.Report(new SetupProgress
                    {
                        Stage = "Ollama service ready",
                        Detail = OllamaApiBase,
                        Percent = 100,
                        LogLine = "[Service] Ollama API is online at http://127.0.0.1:11434"
                    });
                    return;
                }
            }
            catch { }

            await Task.Delay(500, ct);
        }

        throw new TimeoutException("Timed out waiting for the local Ollama server (http://127.0.0.1:11434) to start.");
    }

    private static async Task PullModelAsync(
        string modelTag,
        int currentIndex,
        int totalModels,
        IProgress<SetupProgress> progress,
        CancellationToken ct)
    {
        string stageLabel = $"Pulling model ({currentIndex}/{totalModels}): {modelTag}";
        progress.Report(new SetupProgress
        {
            Stage = stageLabel,
            Detail = "Connecting to Ollama registry...",
            Percent = 0,
            LogLine = $"[Model {currentIndex}/{totalModels}] Starting pull for '{modelTag}'..."
        });

        var payload = JsonSerializer.Serialize(new { name = modelTag, stream = true });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{OllamaApiBase}/api/pull")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        string lastStatus = "";
        var sw = Stopwatch.StartNew();
        long lastReportMs = 0;

        while (!reader.EndOfStream)
        {
            ct.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line)) continue;

            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out var errProp))
            {
                throw new InvalidOperationException($"Failed to pull '{modelTag}': {errProp.GetString()}");
            }

            var status = root.TryGetProperty("status", out var statusProp) ? statusProp.GetString() ?? "" : "";
            long completed = root.TryGetProperty("completed", out var compProp) && compProp.ValueKind == JsonValueKind.Number ? compProp.GetInt64() : 0;
            long total = root.TryGetProperty("total", out var totProp) && totProp.ValueKind == JsonValueKind.Number ? totProp.GetInt64() : 0;

            bool statusChanged = !status.Equals(lastStatus, StringComparison.Ordinal);
            if (statusChanged || sw.ElapsedMilliseconds - lastReportMs >= 150)
            {
                lastReportMs = sw.ElapsedMilliseconds;
                lastStatus = status;

                if (total > 0)
                {
                    double pct = Math.Clamp(completed * 100.0 / total, 0, 100);
                    string doneStr = FormatBytes(completed);
                    string totStr = FormatBytes(total);
                    progress.Report(new SetupProgress
                    {
                        Stage = stageLabel,
                        Detail = $"{status} — {doneStr} / {totStr} ({pct:0.0}%)",
                        Percent = pct,
                        LogLine = statusChanged ? $"[Model] {modelTag}: {status} ({totStr})" : null
                    });
                }
                else
                {
                    progress.Report(new SetupProgress
                    {
                        Stage = stageLabel,
                        Detail = status,
                        Percent = status.Equals("success", StringComparison.OrdinalIgnoreCase) ? 100 : -1,
                        LogLine = statusChanged ? $"[Model] {modelTag}: {status}" : null
                    });
                }
            }
        }

        progress.Report(new SetupProgress
        {
            Stage = stageLabel,
            Detail = "Completed",
            Percent = 100,
            LogLine = $"[Model {currentIndex}/{totalModels}] Successfully pulled '{modelTag}'."
        });
    }

    private static string FormatBytes(long bytes)
    {
        const double gb = 1024.0 * 1024.0 * 1024.0;
        const double mb = 1024.0 * 1024.0;
        if (bytes >= gb) return $"{bytes / gb:0.00} GB";
        return $"{bytes / mb:0.0} MB";
    }
}

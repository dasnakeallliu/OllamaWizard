# OllamaWizard

A Windows GUI installer for **Ollama** with custom install/storage paths and hardware-aware open-source LLM recommendations.

## Download

Grab the latest standalone `OllamaAutoSetup.exe` from the [Releases](https://github.com/dasnakeallliu/OllamaWizard/releases) page (self-contained `win-x64` — no .NET runtime required).

## Features

- **Automatic Hardware Detection** — Detects GPU & dedicated VRAM (including >4 GB GPUs via `nvidia-smi` + 64-bit Windows display registry + WMI fallback), System RAM, CPU cores/threads, and free disk space on the selected models drive.
- **Spec-Based Model Recommendations** — Evaluates 22 popular open-source Ollama models (`Llama 3.2/3.1/3.3`, `Qwen 2.5`, `Qwen 2.5 Coder`, `DeepSeek-R1`, `Gemma 3`, `Phi-4`, `Mistral`) against your VRAM and RAM, tagging each as **Best Match / Recommended**, **Hybrid GPU/CPU**, **Slow (CPU Offload)**, or **Too Heavy**.
- **Custom Paths** — Choose both the **Ollama Install Folder** (`/VERYSILENT /DIR="..."`) and the **Models Storage Folder** (`OLLAMA_MODELS` user environment variable + `PATH` update).
- **Live Progress & Custom Tags** — Streams real-time installer download speed and Ollama pull progress via the local API (`http://127.0.0.1:11434/api/pull`), with category filters, search, custom model tag input, cancel support, and a collapsible log viewer.

## Build from Source

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) on Windows.

```powershell
dotnet publish "OllamaAutoSetup.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o dist
```

## License

This project is licensed under the [MIT License](LICENSE).

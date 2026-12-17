using OllamaAutoSetup.Models;

namespace OllamaAutoSetup.Services;

public static class ModelCatalog
{
    public static List<OllamaModelInfo> GetEvaluatedModels(HardwareInfo hw)
    {
        var models = CreateBaseCatalog();
        double vram = hw.EffectiveVramGb;
        double ram = hw.TotalRamGb;

        foreach (var m in models)
        {
            EvaluateFit(m, vram, ram);
        }

        // Mark top picks among Recommended models (at most 1-2 best suited to the user's tier)
        var recommended = models
            .Where(m => m.FitLevel == ModelFitLevel.Recommended)
            .OrderByDescending(m => m.DownloadSizeGb)
            .ToList();

        if (recommended.Count > 0)
        {
            // Pick the best general model that fits comfortably as default pre-selected
            var topGeneral = recommended.FirstOrDefault(m => m.Category == "General") ?? recommended[0];
            topGeneral.IsTopPick = true;
            topGeneral.FitBadgeText = "Best Match";
            topGeneral.FitBadgeColor = "#10B981";
            topGeneral.IsSelected = true;

            // Also highlight best coding model if distinct
            var topCoding = recommended.FirstOrDefault(m => m.Category == "Coding" && m.Tag != topGeneral.Tag);
            if (topCoding != null)
            {
                topCoding.IsTopPick = true;
                topCoding.FitBadgeText = "Top Coding";
                topCoding.FitBadgeColor = "#10B981";
            }
        }
        else
        {
            // Fallback: select smallest model
            var smallest = models.OrderBy(m => m.DownloadSizeGb).First();
            smallest.IsTopPick = true;
            smallest.IsSelected = true;
        }

        // Order: Top picks first, then Recommended, Good, Slow, TooHeavy; within group by size descending for Recommended, ascending otherwise
        return models
            .OrderByDescending(m => m.IsTopPick)
            .ThenBy(m => m.FitLevel)
            .ThenBy(m => m.FitLevel == ModelFitLevel.Recommended ? -m.DownloadSizeGb : m.DownloadSizeGb)
            .ToList();
    }

    private static void EvaluateFit(OllamaModelInfo m, double vram, double ram)
    {
        bool hasDedicatedGpu = vram >= 3.5;

        if (hasDedicatedGpu)
        {
            // Fits comfortably inside dedicated VRAM (with KV cache headroom)
            if (vram >= m.MinVramGb)
            {
                // Avoid marking tiny 1B-3B models as "Recommended" on a 16GB+ GPU — still Good/Fast, save Recommended for tier-appropriate models
                bool isUndersized = (vram >= 15 && m.DownloadSizeGb < 4.0) || (vram >= 23 && m.DownloadSizeGb < 7.0);
                if (isUndersized)
                {
                    m.FitLevel = ModelFitLevel.Good;
                    m.FitBadgeText = "Ultra Fast";
                    m.FitBadgeColor = "#3B82F6";
                    m.FitReason = $"Runs effortlessly on your {vram:0.#} GB GPU (smaller than your hardware capacity).";
                }
                else
                {
                    m.FitLevel = ModelFitLevel.Recommended;
                    m.FitBadgeText = "Recommended";
                    m.FitBadgeColor = "#10B981";
                    m.FitReason = $"Fits fully in your {vram:0.#} GB VRAM for fast GPU acceleration.";
                }
            }
            // Partial GPU offload + System RAM
            else if (vram + (ram * 0.55) >= m.MinRamGb && ram >= m.MinRamGb)
            {
                if (vram >= m.MinVramGb * 0.65)
                {
                    m.FitLevel = ModelFitLevel.Good;
                    m.FitBadgeText = "Hybrid GPU/CPU";
                    m.FitBadgeColor = "#3B82F6";
                    m.FitReason = $"Mostly fits in {vram:0.#} GB VRAM with light CPU RAM offload.";
                }
                else
                {
                    m.FitLevel = ModelFitLevel.Slow;
                    m.FitBadgeText = "Slow (CPU Offload)";
                    m.FitBadgeColor = "#F59E0B";
                    m.FitReason = $"Needs ~{m.MinVramGb:0.#} GB VRAM; will offload heavily to system RAM.";
                }
            }
            else
            {
                m.FitLevel = ModelFitLevel.TooHeavy;
                m.FitBadgeText = "Too Heavy";
                m.FitBadgeColor = "#EF4444";
                m.FitReason = $"Requires ~{m.MinRamGb:0.#} GB RAM or {m.MinVramGb:0.#} GB VRAM.";
            }
        }
        else
        {
            // CPU-only / integrated GPU system
            if (ram >= m.MinRamGb * 1.35 && m.DownloadSizeGb <= 5.5)
            {
                m.FitLevel = ModelFitLevel.Recommended;
                m.FitBadgeText = "Recommended (CPU)";
                m.FitBadgeColor = "#10B981";
                m.FitReason = $"Well-sized for CPU inference with {ram:0.#} GB RAM.";
            }
            else if (ram >= m.MinRamGb)
            {
                m.FitLevel = m.DownloadSizeGb <= 10 ? ModelFitLevel.Good : ModelFitLevel.Slow;
                m.FitBadgeText = m.DownloadSizeGb <= 10 ? "CPU Compatible" : "Slow (CPU)";
                m.FitBadgeColor = m.DownloadSizeGb <= 10 ? "#3B82F6" : "#F59E0B";
                m.FitReason = $"Fits in {ram:0.#} GB RAM, but runs on CPU only.";
            }
            else
            {
                m.FitLevel = ModelFitLevel.TooHeavy;
                m.FitBadgeText = "Insufficient RAM";
                m.FitBadgeColor = "#EF4444";
                m.FitReason = $"Needs at least {m.MinRamGb:0.#} GB RAM (you have {ram:0.#} GB).";
            }
        }
    }

    private static List<OllamaModelInfo> CreateBaseCatalog() => new()
    {
        // Lightweight (1B - 4B)
        new OllamaModelInfo
        {
            Tag = "llama3.2:1b",
            DisplayName = "Llama 3.2 1B",
            Family = "Meta",
            Category = "General",
            Parameters = "1B",
            DownloadSizeGb = 1.3,
            MinVramGb = 2.0,
            MinRamGb = 4.0,
            Description = "Ultra-lightweight assistant for low-RAM laptops and instant responses."
        },
        new OllamaModelInfo
        {
            Tag = "llama3.2:3b",
            DisplayName = "Llama 3.2 3B",
            Family = "Meta",
            Category = "General",
            Parameters = "3B",
            DownloadSizeGb = 2.0,
            MinVramGb = 3.5,
            MinRamGb = 6.0,
            Description = "Fast, capable everyday assistant that runs smoothly on 4GB VRAM or CPU."
        },
        new OllamaModelInfo
        {
            Tag = "qwen2.5:3b",
            DisplayName = "Qwen 2.5 3B",
            Family = "Alibaba",
            Category = "General",
            Parameters = "3B",
            DownloadSizeGb = 1.9,
            MinVramGb = 3.5,
            MinRamGb = 6.0,
            Description = "Strong multilingual and instruction-following compact model."
        },
        new OllamaModelInfo
        {
            Tag = "qwen2.5-coder:3b",
            DisplayName = "Qwen 2.5 Coder 3B",
            Family = "Alibaba",
            Category = "Coding",
            Parameters = "3B",
            DownloadSizeGb = 1.9,
            MinVramGb = 3.5,
            MinRamGb = 6.0,
            Description = "Fast code completion and scripting assistant for modest hardware."
        },
        new OllamaModelInfo
        {
            Tag = "phi4-mini",
            DisplayName = "Phi-4 Mini (3.8B)",
            Family = "Microsoft",
            Category = "Reasoning",
            Parameters = "3.8B",
            DownloadSizeGb = 2.5,
            MinVramGb = 4.0,
            MinRamGb = 8.0,
            Description = "Compact model with strong math, logic, and structured reasoning."
        },
        new OllamaModelInfo
        {
            Tag = "gemma3:4b",
            DisplayName = "Gemma 3 4B",
            Family = "Google",
            Category = "Vision",
            Parameters = "4B",
            DownloadSizeGb = 3.3,
            MinVramGb = 5.0,
            MinRamGb = 8.0,
            Description = "Multimodal text + image understanding in a compact 4B footprint."
        },

        // Mid-range (7B - 14B)
        new OllamaModelInfo
        {
            Tag = "llama3.1:8b",
            DisplayName = "Llama 3.1 8B",
            Family = "Meta",
            Category = "General",
            Parameters = "8B",
            DownloadSizeGb = 4.9,
            MinVramGb = 6.5,
            MinRamGb = 12.0,
            Description = "Popular 8B all-rounder with 128K context and strong tool use."
        },
        new OllamaModelInfo
        {
            Tag = "qwen2.5:7b",
            DisplayName = "Qwen 2.5 7B",
            Family = "Alibaba",
            Category = "General",
            Parameters = "7B",
            DownloadSizeGb = 4.7,
            MinVramGb = 6.5,
            MinRamGb = 12.0,
            Description = "Balanced 7B model excelling at JSON, multilingual tasks, and chat."
        },
        new OllamaModelInfo
        {
            Tag = "qwen2.5-coder:7b",
            DisplayName = "Qwen 2.5 Coder 7B",
            Family = "Alibaba",
            Category = "Coding",
            Parameters = "7B",
            DownloadSizeGb = 4.7,
            MinVramGb = 6.5,
            MinRamGb = 12.0,
            Description = "Top-rated local coding model for 8GB GPUs across 90+ languages."
        },
        new OllamaModelInfo
        {
            Tag = "deepseek-r1:8b",
            DisplayName = "DeepSeek-R1 8B",
            Family = "DeepSeek",
            Category = "Reasoning",
            Parameters = "8B",
            DownloadSizeGb = 4.9,
            MinVramGb = 6.5,
            MinRamGb = 12.0,
            Description = "Step-by-step chain-of-thought reasoning distilled into an 8B model."
        },
        new OllamaModelInfo
        {
            Tag = "mistral:7b",
            DisplayName = "Mistral 7B",
            Family = "Mistral",
            Category = "General",
            Parameters = "7B",
            DownloadSizeGb = 4.1,
            MinVramGb = 6.0,
            MinRamGb = 10.0,
            Description = "Fast, reliable classic 7B open-source model for general tasks."
        },
        new OllamaModelInfo
        {
            Tag = "gemma3:12b",
            DisplayName = "Gemma 3 12B",
            Family = "Google",
            Category = "Vision",
            Parameters = "12B",
            DownloadSizeGb = 8.1,
            MinVramGb = 10.5,
            MinRamGb = 16.0,
            Description = "High-accuracy multimodal (text + image) model ideal for 12GB+ GPUs."
        },
        new OllamaModelInfo
        {
            Tag = "phi4",
            DisplayName = "Phi-4 14B",
            Family = "Microsoft",
            Category = "Reasoning",
            Parameters = "14B",
            DownloadSizeGb = 9.1,
            MinVramGb = 11.5,
            MinRamGb = 16.0,
            Description = "Microsoft's 14B flagship punching far above its size in STEM & coding."
        },
        new OllamaModelInfo
        {
            Tag = "qwen2.5:14b",
            DisplayName = "Qwen 2.5 14B",
            Family = "Alibaba",
            Category = "General",
            Parameters = "14B",
            DownloadSizeGb = 9.0,
            MinVramGb = 11.5,
            MinRamGb = 16.0,
            Description = "Rich general knowledge and strong instruction following for 12-16GB GPUs."
        },
        new OllamaModelInfo
        {
            Tag = "qwen2.5-coder:14b",
            DisplayName = "Qwen 2.5 Coder 14B",
            Family = "Alibaba",
            Category = "Coding",
            Parameters = "14B",
            DownloadSizeGb = 9.0,
            MinVramGb = 11.5,
            MinRamGb = 16.0,
            Description = "Serious local pair-programmer for debugging, refactoring, and generation."
        },
        new OllamaModelInfo
        {
            Tag = "deepseek-r1:14b",
            DisplayName = "DeepSeek-R1 14B",
            Family = "DeepSeek",
            Category = "Reasoning",
            Parameters = "14B",
            DownloadSizeGb = 9.0,
            MinVramGb = 11.5,
            MinRamGb = 16.0,
            Description = "Strong reasoning and problem-solving model for 12GB-16GB VRAM."
        },

        // High-end (27B - 32B)
        new OllamaModelInfo
        {
            Tag = "gemma3:27b",
            DisplayName = "Gemma 3 27B",
            Family = "Google",
            Category = "Vision",
            Parameters = "27B",
            DownloadSizeGb = 17.0,
            MinVramGb = 20.0,
            MinRamGb = 32.0,
            Description = "Google's flagship open multimodal model for 24GB+ GPUs."
        },
        new OllamaModelInfo
        {
            Tag = "qwen2.5:32b",
            DisplayName = "Qwen 2.5 32B",
            Family = "Alibaba",
            Category = "General",
            Parameters = "32B",
            DownloadSizeGb = 20.0,
            MinVramGb = 22.0,
            MinRamGb = 32.0,
            Description = "Near-frontier 32B general model for 24GB VRAM workstations."
        },
        new OllamaModelInfo
        {
            Tag = "qwen2.5-coder:32b",
            DisplayName = "Qwen 2.5 Coder 32B",
            Family = "Alibaba",
            Category = "Coding",
            Parameters = "32B",
            DownloadSizeGb = 20.0,
            MinVramGb = 22.0,
            MinRamGb = 32.0,
            Description = "Premier open-source coding model rivaling proprietary APIs."
        },
        new OllamaModelInfo
        {
            Tag = "deepseek-r1:32b",
            DisplayName = "DeepSeek-R1 32B",
            Family = "DeepSeek",
            Category = "Reasoning",
            Parameters = "32B",
            DownloadSizeGb = 20.0,
            MinVramGb = 22.0,
            MinRamGb = 32.0,
            Description = "Deep analytical reasoning powerhouse for 24GB+ VRAM systems."
        },

        // Workstation (70B)
        new OllamaModelInfo
        {
            Tag = "llama3.3:70b",
            DisplayName = "Llama 3.3 70B",
            Family = "Meta",
            Category = "General",
            Parameters = "70B",
            DownloadSizeGb = 43.0,
            MinVramGb = 46.0,
            MinRamGb = 64.0,
            Description = "Meta's flagship 70B model for dual-GPU or 64GB+ workstation rigs."
        },
        new OllamaModelInfo
        {
            Tag = "deepseek-r1:70b",
            DisplayName = "DeepSeek-R1 70B",
            Family = "DeepSeek",
            Category = "Reasoning",
            Parameters = "70B",
            DownloadSizeGb = 43.0,
            MinVramGb = 46.0,
            MinRamGb = 64.0,
            Description = "Top-tier local reasoning flagship for 48GB+ VRAM / 64GB+ RAM."
        }
    };
}

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("KoiCardTexTool.Tests")]

namespace KoiCardTexTool
{
    internal readonly record struct TextureOverride(string Format, int Limit);

    // Capture on the launching thread, once for all cards in the operation.
    internal sealed class ProcessingOptions
    {
        internal readonly bool ProtectOwn = TexTool.ProtectOwn, MatcapCircleJpeg = TexTool.MatcapCircleJpeg,
            NonalphaJpeg = TexTool.NonalphaJpeg, CopySkipped = SkipCopy.On, OptimizeJpeg = JpegOpt.Enabled,
            UseGrayAlpha = PngEnc.UseGrayAlpha, ColorMode = Resample.ColorMode, DetailMode = Resample.DetailMode,
            Premul = Resample.Premul, SharpAlphaData = Resample.SharpAlphaData &&
                Environment.GetEnvironmentVariable("KOITEX_NOALPHASHARP") != "1";
        internal readonly int ProtectOwnMax = TexTool.ProtectOwnMax, ForceJpgAlphaLevel = TexTool.ForceJpgAlphaLevel,
            SharpenPct = Resample.SharpenPct, UpGlobal = Resample.UpGlobal, UpCeiling = Resample.UpCeiling,
            DenoiseRadius = Resample.DenoiseRadius;
        internal readonly double Sharpen = Resample.Sharpen, SharpenEdgeMax = Resample.SharpenEdgeMax,
            StructGamma = Resample.StructGamma, DirtyThreshold = Resample.DirtyThreshold, DenoiseEps = Resample.DenoiseEps;
        internal readonly string UpKernel = Resample.UpKernel, SharpMode = Resample.SharpMode, Denoise = Resample.Denoise;
        internal AdaptiveMode Adaptive { get; private set; }
        internal ProcessingOptions WithMode(AdaptiveMode mode)
        {
            var copy = (ProcessingOptions)MemberwiseClone();
            copy.Adaptive = mode;
            return copy;
        }
        internal readonly WorkerBudget Workers;
        internal readonly HashSet<string> ForceJpgClasses = new(TexTool.ForceJpgClasses, TexTool.ForceJpgClasses.Comparer);

        internal readonly ResolutionPolicy Resolution;
        private readonly Dictionary<long, TextureOverride> overrides;
        internal TextureOverride OverrideFor(object key) =>
            key is long id && overrides != null && overrides.TryGetValue(id, out var value) ? value : default;

        internal ResolutionPolicy SizingFor(TextureOverride value) =>
            value.Limit > 0 ? new ResolutionPolicy(Resolution.Clamp(value.Limit)) : Resolution;

        internal ProcessingOptions(AdaptiveMode mode, bool protectOwn, int limit,
            IReadOnlyDictionary<long, TextureOverride> overrides = null) : this(adaptive: mode)
        {
            Resolution = new ResolutionPolicy(limit);
            ProtectOwn = protectOwn;
            if (overrides == null) return;
            this.overrides = new(overrides);
            foreach (var value in this.overrides.Values)
                if (value.Limit < 0 || value.Format is not ("keep" or "auto" or "png"))
                    throw new ArgumentException("无效的逐张贴图规则", nameof(overrides));
        }

        internal ProcessingOptions(int cards = 1, int textures = 0, AdaptiveMode adaptive = AdaptiveMode.Off)
        {
            Adaptive = adaptive;
            Workers = new WorkerBudget(Environment.ProcessorCount, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
                cards, textures > 0 ? textures : TexTool.TexJobs(int.MaxValue), PngEnc.ParThreads);
        }

        internal static Dictionary<TKey, Rule> CopyRules<TKey>(Dictionary<TKey, Rule> rules)
        {
            if (rules == null) return null;
            var copy = new Dictionary<TKey, Rule>(rules.Count, rules.Comparer);
            foreach (var pair in rules) copy.Add(pair.Key, pair.Value?.Clone());
            return copy;
        }

        internal static TexTool.Preset CopyPreset(TexTool.Preset preset)
        {
            if (preset == null) return null;
            var copy = new TexTool.Preset
            {
                Source = preset.Source, Parts = CopyRules(preset.Parts), Uniform = preset.Uniform?.Clone(),
                ForceUniform = preset.ForceUniform, SigSet = new List<string>(preset.SigSet),
                IsChara = preset.IsChara, MinMatch = preset.MinMatch
            };
            foreach (var t in preset.Textures)
                copy.Textures.Add(new TexTool.PresetTex { Id = t.Id, Sigs = new List<string>(t.Sigs), Rule = t.Rule?.Clone() });
            return copy;
        }
    }

    // Divide workers across nested loops. Memory estimates are scheduling hints, not a hard RSS limit.
    internal readonly struct WorkerBudget
    {
        const long MiB = 1024 * 1024;
        readonly int cores, textures, rows;
        readonly long bytesPerCard, batchLimit;
        internal int Cards { get; }

        internal WorkerBudget(int processors, long available, int cards, int textureLimit, int rowLimit)
        {
            cores = Math.Max(1, processors);
            long budget = Math.Clamp(available / 3, 512 * MiB, 8192 * MiB);
            Cards = Math.Clamp(cards, 1, Math.Min(cores, Math.Max(1, (int)(budget / (1024 * MiB)))));
            batchLimit = budget;
            bytesPerCard = budget / Cards;
            textures = Math.Clamp(textureLimit, 1, cores / Cards);
            rows = Math.Max(1, rowLimit);
        }

        // Preserve room for Studio, other processes and memory not accounted for by the GC.
        internal long Limit(long available) => Math.Min(batchLimit, Math.Max(0, available) / 2);

        internal long Estimate(int fileBytes) =>
            3L * fileBytes + 384 * MiB * ForCard(int.MaxValue, fileBytes).Textures;

        internal (int Textures, int Rows) ForCard(int count, int fileBytes, long available = long.MaxValue)
        {
            // Reserve space for the original, replacement payloads and rebuilt file.
            long free = Math.Min(bytesPerCard, Limit(available)) - 3L * fileBytes;
            int memoryLimit = Math.Max(1, (int)(free / (384 * MiB)));
            int n = Math.Clamp(count, 1, Math.Min(textures, memoryLimit));
            return (n, Math.Min(rows, cores / Cards / n));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("KoiCardTexTool.Tests")]

namespace KoiCardTexTool
{
    internal readonly record struct TextureOverride(string Format, int Limit);

    // Shared by the workers of one operation. Collections are copied or frozen before dispatch.
    public sealed record ProcessingOptions
    {
        public bool ProtectOwn { get; init; } = TexTool.ProtectOwn;
        public bool MatcapCircleJpeg { get; init; } = TexTool.MatcapCircleJpeg;
        public bool NonalphaJpeg { get; init; } = TexTool.NonalphaJpeg;
        public bool CopySkipped { get; init; } = SkipCopy.On;
        public bool OptimizeJpeg { get; init; } = JpegOpt.Enabled;
        public bool UseGrayAlpha { get; init; } = PngEnc.UseGrayAlpha;
        public bool ColorMode { get; init; } = Resample.ColorMode;
        public bool DetailMode { get; init; } = Resample.DetailMode;
        public bool Premul { get; init; } = Resample.Premul;
        public bool SharpenAlpha { get; init; } = Resample.SharpAlphaData;
        public int ProtectOwnMax { get; init; } = TexTool.ProtectOwnMax;
        public int ForceJpgAlphaLevel { get; init; } = TexTool.ForceJpgAlphaLevel;
        public int SharpenPct { get; init; } = Resample.SharpenPct;
        public int UpGlobal { get; init; } = Resample.UpGlobal;
        public int UpCeiling { get; init; } = Resample.UpCeiling;
        public int DenoiseRadius { get; init; } = Resample.DenoiseRadius;
        public double Sharpen { get; init; } = Resample.Sharpen;
        public double SharpenEdgeMax { get; init; } = Resample.SharpenEdgeMax;
        public double StructGamma { get; init; } = Resample.StructGamma;
        public double DirtyThreshold { get; init; } = Resample.DirtyThreshold;
        public double DenoiseEps { get; init; } = Resample.DenoiseEps;
        public string UpKernel { get; init; } = Resample.UpKernel;
        public string SharpMode { get; init; } = Resample.SharpMode;
        public string Denoise { get; init; } = Resample.Denoise;
        public FrozenSet<string> ForceJpgClasses { get; init; } = TexTool.ForceJpgClasses;
        readonly bool allowAlpha = Environment.GetEnvironmentVariable("KOITEX_NOALPHASHARP") != "1";
        internal bool SharpAlphaData => SharpenAlpha && allowAlpha;
        public AdaptiveMode Adaptive { get; private init; }
        internal ProcessingOptions WithMode(AdaptiveMode mode) => this with { Adaptive = mode };
        internal readonly WorkerBudget Workers;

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

        public ProcessingOptions(int cards = 1, int textures = 0, AdaptiveMode adaptive = AdaptiveMode.Off, int memoryMiB = 0)
        {
            Adaptive = adaptive;
            Workers = new WorkerBudget(Environment.ProcessorCount, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
                cards, textures > 0 ? textures : TexTool.TexJobs(int.MaxValue), PngEnc.ParThreads, memoryMiB);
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

        internal WorkerBudget(int processors, long available, int cards, int textureLimit, int rowLimit, int memoryMiB = 0)
        {
            cores = Math.Max(1, processors);
            long budget = Math.Clamp(available / 3, 512 * MiB, 8192 * MiB);
            Cards = Math.Clamp(cards, 1, Math.Min(cores, Math.Max(1, (int)(budget / (1024 * MiB)))));
            // Bound concurrent reservations separately from each card's CPU share.
            // Keep single-card processing unchanged and always allow one oversized job.
            if (memoryMiB != 0 && (memoryMiB is < 128 or > 8192))
                throw new ArgumentOutOfRangeException(nameof(memoryMiB));
            // Two 200 MiB cards with four texture workers each fit. Smaller cards
            // can share the remaining headroom without exceeding the system budget.
            long cap = memoryMiB > 0 ? memoryMiB * MiB : Cards > 1 ? 5632 * MiB : budget;
            batchLimit = Math.Min(budget, cap);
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

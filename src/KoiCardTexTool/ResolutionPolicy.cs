using System;
using System.Drawing;

namespace KoiCardTexTool
{
    // Default(struct) preserves legacy plan/slot/preset sizes. The WPF host opts in once per job.
    internal readonly struct ResolutionPolicy
    {
        readonly bool automatic;
        internal readonly int Limit;

        internal ResolutionPolicy(int limit)
        {
            if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
            automatic = true;
            Limit = limit;
        }

        internal bool Exceeds(int edge) => Limit > 0 && edge > Limit;
        internal int Clamp(int edge) => Exceeds(edge) ? Limit : edge;

        // Increase the initial pixel budget in proportion to the source long edge.
        // Double the source dimensions -> twice the initial pixels, not four times.
        // Preserve small maps, snap to 64 px and let the content pass raise the target.
        internal int Initial(AdaptiveMode mode, int source, int rule, int exclusive = 0)
        {
            if (!automatic || mode == AdaptiveMode.Off) return Math.Max(rule, exclusive);
            int weight = mode switch
            {
                AdaptiveMode.Compact => 64,
                AdaptiveMode.Balanced => 128,
                AdaptiveMode.Quality => 256,
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
            int edge = (int)Math.Round(Math.Sqrt((double)source * weight) / 64) * 64;
            int floor = mode == AdaptiveMode.Compact ? 256 : 384;
            int ceiling = mode == AdaptiveMode.Compact ? 1024 : 2048;
            return Math.Min(source, Math.Max(exclusive, Math.Clamp(edge, floor, ceiling)));
        }

        internal int Target(AdaptiveMode mode, Bitmap image, string cls, int rule, int exclusive,
            bool opaque, int pngBytes, out string protection)
        {
            int source = Math.Max(image.Width, image.Height);
            int start = Initial(mode, source, rule, exclusive);
            protection = null;
            if (mode == AdaptiveMode.Off || start <= 0 || start >= source || (Limit > 0 && start >= Limit))
                return Clamp(start);
            int chosen = AdaptiveResolution.Choose(image, cls, start, opaque, pngBytes, mode, out protection);
            // The quality profile should not discard a thin thread protected by balanced.
            // Skip the extra sampling if the source, manual limit or detail ceiling is already met.
            if (automatic && mode == AdaptiveMode.Quality && cls == "maintex"
                && chosen < Clamp(Math.Min(source, 2048)))
            {
                int baseline = Initial(AdaptiveMode.Balanced, source, rule, exclusive);
                int detail = AdaptiveResolution.Choose(image, cls, baseline, opaque, pngBytes,
                    AdaptiveMode.Balanced, out string reason);
                if (detail > chosen)
                {
                    chosen = detail;
                    protection = reason;
                }
            }
            return Clamp(chosen);
        }

        internal int Trial(AdaptiveMode mode, string cls, int selected, int source) =>
            Clamp(AdaptiveResolution.TrialEdge(mode, cls, selected, source));
    }
}

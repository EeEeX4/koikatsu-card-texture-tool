using System;
using System.Drawing;
using System.Drawing.Imaging;

namespace KoiCardTexTool
{
    internal enum AdaptiveMode { Off, Compact, Balanced, Quality }

    // Opt-in: a positive size is a baseline, not a hard ceiling. Never enlarge a source.
    internal static class AdaptiveResolution
    {
        // Packed data channels do not predict rendered colour error. Keep their initial cap.
        internal static int TrialEdge(AdaptiveMode mode, string cls, int cap, int sourceEdge) =>
            mode == AdaptiveMode.Balanced && cap > 0 && cap < 2048 && cap < sourceEdge && !Resample.IsDataClass(cls)
                ? Math.Min(sourceEdge, Math.Min(2048, 2 * cap)) : cap;

        // Deterministic, stratified samples in source space. Compare actual resized pixels
        // before encoding. Weight colour by alpha so hidden RGB does not trigger a larger trial.
        internal static unsafe double ColourError(Bitmap source, Bitmap candidate)
        {
            int w = source.Width, h = source.Height, cw = candidate.Width, ch = candidate.Height;
            var fmt = PixelFormat.Format32bppArgb;
            var a = source.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, fmt);
            try
            {
                var b = candidate.LockBits(new Rectangle(0, 0, cw, ch), ImageLockMode.ReadOnly, fmt);
                try
                {
                    int dx = (w + 191) / 192, dy = (h + 191) / 192, count = 0;
                    double sum = 0;
                    uint seed = 17;
                    for (int j = 0; j < h; j += dy)
                    for (int i = 0; i < w; i += dx)
                    {
                        seed = unchecked(seed * 1664525u + 1013904223u);
                        int x = i + (int)((seed >> 16) % Math.Min(dx, w - i));
                        int y = j + (int)((seed & 65535) % Math.Min(dy, h - j));
                        byte* p = (byte*)a.Scan0 + y * a.Stride + 4 * x;
                        double u = Math.Clamp((x + .5) * cw / w - .5, 0, cw - 1);
                        double v = Math.Clamp((y + .5) * ch / h - .5, 0, ch - 1);
                        int x0 = (int)u, y0 = (int)v;
                        u -= x0; v -= y0;
                        byte* q = (byte*)b.Scan0 + y0 * b.Stride + 4 * x0;
                        int right = x0 + 1 < cw ? 4 : 0, down = y0 + 1 < ch ? b.Stride : 0;
                        for (int c = 0; c < 4; c++)
                        {
                            bool premul = c != 3;
                            double top = Value(q, c, premul) * (1-u) + Value(q+right, c, premul) * u;
                            double bottom = Value(q+down, c, premul) * (1-u) + Value(q+down+right, c, premul) * u;
                            sum += Math.Abs(Value(p, c, premul) - (top * (1-v) + bottom * v));
                        }
                        count++;
                    }
                    return sum / (4 * count);
                }
                finally { candidate.UnlockBits(b); }
            }
            finally { source.UnlockBits(a); }

            static double Value(byte* p, int c, bool premul) => premul ? p[c] * p[3] / 255.0 : p[c];
        }

        // Always measure the final payload, including JPEG quantization and PNG repacking.
        internal static double EncodedError(Bitmap source, TexJob job)
        {
            if (TextureBudget.SourcePixels(job)) return 0;
            using var stream = new System.IO.MemoryStream(job.Out, writable: false);
            using var decoded = new Bitmap(stream);
            return ColourError(source, decoded);
        }

        internal static bool Improves(double before, double after) =>
            before >= 2 && before - after >= Math.Max(.5, before * .14);

        internal static AdaptiveMode Parse(string choice) => choice.ToLowerInvariant() switch
        {
            "0" or "off" => AdaptiveMode.Off,
            "compact" => AdaptiveMode.Compact,
            "balanced" => AdaptiveMode.Balanced,
            "1" or "quality" => AdaptiveMode.Quality,
            _ => throw new ArgumentException("adaptive=0|compact|balanced|quality (1=quality)")
        };

        internal static unsafe int Choose(Bitmap bitmap, string cls, int baseline, bool opaque, int pngBytes,
                                          AdaptiveMode mode = AdaptiveMode.Quality)
        {
            int w = bitmap.Width, h = bitmap.Height, edge = Math.Max(w, h);
            if (mode == AdaptiveMode.Off || baseline <= 0 || edge <= baseline) return baseline;

            // Sparse overlays cost little on disk and fine lines can disappear in a single reduction.
            bool sparse = pngBytes > 0 && pngBytes <= (long)w * h / 32;
            if (sparse && (mode == AdaptiveMode.Quality ||
                (mode == AdaptiveMode.Balanced && pngBytes <= 128 * 1024))) return edge;
            if (w < 2 || h < 2) return edge;

            int samples = 0, strong = 0, alpha = 0;
            int dx = Math.Max(1, w / 128), dy = Math.Max(1, h / 128);
            int radius = Math.Clamp(edge / baseline, 1, 8);
            var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h - 1; y += dy)
                {
                    byte* row = (byte*)data.Scan0 + y * data.Stride;
                    byte* below = (byte*)data.Scan0 + Math.Min(h - 1, y + radius) * data.Stride;
                    // Stagger the sample grid to avoid aliasing periodic patterns.
                    for (int x = (y / dy * 17) % dx; x < w - 1; x += dx)
                    {
                        byte* p = row + x * 4;
                        byte* right = row + Math.Min(w - 1, x + radius) * 4;
                        byte* down = below + x * 4;
                        samples++;
                        if (!opaque && (Math.Abs(p[3] - right[3]) >= 24 || Math.Abs(p[3] - down[3]) >= 24)) alpha++;
                        for (int c = 0; c < 3; c++)
                            if (Math.Abs(p[c] - right[c]) >= 24 || Math.Abs(p[c] - down[c]) >= 24)
                            { strong++; break; }
                    }
                }
            }
            finally { bitmap.UnlockBits(data); }

            bool dataMap = Resample.IsDataClass(cls);
            // Compact spends extra pixels only on frequent, sharp transparency transitions.
            // Balanced also protects sparse overlays and pronounced data-map or colour edges.
            if (mode == AdaptiveMode.Compact)
                return alpha * 20 >= samples ? (int)Math.Min(edge, baseline * 3L / 2) : baseline;
            if (mode == AdaptiveMode.Balanced)
            {
                bool protect = sparse || alpha * 100 >= samples ||
                    (dataMap ? strong * 10 >= samples : strong * 5 >= samples);
                return protect ? (int)Math.Min(edge, 2L * baseline) : baseline;
            }
            int factor = alpha * 100 >= samples || (dataMap && strong * 10 >= samples) ? 4
                       : dataMap || strong * 20 >= samples || alpha * 500 >= samples ? 2 : 1;
            return (int)Math.Min(edge, (long)baseline * factor);
        }
    }
}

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

        internal static int Choose(Bitmap bitmap, string cls, int baseline, bool opaque, int pngBytes,
                                   AdaptiveMode mode = AdaptiveMode.Quality) =>
            Choose(bitmap, cls, baseline, opaque, pngBytes, mode, out _);

        internal static unsafe int Choose(Bitmap bitmap, string cls, int baseline, bool opaque, int pngBytes,
                                          AdaptiveMode mode, out string protection)
        {
            protection = null;
            int w = bitmap.Width, h = bitmap.Height, edge = Math.Max(w, h);
            if (mode == AdaptiveMode.Off || baseline <= 0 || edge <= baseline) return baseline;

            // Sparse overlays cost little on disk and fine lines can disappear in a single reduction.
            bool sparse = pngBytes > 0 && pngBytes <= (long)w * h / 32;
            if (sparse && (mode == AdaptiveMode.Quality ||
                (mode == AdaptiveMode.Balanced && pngBytes <= 128 * 1024))) return edge;
            if (w < 2 || h < 2) return edge;

            bool inspect = mode == AdaptiveMode.Balanced && cls == "maintex" && edge >= 512 &&
                baseline < 2048 && w >= 8 && h >= 8;
            int probes = 0, narrow = 0, crossings = 0, ink = 0, linked = 0, smooth = 0;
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
                if (inspect)
                {
                    // One jittered sample per cell. A narrow stroke has similar colours
                    // on either side, unlike a silhouette. Ignore RGB hidden by alpha.
                    uint seed = 913;
                    int sx = (w + 191) / 192, sy = (h + 191) / 192;
                    for (int y = 2; y < h - 2; y += sy)
                    for (int x = 2; x < w - 2; x += sx)
                    {
                        seed = unchecked(seed * 1664525u + 1013904223u);
                        int u = x + (int)((seed >> 16) % Math.Min(sx, w - 2 - x));
                        seed = unchecked(seed * 1664525u + 1013904223u);
                        int v = y + (int)((seed >> 16) % Math.Min(sy, h - 2 - y));
                        byte* p = (byte*)data.Scan0 + v * data.Stride + 4 * u;
                        probes++;
                        if (Math.Abs(p[3] - p[7]) < 15) smooth++;

                        bool a = !opaque && Cut(p, 8);
                        bool b = !opaque && Cut(p, 2 * data.Stride);
                        if (a || b)
                        {
                            narrow++;
                            if (a && b) crossings++;
                            if (Continuous(p, data.Stride + 4, true) || Continuous(p, data.Stride - 4, true) ||
                                (a && Continuous(p, data.Stride, true)) ||
                                (b && Continuous(p, 4, true))) linked++;
                        }
                        if (!opaque && p[3] < 224) continue;
                        bool horizontal = Ink(p, 8), vertical = Ink(p, 2 * data.Stride);
                        if ((horizontal && Continuous(p, data.Stride, false)) ||
                            (vertical && Continuous(p, 4, false)) ||
                            ((horizontal || vertical) &&
                             (Continuous(p, data.Stride + 4, false) || Continuous(p, data.Stride - 4, false)))) ink++;
                    }
                }
            }
            finally { bitmap.UnlockBits(data); }

            static bool Ridge(int c, int l, int r) =>
                Math.Abs(l - r) < 60 && Math.Abs(c - l) >= 80 && Math.Abs(c - r) >= 80;
            static int Light(byte* p) => (p[0] + 2 * p[1] + p[2]) / 4;
            static bool Cut(byte* p, int step) => Ridge(p[3], p[3 - step], p[3 + step]);
            // Follow a stroke along its tangent to avoid treating random speckle as line art.
            static bool Continuous(byte* p, int step, bool alpha)
            {
                for (int offset = -2; offset <= 2; offset++)
                {
                    if (offset == 0) continue;
                    byte* q = p + offset * step;
                    if (alpha ? Math.Abs(q[3] - p[3]) > 40 :
                        q[3] < 224 || Math.Abs(Light(q) - Light(p)) > 32) return false;
                }
                return true;
            }
            static bool Ink(byte* p, int step) =>
                p[3] >= 224 && p[3 - step] >= 224 && p[3 + step] >= 224 &&
                Ridge(Light(p), Light(p - step), Light(p + step));

            bool dataMap = Resample.IsDataClass(cls);
            // Compact spends extra pixels only on frequent, sharp transparency transitions.
            // Balanced also protects sparse overlays and pronounced data-map or colour edges.
            if (mode == AdaptiveMode.Compact)
                return alpha * 20 >= samples ? (int)Math.Min(edge, baseline * 3L / 2) : baseline;
            if (mode == AdaptiveMode.Balanced)
            {
                bool protect = sparse || alpha * 100 >= samples ||
                    (dataMap ? strong * 10 >= samples : strong * 5 >= samples);
                int initial = protect ? (int)Math.Min(edge, 2L * baseline) : baseline;
                if (!inspect || probes < 1024 || initial >= 2048) return initial;
                // Dense perforations have sharp two-axis peaks on a mostly smooth
                // field. Exclude random alpha noise, even when peaks are frequent.
                bool mesh = narrow * 100 >= probes * 3 && crossings * 200 >= probes && smooth * 2 > probes;
                bool thin = narrow * 10000 >= probes * 8 && narrow >= 24 && linked * 6 >= narrow && smooth * 2 > probes;
                bool lines = ink * 500 >= probes && ink >= 32;
                if (!mesh && !thin && !lines) return initial;
                int preferred = (int)Math.Min(Math.Min(edge, 2048), baseline * (mesh ? 4L : thin ? 3L : 2L));
                if (preferred <= initial) return initial;
                protection = mesh ? "mesh" : thin ? "alpha" : "ink";
                return preferred;
            }
            int factor = alpha * 100 >= samples || (dataMap && strong * 10 >= samples) ? 4
                       : dataMap || strong * 20 >= samples || alpha * 500 >= samples ? 2 : 1;
            return (int)Math.Min(edge, (long)baseline * factor);
        }
    }
}

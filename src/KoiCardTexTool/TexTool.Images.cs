using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace KoiCardTexTool
{
    public static partial class TexTool
    {
        // ---------- image helpers ----------
        static Bitmap Load(BinRef source)
        {
            // Keep the bounded stream alive until GDI+ has detached the decoded bitmap.
            using (var ms = new MemoryStream(source.B, source.Off, source.Len, false))
            using (var im = Image.FromStream(ms, false, false))
                return new Bitmap(im);
        }

        static Bitmap ToArgb(Bitmap src)
        {
            if (src.PixelFormat == PixelFormat.Format32bppArgb) return src;
            var o = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(o))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height));
            }
            return o;
        }

        /// <summary>扫一遍像素，判断三类事实：
        /// flatAlpha  = alpha 是否恒为 255（"平坦 alpha"）
        /// gray       = 是否每个像素 R==G==B（严格灰度，可无损降通道）
        /// alphaFlat05= alpha 是否**几乎恒为 127（≈0.5）的占位值**
        ///
        /// 第三项是为「alpha 也锐化」把关的：实测 37 张被锐化的法线里，多数 alpha 的
        /// p5 和 p95 都等于 127 —— 那是作者工具写进去的**占位常数**，不是掩罩。
        /// 锐化一条几乎恒定的通道只会放大那几个离群点（体积 +、画质无），所以这种要跳过。
        ///
        /// 第四项 alphaCircleOnly 是给 matcap 的例外规则把关的（见 MatcapCircleJpeg 注释）：
        /// "非不透明"（**a &lt; 250**，把 254/253 这种抖动也算上）的像素，是否**只出现在内切圆之外**。
        /// 判据是"圆内 a&lt;250 的像素占圆内面积的比例 ≤ 0.5%"。
        /// 5% 内不算：实测 9 张可放行的 matcap 圆内占比都在 0.17% 以下，而真形状掩罩是 2.1% / 23%。</summary>
        static void Analyze(Bitmap argb, out bool flatAlpha, out bool gray, out bool alphaFlat05,
                            out bool alphaCircleOnly)
        {
            flatAlpha = true; gray = true; alphaFlat05 = true; alphaCircleOnly = false;
            int w = argb.Width, h = argb.Height;
            long n = 0, nmid = 0, nlow = 0, nlowIn = 0;
            var bd = argb.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                unsafe
                {
                    for (int y = 0; y < h; y++)
                    {
                        byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                        // 内切圆判据：把像素中心归一化到 [-1,1]，半径 > 1 即在圆外
                        double dy = (y + 0.5) / h * 2 - 1;
                        for (int x = 0; x < w; x++)
                        {
                            byte b0 = row[x * 4], g0 = row[x * 4 + 1], r0 = row[x * 4 + 2], a0 = row[x * 4 + 3];
                            if (a0 != 255) flatAlpha = false;
                            if (gray && (b0 != g0 || g0 != r0)) gray = false;
                            n++;
                            if (a0 >= 120 && a0 <= 136) nmid++;
                            if (a0 < 250)
                            {
                                nlow++;
                                double dx = (x + 0.5) / w * 2 - 1;
                                if (dx * dx + dy * dy <= 1.0) nlowIn++;
                            }
                            // 三项都已有结论才提前退出：flatAlpha 和 gray 已否，且中段像素已超 5%
                            if (!flatAlpha && !gray && nmid * 20 > n) return;
                        }
                    }
                }
            }
            finally { argb.UnlockBits(bd); }
            // 阈值 95%：实测"占位 127"的那些 ≥99% 落在 ±8 内；
            // 真有内容的（双峰掩罩 / 与亮度相关 / 宽分布）远远低于这个值。
            alphaFlat05 = n > 0 && (double)nmid / n > 0.95;
            // 分母用"圆内像素数"而不是总像素数：圆边掩罩的四个角本来就不该参与判定。
            alphaCircleOnly = n == 0 || (double)nlowIn / n <= 0.005;
        }

        static void Analyze(Bitmap argb, out bool flatAlpha, out bool gray, out bool alphaFlat05)
        {
            bool dummyCircle;
            Analyze(argb, out flatAlpha, out gray, out alphaFlat05, out dummyCircle);
        }

        static void Analyze(Bitmap argb, out bool flatAlpha, out bool gray)
        {
            bool dummy, dummy2;
            Analyze(argb, out flatAlpha, out gray, out dummy, out dummy2);
        }

        /// <summary>同尺寸下的**精确**像素拷贝（不做任何插值）。
        /// 为什么需要：GDI+ 的 DrawImage 即使 1:1 + HighQualityBicubic 也会让像素挪动 ±1
        /// （实测某张灰度+alpha 贴图有近一半像素的灰阶差 1），这会破坏"无损"承诺。</summary>
        static unsafe Bitmap CopyExact(Bitmap src, PixelFormat want)
        {
            int w = src.Width, h = src.Height;
            var dst = new Bitmap(w, h, want);
            var sd = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var dd = dst.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, want);
            try
            {
                bool rgb24 = want == PixelFormat.Format24bppRgb;
                for (int y = 0; y < h; y++)
                {
                    byte* s = (byte*)sd.Scan0 + y * sd.Stride;
                    byte* d = (byte*)dd.Scan0 + y * dd.Stride;
                    if (!rgb24) Buffer.MemoryCopy(s, d, (long)w * 4, (long)w * 4);
                    else for (int x = 0; x < w; x++) { d[x * 3] = s[x * 4]; d[x * 3 + 1] = s[x * 4 + 1]; d[x * 3 + 2] = s[x * 4 + 2]; }
                }
            }
            finally { src.UnlockBits(sd); dst.UnlockBits(dd); }
            return dst;
        }

        static Bitmap Resize(Bitmap src, int w, int h, bool gray, bool flatAlpha, bool detail, bool premul, bool denoise,
                             bool alphaSharp, double sharpK, double sharpKEdge, string sharpMode,
                             ProcessingOptions options, TextureMetrics metrics)
        {
            // GDI+ cannot create a Graphics from an indexed bitmap, so resample into a normal
            // format first and only then (optionally) pack into 8bpp gray.
            PixelFormat work = flatAlpha ? PixelFormat.Format24bppRgb : PixelFormat.Format32bppArgb;
            bool downscaled = (w < src.Width || h < src.Height);
            bool upscaled = (w > src.Width || h > src.Height);      // v2.33
            Bitmap tmp = null;
            bool areaPath = false;

            // ---- 第 1 步：降采样 ----
            // 「细节图保细节」只决定**用哪种降采样核**：勾上 = 数据贴图用面积平均（+彩色贴图看 colorArea），
            // 不勾 = 退回 GDI+ 双三次。它不再管锐化（锐化已独立成第 3 步）。
            if (w == src.Width && h == src.Height)
            {
                tmp = CopyExact(src, work);                  // 同尺寸：精确拷贝，绝不插值
            }
            // ---- 第 1 步之二：放大（v2.33；目标大于源时才有这一步）----
            // 放在降采样分支**之前**决定路径：两者互斥（一个放大一个缩小），
            // 但放大不依赖「细节图保细节」那个开关 —— 那个开关管的是"缩小用哪种核"。
            if (tmp == null && upscaled)
            {
                // 核名从**只读**静态取：没有"按贴图指定放大核"这种需求，所以不存在逐贴图写静态的串味问题
                // （锐化之所以要逐贴图传参，是因为它可以按贴图覆盖）。
                tmp = Resample.Upscale(src, w, h, options.UpKernel, premul);
            }
            if (tmp == null && downscaled && detail && options.DetailMode)
            {
                // 【实验项 E】结构保留降采样：在"平均"这一步就保住细线/蕾丝。
                tmp = options.StructGamma > 0 ? Resample.AreaStruct(src, w, h, premul, options.StructGamma) : null;
                if (tmp == null) tmp = Resample.Area(src, w, h, premul);      // 整数倍：块平均（快）
                if (tmp == null) tmp = Resample.AreaF(src, w, h, premul);   // 非整数倍：分数权重面积平均
                if (tmp != null) { metrics.AreaUsed++; areaPath = true; }
            }
            if (tmp == null)
            {
                tmp = new Bitmap(w, h, work);
                using (var g = Graphics.FromImage(tmp))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, w, h));
                }
            }

            // ---- 第 2 步：降噪/去块（off / all / dirty）----
            // 只处理源自带 JPEG 伪影的（作者从 JPEG 导出的）。必须排在锐化**前面**：
            // 先锐化再降噪等于把刚放大的噪声又抹一遍，白费。
            if (areaPath && denoise && options.Denoise != "off")
            {
                bool dirty = false;
                if (options.Denoise == "dirty")
                {
                    dirty = Resample.Blockiness(src) > options.DirtyThreshold;
                    if (dirty) metrics.DirtSeen++;
                }
                if (options.Denoise == "all" || dirty)
                {
                    Resample.Guided(tmp, options.DenoiseRadius, options.DenoiseEps);
                    metrics.Denoised++;
                }
            }

            // ---- 第 3 步：锐化（**独立阶段**）----
            // 运行条件只有一条：**这张贴图的分辨率真的变过**（缩小或放大）。
            // 不再要求"数据类贴图"、不再要求"勾了细节图保细节" —— 彩色贴图走 GDI+ 双三次那条路
            // 也会被锐化。没变分辨率的贴图（同尺寸精确拷贝）一律不锐化。
            // v2.33：放大也算"变过" —— 放大后的画面天生偏软（重建插值必然低通），
            // 这时候的锐化是补回锐度的主力，不锐化等于白白放大。
            // 强度/方式由调用方算好传进来（可能是这张贴图自己的按贴图规则，
            // 也可能是全局值）—— 不能在这里读 Resample 的静态字段：贴图是**并行**处理的，
            // 按贴图改静态值会串味。
            if ((downscaled || upscaled) && sharpK > 0)
            {
                if (sharpMode == "cas") Resample.CasInPlace(tmp, sharpK, alphaSharp, premul);
                else Resample.UnsharpInPlace(tmp, sharpK, sharpKEdge, alphaSharp, premul);
                metrics.SharpUsed++;
            }

            // ---- 第 4 步：可选打包成 8bpp 灰度 ----
            if (!(gray && flatAlpha)) return tmp;

            var idx = new Bitmap(w, h, PixelFormat.Format8bppIndexed);
            var pal = idx.Palette;
            for (int i = 0; i < 256; i++) pal.Entries[i] = Color.FromArgb(255, i, i, i);
            idx.Palette = pal;
            var sd = tmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, work);
            var dd = idx.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
            try
            {
                unsafe
                {
                    int bpp = flatAlpha ? 3 : 4;
                    for (int y = 0; y < h; y++)
                    {
                        byte* s = (byte*)sd.Scan0 + y * sd.Stride;
                        byte* d = (byte*)dd.Scan0 + y * dd.Stride;
                        for (int x = 0; x < w; x++) d[x] = s[x * bpp + (flatAlpha ? 0 : 0)];
                    }
                }
            }
            finally { tmp.UnlockBits(sd); idx.UnlockBits(dd); }
            tmp.Dispose();
            return idx;
        }

        static byte[] EncodePng(Bitmap b)
        {
            using (var ms = new MemoryStream())
            {
                b.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        static byte[] EncodeJpeg(Bitmap b, int quality)
        {
            ImageCodecInfo jpg = null;
            foreach (var c in ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == ImageFormat.Jpeg.Guid) { jpg = c; break; }
            using (var ps = new EncoderParameters(1))
            {
                ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                using (var ms = new MemoryStream())
                {
                    b.Save(ms, jpg, ps);
                    return ms.ToArray();
                }
            }
        }

        /// <summary>把 HDR 贴图按线性空间缩到上限内并重新编码成 RGBE。
        /// 返回 null 表示不改（尺寸已经够小 / 编出来反而更大 / 头部异常），调用方原样保留。</summary>
        static byte[] ReduceHdr(byte[] raw, Rule rule, string mode, int maxSize, int maskSize, Action<string> log, ref TexStat st, AdaptiveMode adaptive, ResolutionPolicy sizing)
        {
            int pw, ph;
            if (!Hdr.PeekSize(raw, out pw, out ph))
            {
                if (sizing.Limit > 0)
                    throw new InvalidDataException($"TexID {st.Id} 无法读取 HDR 尺寸，无法确认长边上限。");
                log("  [跳过] TexID " + st.Id + ": HDR 头部异常，原样保留");
                return null;
            }
            st.Before = pw + "x" + ph;
            st.After = pw + "x" + ph;
            int cap = rule != null ? rule.Size : (mode == "png" ? maskSize : maxSize);
            int source = Math.Max(pw, ph);
            cap = sizing.Clamp(sizing.Initial(adaptive, source, cap));
            if (cap <= 0 || source <= cap)
            {
                log(string.Format("  [HDR] TexID {0}: {1}x{2} 未超过上限 {3}，原样保留（{4} 字节）",
                    st.Id, pw, ph, cap <= 0 ? "不限" : cap.ToString(), raw.Length));
                return null;
            }
            double sc = (double)cap / Math.Max(pw, ph);
            int nw = Math.Max(1, (int)Math.Round(pw * sc)), nh = Math.Max(1, (int)Math.Round(ph * sc));
            try
            {
                var im = Hdr.Decode(raw);
                var sm = Hdr.ResizeBox(im, nw, nh);
                var enc = Hdr.Encode(sm);
                st.After = nw + "x" + nh;
                if (enc.Length >= raw.Length && !sizing.Exceeds(source))
                {
                    st.After = pw + "x" + ph;
                    log(string.Format("  [HDR] TexID {0}: 重新编码后没有更小（{1} → {2} 字节），原样保留",
                        st.Id, raw.Length, enc.Length));
                    return null;
                }
                log(string.Format("  [HDR] TexID {0}: {1}x{2} → {3}x{4}，{5} → {6} 字节（线性空间盒式缩放，格式仍是 HDR）",
                    st.Id, pw, ph, nw, nh, raw.Length, enc.Length));
                return enc;
            }
            catch (Exception ex)
            {
                if (sizing.Exceeds(source)) throw;
                st.After = pw + "x" + ph;
                log(string.Format("  [跳过] TexID {0}: HDR 处理失败（{1}），原样保留", st.Id, ex.Message));
                return null;
            }
        }

        static Bitmap To24(Bitmap src)
        {
            var o = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(o))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height));
            }
            return o;
        }

        static bool Risky(List<string> pl)
        {
            foreach (var p in pl)
            {
                if (p == null) continue;
                if (p.Contains("Bump") || p.Contains("Mask") || p.Contains("Normal")) return true;
            }
            return false;
        }

        static string Desc(PixelFormat pf)
        {
            if ((pf & PixelFormat.Alpha) != 0) return "ARGB";
            if (pf == PixelFormat.Format8bppIndexed || pf == PixelFormat.Format4bppIndexed || pf == PixelFormat.Format1bppIndexed) return "P";
            if (pf == PixelFormat.Format24bppRgb) return "RGB";
            return pf.ToString().Replace("Format", "");
        }
    }
}

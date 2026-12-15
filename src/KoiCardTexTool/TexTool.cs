using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace KoiCardTexTool
{
    /// <summary>一条贴图规则：格式 + 最大边，外加三项**可按部位/按贴图单独指定**的处理方式。
    ///
    /// 三项的"跟随"用哨兵值表示（-1 / 空串），表示"用界面上那套全局设置"：
    ///   SharpenPct  -1 = 跟随全局锐化强度（0 表示这张不锐化）
    ///   SharpenMode "" = 跟随全局锐化方式（cas | edge）
    ///   GrayA       -1 = 跟随全局「灰度用 2 通道」
    /// 这样老预设/老 plan（没这三个字段）读进来就是"全部跟随"，行为与以前完全一致。</summary>
    public sealed class Rule
    {
        public string Format = "keep";   // keep | png | jpeg | auto
        public int Size = 0;             // max edge, 0 = do not rescale
        public int SharpenPct = -1;      // -1 = 跟随全局；0 = 这张不锐化
        public string SharpenMode = "";  // "" = 跟随全局；cas | edge
        public int GrayA = -1;           // -1 = 跟随全局；0 = 关；1 = 开
        /// <summary>放大倍率（v2.33）：-1 = 跟随全局；0 = 不放大；2 = ×2；4 = ×4。
        /// 只对**彩色类**生效（法线/掩罩/高度忽略并记一行日志）。
        /// 放大要受「最大边」和 Resample.UpCeiling 双上限约束：装不下就降级（×4→×2→不放大）。</summary>
        public int Up = -1;
        public Rule() { }
        public Rule(string f, int s) { Format = f; Size = s; }
        public Rule Clone()
        {
            return new Rule(Format, Size) { SharpenPct = SharpenPct, SharpenMode = SharpenMode, GrayA = GrayA, Up = Up };
        }
        /// <summary>四项都是"跟随"吗？（决定要不要写进 JSON）</summary>
        public bool AllFollow { get { return SharpenPct < 0 && string.IsNullOrEmpty(SharpenMode) && GrayA < 0 && Up < 0; } }
    }

    public static class Classes
    {
        public static readonly string[] Order =
        {
            "maintex", "normal", "mask", "height", "emission", "reflection", "matcap", "highcolor", "other"
        };

        public static string Label(string c)
        {
            switch (c)
            {
                case "maintex": return "主贴图 MainTex（衣服主体颜色）";
                case "normal": return "法线贴图 Normal/Bump";
                case "mask": return "遮罩 Mask";
                case "height": return "高度/视差 Parallax/Height";
                case "emission": return "发光 Emission";
                case "reflection": return "反射 Reflection";
                case "matcap": return "材质球 MatCap";
                case "highcolor": return "高光色 HighColor";
                default: return "其它 / 未分类";
            }
        }

        /// <summary>短标签（下拉框用；完整标签见 <see cref="Label"/>）。</summary>
        public static string Short(string c)
        {
            switch (c)
            {
                case "maintex": return "主贴图";
                case "normal": return "法线贴图";
                case "mask": return "遮罩";
                case "height": return "高度/视差";
                case "emission": return "发光";
                case "reflection": return "反射";
                case "matcap": return "材质球";
                case "highcolor": return "高光色";
                default: return "其它/未分类";
            }
        }

        public static string Note(string c)
        {
            switch (c)
            {
                case "maintex": return "JPEG 安全（无 alpha 时），压缩收益最大";
                case "normal": return "JPEG 会产生明暗色带，建议原样或只降分辨率";
                case "mask": return "JPEG 噪声变成阴影条带，建议原样";
                case "height": return "凹凸细节，建议原样";
                case "emission": return "发光图，JPEG 一般可行";
                case "reflection": return "反射图，通常很小";
                case "matcap": return "球面高光图，JPEG 一般可行";
                case "highcolor": return "高光颜色图，JPEG 一般可行";
                default: return "无法判定的贴图，默认不动最安全";
            }
        }

        /// <summary>Classify by shader property name (first rule hit wins) - never by TexID.
        /// 法线/遮罩/高度 优先（怕 JPEG），其余按 MainTex 优先，这样"主贴图"行覆盖所有含 MainTex 的贴图。</summary>
        public static string Classify(List<string> props)
        {
            string[] order = { "mask", "normal", "height", "maintex", "emission", "reflection", "matcap", "highcolor" };
            foreach (var key in order)
            {
                foreach (var p0 in props)
                {
                    string p = (p0 ?? "").ToLowerInvariant();
                    switch (key)
                    {
                        case "mask": if (p.Contains("mask")) return key; break;
                        case "normal": if (p.Contains("normal") || p.Contains("bump")) return key; break;
                        case "height": if (p.Contains("parallax") || p.Contains("height")) return key; break;
                        case "emission": if (p.Contains("emission") || p.Contains("emitt")) return key; break;
                        case "reflection": if (p.Contains("reflection") || p.Contains("reflective")) return key; break;
                        case "matcap": if (p.Contains("matcap")) return key; break;
                        case "highcolor": if (p.Contains("highcolor") || p.Contains("high_color")) return key; break;
                        case "maintex": if (p.Contains("maintex") || p.Contains("main_tex")) return key; break;
                    }
                }
            }
            return "other";
        }

        public static Dictionary<string, Rule> DefaultPlan()
        {
            var plan = new Dictionary<string, Rule>();
            foreach (var c in Order) plan[c] = new Rule("keep", 0);
            plan["maintex"] = new Rule("auto", 1024);
            return plan;
        }

        public static bool IsNoop(Dictionary<string, Rule> plan)
        {
            foreach (var kv in plan) if (kv.Value.Format != "keep") return false;
            return true;
        }
    }

    public sealed class TexStat
    {
        public object Id;
        public string Cls = "", Before = "-", After = "-", Fmt = "", Mode = "", Props = "-";
        public long InBytes, OutBytes;
        internal bool PreferPacked;
        internal double? EncodedMae;
        internal string Choice, SourceFormat, Protection;
    }

    /// <summary>一张贴图的处理产出（贴图级并行的单位）。所有原本写进 RepackResult 的计数都先记在这里，
    /// 等串行收尾时再按原顺序合并 —— 这样并行度不影响任何输出。</summary>
    public sealed class TexJob
    {
        internal readonly TextureMetrics Metrics = new();
        public object Key;
        internal double ErrorGain, InitialError, EncodedBaseline;
        internal TextureBudget.Sample Sample;
        internal int RetryEdge;
        internal TexJob Baseline;
        internal TexJob BeforeTrial()
        {
            var job = new TexJob
            {
                Key = Key, St = new TexStat { Protection = St.Protection, SourceFormat = St.SourceFormat, Id = St.Id, Cls = St.Cls, InBytes = St.InBytes, Props = St.Props },
                NShaderJpeg = NShaderJpeg, NForcedAlphaLost = NForcedAlphaLost, NOwnProtected = NOwnProtected,
                NUpBlockedCap = NUpBlockedCap, NUpBlockedData = NUpBlockedData, PresetMatched = PresetMatched
            };
            job.Lines.AddRange(Lines);
            job.UsedTex.AddRange(UsedTex);
            job.Skipped.AddRange(Skipped);
            return job;
        }
        public byte[] Out;
        public TexStat St;
        public readonly List<string> Lines = new List<string>();        // 这一张要打的日志（按原顺序缓冲）
        public readonly List<string> Skipped = new List<string>();
        public readonly List<string> GrayAlphaIds = new List<string>();
        public readonly List<string> UsedTex = new List<string>();
        public int NSame, PngPacked, NKeepOpt, NOwnProtected, NGrayAlpha, PresetMatched, NShaderJpeg, NForcedAlphaLost;
        public long PngSaved, KeepOptSaved, GrayAlphaSaved;
        public double TDecode, TResize, TPng, TJpg, TReopt;
        // v2.33 放大：真的放大了几张 / 被挡下几张（数据类、上限装不下），以及放大过的 TexID（审计用）
        public int NUp, NUpBlocked, NUpBlockedData, NUpBlockedCap;
        public long UpPixelsBefore, UpPixelsAfter;
        public readonly List<string> UpIds = new List<string>();
    }

    public sealed class RepackResult
    {
        internal readonly TextureMetrics Metrics = new();
        public string Verification = "";
        public bool Verified(out string message)
        {
            message = Verification;
            return Rc == 0 && !string.IsNullOrEmpty(Verification);
        }
        public int Rc;
        public int NTex, NJpg, NPng, NKeep, NHdr;
        /// <summary>分阶段耗时（毫秒，仅诊断用；KOITEX_TIME=1 时打印）。</summary>
        public double TDecode, TResize, TPng, TJpg, TReopt, TPack;
        /// <summary>有几张 PNG 换用了自写编码器、一共省了多少字节（无损）。</summary>
        public int PngPacked;
        public long PngSaved;
        /// <summary>有几张改成了灰度/灰度+alpha 通道、省了多少（无损；只对"每个像素 R==G==B"的贴图生效）。</summary>
        public int NGrayAlpha;
        public long GrayAlphaSaved;
        public readonly List<string> GrayAlphaIds = new List<string>();
        /// <summary>真的解码重编码过、但结果没比原字节更小 → 保留原字节的那几张（和"没打算动"的 NKeep 不是一回事）。</summary>
        public int NSame;
        public int NKeepOpt;                 // "原图更小、差点逐字节沿用"但被我们无损优化过的张数
        public int NOwnProtected;            // 因「独占贴图保护」被放宽上限的张数
        public int NShaderJpeg;              // 【测试】被强制转成 JPEG 的张数
        public int NForcedAlphaLost;         // 【测试】其中 alpha 非平坦（会丢 alpha）的张数
        public long KeepOptSaved;            // 这一步省下的字节（像素逐位不变）
        /// <summary>v2.33 放大：真的放大了几张、被挡下几张（哪一类原因），以及放大过的 TexID。</summary>
        public int NUp, NUpBlocked, NUpBlockedData, NUpBlockedCap;
        public long UpPixelsBefore, UpPixelsAfter;
        public readonly List<string> UpIds = new List<string>();
        public long CardBefore, CardAfter, PayloadBefore, PayloadAfter;
        /// <summary>【不匹配/处理不了的卡直接复制】本卡没有压缩，而是原样复制到了输出目录。
        /// 此时 Rc == 0 且 CardAfter == CardBefore（体积不变），但**不算"压缩成功"**，
        /// 汇总里单独记一笔，免得看起来像"压了但没变小"。</summary>
        public bool Copied;
        /// <summary>Rc != 0 时的一句话原因（汇总日志要用），成功时为空。</summary>
        public string Reason = "";
        /// <summary>被跳过的贴图：形如 "TexID 6 (HDR): 原因"。这些贴图原样保留，卡片本身仍算成功。</summary>
        public readonly List<string> Skipped = new List<string>();
        /// <summary>预设命中了几张单贴图规则 / 预设里哪些单贴图规则在本卡没找到对应贴图。</summary>
        public int PresetMatched;
        public readonly List<string> PresetMissed = new List<string>();
        /// <summary>与预设的"同款匹配度"（0~1；没套预设时是 1）。</summary>
        public double OutfitScore = 1.0;
        public readonly List<TexStat> Stats = new List<TexStat>();
        /// <summary>返回码 → 人话。</summary>
        public static string RcText(int rc)
        {
            switch (rc)
            {
                case 0: return "成功";
                case 2: return "不是服装卡（没有 PNG/IEND 结构）";
                case 3: return "卡里没有贴图（没有 MaterialEditor TextureDictionary）";
                case 4: return "卡片结构异常（TextureDictionary 不是预期结构）";
                case 5: return "已取消";
                case 6: return "与预设不是同款服装，已跳过";
            }
            return "未知返回码 " + rc;
        }
    }

    /// <summary>【不匹配/处理不了的卡 → 直接复制】的开关（命令行 `copyskips=1`）。
    /// 打开后，本来会"跳过不处理"的卡（不是卡片 / 结构异常 / 与预设不匹配）不再报错跳过，
    /// 而是把**原文件**复制到输出目录，方便"一批卡里混了几张处理不了的"时输出目录仍然完整。
    /// 复制出来的卡不会被压缩，体积与原来一样。</summary>
    public static class SkipCopy
    {
        public static bool On = false;
        /// <summary>这次运行一共复制了几张（汇总用）。</summary>
        [ThreadStatic] public static int Count;

        /// <summary>把跳过改成"复制过去"。返回 true 表示已复制（调用方直接返回 res）。</summary>
        public static bool TryCopy(string src, string dst, RepackResult res, Action<string> log, string why, byte[] original, Func<bool> cancel, bool? copy = null)
        {
            if (!(copy ?? On)) return false;
            try
            {
                CardOutput.Write(dst, original, cancel);
                res.Verification = "原样复制";
                Count++;
                res.Rc = 0; res.Copied = true; res.Reason = "";
                long n = 0; try { n = new FileInfo(src).Length; } catch { }
                res.CardBefore = res.CardAfter = n;
                log(string.Format("  [直接复制] {0} —— 原样复制到输出目录（不压缩）", why));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                res.Rc = 7; res.Reason = "复制失败：" + ex.Message;
                log("  [X] 复制失败：" + ex.Message);
            }
            return true;
        }
    }

    public sealed class ScanResult
    {
        public int NTex;
        public long Bytes;
        public readonly Dictionary<string, long[]> Classes = new Dictionary<string, long[]>(); // [count, bytes, maxdim]
        public readonly Dictionary<object, List<string>> Props = new Dictionary<object, List<string>>();
    }

    public static partial class TexTool
    {
        public static string Human(long n)
        {
            double d = n;
            string[] u = { "B", "KB", "MB", "GB" };
            int i = 0;
            while (d >= 1024 && i < 3) { d /= 1024; i++; }
            return i == 0 ? string.Format("{0} {1}", n, u[i]) : string.Format("{0:0.00} {1}", d, u[i]);
        }

        /// <summary>「独占贴图保护」：只被**一个部位**引用的贴图，往往"体积占比小、观感权重高"，
        /// 统一上限会把它砍得最狠。实测 Chronopattern 卡：胸罩独占的法线 4096²→1024² 后边缘锐度
        /// 只剩 42.7%，而同样这张图走无损路径能**零损失省 46%**。
        /// 打开后这类贴图改用 <see cref="ProtectOwnMax"/> 作为放宽上限（0 = 完全不降采样）。
        /// 默认开——花的是"最不该丢的那部分精度"的钱。</summary>
        public static bool ProtectOwn = true;
        public static int ProtectOwnMax = 4096;

        static byte[] ReadAll(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var b = new byte[fs.Length];
                int off = 0;
                while (off < b.Length)
                {
                    int n = fs.Read(b, off, b.Length - off);
                    if (n <= 0) throw new EndOfStreamException("读取卡片时文件长度发生变化");
                    off += n;
                }
                System.Threading.Interlocked.Increment(ref FullReads);
                System.Threading.Interlocked.Add(ref FullReadBytes, b.Length);
                return b;
            }
        }

        /// <summary>诊断用（v2.24）：整文件读取的次数与字节数 —— 用来定位"读卡慢"到底读了几遍。</summary>
        public static int FullReads;
        public static long FullReadBytes;
        /// <summary>只读文件头部若干字节（判断卡种/读卡名用，不用把 270MB 全读进来）。</summary>
        public static byte[] ReadHead(string path, int maxBytes)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int n = (int)Math.Min(maxBytes, fs.Length);
                    var b = new byte[n];
                    int off = 0;
                    while (off < n) { int k = fs.Read(b, off, n - off); if (k <= 0) break; off += k; }
                    if (off < n) Array.Resize(ref b, off);
                    return b;
                }
            }
            catch { return new byte[0]; }
        }

        // ---- 卡片字节缓存：同一张卡在 扫描 / 缩略图预览 / 压缩 之间只读一次 ----
        // （人物卡动辄 230~270 MB，反复读盘会明显变慢；按 路径+修改时间+长度 判定有效性）
        static string cachePath;
        static long cacheTicks, cacheLen;
        static byte[] cacheBytes;

        static readonly object cacheLock = new();
        public static byte[] ReadAllCached(string path)
        {
            lock (cacheLock) return ReadCachedCore(path);
        }

        static byte[] ReadCachedCore(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                if (cacheBytes != null && path == cachePath && fi.LastWriteTimeUtc.Ticks == cacheTicks && fi.Length == cacheLen)
                    return cacheBytes;
                var b = File.ReadAllBytes(path);
                System.Threading.Interlocked.Increment(ref FullReads);
                System.Threading.Interlocked.Add(ref FullReadBytes, b.Length);
                if (b.Length <= 400L * 1024 * 1024)          // 只缓存 400MB 以内，别把内存吃光
                {
                    cachePath = path; cacheTicks = fi.LastWriteTimeUtc.Ticks; cacheLen = fi.Length; cacheBytes = b;
                }
                else { cacheBytes = null; }
                return b;
            }
            catch { return ReadAll(path); }
        }

        /// <summary>取一张贴图的原始字节（给缩略图预览用）。返回 null 表示没有这张/读不了。</summary>
        public static byte[] TextureBytes(string path, object texId)
        {
            try
            {
                byte[] b = ReadAllCached(path);
                return TextureBytes(b, texId);
            }
            catch { return null; }
        }

        /// <summary>同上，但直接用在内存里的卡字节 —— 界面刚读完卡时**不要**再按路径读一遍。</summary>
        public static byte[] TextureBytes(byte[] b, object texId)
        {
            try
            {
                return b == null ? null : CardDocument.Open(b).Texture(texId);
            }
            catch { return null; }
        }

        /// <summary>给预览用：把贴图字节解成 Image（PNG/JPEG 走 GDI+，HDR 走自己的解码器 + 色调映射）。</summary>
        public static Image LoadTextureImage(byte[] raw, out string err)
        {
            err = "";
            if (raw == null || raw.Length == 0) { err = "取不到贴图字节"; return null; }
            var fmt = Sniff(raw);
            try
            {
                if (fmt == TexFmt.Hdr) return HdrToBitmap(Hdr.Decode(raw));
                if (fmt == TexFmt.Png || fmt == TexFmt.Jpeg)
                {
                    var ms = new MemoryStream(raw, false);
                    return Image.FromStream(ms);
                }
                err = "这个格式（" + FmtName(fmt) + "）本工具不预览";
                return null;
            }
            catch (Exception ex) { err = ex.Message; return null; }
        }

        /// <summary>HDR 是线性浮点，不能当普通图看：x/(1+x) 色调映射后再转 sRGB 画成 8 位位图。</summary>
        public static Image HdrToBitmap(Hdr.Image h)
        {
            var bmp = new Bitmap(h.W, h.H, PixelFormat.Format24bppRgb);
            var bd = bmp.LockBits(new Rectangle(0, 0, h.W, h.H), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                unsafe
                {
                    for (int y = 0; y < h.H; y++)
                    {
                        byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                        for (int x = 0; x < h.W; x++)
                        {
                            int si = (y * h.W + x) * 3;
                            for (int c = 0; c < 3; c++)
                            {
                                float v = h.Rgb[si + c];
                                if (v < 0f) v = 0f;
                                float t = v / (1f + v);
                                int b8 = (int)(Math.Pow(t, 1.0 / 2.2) * 255f + 0.5f);
                                if (b8 < 0) b8 = 0;
                                if (b8 > 255) b8 = 255;
                                row[x * 3 + (2 - c)] = (byte)b8;      // GDI+ 位图是 BGR
                            }
                        }
                    }
                }
            }
            finally { bmp.UnlockBits(bd); }
            return bmp;
        }

        public static ScanResult Scan(string path)
        {
            byte[] b = ReadAll(path);
            int end = Card.PngEnd(b);
            if (end < 0) return null;
            if (!Card.ReadInfo(b).IsCard) return null;
            var dic = CardDocument.Open(b).DictionaryMap;
            if (dic == null) return new ScanResult { NTex = 0 };
            var props = Card.TextureProperties(b);
            var res = new ScanResult();
            for (int i = 0; i < dic.Keys.Count; i++)
            {
                var v = dic.Vals[i] as BinRef;
                if (v == null) continue;
                List<string> pl;
                if (!props.TryGetValue(dic.Keys[i], out pl)) pl = new List<string>();
                string cls = Classes.Classify(pl);
                int dim = DimOf(v.Bytes());
                long[] a;
                if (!res.Classes.TryGetValue(cls, out a)) { a = new long[3]; res.Classes[cls] = a; }
                a[0]++; a[1] += v.Len; if (dim > a[2]) a[2] = dim;
                res.Bytes += v.Len;
                res.NTex++;
            }
            return res;
        }

        // ---------------------------------------------------------------- 格式识别
        // 衣服卡里的贴图不一定是 PNG：实测有 Radiance HDR（lilToon 的 ReflectionCubeTex，
        // 4096x2160 展开环境图）。GDI+ 解不了 HDR，照着"一定是 PNG/JPEG"去解码会
        // 直接抛 ArgumentException: Parameter is not valid. 并废掉整张卡。

        public enum TexFmt { Png, Jpeg, Hdr, Exr, Unknown }

        internal static TexFmt Sniff(BinRef item)
        {
            // The longest signature (Radiance) only inspects the first 64 bytes.
            return Sniff(item.B.AsSpan(item.Off, Math.Min(item.Len, 64)).ToArray());
        }

        public static TexFmt Sniff(byte[] raw)
        {
            if (raw == null || raw.Length < 4) return TexFmt.Unknown;
            if (raw.Length > 8 && raw[0] == 0x89 && raw[1] == 0x50 && raw[2] == 0x4E && raw[3] == 0x47) return TexFmt.Png;
            if (raw[0] == 0xFF && raw[1] == 0xD8 && raw[2] == 0xFF) return TexFmt.Jpeg;
            if (Hdr.IsHdr(raw)) return TexFmt.Hdr;
            if (raw[0] == 0x76 && raw[1] == 0x2F && raw[2] == 0x31 && raw[3] == 0x01) return TexFmt.Exr;
            return TexFmt.Unknown;
        }

        public static string FmtName(TexFmt f)
        {
            switch (f)
            {
                case TexFmt.Png: return "PNG";
                case TexFmt.Jpeg: return "JPEG";
                case TexFmt.Hdr: return "HDR";
                case TexFmt.Exr: return "EXR";
            }
            return "未知格式";
        }

        /// <summary>最长边（拿不到返回 0）。HDR 读头部分辨率行，PNG/JPEG 用 GDI+。</summary>
        public static int DimOf(byte[] raw)
        {
            var f = Sniff(raw);
            if (f == TexFmt.Hdr)
            {
                try { int w, h; return Hdr.PeekSize(raw, out w, out h) ? Math.Max(w, h) : 0; }
                catch { return 0; }
            }
            if (f != TexFmt.Png && f != TexFmt.Jpeg) return 0;
            try { using (var im = Image.FromStream(new MemoryStream(raw, false), false, false)) return Math.Max(im.Width, im.Height); }
            catch { return 0; }
        }

        // ---------------------------------------------------------------- 按部位扫描
        // 给「按部位压缩」分页用：一张卡里每个部位有哪些贴图、每张贴图多大、
        // 以及每张贴图还被哪些别的部位共用（共用的只能有一种处理方式）。

        /// <summary>一张贴图被哪些类别的槽位使用。可以同时成立：
        /// 人物卡里同一张图常被多套换装共用，甚至既挂在服装槽又挂在饰品槽。</summary>
        [Flags]
        public enum TexUse { None = 0, Clothes = 1, Accessory = 2, Body = 4 }

        /// <summary>槽位键 → 用途标记。人物卡的键要先剥掉组号（Chara.KeySlot），
        /// 否则 100000+ 的键会被误判成"身体"。</summary>
        public static TexUse UseOf(List<int> slotKeys)
        {
            TexUse u = TexUse.None;
            if (slotKeys == null) return u;
            foreach (var k in slotKeys)
            {
                int raw = Chara.IsCharaKey(k) ? Chara.KeySlot(k) : k;
                int ot = Card.SlotObjType(raw);
                if (ot == Card.ObjClothes) u |= TexUse.Clothes;
                else if (ot == Card.ObjAccessory) u |= TexUse.Accessory;
                else u |= TexUse.Body;
            }
            return u;
        }

        /// <summary>机器可读的用途 token（manifest.csv / CLI 过滤用）：
        /// clothes / accessory / body / 组合（clothes+accessory）/ orphan。</summary>
        public static string UseToken(List<int> slotKeys)
        {
            var u = UseOf(slotKeys);
            if (u == TexUse.None) return "orphan";
            var l = new List<string>();
            if ((u & TexUse.Clothes) != 0) l.Add("clothes");
            if ((u & TexUse.Accessory) != 0) l.Add("accessory");
            if ((u & TexUse.Body) != 0) l.Add("body");
            return string.Join("+", l.ToArray());
        }

        /// <summary>给人看的用途短文本（界面「用途」列）：
        /// 衣服·top+bra / 饰品·acc3 / 身体 / 未引用。衣服槽用机器名（top/bot/…），
        /// 这样跨语言界面也不需要翻译；槽位编号排序后再拼，顺序稳定。</summary>
        public static string UseLabel(List<int> slotKeys)
        {
            return UseLabelCore(slotKeys, delegate (string s) { return s; });
        }

        static string UseLabelCore(List<int> slotKeys, Func<string, string> tr)
        {
            if (slotKeys == null || slotKeys.Count == 0) return tr("未引用");
            var clothes = new List<int>();
            var acc = new List<int>();
            bool body = false;
            foreach (var k in slotKeys)
            {
                int raw = Chara.IsCharaKey(k) ? Chara.KeySlot(k) : k;
                int ot = Card.SlotObjType(raw), sn = Card.SlotIndex(raw);
                if (ot == Card.ObjClothes) { if (!clothes.Contains(sn)) clothes.Add(sn); }
                else if (ot == Card.ObjAccessory) { if (!acc.Contains(sn)) acc.Add(sn); }
                else body = true;
            }
            clothes.Sort();
            acc.Sort();
            var parts = new List<string>();
            if (clothes.Count > 0)
            {
                var names = new List<string>();
                foreach (var sn in clothes)
                    names.Add(sn >= 0 && sn < Card.ClothesSlotTokens.Length ? Card.ClothesSlotTokens[sn] : ("slot" + sn));
                parts.Add(tr("衣服") + "·" + string.Join("+", names.ToArray()));
            }
            if (acc.Count > 0)
            {
                var names = new List<string>();
                foreach (var sn in acc) names.Add("acc" + sn);
                parts.Add(tr("饰品") + "·" + string.Join("+", names.ToArray()));
            }
            if (body) parts.Add(tr("身体"));
            return string.Join(" / ", parts.ToArray());
        }

        public sealed class PartTex
        {
            public object Id;
            public string Cls = "", Props = "-", Fmt = "";
            public int Dim;                 // 最长边
            public long Bytes;
            public List<int> SlotKeys = new List<int>();
            public string SlotNames = "";
            public List<string> Sigs = new List<string>();     // 绑定签名（预设匹配/导出用）
            /// <summary>这张图被哪类槽位引用（衣服 / 饰品 / 身体，可多选；未引用 = None）。</summary>
            public TexUse Use;
            /// <summary>用途的显示文本（见 <see cref="UseLabel"/>），扫描时算好，界面直接绑。</summary>
            public string UseText = "";
            public bool Shared { get { return SlotKeys.Count > 1; } }
        }

        public sealed class PartInfo
        {
            public int SlotKey;
            public string Name = "";
            public List<PartTex> Tex = new List<PartTex>();
            public long Bytes;              // 该部位涉及的全部贴图字节（含共享）
            public long OwnBytes;           // 只属于这个部位的
            public int OwnCount;
            public List<string> Materials = new List<string>();
            public string MatText { get { return Materials.Count == 0 ? "-" : string.Join(",", Materials.ToArray()); } }
        }

        public sealed class PartsScan
        {
            public List<PartInfo> Parts = new List<PartInfo>();
            public List<PartTex> All = new List<PartTex>();
            public List<PartTex> Orphans = new List<PartTex>();     // 没有任何部位引用
            public int NTex;
            public long Bytes;
            public string Err = "";
            /// <summary>这次扫描读进来的原始字节（= 整张卡）。调用方要用（读卡名/卡种/预览）
            /// 就直接用它，**别再 ReadAll 一遍** —— 人物卡 270MB，多读一次就是几百毫秒到几秒。</summary>
            public byte[] Raw;
            public PartInfo Find(int slotKey)
            {
                foreach (var p in Parts) if (p.SlotKey == slotKey) return p;
                return null;
            }
        }

        public static PartsScan ScanParts(string path)
        {
            PartsScan res;
            try { res = ScanPartsCore(path); }
            catch (Exception ex) { return new PartsScan { Err = ex.Message }; }
            ScanCachePut(path, res);
            return res;
        }

        // ---- 扫描结果缓存（v2.25）：同一张卡再读一次就不用重扫 ----------------------
        // 只留最近 2 张：够覆盖"两页之间来回切"，又不会把内存吃满。
        // 为了省内存，**只有最新那条保留 Raw**（Raw = 整张卡字节，270MB 级），
        // 旧条目仍可用（表格、规则都在），只是预览会退回按路径读一次。
        sealed class ScanEntry { public string Key; public PartsScan Scan; }
        static readonly List<ScanEntry> scanCache = new List<ScanEntry>();
        static readonly object scanCacheLock = new object();

        static string ScanKey(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                return path + "|" + fi.LastWriteTimeUtc.Ticks + "|" + fi.Length;
            }
            catch { return path; }
        }

        /// <summary>命中缓存就返回上次的扫描结果（按 路径+修改时间+大小 判有效）。</summary>
        public static PartsScan ScanPartsCached(string path)
        {
            string key = ScanKey(path);
            lock (scanCacheLock)
            {
                for (int i = 0; i < scanCache.Count; i++)
                    if (scanCache[i].Key == key && scanCache[i].Scan != null && scanCache[i].Scan.Err.Length == 0)
                    {
                        var e = scanCache[i];
                        scanCache.RemoveAt(i);
                        scanCache.Insert(0, e);
                        CacheHits++;
                        return e.Scan;
                    }
            }
            CacheMiss++;
            var s = ScanParts(path);                    // 内部会放进缓存
            return s;
        }

        static void ScanCachePut(string path, PartsScan s)
        {
            if (s == null || s.Err.Length > 0) return;
            string key = ScanKey(path);
            lock (scanCacheLock)
            {
                for (int i = 0; i < scanCache.Count; i++) if (scanCache[i].Key == key) scanCache.RemoveAt(i);
                scanCache.Insert(0, new ScanEntry { Key = key, Scan = s });
                while (scanCache.Count > 2) scanCache.RemoveAt(scanCache.Count - 1);
                for (int i = 1; i < scanCache.Count; i++) if (scanCache[i].Scan != null) scanCache[i].Scan.Raw = null;
            }
        }

        /// <summary>诊断：扫描缓存命中 / 未命中次数。</summary>
        public static int CacheHits, CacheMiss;

        static PartsScan ScanPartsCore(string path)
        {
            var res = new PartsScan();
            byte[] b;
            var swAll = Stopwatch.StartNew();          // 诊断：KOITEX_SCANTIME=1 时打印分阶段耗时
            int c0 = Card.KeyScanCount; long m0 = Card.KeyScanMs;
            try { b = ReadAll(path); }
            catch (Exception ex) { res.Err = ex.Message; return res; }
            long tRead = swAll.ElapsedMilliseconds;
            res.Raw = b;                       // 调用方要卡名/卡种时直接用它，别再读一遍
            res.Bytes = b.Length;
            int end = Card.PngEnd(b);
            if (end < 0) { res.Err = "不是服装卡（没有 PNG/IEND 结构）"; return res; }

            var texmap = CardDocument.Open(b).DictionaryMap;
            if (texmap == null) { res.Err = "卡里没有贴图（没有 MaterialEditor TextureDictionary）"; return res; }
            long tDict = swAll.ElapsedMilliseconds;

            bool chara = Chara.IsCharaCard(b);
            long tChara = swAll.ElapsedMilliseconds;
            var props = Card.TextureProperties(b);
            long tProps = swAll.ElapsedMilliseconds;
            var binds = chara ? null : Card.SlotBindings(b);
            long tBinds = swAll.ElapsedMilliseconds;
            var sigs = SigMap(b, chara);
            long tSigs = swAll.ElapsedMilliseconds;
            // 贴图 → 键；键 → 贴图 / 键 → 材质
            var texKeys = TexKeys(b, chara);
            long tKeys = swAll.ElapsedMilliseconds;
            var chBinds = chara ? Chara.Bindings(b) : null;
            long tChBinds = swAll.ElapsedMilliseconds;

            var texSlots = new Dictionary<object, List<int>>();
            var slotTex = new Dictionary<int, List<object>>();
            var slotMat = new Dictionary<int, List<string>>();
            if (chara)
            {
                foreach (var bd in chBinds)
                {
                    List<object> tl;
                    if (!slotTex.TryGetValue(bd.Key, out tl)) { tl = new List<object>(); slotTex[bd.Key] = tl; }
                    if (!tl.Contains(bd.TexId)) tl.Add(bd.TexId);
                    List<string> ml;
                    if (!slotMat.TryGetValue(bd.Key, out ml)) { ml = new List<string>(); slotMat[bd.Key] = ml; }
                    if (bd.Material.Length > 0 && !ml.Contains(bd.Material)) ml.Add(bd.Material);
                }
                texSlots = texKeys;
            }
            else
            {
                foreach (var bd in binds)
                {
                    List<int> sl;
                    if (!texSlots.TryGetValue(bd.TexId, out sl)) { sl = new List<int>(); texSlots[bd.TexId] = sl; }
                    if (!sl.Contains(bd.SlotKey)) sl.Add(bd.SlotKey);
                    List<object> tl;
                    if (!slotTex.TryGetValue(bd.SlotKey, out tl)) { tl = new List<object>(); slotTex[bd.SlotKey] = tl; }
                    if (!tl.Contains(bd.TexId)) tl.Add(bd.TexId);
                    List<string> ml;
                    if (!slotMat.TryGetValue(bd.SlotKey, out ml)) { ml = new List<string>(); slotMat[bd.SlotKey] = ml; }
                    if (bd.Material.Length > 0 && !ml.Contains(bd.Material)) ml.Add(bd.Material);
                }
            }

            // 每张贴图的公共信息
            var info = new Dictionary<object, PartTex>();
            for (int i = 0; i < texmap.Keys.Count; i++)
            {
                var v = texmap.Vals[i] as BinRef;
                if (v == null) continue;
                var tid = texmap.Keys[i];
                List<string> pl;
                if (!props.TryGetValue(tid, out pl)) pl = new List<string>();
                byte[] raw = v.Bytes();
                var t = new PartTex
                {
                    Id = tid, Cls = Classes.Classify(pl), Props = Card.PropsToString(pl),
                    Fmt = FmtName(Sniff(raw)), Dim = DimOf(raw), Bytes = v.Len
                };
                if (texSlots.ContainsKey(tid)) t.SlotKeys = texSlots[tid];
                t.Use = UseOf(t.SlotKeys);
                t.UseText = UseLabel(t.SlotKeys);
                List<string> sg;
                if (sigs.TryGetValue(tid, out sg)) t.Sigs = sg;
                var names = new List<string>();
                foreach (var sk in t.SlotKeys) names.Add(KName(sk));
                t.SlotNames = names.Count == 0 ? "（无部位引用）" : string.Join(" + ", names.ToArray());
                info[tid] = t;
                res.All.Add(t);
                res.NTex++;
                if (t.SlotKeys.Count == 0) res.Orphans.Add(t);
            }

            // 部位表：卡片里出现过的槽位（按槽位号排序）
            var keys = new List<int>(slotTex.Keys);
            keys.Sort();
            foreach (var sk in keys)
            {
                var pi = new PartInfo { SlotKey = sk, Name = KName(sk) };
                List<string> ml;
                if (slotMat.TryGetValue(sk, out ml)) { ml.Sort(StringComparer.Ordinal); pi.Materials = ml; }
                foreach (var tid in slotTex[sk])
                {
                    PartTex t;
                    if (!info.TryGetValue(tid, out t)) continue;
                    pi.Tex.Add(t);
                    pi.Bytes += t.Bytes;
                    if (!t.Shared) { pi.OwnBytes += t.Bytes; pi.OwnCount++; }
                }
                pi.Tex.Sort(delegate (PartTex x, PartTex y) { return y.Bytes.CompareTo(x.Bytes); });
                res.Parts.Add(pi);
            }
            // 没用到的部位也补一行：衣服卡补 9 个服装槽；人物卡补「角色本体 + 7 套换装」表头
            if (chara)
            {
                for (int g = 0; g <= Chara.CoordNames.Length; g++)
                {
                    int hk = Chara.PackKey(g, 0);
                    if (!slotTex.ContainsKey(hk))
                        res.Parts.Add(new PartInfo { SlotKey = hk, Name = Chara.GroupName(g) });
                }
            }
            else
            {
                for (int sn = 0; sn < Card.ClothesSlotNames.Length; sn++)
                {
                    int sk = Card.SlotKey(Card.ObjClothes, sn);
                    if (!slotTex.ContainsKey(sk))
                        res.Parts.Add(new PartInfo { SlotKey = sk, Name = Card.SlotName(sk) });
                }
            }
            res.Parts.Sort(delegate (PartInfo x, PartInfo y)
            {
                if (x.Tex.Count == 0 && y.Tex.Count > 0) return 1;
                if (y.Tex.Count == 0 && x.Tex.Count > 0) return -1;
                return x.SlotKey.CompareTo(y.SlotKey);
            });
            if (Environment.GetEnvironmentVariable("KOITEX_SCANTIME") == "1")
            {
                Console.WriteLine(string.Format("  [读卡耗时] 文件 {0:F1} MB | 读盘 {1}ms | 解析字典 {2}ms | 判定卡种 {3}ms | " +
                    "属性表 {4}ms | 部位绑定 {5}ms | 签名 {6}ms | 贴图键 {7}ms | 人物卡绑定 {8}ms | " +
                    "收尾 {9}ms || 整文件键扫描 {10} 次 / {11}ms",
                    b.Length / 1048576.0, tRead, tDict - tRead, tChara - tDict,
                    tProps - tChara, tBinds - tProps, tSigs - tBinds, tKeys - tSigs, tChBinds - tKeys,
                    swAll.ElapsedMilliseconds - tChBinds,
                    Card.KeyScanCount - c0, Card.KeyScanMs - m0));
            }
            return res;
        }


        /// <summary>读卡耗时（诊断/自检用）：跑一遍 ScanParts 并回报各阶段毫秒。</summary>
        public static string ScanPartsTimed(string path)
        {
            string old = Environment.GetEnvironmentVariable("KOITEX_SCANTIME");
            int c0 = Card.KeyScanCount; long m0 = Card.KeyScanMs;
            var sw = Stopwatch.StartNew();
            var r = ScanParts(path);
            sw.Stop();
            return string.Format("{0}：共 {1}ms（读盘+解析），整文件键扫描 {2} 次 / {3}ms，{4} 个部位 / {5} 张贴图{6}",
                System.IO.Path.GetFileName(path), sw.ElapsedMilliseconds,
                Card.KeyScanCount - c0, Card.KeyScanMs - m0, r.Parts.Count, r.NTex,
                r.Err.Length > 0 ? "  错误：" + r.Err : "");
        }

        /// <summary>诊断用：读一次卡并回报耗时（不打印到控制台）。</summary>
        public static string ScanPartsDetail(string path)
        {
            int c0 = Card.KeyScanCount; long m0 = Card.KeyScanMs;
            var sw = Stopwatch.StartNew();
            var r = ScanParts(path);
            sw.Stop();
            return string.Format("总 {0}ms（其中整文件键扫描 {1} 次 / {2}ms）",
                sw.ElapsedMilliseconds, Card.KeyScanCount - c0, Card.KeyScanMs - m0);
        }

        // ---------------------------------------------------------------- 导出贴图（v1.1）
        // 把卡片里的贴图按原格式（或统一 PNG）写到磁盘，并生成 manifest.csv。
        // 只读操作：不改卡片、不改任何源文件。批量入口与 GUI 共用这一套，
        // 保证命令行与界面导出的文件名、清单、统计完全一致。

        /// <summary>导出选项。默认值 = 保持原格式 / 全部用途 / 按卡分目录 / 写清单。</summary>
        public sealed class ExportOptions
        {
            public string OutDir = "";
            /// <summary>orig = 原字节原扩展名；png = 统一转 PNG（HDR 做色调映射，EXR 不支持）。</summary>
            public string Format = "orig";
            /// <summary>all | clothes | accessory | body | referenced | orphan</summary>
            public string Purpose = "all";
            public bool Overwrite = false;
            /// <summary>true = 每张卡一个子目录（默认）；false = 全部平铺到输出目录。</summary>
            public bool PerCardFolder = true;
            public bool WriteManifest = true;
            /// <summary>非空时只导出这些 TexID（界面「导出选中贴图」用）；null = 全部。</summary>
            public HashSet<string> OnlyIds = null;
        }

        /// <summary>一次导出（可能多张卡）的统计。</summary>
        public sealed class ExportResult
        {
            public int Cards, Files, Skipped, Failed;
            public int Clothes, Accessory, Body, Orphan;
            public long Bytes;                       // 实际写出的字节
            public string ManifestPath = "";
            public readonly List<string> Errors = new List<string>();
            internal readonly List<string> Lines = new List<string>();
            public bool Any { get { return Files > 0; } }
        }

        /// <summary>批量导出的默认输出目录：文件夹 → 文件夹\_textures；单卡 → 父目录\_textures。
        /// 与压缩的 DefaultOut 一样，结果留在源目录旁边，但用独立名字，不和压缩输出混在一起。</summary>
        public static string DefaultExportOut(string inputPath)
        {
            if (Directory.Exists(inputPath))
            {
                string name = Path.GetFileName(inputPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (name.Length == 0) name = "cards";
                return Path.Combine(Path.GetFullPath(inputPath), "_textures");
            }
            string parent = Path.GetDirectoryName(Path.GetFullPath(inputPath));
            return Path.Combine(parent ?? ".", "_textures");
        }

        /// <summary>把卡号/文件名里不能出现在 Windows 文件名里的字符换掉。卡片名是用户起的，
        /// 出现过 "White&Deep_Blue 2" 这种带 & 的（合法），也见过带冒号的（不合法）。</summary>
        public static string SafeFileName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "card";
            var bad = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(Array.IndexOf(bad, c) >= 0 ? '_' : c);
            string r = sb.ToString().Trim().TrimEnd('.');
            return r.Length == 0 ? "card" : r;
        }

        /// <summary>导出多张卡（路径由调用方给，CLI 用 Enumerate、GUI 用当前选中）。
        /// 单张卡失败不打断整批；返回统计与错误清单。progress(本卡第几张, 本卡总数, 描述)。</summary>
        public static ExportResult ExportCards(IList<string> cards, ExportOptions opt,
                                               Action<int, int, string> progress, Action<string> log)
        {
            if (log == null) log = delegate (string s) { };
            var res = new ExportResult();
            if (opt == null) opt = new ExportOptions();
            if (string.IsNullOrEmpty(opt.OutDir)) opt.OutDir = cards.Count == 1 ? DefaultExportOut(cards[0]) : ".";
            Directory.CreateDirectory(opt.OutDir);
            MarkOut(opt.OutDir);                       // 下次批量扫描不会把贴图目录当卡片
            if (opt.WriteManifest) res.ManifestPath = Path.Combine(opt.OutDir, "manifest.csv");

            var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var input in cards)
            {
                string stem = SafeFileName(Path.GetFileNameWithoutExtension(input));
                names.TryGetValue(stem, out int count);
                names[stem] = count + 1;
            }
            var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var input in cards) sources.Add(Path.GetFullPath(input));
            foreach (var card in cards)
            {
                res.Cards++;
                var ps = ScanParts(card);
                if (!string.IsNullOrEmpty(ps.Err))
                {
                    res.Failed++;
                    string e = Path.GetFileName(card) + "：" + ps.Err;
                    res.Errors.Add(e);
                    log("[跳过卡] " + e);
                    continue;
                }
                string cardName = Path.GetFileNameWithoutExtension(card);
                string safeName = SafeFileName(cardName);
                if (names[safeName] > 1)
                {
                    var fingerprint = System.Security.Cryptography.SHA256.HashData(
                        Encoding.UTF8.GetBytes(Path.GetFullPath(card).ToUpperInvariant()));
                    cardName += "_" + Convert.ToHexString(fingerprint, 0, 6);
                }
                string dir = opt.PerCardFolder
                    ? Path.Combine(opt.OutDir, SafeFileName(cardName))
                    : opt.OutDir;
                try { Directory.CreateDirectory(dir); }
                catch (Exception ex)
                {
                    res.Failed++;
                    string e = cardName + "：无法创建输出目录 —— " + ex.Message;
                    res.Errors.Add(e);
                    log("[失败] " + e);
                    continue;
                }

                int n = 0, total = ps.All.Count;
                int wrote = 0, skipped = 0, failed = 0;
                foreach (var t in ps.All)
                {
                    n++;
                    EnsureUse(t);
                    if (opt.OnlyIds != null && !opt.OnlyIds.Contains(t.Id == null ? "" : t.Id.ToString())) continue;
                    if (!PurposeMatches(t.Use, opt.Purpose)) continue;
                    if (progress != null) progress(n, total, cardName + " / TexID " + t.Id);
                    try
                    {
                        byte[] raw = ps.Raw != null ? TextureBytes(ps.Raw, t.Id) : TextureBytes(card, t.Id);
                        if (raw == null)
                        {
                            failed++;
                            res.Errors.Add(cardName + " / TexID " + t.Id + "：取不到贴图字节");
                            continue;
                        }
                        byte[] outBytes = raw;
                        TexFmt fmt = Sniff(raw);
                        string ext = ExtFor(fmt);
                        if (string.Equals(opt.Format, "png", StringComparison.OrdinalIgnoreCase))
                        {
                            string err;
                            outBytes = ToPng(raw, out err);
                            if (outBytes == null)
                            {
                                failed++;
                                res.Errors.Add(cardName + " / TexID " + t.Id + "：" + err);
                                continue;
                            }
                            ext = ".png";
                        }
                        string file = string.Format("{0}_{1}_{2}{3}",
                            t.Id, t.Cls.Length == 0 ? "other" : t.Cls, UseTag(t), ext);
                        if (!opt.PerCardFolder) file = SafeFileName(cardName) + "_" + file;
                        string dst = Path.Combine(dir, file);
                        if (sources.Contains(Path.GetFullPath(dst)) || !assigned.Add(dst))
                            throw new IOException("导出目标路径冲突：" + dst);
                        bool exists = File.Exists(dst);
                        if (exists && !opt.Overwrite)
                        {
                            if (!File.ReadAllBytes(dst).AsSpan().SequenceEqual(outBytes))
                                throw new IOException("已有不同内容的同名文件，未覆盖：" + dst);
                            skipped++;
                        }
                        else
                        {
                            File.WriteAllBytes(dst, outBytes);
                            wrote++;
                            res.Files++;
                            res.Bytes += outBytes.Length;
                            if ((t.Use & TexUse.Clothes) != 0) res.Clothes++;
                            if ((t.Use & TexUse.Accessory) != 0) res.Accessory++;
                            if ((t.Use & TexUse.Body) != 0) res.Body++;
                            if (t.Use == TexUse.None) res.Orphan++;
                        }
                        // 清单行即使跳过也写：这样「全部已存在」的重复导出不会把清单清空；
                        // 合并逻辑会按 (card, TexID) 去重，旧行只在本次没扫到时保留。
                        if (opt.WriteManifest)
                        {
                            int w, h;
                            DimsOf(raw, out w, out h);
                            res.Lines.Add(string.Join(",", new[] {
                                Csv(cardName), Csv(t.Id == null ? "" : t.Id.ToString()), Csv(t.Cls),
                                Csv(UseToken(t.SlotKeys)), Csv(t.Fmt), w.ToString(), h.ToString(),
                                raw.Length.ToString(), outBytes.Length.ToString(),
                                Csv(t.SlotNames), Csv(MaterialsFor(ps, t)), Csv(t.Props),
                                Csv(Path.GetRelativePath(opt.OutDir, dst))
                            }));
                        }
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        res.Errors.Add(cardName + " / TexID " + t.Id + "：" + ex.Message);
                    }
                }
                res.Skipped += skipped;
                res.Failed += failed;
                log(string.Format("{0}：导出 {1} 张 / 跳过 {2} 张 / 失败 {3} 张（贴图共 {4} 张）",
                    cardName, wrote, skipped, failed, total));
            }

                if (opt.WriteManifest && res.ManifestPath.Length > 0)
                {
                    try { WriteManifestMerged(res.ManifestPath, res.Lines); }
                    catch (Exception ex)
                    {
                        res.Failed++;
                        res.Errors.Add("manifest.csv 写入失败：" + ex.Message);
                    }
                }
            return res;
        }

        /// <summary>用途过滤。未知值按 all 处理（CLI 会先校验参数，这里只是兜底）。</summary>
        public static bool PurposeMatches(TexUse u, string purpose)
        {
            string p = (purpose ?? "all").Trim().ToLowerInvariant();
            if (p.Length == 0 || p == "all") return true;
            if (p == "clothes") return (u & TexUse.Clothes) != 0;
            if (p == "accessory") return (u & TexUse.Accessory) != 0;
            if (p == "body") return (u & TexUse.Body) != 0;
            if (p == "referenced") return u != TexUse.None;
            if (p == "orphan") return u == TexUse.None;
            return true;
        }

        /// <summary>老的缓存/其它构造点可能没填 Use —— 用的时候现算一次，别显示空白。</summary>
        static void EnsureUse(PartTex t)
        {
            if (string.IsNullOrEmpty(t.UseText)) { t.Use = UseOf(t.SlotKeys); t.UseText = UseLabel(t.SlotKeys); }
        }

        /// <summary>文件名里的用途/槽位片段：clothes_top+bra、accessory_acc3、clothes+accessory_top+acc1、body、orphan。</summary>
        static string UseTag(PartTex t)
        {
            var u = t.Use;
            var parts = new List<string>();
            if ((u & TexUse.Clothes) != 0) parts.Add("clothes");
            if ((u & TexUse.Accessory) != 0) parts.Add("accessory");
            if ((u & TexUse.Body) != 0) parts.Add("body");
            if (parts.Count == 0) parts.Add("orphan");
            var slots = new List<string>();
            foreach (var k in t.SlotKeys)
            {
                int raw = Chara.IsCharaKey(k) ? Chara.KeySlot(k) : k;
                int ot = Card.SlotObjType(raw), sn = Card.SlotIndex(raw);
                string s = ot == Card.ObjClothes
                    ? (sn >= 0 && sn < Card.ClothesSlotTokens.Length ? Card.ClothesSlotTokens[sn] : "slot" + sn)
                    : (ot == Card.ObjAccessory ? "acc" + sn : "body" + sn);
                if (!slots.Contains(s)) slots.Add(s);
            }
            return string.Join("+", parts.ToArray()) + (slots.Count > 0 ? "_" + string.Join("+", slots.ToArray()) : "");
        }

        static string ExtFor(TexFmt f)
        {
            switch (f)
            {
                case TexFmt.Png: return ".png";
                case TexFmt.Jpeg: return ".jpg";
                case TexFmt.Hdr: return ".hdr";
                case TexFmt.Exr: return ".exr";
            }
            return ".bin";
        }

        /// <summary>统一转 PNG。HDR 走 LoadTextureImage 的色调映射；EXR 本工具解不了，明确报错而不是写出坏图。</summary>
        static byte[] ToPng(byte[] raw, out string err)
        {
            err = "";
            if (Sniff(raw) == TexFmt.Exr) { err = "EXR 暂不支持转 PNG（可先用 orig 原样导出）"; return null; }
            using (var img = LoadTextureImage(raw, out err))
            {
                if (img == null) return null;
                using (var ms = new MemoryStream())
                {
                    img.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        /// <summary>贴图宽高（清单用）。HDR 读头，PNG/JPEG 走 GDI+；其它格式返回 0。</summary>
        static void DimsOf(byte[] raw, out int w, out int h)
        {
            w = h = 0;
            if (raw == null || raw.Length == 0) return;
            var f = Sniff(raw);
            if (f == TexFmt.Hdr)
            {
                try { Hdr.PeekSize(raw, out w, out h); } catch { w = h = 0; }
                return;
            }
            if (f != TexFmt.Png && f != TexFmt.Jpeg) return;
            try
            {
                using (var im = Image.FromStream(new MemoryStream(raw, false), false, false))
                { w = im.Width; h = im.Height; }
            }
            catch { w = h = 0; }
        }

        /// <summary>这张贴图所属部位的材质名（去重、排序）；没有部位引用时为空串。</summary>
        static string MaterialsFor(PartsScan ps, PartTex t)
        {
            var set = new List<string>();
            foreach (var p in ps.Parts)
            {
                if (!t.SlotKeys.Contains(p.SlotKey)) continue;
                foreach (var m in p.Materials)
                    if (!set.Contains(m)) set.Add(m);
            }
            set.Sort(StringComparer.Ordinal);
            return string.Join(",", set.ToArray());
        }

        /// <summary>CSV 字段转义：逗号/引号/换行都包起来。</summary>
        static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>把本次导出行合并进已有 manifest：同一 (card, TexID) 用本次的覆盖，
        /// 旧清单里本次没扫到的行保留 —— 重复导出（尤其全部跳过同名）不会把清单清空。</summary>
        static void WriteManifestMerged(string path, List<string> lines)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var l in lines)
            {
                var f = ParseCsvLine(l);
                keys.Add(f.Count > 1 ? f[0] + "\u0001" + f[1] : l);
            }
            var merged = new List<string>();
            if (File.Exists(path))
            {
                try
                {
                    foreach (var old in File.ReadAllLines(path))
                    {
                        if (old.Length == 0) continue;
                        var f = ParseCsvLine(old);
                        string first = f.Count > 0 ? f[0].TrimStart('\ufeff') : "";
                        if (f.Count > 1 && first == "card" && f[1] == "texid") continue;   // 表头
                        string k = f.Count > 1 ? first + "\u0001" + f[1] : old;
                        if (keys.Contains(k)) continue;                                      // 本次重新写
                        merged.Add(old);
                    }
                }
                catch { }
            }
            merged.AddRange(lines);
            var sb = new StringBuilder();
            sb.AppendLine("card,texid,class,use,format,width,height,bytes,out_bytes,slots,materials,properties,file");
            foreach (var l in merged) sb.AppendLine(l);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        /// <summary>最小 CSV 行解析（支持双引号包字段与 "" 转义），清单合并用。</summary>
        static List<string> ParseCsvLine(string line)
        {
            var res = new List<string>();
            var sb = new StringBuilder();
            bool q = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (q)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                        else q = false;
                    }
                    else sb.Append(c);
                }
                else
                {
                    if (c == '"') q = true;
                    else if (c == ',') { res.Add(sb.ToString()); sb.Length = 0; }
                    else sb.Append(c);
                }
            }
            res.Add(sb.ToString());
            return res;
        }

        // ---------------------------------------------------------------- 删除贴图（v1.1）
        // 物理删除：从 TextureDictionary 移除指定 TexID，同时把 MaterialTexturePropertyList
        // 里引用这些 TexID 的条目删掉。不重新序列化整张卡 —— 用 MpSpan 切出每个条目的原始
        // 字节再拼接，float 宽度/字段顺序/未知字段都不会被改动。
        // 只改两个 bin 的载荷与 bin 头，其余字节按原偏移原样复制。

        /// <summary>一次删除的结果。<see cref="Bytes"/> 为 null 表示失败（看 Error）。</summary>
        public sealed class RemoveResult
        {
            public byte[] Bytes;
            public int Removed;                 // 从字典里删掉的 TexID 数
            public int RemovedRefs;             // 从绑定表里删掉的引用条数
            public long BytesBefore, BytesAfter;
            public readonly List<string> Missing = new List<string>();   // 请求了但卡里没有的 TexID
            public readonly List<string> Warnings = new List<string>();
            public string Error = "";
            public bool Ok { get { return Error.Length == 0 && Bytes != null; } }
        }

        sealed class BinReplace
        {
            public int Start, End;
            public byte[] NewBytes;
        }

        /// <summary>从卡片字节里删除指定 TexID（字典 + 绑定表），返回新字节与自检结果。
        /// 原字节不会被修改；失败时 Bytes = null。删除全部贴图是允许的（日志会提示）。</summary>
        public static RemoveResult RemoveTextures(byte[] card, ICollection<string> texIds)
        {
            try { return RemoveCore(card, texIds); }
            catch (Exception ex) { return new RemoveResult { Error = ex.Message }; }
        }

        static RemoveResult RemoveCore(byte[] card, ICollection<string> texIds)
        {
            var res = new RemoveResult();
            if (card == null || card.Length == 0) { res.Error = "卡片为空"; return res; }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (texIds != null)
                foreach (var s in texIds)
                    if (!string.IsNullOrEmpty(s)) ids.Add(s.Trim());
            if (ids.Count == 0) { res.Error = "没有指定要删除的 TexID"; return res; }
            var document = CardDocument.Open(card);
            if (document.DictionaryMap == null) { res.Error = "没有 MaterialEditor 贴图字典"; return res; }
            res.BytesBefore = card.Length;

            var reps = new List<BinReplace>();
            var found = new HashSet<string>(StringComparer.Ordinal);
            int removedRefs = 0;

            // Parse the two target fields once. A missing optional binding table is valid.
            void Filter(BinRef bin, bool bindings)
            {
                var spans = bindings ? MP.ArraySpans(card, bin.Off, out _, out _)
                                     : MP.MapSpans(card, bin.Off, out _, out _);
                var keep = new List<MpSpan>();
                foreach (var span in spans)
                {
                    int q = span.Start;
                    object item = MP.Read(card, ref q);
                    if (bindings && item is not MMap)
                        throw new InvalidDataException("不支持的贴图绑定条目");
                    string id = (bindings ? ((MMap)item).Get("TexID") : item)?.ToString();
                    if (id == null || !ids.Contains(id)) { keep.Add(span); continue; }
                    found.Add(id);
                    if (bindings) removedRefs++;
                    else res.Removed++;
                }
                if (keep.Count == spans.Count) return;
                reps.Add(new BinReplace
                {
                    Start = bin.Off - bin.HeaderLen,
                    End = bin.Off + bin.Len,
                    NewBytes = BuildBinPayload(bindings ? MP.ArrayHeader(keep.Count) : MP.MapHeader(keep.Count), card, keep)
                });
            }
            Filter(document.DictionaryBin, false);
            int binding = document.Field("MaterialTexturePropertyList");
            if (binding >= 0 && MP.Read(card, ref binding) is BinRef refs) Filter(refs, true);

            foreach (var id in ids) if (!found.Contains(id)) res.Missing.Add(id);
            res.RemovedRefs = removedRefs;
            if (reps.Count == 0)
            {
                res.Bytes = card;                 // 没找到：原样返回，调用方按 Missing 提示
                res.BytesAfter = card.Length;
                return res;
            }

            // ---- 3) 按偏移升序拼接（区间不能重叠）----
            reps.Sort(delegate (BinReplace a, BinReplace b) { return a.Start.CompareTo(b.Start); });
            for (int i = 1; i < reps.Count; i++)
                if (reps[i].Start < reps[i - 1].End) { res.Error = "内部错误：替换区间重叠"; return res; }
            long newLen = card.Length;
            foreach (var r in reps) newLen += (long)r.NewBytes.Length - (r.End - r.Start);
            if (newLen <= 0 || newLen > int.MaxValue) { res.Error = "新卡片长度异常（" + newLen + "）"; return res; }
            var outBytes = new byte[newLen];
            int w = 0, cur = 0;
            foreach (var r in reps)
            {
                if (r.Start < cur || r.End > card.Length || r.Start >= r.End) { res.Error = "内部错误：替换区间越界"; return res; }
                Buffer.BlockCopy(card, cur, outBytes, w, r.Start - cur); w += r.Start - cur;
                Buffer.BlockCopy(r.NewBytes, 0, outBytes, w, r.NewBytes.Length); w += r.NewBytes.Length;
                cur = r.End;
            }
            Buffer.BlockCopy(card, cur, outBytes, w, card.Length - cur); w += card.Length - cur;
            if (w != outBytes.Length) { res.Error = "内部错误：输出长度不一致"; return res; }

            outBytes = document.Finish(outBytes, reps[0].Start, reps[reps.Count - 1].End, ids);

            // ---- 4) 写出前自检 ----
            string err = VerifyRemoval(outBytes, ids, res.Warnings);
            if (!string.IsNullOrEmpty(err)) { res.Error = "自检失败：" + err; return res; }
            res.Bytes = outBytes;
            res.BytesAfter = outBytes.Length;
            return res;
        }

        /// <summary>用「新头部 + 保留条目的原始字节」拼一个 bin32 载荷。</summary>
        static byte[] BuildBinPayload(byte[] header, byte[] card, List<MpSpan> keep)
        {
            long n = 5L + header.Length;
            foreach (var sp in keep) n += sp.End - sp.Start;
            if (n > int.MaxValue) throw new InvalidOperationException("载荷过大");
            var o = new byte[(int)n];
            var bh = MP.Bin32Header((int)(n - 5));
            Buffer.BlockCopy(bh, 0, o, 0, 5);
            int w = 5;
            Buffer.BlockCopy(header, 0, o, w, header.Length); w += header.Length;
            foreach (var sp in keep)
            {
                int len = sp.End - sp.Start;
                Buffer.BlockCopy(card, sp.Start, o, w, len); w += len;
            }
            return o;
        }

        /// <summary>删除后的结构自检：PNG 完整、被删 TexID 不残留在字典/绑定表。
        /// 原卡本来就有的悬空引用只记警告，不算失败。</summary>
        static string VerifyRemoval(byte[] card, HashSet<string> removed, List<string> warnings)
        {
            if (Card.PngEnd(card) < 0) return "PNG/IEND 结构损坏";
            var document = CardDocument.Open(card);
            var dict = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in document.DictionaryMap.Keys) dict.Add(key.ToString());
            var dangling = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in Chara.Bindings(card))
            {
                string id = row.TexId.ToString();
                if (removed.Contains(id)) return "TexID " + id + " 仍被绑定表引用";
                if (!dict.Contains(id)) dangling.Add(id);
            }
            foreach (var id in removed) if (dict.Contains(id)) return "TexID " + id + " 仍在字典里";
            if (dangling.Count > 0 && warnings != null)
            {
                var l = new List<string>(dangling);
                l.Sort(StringComparer.Ordinal);
                if (l.Count > 12) l.RemoveRange(12, l.Count - 12);
                warnings.Add("新卡仍有 " + dangling.Count + " 个悬空引用（原卡可能就有）：" + string.Join(",", l.ToArray()));
            }
            return "";
        }

        /// <summary>按部位压缩时，把各部位对同一张贴图的要求合并成一条规则。
        /// 规则：拥有它的部位必须**全部**启用（有一个没启用/选了「原样不动」就整张不动），
        /// 合并时格式取最保守（PNG < 自动 < JPEG）、尺寸取最大（更保外观）。
        /// 返回 false 表示这张贴图不该动，why 说明原因。</summary>
        public static bool MergeSlotRules(List<int> owners, Dictionary<int, Rule> slotRules,
                                          out Rule merged, out string why)
        {
            merged = null; why = "";
            if (owners == null || owners.Count == 0) { why = "没有任何部位引用它"; return false; }
            var off = new List<string>();
            Rule best = null;
            foreach (var sk in owners)
            {
                Rule r;
                if (slotRules == null || !slotRules.TryGetValue(sk, out r) || r == null)
                { off.Add(KName(sk) + "(未启用)"); continue; }
                if (r.Format == "keep") { off.Add(KName(sk) + "(原样不动)"); continue; }
                best = RuleResolver.Merge(best, r);
            }
            if (off.Count > 0) { why = "被 " + string.Join("、", off.ToArray()) + " 共用，那些部位选择不动它"; return false; }
            merged = best;
            return best != null;
        }

        /// <summary>槽位 → 名字（日志用）。人物卡的键（≥100000）会带上组名。</summary>
        public static string KName(int key)
        {
            return Chara.IsCharaKey(key) ? Chara.KeyName(key) : Card.SlotName(key);
        }

        /// <summary>槽位 → 名字（日志用）。</summary>
        internal static List<string> OwnerNames(List<int> keys)
        {
            var l = new List<string>();
            if (keys == null) return l;
            foreach (var k in keys) l.Add(KName(k));
            return l;
        }

        /// <summary>贴图 → 拥有它的键列表。衣服卡用「槽位键」，人物卡用「组·部位键」。</summary>
        public static Dictionary<object, List<int>> TexKeys(byte[] b, bool chara)
        {
            var d = new Dictionary<object, List<int>>();
            if (chara)
            {
                foreach (var bd in Chara.Bindings(b))
                {
                    List<int> l;
                    if (!d.TryGetValue(bd.TexId, out l)) { l = new List<int>(); d[bd.TexId] = l; }
                    if (!l.Contains(bd.Key)) l.Add(bd.Key);
                }
                return d;
            }
            foreach (var bd in Card.SlotBindings(b))
            {
                List<int> l;
                if (!d.TryGetValue(bd.TexId, out l)) { l = new List<int>(); d[bd.TexId] = l; }
                if (!l.Contains(bd.SlotKey)) l.Add(bd.SlotKey);
            }
            return d;
        }

        /// <summary>每张贴图的绑定签名集合（人物卡按「组·部位|材质|属性」）。</summary>
        public static Dictionary<object, List<string>> SigMap(byte[] b, bool chara)
        {
            if (!chara) return TextureSigs(b);
            var d = new Dictionary<object, List<string>>();
            foreach (var bd in Chara.Bindings(b))
            {
                List<string> l;
                if (!d.TryGetValue(bd.TexId, out l)) { l = new List<string>(); d[bd.TexId] = l; }
                string s = Chara.KeyName(bd.Key) + "|" + NormMaterial(bd.Material) + "|" + (bd.Property ?? "");
                if (!l.Contains(s)) l.Add(s);
                if (bd.ObjType >= 3)                       // 本体贴图再加一条不带组名的签名，便于跨卡匹配
                {
                    string s2 = Chara.BodySig(bd);
                    if (!l.Contains(s2)) l.Add(s2);
                }
            }
            foreach (var k in new List<object>(d.Keys)) d[k].Sort(StringComparer.Ordinal);
            return d;
        }

        // ---------------------------------------------------------------- 预设（可导出、可套用到同款服装）
        // 「同款服装、只有贴图不同」的卡之间，TexID 会平移、材质会多出 .MECopy1 副本，
        // 但「哪个部位、哪个材质、哪个属性用哪张贴图」这套绑定关系是一致的 → 用它当跨卡匹配键。
        // 实测三张 KKCoordeF 参考卡：卡1↔卡3 有 78 个 TexID 绑定完全一致；
        // 卡1↔卡2（早期版本）TexID 集合都不同、53 个共有里 14 个绑定不同，
        // 但按「部位|材质|属性」签名匹配仍有 59 个能对上，且签名无重复。

        /// <summary>材质名归一化：去掉 MaterialEditor 的 ".MECopyN" 副本后缀（同款服装不同版本的主要差异）。</summary>
        public static string NormMaterial(string m)
        {
            if (string.IsNullOrEmpty(m)) return "";
            int i = m.LastIndexOf(".MECopy", StringComparison.OrdinalIgnoreCase);
            if (i <= 0) return m;
            for (int k = i + 7; k < m.Length; k++)
                if (m[k] < '0' || m[k] > '9') return m;          // .MECopy 后面不是纯数字 → 不是副本后缀
            return m.Substring(0, i);
        }

        /// <summary>每张贴图被哪些 shader 用到（读 MaterialShaderList + 贴图绑定关联起来）。
        /// key = TexID；值 = 用到它的所有 shader 名（去重）。缺数据时返回空表。</summary>
        public static Dictionary<object, List<string>> TexShaders(byte[] b)
        {
            var d = new Dictionary<object, List<string>>();
            var mats = Card.MaterialShaders(b);
            if (mats.Count == 0) return d;
            var byKey = new Dictionary<string, string>();
            foreach (var m in mats)
            {
                // 同一 (槽位,材质名) 可能有多条（不同 RenderQueue），取第一条即可
                string k = m.SlotKey + "|" + NormMaterial(m.Material);
                if (!byKey.ContainsKey(k)) byKey[k] = m.Shader;
            }
            foreach (var bd in Card.SlotBindings(b))
            {
                string sh;
                if (!byKey.TryGetValue(bd.SlotKey + "|" + NormMaterial(bd.Material), out sh)) continue;
                if (string.IsNullOrEmpty(sh)) continue;
                List<string> l;
                if (!d.TryGetValue(bd.TexId, out l)) { l = new List<string>(); d[bd.TexId] = l; }
                if (!l.Contains(sh)) l.Add(sh);
            }
            foreach (var k in new List<object>(d.Keys)) d[k].Sort(StringComparer.Ordinal);
            return d;
        }

        /// <summary>【测试用】按**贴图类型**强制转 JPEG 的类型集合（命令行 `forcejpg=matcap` 或 `forcejpg=matcap,reflection`）。
        ///
        /// 和上面那条 `NonalphaJpeg`（已被证伪的 shader 名规则）不同，这里用的是**类型**，
        /// 而且是从用户的游戏内实测出发的：matcap 转 JPEG 观感基本无影响（已实测）。
        ///
        /// ⚠ 依然要注意：**JPEG 没有 alpha 通道**。强制转 JPEG 会把 alpha 丢掉 ——
        /// 这正是上一轮 black Lunalice 凭空多出反光的原因（那条规则误伤了 5 张带真 alpha 的贴图）。
        /// 所以这里会额外统计"被强制转、但 alpha 非平坦"的张数（NForcedAlphaLost），
        /// 供判断风险面。</summary>
        public static HashSet<string> ForceJpgClasses = new HashSet<string>();

        /// <summary>【内建判据，v2.19 起默认开】matcap 类：只要"圆内几乎没有非不透明像素"，
        /// 就允许用 JPEG（命令行 `matcapjpg=0` 可关，仅供对照实验）。
        ///
        /// 依据是**游戏内实测**：matcap 转 JPEG 观感基本无影响（用户已验），
        /// 以及 alpha 的解剖 —— 实测 8 张可安全放行的 matcap，它们的非 255 像素
        /// 要么只有 JPEG 往返的 254/253 抖动，要么集中在**内切圆之外**（圆边掩罩，
        /// 而标准 matcap UV 只采样内切圆 → 那些像素永远取不到）。
        ///
        /// ⚠ 严格到"圆内一个非 255 都没有"是**做不到**的：实测 9 张里全部都在圆内
        /// 有 28~16909 个非 255 像素（圆边掩罩的抗锯齿环 + 抖动），收益直接归零。
        /// 所以保留 0.5% 的容差，阈值取 a&lt;250（比 a&lt;200 更严，能多拦住"整体偏暗的掩罩"）。
        ///
        /// ⚠⚠ **不要把这个例外推广到别的类**。实测教训：`KKCoordeF_20250607174302180`
        /// 的 maintex alpha **恒等于 230**（一个像素都不例外，230/255 = 0.902），
        /// 当时按"alpha 里没有 a&lt;200 的像素 = 没有数据"放行 → 游戏内**大片半透明布料变成不透明**。
        /// 结论：**非 255 的 alpha 只要落在会被采样到的区域，就可能是真的不透明度**。</summary>
        public static bool MatcapCircleJpeg = true;

        /// <summary>【仅测试】给"按类型强制转 JPEG"（`forcejpg=`）加的 alpha 闸门：
        /// 0=不加（只统计风险）、1=只转 alpha 恒为 255 的、2=matcap 圆掩罩安全规则。命令行 `forcejpgsafe=0|1|2`。
        ///
        /// 存在的意义是**分离收益来源**：`auto` 本来就是「alpha 平坦 → JPEG」，
        /// 所以 alpha 平坦的 matcap 在基线里**早就是 JPEG 了**，强制开关对它们毫无作用。
        /// 实测：加闸门 1 之后收益**归零**（1,770,042 → 0）→
        /// 「matcap 转 JPEG 省的这点空间，全部是丢掉在用 alpha 换来的」（那个 0.49% 的版本已废弃）。
        /// 闸门 2（圆掩罩）才是留下 0.42% 的那条，已提升为内建判据（见 MatcapCircleJpeg）。</summary>
        public static int ForceJpgAlphaLevel = 0;

        /// <summary>【测试用·已被证伪，留作反面教材】把"材质用的 shader 名里没有 alpha"的贴图强制转 JPEG。
        /// 默认关；命令行 `nonalphajpeg=1` 打开。
        ///
        /// ⚠ **这条规则已被实测证伪**（2.19 起加了第二道闸门）：
        ///   1) `Goo` / `KKUTS` 这些名字里没有 "alpha" 的 mod 着色器**照样会用 alpha 通道**；
        ///   2) 连游戏自带的 `Shader Forge/main_opaque` 也用 —— 它的定义里写着
        ///      `_Cutoff ("Alpha cutoff", Range(0,1)) = 0.5`、`QUEUE = AlphaTest`、
        ///      `Blend One OneMinusSrcAlpha`。"opaque" 只是"不做半透明排序"，**不是"不用 alpha"**；
        ///   3) 实测 black Lunalice 11 ME-PRO：被这条规则转成 JPEG 的 6 张贴图**全部**带真 alpha，
        ///      丢掉 alpha 之后材质上**凭空多出反光**（alpha 掩罩失效 → shader 读到 1.0）。
        ///
        /// 因此加了第二道闸门：**只对 alpha 全为 255 的贴图**强制 JPEG（那种情况没什么可丢）。
        /// 判定：这张贴图用到的所有 shader 名都不含 "alpha" **且** alpha 平坦。</summary>
        public static bool NonalphaJpeg = false;

        /// <summary>该贴图是否"完全不含 alpha 着色器"。texShaders 为空（读不到 shader）时返回 false（保守）。</summary>
        static bool AllShadersNonAlpha(Dictionary<object, List<string>> texShaders, object key)
        {
            List<string> names;
            if (texShaders == null || !texShaders.TryGetValue(key, out names) || names.Count == 0) return false;
            foreach (var n in names)
                if (n != null && n.ToLowerInvariant().Contains("alpha")) return false;
            return true;
        }

        /// <summary>一条绑定的签名：部位|材质(去副本后缀)|属性。</summary>
        public static string BindingSig(int slotKey, string material, string prop)
        {
            return Card.SlotKey2Text(slotKey) + "|" + NormMaterial(material) + "|" + (prop ?? "");
        }

        /// <summary>每张贴图的绑定签名集合（去重排序）。</summary>
        public static Dictionary<object, List<string>> TextureSigs(byte[] b)
        {
            var d = new Dictionary<object, List<string>>();
            foreach (var bd in Card.SlotBindings(b))
            {
                List<string> l;
                if (!d.TryGetValue(bd.TexId, out l)) { l = new List<string>(); d[bd.TexId] = l; }
                string s = BindingSig(bd.SlotKey, bd.Material, bd.Property);
                if (!l.Contains(s)) l.Add(s);
            }
            foreach (var k in new List<object>(d.Keys)) d[k].Sort(StringComparer.Ordinal);
            return d;
        }

        /// <summary>预设里的一张单贴图规则。</summary>
        public sealed class PresetTex
        {
            public string Id = "";
            public List<string> Sigs = new List<string>();
            public Rule Rule;
        }

        /// <summary>导出/套用的预设：部位规则 + 单张贴图规则 + 通用设置。</summary>
        public sealed class Preset
        {
            public string Source = "";
            public Dictionary<int, Rule> Parts = new Dictionary<int, Rule>();
            public List<PresetTex> Textures = new List<PresetTex>();

            // ---- 通用设置：**只用于不匹配的服装**（勾了强制时）----
            /// <summary>通用规则：与预设不是同款服装、又勾了「不匹配服装使用通用设置压缩」时，
            /// 整卡按它压。同款卡永远用部位/单张贴图规则，通用设置不参与。</summary>
            public Rule Uniform;
            /// <summary>运行时开关（不写进 JSON）：不匹配的服装是否用通用设置压。</summary>
            public bool ForceUniform;
            /// <summary>整卡的绑定签名指纹（同款检测用）。只写部位规则、没有单张贴图规则时，
            /// 单靠 Textures 里那几条签名算不出匹配度，必须单独存一份整卡指纹。</summary>
            public List<string> SigSet = new List<string>();
            /// <summary>预设来源是人物卡还是衣服卡。人物卡的「组·部位」规则与具体穿什么衣服无关，
            /// 所以人物卡预设套到任何人物卡上直接放行；只有种类不同（人物卡↔衣服卡）才判不匹配。</summary>
            public bool IsChara;
            /// <summary>判定"同款服装"的最低匹配度（写进 JSON，可手改）。</summary>
            public double MinMatch = 0.5;

            /// <summary>找出套用到某张贴图上的全部预设规则（可能多条 → 由调用方按保守规则合并）。</summary>
            public List<Rule> Match(object id, List<string> sigs)
            {
                var res = new List<Rule>();
                string ids = id == null ? "" : id.ToString();
                foreach (var t in Textures)
                {
                    if (t.Rule == null) continue;
                    bool hit = false;
                    if (t.Id == ids && (sigs == null || sigs.Count == 0 || t.Sigs.Count == 0))
                        hit = true;                                 // 没有签名信息时只能按编号认
                    if (!hit && sigs != null)
                        foreach (var s in t.Sigs)
                            if (sigs.Contains(s)) { hit = true; break; }   // 绑定级命中（跨版本也能对上）
                    if (hit) res.Add(t.Rule);
                }
                return res;
            }

            /// <summary>预设涉及的全部绑定签名：优先用整卡指纹，没有就退回单张贴图规则里的签名。</summary>
            public HashSet<string> AllSigs()
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                if (SigSet.Count > 0) foreach (var s in SigSet) set.Add(s);
                else foreach (var t in Textures) foreach (var s in t.Sigs) set.Add(s);
                return set;
            }

            /// <summary>目标卡片的全部绑定签名。</summary>
            public static HashSet<string> CardSigs(byte[] b)
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                foreach (var kv in TextureSigs(b)) foreach (var s in kv.Value) set.Add(s);
                return set;
            }

            /// <summary>同款判定：预设签名里有多少比例能在目标卡上找到（0~1）。</summary>
            public double Score(HashSet<string> cardSigs)
            {
                var mine = AllSigs();
                if (mine.Count == 0) return 1.0;                 // 没记签名（老预设）→ 不拦
                if (cardSigs == null) return 0.0;
                int hit = 0;
                foreach (var s in mine) if (cardSigs.Contains(s)) hit++;
                return (double)hit / mine.Count;
            }
        }

        /// <summary>把预设 JSON 读进来（System.Text.Json，无外部依赖）。</summary>
        public static Preset PresetLoad(string path)
        {
            // 预设可能是「卡面 PNG + 内嵌 JSON」（PresetIo 存的），也可能是老的纯 .json
            string text = PresetIo.ReadJson(path);
            if (text == null) throw new IOException("读不出预设内容：" + path);
            return PresetLoadText(text);
        }

        /// <summary>从 JSON 文本读预设（PresetIo 也可以直接用）。</summary>
        public static Preset PresetLoadText(string text)
        {
            var pf = new Preset();
            using (var doc = System.Text.Json.JsonDocument.Parse(text))
            {
                var root = doc.RootElement;
                System.Text.Json.JsonElement e;
                if (root.TryGetProperty("source", out e) && e.ValueKind == System.Text.Json.JsonValueKind.String)
                    pf.Source = e.GetString();
                if (root.TryGetProperty("cardType", out e) && e.ValueKind == System.Text.Json.JsonValueKind.String)
                    pf.IsChara = string.Equals(e.GetString(), "chara", StringComparison.OrdinalIgnoreCase);
                if (root.TryGetProperty("minMatch", out e) && e.ValueKind == System.Text.Json.JsonValueKind.Number)
                    pf.MinMatch = e.GetDouble();
                if (root.TryGetProperty("uniform", out e) && e.ValueKind == System.Text.Json.JsonValueKind.Object)
                    pf.Uniform = ReadRule(e);
                if (root.TryGetProperty("sigs", out e) && e.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var s in e.EnumerateArray())
                        if (s.ValueKind == System.Text.Json.JsonValueKind.String) pf.SigSet.Add(s.GetString());
                if (root.TryGetProperty("parts", out e) && e.ValueKind == System.Text.Json.JsonValueKind.Object)
                    foreach (var p in e.EnumerateObject())
                    {
                        int k;
                        if (!int.TryParse(p.Name, out k)) continue;
                        pf.Parts[k] = ReadRule(p.Value);
                    }
                if (root.TryGetProperty("textures", out e) && e.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var t in e.EnumerateArray())
                    {
                        var pt = new PresetTex { Rule = ReadRule(t) };
                        if (t.TryGetProperty("id", out e) && e.ValueKind == System.Text.Json.JsonValueKind.String)
                            pt.Id = e.GetString();
                        if (t.TryGetProperty("sigs", out e) && e.ValueKind == System.Text.Json.JsonValueKind.Array)
                            foreach (var s in e.EnumerateArray())
                                if (s.ValueKind == System.Text.Json.JsonValueKind.String) pt.Sigs.Add(s.GetString());
                        pf.Textures.Add(pt);
                    }
            }
            // 老预设 / 手改的预设可能没有 cardType：用「部位键是不是组·部位键（≥100000）」反推卡种，
            // 否则人物卡预设套到人物卡上会被当成「预设是衣服卡预设」直接跳过。
            if (!pf.IsChara)
                foreach (var k in pf.Parts.Keys)
                    if (Chara.IsCharaKey(k)) { pf.IsChara = true; break; }
            return pf;
        }

        public static Rule ReadRule(System.Text.Json.JsonElement o)
        {
            var r = new Rule("keep", 0);
            System.Text.Json.JsonElement v;
            if (o.TryGetProperty("format", out v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                r.Format = v.GetString();
            if (o.TryGetProperty("size", out v) && v.ValueKind == System.Text.Json.JsonValueKind.Number)
                r.Size = v.GetInt32();
            // 可选字段：老文件没有 → 保持 -1/""（跟随全局），行为与以前一致
            if (o.TryGetProperty("sh", out v) && v.ValueKind == System.Text.Json.JsonValueKind.Number)
                r.SharpenPct = v.GetInt32();
            if (o.TryGetProperty("shm", out v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                r.SharpenMode = v.GetString();
            if (o.TryGetProperty("ga", out v) && v.ValueKind == System.Text.Json.JsonValueKind.Number)
                r.GrayA = v.GetInt32();
            if (o.TryGetProperty("up", out v) && v.ValueKind == System.Text.Json.JsonValueKind.Number)
                r.Up = v.GetInt32();
            return r;
        }

        /// <summary>把四项"按贴图处理方式"追加进一段 JSON 对象（都是"跟随"时什么都不写，
        /// 这样生成的 plan/预设跟以前逐字节一样，老工具也读得懂）。</summary>
        public static string RuleExtraJson(Rule r)
        {
            if (r == null || r.AllFollow) return "";
            var sb = new StringBuilder();
            if (r.SharpenPct >= 0) sb.AppendFormat(", \"sh\": {0}", r.SharpenPct);
            if (!string.IsNullOrEmpty(r.SharpenMode)) sb.AppendFormat(", \"shm\": \"{0}\"", r.SharpenMode);
            if (r.GrayA >= 0) sb.AppendFormat(", \"ga\": {0}", r.GrayA);
            if (r.Up >= 0) sb.AppendFormat(", \"up\": {0}", r.Up);
            return sb.ToString();
        }

        /// <summary>导出预设 JSON（人可读、可手改）。</summary>
        public static void PresetSave(Preset pf, string path)
        {
            File.WriteAllText(path, PresetJson(pf), new UTF8Encoding(false));
        }

        /// <summary>预设 → JSON 文本（PresetIo 包成「卡面 PNG + 内嵌 JSON」时要用）。</summary>
        public static string PresetJson(Preset pf)
        {
            var sb = new StringBuilder();
            sb.Append("{\n  \"tool\": \"KoiCardTexTool\",\n  \"version\": 1,\n");
            sb.Append("  \"note\": \"部位规则 + 单张贴图规则 + 通用设置 + 整卡签名指纹；可套用到同款服装（只有贴图不同）的其它卡\",\n");
            sb.AppendFormat("  \"source\": \"{0}\",\n", Escape(pf.Source));
            sb.AppendFormat("  \"cardType\": \"{0}\",\n", pf.IsChara ? "chara" : "clothes");
            sb.AppendFormat("  \"minMatch\": {0},\n", pf.MinMatch.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
            if (pf.Uniform != null)
                sb.AppendFormat("  \"uniform\": {{ \"format\": \"{0}\", \"size\": {1}{2} }},\n",
                    pf.Uniform.Format, pf.Uniform.Size, RuleExtraJson(pf.Uniform));
            else sb.Append("  \"uniform\": null,\n");
            sb.AppendFormat("  \"sigCount\": {0},\n  \"sigs\": [", pf.SigSet.Count);
            for (int k = 0; k < pf.SigSet.Count; k++)
                sb.AppendFormat("{0}{1}\"{2}\"", k == 0 ? "" : ", ", k % 4 == 0 ? "\n    " : "", Escape(pf.SigSet[k]));
            sb.Append(pf.SigSet.Count > 0 ? "\n  ],\n" : "],\n");
            sb.Append("  \"parts\": {");
            int i = 0;
            foreach (var kv in pf.Parts)
                sb.AppendFormat("{0}\n    \"{1}\": {{ \"name\": \"{2}\", \"format\": \"{3}\", \"size\": {4}{5} }}",
                    i++ == 0 ? "" : ",", kv.Key, Escape(Card.SlotName(kv.Key)), kv.Value.Format, kv.Value.Size,
                    RuleExtraJson(kv.Value));
            sb.Append(pf.Parts.Count > 0 ? "\n  },\n" : "},\n");
            sb.Append("  \"textures\": [");
            for (int n = 0; n < pf.Textures.Count; n++)
            {
                var t = pf.Textures[n];
                sb.AppendFormat("{0}\n    {{ \"id\": \"{1}\", \"format\": \"{2}\", \"size\": {3}{4}, \"sigs\": [",
                    n == 0 ? "" : ",", Escape(t.Id), t.Rule == null ? "keep" : t.Rule.Format,
                    t.Rule == null ? 0 : t.Rule.Size, RuleExtraJson(t.Rule));
                for (int k = 0; k < t.Sigs.Count; k++)
                    sb.AppendFormat("{0}\"{1}\"", k == 0 ? "" : ", ", Escape(t.Sigs[k]));
                sb.Append("] }");
            }
            sb.Append(pf.Textures.Count > 0 ? "\n  ]\n}\n" : "]}\n");
            return sb.ToString();
        }

        static string Escape(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        /// <summary>只读文件头/卡片信息（不解析贴图），供拖入时立即显示。</summary>
        public static byte[] Peek(string path)
        {
            try { return ReadAll(path); }
            catch { return new byte[0]; }
        }

        /// <summary>只读**卡头**（默认前 1 MB）—— 判断"是不是卡片/哪种卡/卡名"只需要这一段。
        ///
        /// 为什么重要：卡里那个 PNG 缩略图的 IEND 实测都在 140~152 KB 处，
        /// 而 Card.ReadInfo 需要的 tag/版本/卡名/`§version` 全在它后面一点点。
        /// 以前这些判断一律走 Peek()（整读 270 MB），
        /// 而「导入时自动展开人物卡组过滤」一次要看 8 张卡 —— 那就是 2 GB 的读盘。
        /// 找不到 IEND（异常格式）时返回 null，调用方自己退回整读。</summary>
        public static byte[] PeekHead(string path)
        {
            try
            {
                var b = ReadHead(path, 1 << 20);
                if (b.Length < 8) return null;
                return Card.PngEnd(b) < 0 ? null : b;
            }
            catch { return null; }
        }

        /// <summary>只要"是不是人物卡"：优先用卡头判断（读 1MB），判断不了才整读。</summary>
        public static bool IsCharaCardFast(string path)
        {
            var h = PeekHead(path);
            if (h != null) return Chara.IsCharaCard(h);
            return Chara.IsCharaCard(Peek(path));
        }

        /// <summary>卡信息 + 贴图分类统计，供拖入时"直接读取"或 info 命令打印。</summary>
        public static string Describe(string path, ScanResult scan, Card.Info info)
        {
            var sb = new StringBuilder();
            string fn = Path.GetFileName(path);
            if (info == null || !info.IsCard)
            {
                if (info != null && info.PngMissing.Length > 0) sb.AppendLine(fn + "：" + info.PngMissing);
                else if (info != null) sb.AppendLine(fn + "：像是卡片但标识是 " + info.Tag);
            }
            if (info != null && info.IsCard)
                sb.AppendLine(string.Format("{0}  〖{1}〗 版本 {2} / 数据 {3}  名称：{4}  部件 {5} 个",
                    fn, info.Tag.Replace("【", "").Replace("】", ""), info.HeaderVersion, info.DataVersion,
                    info.Name, info.Parts));
            if (scan == null) { sb.Append(fn + "：无法读取"); return sb.ToString(); }
            if (scan.NTex == 0) { sb.AppendLine(fn + "：这张卡没有内嵌贴图（普通卡），无可压缩内容"); return sb.ToString(); }
            sb.AppendLine(string.Format("  贴图 {0} 张 / {1}", scan.NTex, Human(scan.Bytes)));
            foreach (var c in Classes.Order)
            {
                long[] v;
                if (scan.Classes.TryGetValue(c, out v) && v[0] > 0)
                    sb.AppendLine(string.Format("    {0,-10} {1,4} 张  {2,10}  最大 {3}px", c, v[0], Human(v[1]), v[2]));
            }
            return sb.ToString().TrimEnd();
        }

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

        // ---------- main work ----------
        /// <summary>老签名：完全按原来的行为（类型表 + 全局 mode/max）。</summary>
        public static RepackResult Repack(string src, string dst,
                                          Dictionary<string, Rule> plan, int maxSize, string mode,
                                          int quality, int maskSize, List<string> only, bool protectAlpha,
                                          Action<string> log, Action<int, int> progress, Func<bool> cancel)
        {
            return Repack(src, dst, plan, maxSize, mode, quality, maskSize, only, protectAlpha,
                          null, log, progress, cancel);
        }

        /// <summary>按部位压缩（slotRules 非空时启用）：每张贴图的规则来自它所属的部位，
        /// 共用的贴图必须所有拥有者都启用才动，合并规则见 MergeSlotRules。</summary>
        public static RepackResult Repack(string src, string dst,
                                          Dictionary<string, Rule> plan, int maxSize, string mode,
                                          int quality, int maskSize, List<string> only, bool protectAlpha,
                                          Dictionary<int, Rule> slotRules,
                                          Action<string> log, Action<int, int> progress, Func<bool> cancel)
        {
            return Repack(src, dst, plan, maxSize, mode, quality, maskSize, only, protectAlpha,
                          slotRules, null, log, progress, cancel);
        }

        /// <summary>再带一个预设：预设的「单张贴图规则」优先级最高（用户明确点过的那一张），
        /// 部位规则仍由 slotRules 决定（预设里的 parts 只在 slotRules 为 null 时顶上）。</summary>
        public static RepackResult Repack(string src, string dst,
                                          Dictionary<string, Rule> plan, int maxSize, string mode,
                                          int quality, int maskSize, List<string> only, bool protectAlpha,
                                          Dictionary<int, Rule> slotRules, Preset preset,
                                          Action<string> log, Action<int, int> progress, Func<bool> cancel)
        {
            return Repack(src, dst, plan, maxSize, mode, quality, maskSize, only, protectAlpha,
                          slotRules, preset, 0, log, progress, cancel);
        }

        /// <summary>贴图级并行度：KOITEX_TEXJOBS 覆盖；默认 min(8, 核数)。
        /// 比卡级并行保守，是因为同一张卡里的贴图要共用一批大缓冲区，开太多反而互相抢内存带宽。</summary>
        public static int TexJobs(int total)
        {
            int n = 0;
            string e = Environment.GetEnvironmentVariable("KOITEX_TEXJOBS");
            if (!string.IsNullOrEmpty(e)) { int v; if (int.TryParse(e, out v)) n = v; }
            if (n <= 0) n = Math.Min(8, Environment.ProcessorCount);
            if (n < 1) n = 1;
            if (n > total) n = Math.Max(1, total);
            return n;
        }

        /// <summary>卡级并行度（GUI 批量用）：KOITEX_JOBS 覆盖；默认 min(4, 核数)。
        /// 不按核数开是因为真正限制并发的是**内存**（一张 200 MB 的卡峰值约 1.1 GB）。
        /// 命令行 batch 另有 jobs=N 参数，走 CommandLine.ParseJobs。</summary>
        public static int CardJobs(int total)
        {
            int n = 0;
            string e = Environment.GetEnvironmentVariable("KOITEX_JOBS");
            if (!string.IsNullOrEmpty(e)) { int v; if (int.TryParse(e, out v)) n = v; }
            if (n <= 0) n = Math.Min(4, Environment.ProcessorCount);
            if (n < 1) n = 1;
            if (n > total) n = Math.Max(1, total);
            return n;
        }

        public static RepackResult Repack(string src, string dst,
                                          Dictionary<string, Rule> plan, int maxSize, string mode,
                                          int quality, int maskSize, List<string> only, bool protectAlpha,
                                          Dictionary<int, Rule> slotRules, Preset preset, int charaGroupMask,
                                          Action<string> log, Action<int, int> progress, Func<bool> cancel)
        {
            return Repack(new ProcessingOptions(), src, dst, ProcessingOptions.CopyRules(plan), maxSize,
                mode, quality, maskSize, only == null ? null : new List<string>(only), protectAlpha,
                ProcessingOptions.CopyRules(slotRules), ProcessingOptions.CopyPreset(preset),
                charaGroupMask, log, progress, cancel);
        }

        // The caller owns these frozen rules and settings for the full run.
        internal static RepackResult Repack(ProcessingOptions options, string src, string dst,
                                          Dictionary<string, Rule> plan, int maxSize, string mode,
                                          int quality, int maskSize, List<string> only, bool protectAlpha,
                                          Dictionary<int, Rule> slotRules, Preset preset, int charaGroupMask,
                                          Action<string> log, Action<int, int> progress, Func<bool> cancel, bool preview = false)
        {
            if (log == null) log = delegate (string s) { };
            if (!preview && CardOutput.Same(src, dst))
                return new RepackResult { Rc = 7, Reason = "压缩输出不能覆盖输入卡" };
            try
            {
                if (cancel?.Invoke() == true) throw new OperationCanceledException();
                return RepackCore(options, src, dst, plan, maxSize, mode, quality, maskSize, only, slotRules,
                                  preset, charaGroupMask, log, progress, cancel, preview);
            }
            catch (OperationCanceledException)
            {
                return new RepackResult { Rc = 5, Reason = RepackResult.RcText(5) };
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is InvalidOperationException ||
                                       ex is OverflowException || ex is ArgumentException || ex is IndexOutOfRangeException)
            {
                return new RepackResult { Rc = 4, Reason = ex.Message };
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return new RepackResult { Rc = 7, Reason = ex.Message };
            }
        }

        static RepackResult RepackCore(ProcessingOptions options, string src, string dst, Dictionary<string, Rule> plan,
            int maxSize, string mode, int quality, int maskSize, List<string> only,
            Dictionary<int, Rule> slotRules, Preset preset, int charaGroupMask,
            Action<string> log, Action<int, int> progress, Func<bool> cancel, bool preview = false,
            byte[] snapshot = null, PreviewCache cache = null)
        {
            if (slotRules == null && preset != null && preset.Parts.Count > 0)
                slotRules = preset.Parts;
            var res = new RepackResult();
            byte[] b = snapshot ?? ReadAll(src);
            res.CardBefore = b.Length;

            int end = Card.PngEnd(b);
            if (end < 0)
            {
                if (!preview && SkipCopy.TryCopy(src, dst, res, log, "不是卡片（没有 PNG/IEND 结构）", b, cancel, options.CopySkipped)) return res;
                log("不是卡片（没有 PNG/IEND 结构）: " + src);
                res.Rc = 2; res.Reason = RepackResult.RcText(2); return res;
            }

            var document = CardDocument.Open(b);
            // ---- 同款检测 + 通用设置 ----
            // 预设是给「同款服装（只有贴图不同）」用的：拿绑定签名算匹配度，不像同款就别硬压
            // （部位规则套到别的衣服上只会误伤）。匹配度低于 minMatch 时默认跳过；
            // 勾了「不匹配服装使用通用设置压缩」则改用通用设置整卡统一压
            // —— 通用设置**只在这一种情况下生效**，绝不参与同款卡的部位规则。
            bool uniformMode = false;
            if (preset != null)
            {
                bool cardIsChara = Chara.IsCharaCard(b);
                if (preset.IsChara != cardIsChara)
                {
                    // 种类都不同（人物卡预设套衣服卡 / 反之）→ 直接跳过，别硬套
                    res.Reason = string.Format("预设是{0}，本卡是{1}",
                        preset.IsChara ? "人物卡预设" : "衣服卡预设", cardIsChara ? "人物卡" : "衣服卡");
                    if (!preview && SkipCopy.TryCopy(src, dst, res, log, res.Reason, b, cancel, options.CopySkipped)) return res;
                    res.Rc = 6;
                    log("  [跳过] " + res.Reason);
                    return res;
                }
                if (cardIsChara)
                {
                    // 人物卡：预设的「组·部位」规则是通用的（哪套衣服、哪个部位），跟具体穿什么无关，
                    // 不再做同款检测 —— 之前拿签名重叠度去比，两张不同角色卡只有 28.6%，会被误跳过。
                    log("  [人物卡] 按预设的「组·部位」规则处理（人物卡之间不做同款检测）");
                }
                else
                {
                    double sc = preset.Score(Preset.CardSigs(b));
                    res.OutfitScore = sc;
                    if (sc < preset.MinMatch)
                    {
                        if (preset.ForceUniform && preset.Uniform != null && preset.Uniform.Format != "keep")
                        {
                            uniformMode = true;
                            log(string.Format("  [不匹配服装] 与预设匹配度 {0:0.0}%（低于 {1:0.0}%）→ 按通用设置 {2}{3} 整卡压",
                                sc * 100, preset.MinMatch * 100, preset.Uniform.Format,
                                preset.Uniform.Size > 0 ? "/" + preset.Uniform.Size : "/不缩放"));
                        }
                        else
                        {
                            res.Reason = preset.ForceUniform
                                ? string.Format("与预设不是同款服装（匹配度 {0:0.0}%），且没有可用的通用设置", sc * 100)
                                : string.Format("与预设不是同款服装（匹配度 {0:0.0}%，要求 ≥{1:0.0}%）",
                                                sc * 100, preset.MinMatch * 100);
                            if (!preview && SkipCopy.TryCopy(src, dst, res, log, res.Reason, b, cancel, options.CopySkipped)) return res;
                            res.Rc = 6;
                            log("  [跳过] " + res.Reason
                                + (preset.ForceUniform ? " —— 如要压，命令行加 force=1（改用预设里的通用设置）"
                                                       : " —— 如要原样保留这张卡，勾上「不匹配的服装直接复制到输出目录」"));
                            return res;
                        }
                    }
                    else
                    {
                        log(string.Format("  [同款] 与预设匹配度 {0:0.0}% ✓ 按预设的部位/单张贴图规则处理", sc * 100));
                    }
                }
            }

            var bin = document.DictionaryBin;
            var dic = document.DictionaryMap;
            if (dic == null)
            {
                res.Rc = 3; res.Reason = RepackResult.RcText(3);
                if (!preview && SkipCopy.TryCopy(src, dst, res, log, res.Reason, b, cancel, options.CopySkipped)) return res;
                return res;
            }

            var props = Card.TextureProperties(b);
            res.PayloadBefore = bin.Len;

            // 按部位/按组模式才需要：贴图 → 拥有它的键（衣服卡=槽位键，人物卡=组·部位键）
            // 「独占贴图保护」也需要它（要数一张贴图被几个部位引用），所以把它加进条件
            bool charaCard = Chara.IsCharaCard(b);
            Dictionary<object, List<int>> texSlots = null;
            Dictionary<object, List<string>> texSigs = null;
            if (slotRules != null || charaGroupMask != 0 || (preset != null && preset.Textures.Count > 0) || options.ProtectOwn)
            {
                texSlots = TexKeys(b, charaCard);
                if (charaCard && (slotRules != null || charaGroupMask != 0))
                    log(string.Format("  [人物卡] 角色本体 + {0} 套换装：{1} 张贴图 / {2} 个「组·部位」组合",
                        Chara.CoordNames.Length,
                        (texSlots.Count), CountKeys(texSlots)));
            }
            if (preset != null && preset.Textures.Count > 0)
                texSigs = SigMap(b, charaCard);
            Dictionary<object, List<string>> texShaders = options.NonalphaJpeg ? TexShaders(b) : null;   // 仅测试开关打开时才建
            var usedPresetTex = new List<string>();

            int total = dic.Keys.Count;
            // ---- 贴图级并行 ----
            // 一张贴图与另一张完全独立（各读各的字节、各算各的结果），只有**写 msgpack** 必须按原顺序。
            // 所以分两遍：并行把每张贴图算成 j.Out，再串行按顺序写入。日志也按原顺序缓存在 job 里一起打。
            var (texN, rowWorkers) = options.Workers.ForCard(total, b.Length, BatchScheduler.Available());
            if (texN > 1) log(string.Format("  贴图级并行：{0} 路（KOITEX_TEXJOBS / texjobs=N 可改）", texN));
            var rules = new TextureRules(dic, props, plan, only, charaCard, charaGroupMask,
                texSlots, slotRules, preset, texSigs, uniformMode);
            using var sources = new RetrySources(64L * 1024 * 1024 / options.Workers.Cards);
            var encoder = new TextureEncoder(options, mode, maxSize, maskSize, quality, rowWorkers, texSlots, texShaders, sources, cache);
            var candidates = new TexJob[total];
            var jobs = TextureScheduler.Run(total, texN, (index, stopped) =>
            {
                var full = encoder.Encode(rules.Resolve(index), stopped);
                if (full == null || full.ErrorGain <= 0) return full;
                var baseline = full.Baseline;
                full.Baseline = null;
                candidates[index] = full;
                return baseline;
            }, progress, cancel);
            if (options.Adaptive == AdaptiveMode.Balanced)
                TextureBudget.Apply(jobs, candidates,
                    i => encoder.Encode(rules.Resolve(i), () => cancel?.Invoke() == true, candidates[i]), log, cancel);

            // Release retained images before allocating the rebuilt card. The using
            // declaration also handles cancellation and exceptional exits.
            sources.Dispose();
            if (options.Adaptive == AdaptiveMode.Balanced)
                log($"  [reuse] decoded={sources.Hits} directPng={sources.DirectPngTrials}");

            // Keep diagnostics in dictionary order regardless of worker completion order.
            for (int i = 0; i < total; i++)
            {
                var j = jobs[i];
                foreach (var ln in j.Lines) log(ln);
                res.Metrics.Add(j.Metrics);
                res.Stats.Add(j.St);
                if (j.St.Fmt == "JPEG") res.NJpg++;
                else if (j.St.Fmt == "PNG") res.NPng++;
                else if (j.St.Fmt == "HDR") res.NHdr++;
                else if (j.St.Fmt == "keep") res.NKeep++;
                res.NSame += j.NSame; res.PngPacked += j.PngPacked; res.PngSaved += j.PngSaved;
                res.NKeepOpt += j.NKeepOpt; res.KeepOptSaved += j.KeepOptSaved;
                res.NOwnProtected += j.NOwnProtected;
                res.NShaderJpeg += j.NShaderJpeg;
                res.NForcedAlphaLost += j.NForcedAlphaLost;
                res.NGrayAlpha += j.NGrayAlpha; res.GrayAlphaSaved += j.GrayAlphaSaved;
                foreach (var g in j.GrayAlphaIds) res.GrayAlphaIds.Add(g);
                // v2.33 放大
                res.NUp += j.NUp; res.NUpBlockedData += j.NUpBlockedData; res.NUpBlockedCap += j.NUpBlockedCap;
                res.UpPixelsBefore += j.UpPixelsBefore; res.UpPixelsAfter += j.UpPixelsAfter;
                foreach (var u in j.UpIds) res.UpIds.Add(u);
                foreach (var s in j.Skipped) res.Skipped.Add(s);
                res.PresetMatched += j.PresetMatched;
                if (usedPresetTex != null) foreach (var u in j.UsedTex) usedPresetTex.Add(u);
                res.TDecode += j.TDecode; res.TResize += j.TResize; res.TPng += j.TPng;
                res.TJpg += j.TJpg; res.TReopt += j.TReopt;
            }

            var swPack = Stopwatch.StartNew();
            if (cancel?.Invoke() == true) throw new OperationCanceledException();
            var output = document.Plan(jobs, out int payloadSize);
            if (!VerifyTextures(dic, jobs, cancel, out res.Verification))
                throw new InvalidDataException(res.Verification);
            if (!preview) CardOutput.Write(dst, output, cancel, file => document.CheckOutput(file, jobs, payloadSize));
            res.TPack += swPack.Elapsed.TotalMilliseconds;

            log(string.Format("{0,-10} {1,-9} {2,-11} {3,-11} {4,11} {5,11}  {6,-6} {7,-20} {8}",
                "id", "class", "before", "after", "bytes(in)", "bytes(out)", "fmt", "mode", "bound properties"));
            foreach (var s in res.Stats)
                log(string.Format("{0,-10} {1,-9} {2,-11} {3,-11} {4,11} {5,11}  {6,-6} {7,-20} {8}",
                    s.Id, s.Cls, s.Before, s.After, s.InBytes, s.OutBytes, s.Fmt, s.Mode,
                    s.Props.Length > 56 ? s.Props.Substring(0, 56) : s.Props));
            res.NTex = res.Stats.Count;
            res.PayloadAfter = payloadSize;
            res.CardAfter = output.Length;
            if (preset != null && preset.Textures.Count > 0)
            {
                // 预设里哪些单贴图规则在本卡没落地（换版本/换材质时会有）——不静默吞掉
                foreach (var pt in preset.Textures)
                {
                    bool hit = usedPresetTex.Contains(pt.Id);
                    if (!hit && texSigs != null)
                        foreach (var s in pt.Sigs)
                            foreach (var kv in texSigs)
                                if (kv.Value.Contains(s)) { hit = true; break; }
                    if (!hit) res.PresetMissed.Add("TexID " + pt.Id + "（" + string.Join("；", pt.Sigs.ToArray()) + "）");
                }
                log(string.Format("预设：命中 {0} 张单贴图规则；未匹配 {1} 张{2}",
                    res.PresetMatched, res.PresetMissed.Count,
                    res.PresetMissed.Count > 0 ? " —— " + string.Join(" / ", res.PresetMissed.ToArray()) : ""));
            }
            log(string.Format("贴图 {0} 张：JPEG {1} / PNG {2} / HDR {3} / 原样 {4}（q{5}）",
                res.NTex, res.NJpg, res.NPng, res.NHdr, res.NKeep, quality));
            if (res.NSame > 0)
                log(string.Format("  （另有 {0} 张按规则重编码了，但没比原字节更小 → 保留原字节，卡片不会变大）", res.NSame));
            if (res.PngPacked > 0)
                log(string.Format("  （其中 {0} 张 PNG 换用自写编码器：自适应滤波 + zlib-ng，无损再省 {1}）",
                    res.PngPacked, Human(res.PngSaved)));
            if (res.NOwnProtected > 0)
                log(string.Format("  （其中 {0} 张是「独占贴图」（只被一个部位引用），已按 {1} 的放宽上限处理）",
                    res.NOwnProtected, options.ProtectOwnMax > 0 ? options.ProtectOwnMax + "px" : "原尺寸"));
            if (res.NKeepOpt > 0)
                log(string.Format("  （另有 {0} 张走「不经 GDI+ 的纯无损路径」：直接对原字节做无损再压缩+降通道，省 {1}，像素逐位不变）",
                    res.NKeepOpt, Human(res.KeepOptSaved)));
            var metrics = res.Metrics;
            int dAreaU = metrics.AreaUsed, dSharpU = metrics.SharpUsed;
            int dDen = metrics.Denoised, dDirt = metrics.DirtSeen;
            int dJpU = metrics.JpegUsed; long dJpS = metrics.JpegSaved;
            if (options.Denoise != "off")
                log(string.Format("  （降噪模式 {0}：命中脏源 {1} 张，实际降噪 {2} 张）",
                    options.Denoise, dDirt, dDen));
            if (dAreaU > 0)
                log(string.Format("  （其中 {0} 张数据贴图走了面积平均{1}）",
                    dAreaU, dSharpU > 0 ? " + 低分辨率域轻度锐化" : ""));
            if (dJpU > 0)
                log(string.Format("  （其中 {0} 张 JPEG 做了无损哈夫曼再优化，省 {1}，像素逐位不变）",
                    dJpU, Human(dJpS)));
            if (res.NGrayAlpha > 0)
                log(string.Format("  （另有 {0} 张是灰度/灰度+alpha，改成 2/1 通道无损存储，省 {1}：TexID {2}）",
                    res.NGrayAlpha, Human(res.GrayAlphaSaved), string.Join(", ", res.GrayAlphaIds.ToArray())));
            if (res.NUp > 0)
                log(string.Format("  【放大】{0} 张真放大了（{1} 核，像素 {2} -> {3}，{4:0.0} 倍）：TexID {5}",
                    res.NUp, options.UpKernel, res.UpPixelsBefore, res.UpPixelsAfter,
                    (double)res.UpPixelsAfter / Math.Max(1, res.UpPixelsBefore),
                    string.Join(", ", res.UpIds.ToArray())));
            if (res.NUpBlockedData > 0 || res.NUpBlockedCap > 0)
                log(string.Format("  【放大】被挡下 {0} 张（数据贴图 {1} 张——法线/掩罩/高度放大没有意义且体积 ×3；"
                    + "上限装不下 {2} 张——{3}）",
                    res.NUpBlockedData + res.NUpBlockedCap, res.NUpBlockedData, res.NUpBlockedCap,
                    options.UpCeiling > 0 ? "放大会越过「最大边」或 " + options.UpCeiling + "px 硬上限"
                                          : "放大会越过「最大边」"));
            log(string.Format("贴图载荷: {0} -> {1} 字节（{2:0.00} MB -> {3:0.00} MB）",
                res.PayloadBefore, res.PayloadAfter, res.PayloadBefore / 1048576.0, res.PayloadAfter / 1048576.0));
            log(string.Format("卡片: {0} -> {1} 字节（{2:0.0}%）", res.CardBefore, res.CardAfter,
                100.0 * res.CardAfter / Math.Max(1, res.CardBefore)));
            if (res.NShaderJpeg > 0)
                log(string.Format("  [测试] 强制转 JPEG {0} 张，其中 alpha 非平坦（**丢了 alpha**）{1} 张",
                    res.NShaderJpeg, res.NForcedAlphaLost));
            if (Environment.GetEnvironmentVariable("KOITEX_TIME") == "1")
            {
                double tot = res.TDecode + res.TResize + res.TPng + res.TJpg + res.TReopt;
                log("  [耗时] 解码+分析 " + res.TDecode.ToString("0") + "ms / 重采样 " + res.TResize.ToString("0")
                    + "ms / PNG编码 " + res.TPng.ToString("0") + "ms / JPEG编码 " + res.TJpg.ToString("0")
                    + "ms / 无损再优化 " + res.TReopt.ToString("0") + "ms / 打包 " + res.TPack.ToString("0")
                    + "ms ｜ 合计 " + tot.ToString("0") + "ms（贴图 " + res.NTex + " 张）");
                log("  [耗时·PNG内部] 解压 " + metrics.TInflate.ToString("0") + "ms / 反滤波+自适应滤波 "
                    + metrics.TFilter.ToString("0") + "ms / deflate " + metrics.TDeflate.ToString("0")
                    + "ms / 其余 " + (res.TReopt - metrics.TInflate - metrics.TFilter - metrics.TDeflate).ToString("0")
                    + "ms ｜ Recompress " + metrics.NRecomp + " 次，Pack " + metrics.NPack + " 次");
                log("  [耗时·PNG量] 送 deflate 扫描线 " + (metrics.TDeflateBytes / 1048576.0).ToString("0.0")
                    + " MB；灰度优先救回 " + metrics.GraySkippedColor + " 次（省掉整轮彩色版滤波+deflate）");
            }
            res.Rc = 0;
            return res;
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

        /// <summary>一张待处理卡片：Src = 完整路径，Rel = 相对输入根的子目录（"" = 顶层）。
        /// Rel 用来把输出按同样的目录结构摆回去。</summary>
        public class CardFile
        {
            public string Src;
            public string Rel;
        }

        /// <summary>输出目录标记文件名：递归读取时，见到这个文件就认定"这是我上次的输出目录"，跳过。
        /// 光靠目录名（[zip]）只能认出默认命名；用户自定义的 out_dir 名字千奇百怪，必须留标记。</summary>
        public const string OutMarker = ".koicardtex-outdir";

        /// <summary>在输出目录里放标记（失败就算了，不影响压缩）。</summary>
        public static void MarkOut(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string p = Path.Combine(dir, OutMarker);
                if (!File.Exists(p))
                    File.WriteAllText(p, "这个目录是 KoiCardTexTool 的输出目录。\r\n"
                        + "递归读取时会跳过它，避免把压缩过的卡再压一遍。\r\n", new UTF8Encoding(false));
            }
            catch { }
        }

        /// <summary>收集 root 下的 .png（递归）。会跳过两类目录，防止把自己的产出再压一遍：
        /// ① outDir 子树（默认输出就在输入文件夹里面，不排除会无限套娃）；
        /// ② 带输出标记的目录，以及任何以 [zip] 结尾的目录（本工具的输出目录命名约定）。</summary>
        public static List<CardFile> Enumerate(string root, string outDir, bool recurse)
        {
            var list = new List<CardFile>();
            if (!Directory.Exists(root)) return list;
            string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string ex = string.IsNullOrEmpty(outDir)
                ? null : Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            WalkDir(rootFull, rootFull, ex, recurse, list);
            list.Sort(delegate (CardFile x, CardFile y)
            {
                return string.Compare(Path.Combine(x.Rel, Path.GetFileName(x.Src)),
                                      Path.Combine(y.Rel, Path.GetFileName(y.Src)),
                                      StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        static void WalkDir(string rootFull, string dir, string exclude, bool recurse, List<CardFile> list)
        {
            string[] fs;
            try { fs = Directory.GetFiles(dir, "*.png"); } catch { fs = new string[0]; }
            foreach (var f in fs)
            {
                string d = Path.GetDirectoryName(f) ?? rootFull;
                string rel = d.Length > rootFull.Length
                    ? d.Substring(rootFull.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    : "";
                list.Add(new CardFile { Src = f, Rel = rel });
            }
            if (!recurse) return;
            string[] ds;
            try { ds = Directory.GetDirectories(dir); } catch { return; }
            foreach (var d in ds)
            {
                if (Path.GetFileName(d).EndsWith("[zip]", StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(Path.Combine(d, OutMarker))) continue;      // 上次跑出来的输出目录
                string full = Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (exclude != null &&
                    (string.Equals(full, exclude, StringComparison.OrdinalIgnoreCase) ||
                     full.StartsWith(exclude + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    continue;
                WalkDir(rootFull, d, exclude, recurse, list);
            }
        }

        /// <summary>输入文件夹 X → 输出目录 ``X\X[zip]``（结果留在源文件夹内部，源文件夹本身不乱）。
        /// 输入是文件时退回 ``父目录\压缩输出``。CLI 与 GUI 共用，保证两边默认值一致。</summary>
        public static string DefaultOut(string inputPath)
        {
            if (Directory.Exists(inputPath))
            {
                string name = Path.GetFileName(inputPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (name.Length == 0) name = "cards";       // 输入是 D:\ 这种根
                return Path.Combine(inputPath, name + "[zip]");
            }
            string parent = Path.GetDirectoryName(inputPath);
            return Path.Combine(parent ?? ".", "compressed");   // v1.0：默认输出目录改成英文
        }

        /// <summary>统计出现了多少个不同的键（组·部位）。</summary>
        static int CountKeys(Dictionary<object, List<int>> d)
        {
            var s = new HashSet<int>();
            foreach (var kv in d) foreach (var k in kv.Value) s.Add(k);
            return s.Count;
        }

        /// <summary>汇总块：失败/跳过清单交给 CLI 与 GUI 共用，保证两边日志措辞一致。
        /// failed / skipped / partial 里的每一条都是「文件名 —— 原因」或「文件名: 贴图原因」。</summary>
        public static void PrintSummary(Action<string> log, int nOk, int nSkip, int nFail,
                                        long bytesBefore, long bytesAfter,
                                        List<string> skipped, List<string> failed, List<string> partial)
        {
            if (log == null) log = delegate (string s) { };
            log("");
            log("================ 汇总 ================");
            log(string.Format("成功 {0} 张，跳过 {1} 张，失败 {2} 张", nOk, nSkip, nFail));
            if (nOk > 0)
                log(string.Format("成功部分的体积：{0} -> {1} 字节（{2:0.0}%）",
                    bytesBefore, bytesAfter, 100.0 * bytesAfter / Math.Max(1, bytesBefore)));
            if (failed != null && failed.Count > 0)
            {
                log(string.Format("失败清单（{0} 张）：", failed.Count));
                foreach (var s in failed) log("  [X] " + s);
            }
            if (skipped != null && skipped.Count > 0)
            {
                log(string.Format("跳过清单（{0} 张，卡里本来就没有可压的贴图，不算失败）：", skipped.Count));
                foreach (var s in skipped) log("  [跳过] " + s);
            }
            if (partial != null && partial.Count > 0)
            {
                log(string.Format("贴图级跳过（{0} 处：这些贴图原样保留，所属卡片本身压缩成功）：", partial.Count));
                foreach (var s in partial) log("  [跳过] " + s);
            }
            if ((failed == null || failed.Count == 0) && (skipped == null || skipped.Count == 0)
                && (partial == null || partial.Count == 0))
                log("没有失败，也没有跳过。");
            log("=====================================");
        }

        /// <summary>Structural check of a written card (mirrors the Python quick_verify).</summary>
        public static bool QuickVerify(string path, out string msg)
        {
            msg = "";
            try { return VerifyTextures(ReadAll(path), out msg); }
            catch (Exception ex) { msg = ex.Message; return false; }
        }

        internal static bool VerifyTextures(byte[] b, out string msg) =>
            VerifyTextures(CardDocument.Open(b).DictionaryMap, null, null, out msg);

        internal static bool VerifyTextures(MMap dic, TexJob[] jobs, Func<bool> cancel, out string msg)
        {
            if (dic == null) { msg = "无贴图字典"; return false; }
            int n = 0, nHdr = 0, nOther = 0;
            for (int i = 0; i < dic.Keys.Count; i++)
            {
                if (cancel?.Invoke() == true) throw new OperationCanceledException();
                byte[] replacement = jobs?[i].Out;
                var v = replacement == null ? (BinRef)dic.Vals[i] : new BinRef { B = replacement, Len = replacement.Length };
                var fmt = Sniff(v);
                if (fmt == TexFmt.Png || fmt == TexFmt.Jpeg)
                {
                    try
                    {
                        using var stream = new MemoryStream(v.B, v.Off, v.Len, false);
                        using var im = Image.FromStream(stream, false, false);
                        int width = im.Width;
                        if (jobs?[i].St.Choice == "custom-keep")
                            jobs[i].St.Before = jobs[i].St.After = $"{width}x{im.Height}";
                    }
                    catch (Exception ex) { msg = "TexID " + dic.Keys[i] + " 无法解码: " + ex.Message; return false; }
                }
                else if (fmt == TexFmt.Hdr)
                {
                    // HDR 走自己的解码器整张解一遍，能解通才算这一步通过
                    try
                    {
                        var im = Hdr.Decode(v.Bytes());
                        if (im.W <= 0 || im.H <= 0) { msg = "TexID " + dic.Keys[i] + " HDR 尺寸异常"; return false; }
                        if (jobs?[i].St.Choice == "custom-keep")
                            jobs[i].St.Before = jobs[i].St.After = $"{im.W}x{im.H}";
                    }
                    catch (Exception ex) { msg = "TexID " + dic.Keys[i] + " HDR 解码失败: " + ex.Message; return false; }
                    nHdr++;
                }
                else nOther++;                       // EXR/其它：不认识的格式只做存在性检查，不动它
                n++;
            }
            msg = (n - nOther) + " 张贴图可解码";
            if (nHdr > 0) msg += "（HDR " + nHdr + " 张按 RGBE 整张解码校验）";
            if (nOther > 0) msg += "；另有 " + nOther + " 张为不认识的格式（未改动）";
            return true;
        }
    }
}

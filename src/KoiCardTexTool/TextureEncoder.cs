using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace KoiCardTexTool
{
    public static partial class TexTool
    {
        // No UI state, file I/O or worker management. Input decisions are independent per texture.
        internal sealed class TextureEncoder(ProcessingOptions options, string mode, int maxSize, int maskSize,
            int quality, int rowWorkers, Dictionary<object, List<int>> texSlots,
            Dictionary<object, List<string>> texShaders, RetrySources sources, PreviewCache cache = null)
        {
            internal TexJob Encode(TextureDecision decision, Func<bool> Cancelled, TexJob prior = null)
            {
                var (j, v, fmt, pl, rule, keep) = decision;
                if (keep) return j;
                var custom = options.OverrideFor(j.Key);
                if (custom.Format == "keep")
                {
                    j.St.Choice = "custom-keep";
                    j.St.Fmt = "keep";
                    j.St.Mode = j.St.Cls + "/原样";
                    j.St.OutBytes = v.Len;
                    return j;
                }
                bool forcePng = custom.Format == "png";
                var sizing = options.SizingFor(custom);
                var key = j.Key;
                var st = j.St;
                var cls = st.Cls;
                Action<string> lg = line => { if (line != null) j.Lines.Add(line); };
                if (Cancelled()) return null;
                if (prior == null && options.Adaptive != AdaptiveMode.Compact &&
                    cache?.TryReuse(v.Off, options.Adaptive, j) == true) return j;
                if (fmt != TexFmt.Png && fmt != TexFmt.Jpeg && fmt != TexFmt.Hdr)
                {
                    st.Choice = "unsupported"; st.OutBytes = v.Len; st.Fmt = "orig"; st.Mode = FmtName(fmt) + " 原样";
                    lg(string.Format("  [跳过] TexID {0}: {1} 格式本工具不解码，原样保留（{2} 字节）",
                        key, FmtName(fmt), v.Len));
                    j.Skipped.Add(string.Format("TexID {0} ({1}): 本工具不认识这种格式，原样保留", key, FmtName(fmt)));
                    return j;
                }
                // Null means keep the original range. Only the HDR and JPEG optimizers need an owned array.
                byte[] outp;
                // v2.33：这一张到底放大了没有。至少要活到下面那条"结果不比原图小就退回原字节"
                // 的判断处（那个作用域比 up 的声明处浅），所以在外层声明。
                bool upApplied = false;
                if (fmt == TexFmt.Hdr)
                {
                    // HDR 不是 Raster 图，走不了 GDI+：只能线性空间缩放后按 RGBE 重新编码
                    // （格式保持 HDR，加载路径与原图完全一致，不会变成 JPEG/PNG）。
                    st.Mode = "HDR";
                    outp = ReduceHdr(v.Bytes(), rule, mode, maxSize, maskSize, lg, ref st, options.Adaptive, sizing);
                    if (outp == null) { st.Fmt = "orig"; st.Mode = "HDR 原样"; j.Skipped.Add(string.Format("TexID {0} (HDR): 没有缩小（已在下限内或编码后更大），原样保留", key)); }
                    else st.Fmt = "HDR";
                }
                else
                {
                    try
                    {
                        int w = 0, h = 0;
                        bool flatAlpha = true, gray = false;
                        string origMode = "";
                        bool useJpg, autoMode;
                        int cap;

                        var swDec = Stopwatch.StartNew();
                        using (var owner = new RetrySources.Owner((prior == null ? null : sources.Take(v.Off)) ?? Load(v)))
                        {
                            var src0 = owner.Image;
                            w = src0.Width; h = src0.Height;
                            origMode = Desc(src0.PixelFormat);
                            using (var converted = src0.PixelFormat == PixelFormat.Format32bppArgb ? null : ToArgb(src0))
                            {
                                var argb = converted ?? src0;
                                bool alphaFlat05, alphaCircleOnly;
                                if (prior == null)
                                    Analyze(argb, out flatAlpha, out gray, out alphaFlat05, out alphaCircleOnly);
                                else
                                {
                                    var sample = prior.Sample;
                                    (flatAlpha, gray, alphaFlat05, alphaCircleOnly) =
                                        (sample.Flat, sample.Gray, sample.Half, sample.Circle);
                                }
                                if (Cancelled()) return null;
                                swDec.Stop();
                                j.TDecode += swDec.Elapsed.TotalMilliseconds;
                                // ---- 内建 alpha 判据（v2.19）----
                                // 工具**自己**决定格式时（auto）必须保证不丢有用的 alpha，判据只有两条：
                                //   ① alpha 逐像素全为 255（JPEG 无 alpha 通道，没什么可丢）
                                //   ② matcap 且"圆内几乎没有非不透明像素"（圆边掩罩，见 options.MatcapCircleJpeg 注释）
                                // 非 255 的 alpha 只要落在会被采样到的区域，就可能是真的不透明度 ——
                                // 实测教训：maintex 的 alpha 恒等于 230 时，那是**大片半透明布料**。
                                bool alphaOk = flatAlpha || (options.MatcapCircleJpeg && cls == "matcap" && alphaCircleOnly);
                                if (rule != null)
                                {
                                    string pref = string.IsNullOrEmpty(rule.Format) ? "auto" : rule.Format;
                                    cap = rule.Size > 0 ? rule.Size : Math.Max(w, h);
                                    // 显式选了 JPEG 就**真的**是 JPEG：不受上面那条内建判据约束。
                                    // （以前这里挂着一个「保护 alpha」开关，勾着的时候「全部 JPEG」其实不全 JPEG，
                                    //   名不副实；v2.19 起把开关删掉，显式选择 = 显式承担后果。）
                                    useJpg = pref == "jpeg" ? true
                                           : (pref == "png" ? false : (alphaOk && !Risky(pl)));
                                    autoMode = pref == "auto";
                                }
                                else
                                {
                                    useJpg = mode == "jpg" ? true : (mode == "auto" ? (alphaOk && !Risky(pl)) : false);
                                    autoMode = mode == "auto";
                                    cap = useJpg ? maxSize : maskSize;
                                }

                                // ---- 【测试开关】按类型强制转 JPEG（例如 forcejpg=matcap）----
                                // 依据是**游戏内实测**：matcap 转 JPEG 观感基本无影响。
                                // 注意 JPEG 没有 alpha → 会丢 alpha；这里统计"被强制转但 alpha 非平坦"的张数，
                                // 让风险面可见（上一轮凭空多出反光就是丢了在用着的 alpha）。
                                if (!forcePng && options.ForceJpgClasses.Count > 0 && options.ForceJpgClasses.Contains(cls)
                                    && (options.ForceJpgAlphaLevel == 0
                                        || (options.ForceJpgAlphaLevel == 1 && flatAlpha)
                                        || (options.ForceJpgAlphaLevel == 2 && (flatAlpha || alphaCircleOnly))))
                                {
                                    if (!useJpg)
                                    {
                                        useJpg = true; autoMode = false;
                                        j.NShaderJpeg++;
                                        if (!flatAlpha) j.NForcedAlphaLost++;
                                        if (j.NShaderJpeg <= 12)
                                            lg(string.Format("  [强制JPEG] TexID {0}（{1}，{2}）alpha{3}",
                                                key, cls, w + "x" + h, flatAlpha ? "平坦"
                                                    : (alphaCircleOnly ? "非平坦但只在圆外（安全）" : "**非平坦→会丢**")));
                                        if (cap <= 0) cap = maxSize;
                                    }
                                }

                                // ---- 【测试开关】非 alpha 着色器的贴图强制转 JPEG ----
                                // 两道闸门都要过：① 材质用的 shader 名都不含 "alpha"
                                //                ② **alpha 全为 255**（JPEG 没有 alpha 通道，先确认没东西可丢）
                                // 只靠 ① 会踩坑：KKUTS/Goo 名字里没 alpha 却用 alpha；连 main_opaque 也用
                                // （AlphaTest 队列 + _Cutoff）。实测丢 alpha 会让材质凭空多出满值反光。
                                if (!forcePng && options.NonalphaJpeg && flatAlpha && AllShadersNonAlpha(texShaders, key))
                                {
                                    if (!useJpg)
                                    {
                                        useJpg = true; autoMode = false;
                                        j.NShaderJpeg++;
                                        if (j.NShaderJpeg <= 12)
                                        {
                                            List<string> sn = null; texShaders.TryGetValue(key, out sn);
                                            lg(string.Format("  [非alpha转JPEG] TexID {0}（{1}，{2}）shader={3}",
                                                key, cls, w + "x" + h, sn == null ? "?" : string.Join("/", sn.ToArray())));
                                        }
                                        if (cap <= 0) cap = maxSize;
                                    }
                                }

                                // ---- 独占贴图保护：只被一个部位引用的贴图，放宽上限 ----
                                // 依据：这类贴图体积占比小（实测全卡 8.4%），却承载该部位 100% 的自身细节；
                                // 按字节加权的质量评估和统一上限都会低估它。放宽后仍受"不放大"约束。
                                if (forcePng) useJpg = autoMode = false;
                                int ruleCap = cap, exclusive = 0;
                                int sourceEdge = Math.Max(w, h);

                                cap = sizing.Initial(options.Adaptive, sourceEdge, ruleCap);
                                if (options.ProtectOwn)
                                {
                                    List<int> ownSlots = null;
                                    if (texSlots != null) texSlots.TryGetValue(key, out ownSlots);
                                    if (ownSlots != null && ownSlots.Count == 1)
                                    {
                                        int pc = options.ProtectOwnMax > 0 ? options.ProtectOwnMax : Math.Max(w, h);
                                        pc = sizing.Clamp(pc);
                                        exclusive = pc;
                                        if (pc > cap)
                                        {
                                            cap = pc;
                                            j.NOwnProtected++;
                                            if (j.NOwnProtected <= 12)
                                                lg(string.Format("  [独占保护] TexID {0}（{1}）只属于「{2}」→ 最大边放宽到 {3}",
                                                    key, cls, KName(ownSlots[0]), pc));
                                        }
                                    }
                                }

                                // ---- 按贴图/按部位覆盖：锐化强度、锐化方式、灰度 2 通道 ----
                                // rule 可能是类型表规则、部位合并规则或单张贴图规则，这三项要么"跟随全局"(-1/空)
                                // 要么是个明确值。算成**局部变量**往下传 —— 贴图是并行处理的，
                                // 绝不能为了让某张贴图用别的强度去改 Resample 的静态字段（会串味）。
                                int shPct = (rule != null && rule.SharpenPct >= 0) ? rule.SharpenPct : options.SharpenPct;
                                string shMode = (rule != null && !string.IsNullOrEmpty(rule.SharpenMode))
                                                ? rule.SharpenMode : options.SharpMode;
                                double shK = options.Sharpen * shPct / 100.0;
                                double shKEdge = Math.Max(options.SharpenEdgeMax, options.Sharpen) * shPct / 100.0;
                                bool grayA = (rule != null && rule.GrayA >= 0) ? rule.GrayA == 1 : options.UseGrayAlpha;
                                // ---- v2.33：放大（目标尺寸大于源尺寸）----
                                // 规则链选出来的 rule（单张贴图 > 按部位 > 类型表）里 Up 明确就听它的，
                                // 否则跟随全局 options.UpGlobal。默认全局是 0（不放大），所以不开这个功能时
                                // 下面的运算结果与 2.32 完全一致。
                                int up = (rule != null && rule.Up >= 0) ? rule.Up : options.UpGlobal;
                                bool upBlockedData = false, upBlockedCap = false;
                                if (up > 1)
                                {
                                    if (Resample.IsDataClass(cls))
                                    {
                                        // 法线/掩罩/高度不放大的理由不是"不好看"，而是**没意义还很贵**：
                                        // 它们的采样方式决定了更大尺寸不会带来新信息，而插值会改动语义
                                        // （法线要保单位长度与方向、掩罩是权重）。白白 3 倍体积。
                                        up = 0; upBlockedData = true;
                                    }
                                    else if (cap <= 0)
                                    {
                                        // 「最大边 = 不缩放」是明确表态：那就连放大也不做。
                                        up = 0; upBlockedCap = true;
                                    }
                                    else
                                    {
                                        int ceiling = cap < options.UpCeiling ? cap : options.UpCeiling;
                                        int longEdge = Math.Max(w, h);
                                        while (up > 1 && (longEdge * up) > ceiling) up = (up >= 4) ? 2 : 0;
                                        if (up <= 1) { up = 0; upBlockedCap = true; }
                                    }
                                }
                                // Predict later passes with their own starting sizes while this image is decoded.
                                int Target(AdaptiveMode profile, out string protection) =>
                                    sizing.Target(profile, argb, cls, ruleCap, exclusive, flatAlpha,
                                        fmt == TexFmt.Png ? v.Len : 0, out protection);
                                if (cache != null && options.Adaptive == AdaptiveMode.Compact)
                                {
                                    void Project(AdaptiveMode profile)
                                    {
                                        int target = up > 1 ? cap : Target(profile, out _);
                                        if (up <= 1 && sizing.Trial(profile, cls, target, sourceEdge) > target) return;
                                        double scale = up > 1 ? up : target > 0 && target < sourceEdge ? (double)target / sourceEdge : 1;
                                        cache.RememberTarget(v.Off, profile, new PreviewCache.Key(v.Off, v.Len,
                                            Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)),
                                            !useJpg && fmt == TexFmt.Png && scale == 1));
                                    }
                                    Project(AdaptiveMode.Balanced);
                                    Project(AdaptiveMode.Quality);
                                }
                                if (up <= 1)
                                {
                                    string reason = prior?.St.Protection;
                                    int next = prior?.Sample.Edge ?? Target(options.Adaptive, out reason);
                                    st.Protection = reason;
                                    if (reason != null) lg($"  [fine-line] TexID {key} {reason} floor={next}");
                                    if (next != cap)
                                        lg($"  [adaptive] TexID {key} ({cls}) {cap} -> {next}");
                                    cap = next;
                                }
                                double sc = (up > 1)
                                            ? up
                                            : ((cap > 0 && Math.Max(w, h) > cap) ? (double)cap / Math.Max(w, h) : 1.0);
                                int tw = Math.Max(1, (int)Math.Round(w * sc));
                                int th = Math.Max(1, (int)Math.Round(h * sc));
                                // 诊断（KOITEX_UPDEBUG=1）：把放大的决策输入与结果逐张打出来。
                                // 排查"日志说放大了、产物却没变"这类问题时，没有这条只能靠猜。
                                if (Environment.GetEnvironmentVariable("KOITEX_UPDEBUG") == "1")
                                    lg(string.Format("  [UPDBG] TexID {0} cls={1} 源={2}x{3} cap={4} up={5} sc={6:0.###} "
                                        + "目标={7}x{8} useJpg={9} fmt={10} grayA={11}",
                                        key, cls, w, h, cap, up, sc, tw, th, useJpg, fmt, grayA));
                                if (up > 1)
                                {
                                    upApplied = true;
                                    j.NUp++;
                                    j.UpPixelsBefore += (long)w * h;
                                    j.UpPixelsAfter += (long)tw * th;
                                    if (j.NUp <= 20) j.UpIds.Add(key.ToString());
                                }
                                else if (upBlockedData) j.NUpBlockedData++;
                                else if (upBlockedCap) j.NUpBlockedCap++;
                                // ---- 纯无损快路径：分辨率不变 + 结果是 PNG 时**完全绕开 GDI+** ----
                                // 为什么必须绕：GDI+ 内部用预乘 alpha，解码→绘制→编码这一圈会让
                                //   · alpha=0 的像素 RGB 被清成 0（实测 198→0）
                                //   · 半透明像素的 RGB 产生 ±1~4 的舍入
                                // 也就是"保持原分辨率 + 重编码"其实**不是无损**。而 PngEnc 自己解 IDAT、
                                // 自己做自适应滤波与 zlib-ng、自己降通道（严格校验 R==G==B），全程不碰 GDI+，
                                // 实测像素逐位不变，还能省 44~49%。所以这里直接对**原字节**做。
                                // v2.33：这里必须是 sc == 1.0（**正好不变**），不能写 sc >= 1.0 ——
                                // 放大时 sc > 1，走这条快路径会把放大请求整个吞掉（尺寸根本不改）。
                                PreviewCache.Key CacheKey(int width, int height, bool original = false)
                                    => new(v.Off, v.Len, width, height, original);
                                if (!useJpg && fmt == TexFmt.Png && sc == 1.0)
                                {
                                    if (cache?.TryUse(CacheKey(w, h, true), j) == true) return j;
                                    st.Before = st.After = w + "x" + h;
                                    string lkind;
                                    var swRe = Stopwatch.StartNew();
                                    byte[] lossless = PngEnc.Recompress(v.B.AsSpan(v.Off, v.Len), grayA, out lkind, rowWorkers, j.Metrics);
                                    j.TReopt += swRe.Elapsed.TotalMilliseconds;
                                    if (lossless != null && lossless.Length < v.Len)
                                    {
                                        j.PngPacked++;
                                        j.PngSaved += v.Len - lossless.Length;
                                        j.NKeepOpt++;
                                        j.KeepOptSaved += v.Len - lossless.Length;
                                        if (!string.IsNullOrEmpty(lkind))
                                        {
                                            j.NGrayAlpha++;
                                            j.GrayAlphaSaved += v.Len - lossless.Length;
                                            j.GrayAlphaIds.Add(key.ToString());
                                        }
                                        outp = lossless; st.Fmt = "PNG*";
                                        st.Mode = origMode + (flatAlpha ? "" : " 有alpha") + "（无损优化）";
                                    }
                                    else
                                    {
                                        outp = null; st.Fmt = "orig"; j.NSame++;
                                        st.Mode = origMode + "（无损优化后没更小，原样）";
                                    }
                                    j.St.OutBytes = outp?.Length ?? v.Len;
                                    j.Out = outp;
                                    cache?.Store(CacheKey(w, h, true), j);
                                    return j;
                                }
                                bool detail = options.DetailMode && (options.ColorMode || Resample.IsDataClass(cls));
                                bool premul = options.Premul && !Resample.IsDataClass(cls);
                                bool den = !Resample.IsDataClass(cls);      // 降噪只对彩色贴图（数据贴图的"噪声"是内容）
                                // alpha 也锐化：只对数据类贴图，且**alpha 必须是真的数据**。
                                // 实测多数法线的 alpha 是作者工具写的占位常数 127（p5=p95=127），
                                // 锐化它只会放大离群点 —— 体积 +0.37% 而画质无收益，所以那种跳过。
                                bool alphaSharp = options.SharpAlphaData && Resample.IsDataClass(cls) && !alphaFlat05;
                                // Both sizes share the decoded source and the first resize.
                                TexJob Finish(Bitmap small, TexJob j, bool candidate = false)
                                {
                                    // Only skip the intermediate PNG when adaptive filtering clearly
                                    // won at the previous resolution. Some textures favour the GDI+ filter.
                                    bool direct = candidate && (prior ?? j.Baseline)?.St.PreferPacked == true &&
                                        (small.Width < w || small.Height < h) && !useJpg && !gray &&
                                        small.PixelFormat is PixelFormat.Format24bppRgb or PixelFormat.Format32bppArgb;
                                    var encodedKey = CacheKey(small.Width, small.Height) with { Direct = direct };
                                    if (cache?.TryUse(encodedKey, j) == true) return j;
                                    var st = j.St;
                                    var targetSize = small.Width + "x" + small.Height;
                                    st.Before = w + "x" + h;
                                    byte[] pngNew = null, jpgNew = null;
                                    // An explicit JPEG request never compares against a PNG candidate.
                                    if (!useJpg || autoMode)
                                    {
                                        var swP = Stopwatch.StartNew();
                                        if (direct)
                                        {
                                            pngNew = PngEnc.PackCandidate(small, rowWorkers, j.Metrics);
                                            System.Threading.Interlocked.Increment(ref sources.DirectPngTrials);
                                        }
                                        else pngNew = EncodePng(small);
                                        j.TPng += swP.Elapsed.TotalMilliseconds;
                                    }
                                    var swJ = Stopwatch.StartNew();
                                    if (useJpg)
                                    {
                                        using (var rgb = (small.PixelFormat == PixelFormat.Format24bppRgb || small.PixelFormat == PixelFormat.Format32bppArgb)
                                                         ? small : To24(small))
                                            jpgNew = EncodeJpeg(rgb, quality);
                                    }
                                    j.TJpg += swJ.Elapsed.TotalMilliseconds;
                                    if (Cancelled()) return null;
                                    bool grayAKeep = (rule != null && rule.GrayA >= 0) ? rule.GrayA == 1 : options.UseGrayAlpha;
                                    string fmtName = "PNG";
                                    byte[] use = pngNew;
                                    if (useJpg)
                                    {
                                        if (autoMode && jpgNew.Length >= pngNew.Length) { use = pngNew; fmtName = "PNG"; }
                                        else { use = jpgNew; fmtName = "JPEG"; }
                                    }
                                    // v2.33：**放大过的贴图不走这条兜底**。
                                    // 这条规则的本意是"压缩不该让贴图比原来还大"，对缩小/重编码是正确的；
                                    // 但放大后必然比原图大 —— 照这条退回原字节，等于把放大结果原地丢掉，
                                    // 而且日志里还写着目标尺寸（st.After 是 tw x th），看起来像"放大了"。
                                    // 实测就是这样骗过去的：日志报 2048x2048，产物里其实是原始 1024x1024。
                                    // A manual cap outranks the usual "keep smaller original" fallback.
                                    if (!upApplied && !sizing.Exceeds(sourceEdge) && (!forcePng || fmt == TexFmt.Png) && use.Length >= v.Len) { use = null; fmtName = "orig"; j.NSame++; }
                                    // 无损再优化 JPEG：最优哈夫曼（像素逐位不变）。同样只在"本来就用我们
                                    // 重编码出来的 JPEG"时替换 —— 不改变哪些贴图走 JPEG。
                                    if (use != null && ReferenceEquals(use, jpgNew) && options.OptimizeJpeg)
                                    {
                                        var swR2 = Stopwatch.StartNew();
                                        byte[] optJ = JpegOpt.Optimize(use, j.Metrics);
                                        j.TReopt += swR2.Elapsed.TotalMilliseconds;
                                        if (optJ != null && optJ.Length < use.Length) use = optJ;
                                    }
                                    // 无损再压缩 PNG：解 GDI+ 产物的扫描线 → 自适应滤波 + zlib-ng。
                                    if (!direct && use != null && ReferenceEquals(use, pngNew))
                                    {
                                        string gtag;
                                        var swR3 = Stopwatch.StartNew();
                                        byte[] altPng = PngEnc.Recompress(pngNew, grayAKeep, out gtag, rowWorkers, j.Metrics);
                                        j.TReopt += swR3.Elapsed.TotalMilliseconds;
                                        if (altPng != null && altPng.Length < use.Length)
                                        {
                                            j.PngPacked++;
                                            j.PngSaved += use.Length - altPng.Length;
                                            st.PreferPacked = altPng.Length < .98 * use.Length;
                                            if (gtag.Length > 0) { j.NGrayAlpha++; j.GrayAlphaSaved += use.Length - altPng.Length; j.GrayAlphaIds.Add(key.ToString()); }
                                            use = altPng;
                                        }
                                    }
                                    // ---- 关键补漏：**原图本身就比我们重编码更小**的那些贴图，
                                    // 以前是逐字节沿用（fmtName="orig"），于是无损重压缩/无损 JPEG 优化**从没跑过**。
                                    // 实测这些原图里能再省 6%~48%（个别反而更大 → 所以仍然"只在更小时替换"）。
                                    // 两条路都是**像素逐位不变**，所以这一步不引入任何精度损失。
                                    if (use == null)
                                    {
                                        byte[] opt = null; string kind = null;
                                        var swR4 = Stopwatch.StartNew();
                                        if (fmt == TexFmt.Png) opt = PngEnc.Recompress(v.B.AsSpan(v.Off, v.Len), grayAKeep, out kind, rowWorkers, j.Metrics);
                                        else if (fmt == TexFmt.Jpeg && options.OptimizeJpeg) opt = JpegOpt.Optimize(v.Bytes(), j.Metrics);
                                        j.TReopt += swR4.Elapsed.TotalMilliseconds;
                                        if (opt != null && opt.Length < v.Len)
                                        {
                                            j.NKeepOpt++;
                                            j.KeepOptSaved += v.Len - opt.Length;
                                            if (fmt == TexFmt.Png)
                                            {
                                                j.PngPacked++;
                                                j.PngSaved += v.Len - opt.Length;
                                                if (kind != null && kind.Length > 0) { j.NGrayAlpha++; j.GrayAlphaSaved += v.Len - opt.Length; j.GrayAlphaIds.Add(key.ToString()); }
                                            }
                                            use = opt;
                                            fmtName = fmt == TexFmt.Png ? "PNG*" : "JPEG*";
                                            j.NSame--;                       // 不再是"原样"，字节变了（但像素没变）
                                        }
                                    }
                                    j.Out = use; j.St.OutBytes = use?.Length ?? v.Len; st.Fmt = fmtName;
                                    st.Mode = origMode + (flatAlpha ? "" : " 有alpha");
                                    // 日志的「结果尺寸」必须报**实际写出去**的尺寸：退回原字节时（包括下面那条
                                    // "结果不比原图小就退回"的兜底）装进卡里的就是源尺寸。
                                    // 不修的话日志会写着目标尺寸（例如 2048x2048），产物里却是 1024x1024 —— 会被骗很久。
                                    st.After = use == null || fmtName.EndsWith("*", StringComparison.Ordinal) ? st.Before : targetSize;
                                    cache?.Store(encodedKey, j);
                                    return j;
                                }

                                Bitmap Scale(int width, int height)
                                {
                                    var timer = Stopwatch.StartNew();
                                    try
                                    {
                                        return Resize(argb, width, height, gray, flatAlpha, detail, premul, den, alphaSharp,
                                            shK, shKEdge, shMode, options, j.Metrics);
                                    }
                                    finally { j.TResize += timer.Elapsed.TotalMilliseconds; }
                                }

                                int trialEdge = sizing.Trial(options.Adaptive, cls, cap, sourceEdge);
                                bool retry = prior != null;
                                // A balanced trial still needs its own error measurement, even on a cache hit.
                                if (!retry && !(sc < 1 && trialEdge > cap) &&
                                    cache?.TryUse(CacheKey(tw, th), j) == true) return j;
                                using var initial = retry ? null : Scale(tw, th);
                                if (Cancelled()) return null;
                                if (retry) trialEdge = prior.RetryEdge;
                                if (sc < 1 && trialEdge > cap)
                                {
                                    double before = prior?.InitialError ?? AdaptiveResolution.ColourError(argb, initial);
                                    if (before >= 2 && !Cancelled())
                                    {
                                        int edge = Math.Max(w, h);
                                        using var trial = Scale(Math.Max(1, (int)Math.Round((double)w * trialEdge / edge)),
                                                                Math.Max(1, (int)Math.Round((double)h * trialEdge / edge)));
                                        double after = AdaptiveResolution.ColourError(argb, trial);
                                        if (AdaptiveResolution.Improves(before, after))
                                        {
                                            j.InitialError = before;
                                            if (retry) before = prior.EncodedBaseline;
                                            else
                                            {
                                                var baseline = j.BeforeTrial();
                                                if (Finish(initial, baseline) == null) return null;
                                                // Original or losslessly optimized source already wins on error.
                                                if (TextureBudget.SourcePixels(baseline))
                                                {
                                                    TextureBudget.CountWork(baseline, j);
                                                    baseline.St.EncodedMae = 0;
                                                    baseline.St.Choice = "source";
                                                    baseline.Lines.Add($"  [adaptive] TexID {key} choice=source saved={v.Len - baseline.St.OutBytes}");
                                                    return baseline;
                                                }
                                                j.Baseline = baseline;
                                                before = AdaptiveResolution.EncodedError(argb, baseline);
                                                baseline.St.EncodedMae = before;
                                                baseline.St.Choice = "base";
                                            }
                                            if (Cancelled()) return null;
                                            var result = Finish(trial, j, true);
                                            if (result == null || Cancelled()) return null;
                                            after = AdaptiveResolution.EncodedError(argb, result);
                                            result.St.EncodedMae = after;
                                            if (!AdaptiveResolution.Improves(before, after))
                                            {
                                                if (retry) return j;
                                                TextureBudget.CountWork(j.Baseline, j);
                                                j.Baseline.St.Choice = "error";
                                                j.Baseline.Lines.Add($"  [encoded-mae] TexID {key} rejected {before:F3} -> {after:F3}");
                                                return j.Baseline;
                                            }
                                            if (!retry && j.St.OutBytes > j.Baseline.St.OutBytes) sources.Offer(v.Off, owner);
                                            lg($"  [encoded-mae] TexID {key} ({cls}) {cap} -> {trialEdge} MAE {before:F3} -> {after:F3}");
                                            j.Sample = new TextureBudget.Sample(cap, trialEdge, flatAlpha, gray, alphaFlat05, alphaCircleOnly);
                                            j.EncodedBaseline = before;
                                            j.ErrorGain = before - after;
                                            return result;
                                        }
                                    }
                                }
                                // A rejected retry contributes no output. The original baseline is already encoded.
                                if (Cancelled()) return null;
                                return retry ? j : Finish(initial, j);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        // 一张贴图解码失败不能废掉整张卡：原样保留这一张，其余照常压。
                        if (j.Baseline != null) return j.Baseline;
                        if (forcePng && fmt != TexFmt.Png)
                            throw new InvalidDataException($"TexID {key} 无法转换为 PNG。", ex);
                        if (sizing.Limit > 0)
                            throw new InvalidDataException($"TexID {key} 无法确认长边上限，已停止处理此卡。", ex);
                        j.St.Choice = "failed";
                        j.ErrorGain = 0; outp = null; st.Fmt = "orig"; st.Mode = FmtName(fmt) + " 解码失败，原样";
                        lg(string.Format("  [跳过] TexID {0} ({1}, {2} 字节): {3} —— 这一张原样保留，其余继续",
                            key, FmtName(fmt), v.Len, ex.Message));
                        j.Skipped.Add(string.Format("TexID {0} ({1}, {2} 字节): 解码失败 —— {3}", key, FmtName(fmt), v.Len, ex.Message));
                    }
                }

                j.St.OutBytes = outp?.Length ?? v.Len;
                j.Out = outp;
                return j;
            }

        }
    }
}

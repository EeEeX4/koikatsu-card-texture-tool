using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.IO;

namespace KoiCardTexTool
{
    // Public entry points and legacy defaults. Snapshot settings at the boundary.
    // See RepackPipeline for a single pass and PreviewCache for the three-pass estimate.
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
        public static readonly bool ProtectOwn = true;
        public static readonly int ProtectOwnMax = 4096;

        /// <summary>【测试用】按**贴图类型**强制转 JPEG 的类型集合（命令行 `forcejpg=matcap` 或 `forcejpg=matcap,reflection`）。
        ///
        /// 和上面那条 `NonalphaJpeg`（已被证伪的 shader 名规则）不同，这里用的是**类型**，
        /// 而且是从用户的游戏内实测出发的：matcap 转 JPEG 观感基本无影响（已实测）。
        ///
        /// ⚠ 依然要注意：**JPEG 没有 alpha 通道**。强制转 JPEG 会把 alpha 丢掉 ——
        /// 这正是上一轮 black Lunalice 凭空多出反光的原因（那条规则误伤了 5 张带真 alpha 的贴图）。
        /// 所以这里会额外统计"被强制转、但 alpha 非平坦"的张数（NForcedAlphaLost），
        /// 供判断风险面。</summary>
        public static readonly FrozenSet<string> ForceJpgClasses = FrozenSet<string>.Empty;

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
        public static readonly bool MatcapCircleJpeg = true;

        /// <summary>【仅测试】给"按类型强制转 JPEG"（`forcejpg=`）加的 alpha 闸门：
        /// 0=不加（只统计风险）、1=只转 alpha 恒为 255 的、2=matcap 圆掩罩安全规则。命令行 `forcejpgsafe=0|1|2`。
        ///
        /// 存在的意义是**分离收益来源**：`auto` 本来就是「alpha 平坦 → JPEG」，
        /// 所以 alpha 平坦的 matcap 在基线里**早就是 JPEG 了**，强制开关对它们毫无作用。
        /// 实测：加闸门 1 之后收益**归零**（1,770,042 → 0）→
        /// 「matcap 转 JPEG 省的这点空间，全部是丢掉在用 alpha 换来的」（那个 0.49% 的版本已废弃）。
        /// 闸门 2（圆掩罩）才是留下 0.42% 的那条，已提升为内建判据（见 MatcapCircleJpeg）。</summary>
        public static readonly int ForceJpgAlphaLevel = 0;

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
        public static readonly bool NonalphaJpeg = false;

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
            return Repack(new ProcessingOptions(), src, dst, plan, maxSize, mode, quality, maskSize,
                only, protectAlpha, slotRules, preset, charaGroupMask, log, progress, cancel);
        }

        // Explicit per-operation settings replace writes to shared switches.
        public static RepackResult Repack(ProcessingOptions options, string src, string dst,
                                          Dictionary<string, Rule> plan, int maxSize, string mode,
                                          int quality, int maskSize, List<string> only, bool protectAlpha,
                                          Dictionary<int, Rule> slotRules, Preset preset, int charaGroupMask,
                                          Action<string> log, Action<int, int> progress, Func<bool> cancel, bool preview = false)
        {
            ArgumentNullException.ThrowIfNull(options);
            return RepackPrepared(options, src, dst, ProcessingOptions.CopyRules(plan), maxSize, mode, quality,
                maskSize, only == null ? null : new List<string>(only), protectAlpha,
                ProcessingOptions.CopyRules(slotRules), ProcessingOptions.CopyPreset(preset),
                charaGroupMask, log, progress, cancel, preview);
        }

        // The caller owns these frozen rules and settings for the full run.
        internal static RepackResult RepackPrepared(ProcessingOptions options, string src, string dst,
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
                return new RepackPipeline(options, src, dst, plan, maxSize, mode, quality, maskSize, only,
                    slotRules, preset, charaGroupMask, log, progress, cancel, preview).Run();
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
                return new RepackResult { Rc = 7, Reason = ex.Message, FileErrorCode = ex.HResult };
            }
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
    }
}

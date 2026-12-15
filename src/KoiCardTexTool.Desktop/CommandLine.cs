using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace KoiCardTexTool
{
    /// <summary>CLI output: console when a console is attached, plus an optional log=file.</summary>
    static class Cli
    {
        public static StreamWriter File;
        public static void W(string s)
        {
            try { Console.WriteLine(s); } catch { }
            if (File != null) { try { File.WriteLine(s); File.Flush(); } catch { } }
        }
    }

    static class CommandLine
    {
        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(int pid);
        const int ATTACH_PARENT_PROCESS = -1;
        internal static int Run(string[] args)
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            HookConsole();
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            try { return RunCli(args); }
            finally
            {
                Cli.File?.Dispose();
                Cli.File = null;
            }
        }

        /// <summary>WinExe 没有自己的控制台：AttachConsole 之后 stdout 句柄可能仍是无效的，
        /// 这时 Console.WriteLine 会静默丢弃（这就是"CLI 什么都不打印"的原因）。
        /// 重新用 Console.OpenStandardOutput() 包一个 stream 就能写出来了。</summary>
        static void HookConsole()
        {
            try
            {
                var so = Console.OpenStandardOutput();
                // 句柄无效时 OpenStandardOutput 返回 Stream.Null —— 千万别拿它去 SetOut，
                // 否则后面所有 Console.WriteLine 都会被静默吞掉。
                if (so != null && so != Stream.Null)
                    Console.SetOut(new StreamWriter(so, new UTF8Encoding(false)) { AutoFlush = true });
            }
            catch { }
            try
            {
                var se = Console.OpenStandardError();
                if (se != null && se != Stream.Null)
                    Console.SetError(new StreamWriter(se, new UTF8Encoding(false)) { AutoFlush = true });
            }
            catch { }
        }
        internal static bool IsCommand(string s)
        {
            string c = (s ?? "").ToLowerInvariant();
            return c == "scan" || c == "compress" || c == "batch" || c == "info" || c == "help" || c == "-h" || c == "--help" || c == "hdrtest" || c == "parts" || c == "preset" || c == "chara" || c == "pngtest" || c == "pngre" || c == "jpegopt" || c == "blk" || c == "extract" || c == "delete" || c == "check" || c == "repair-length";
        }

        static bool IsAllDigits(string s)
        {
            if (s.Length == 0) return false;
            foreach (char c in s) if (c < '0' || c > '9') return false;
            return true;
        }

        static int CountParts(TexTool.PartsScan ps)
        {
            int n = 0;
            foreach (var p in ps.Parts) if (p.Tex.Count > 0) n++;
            return n;
        }

        /// <summary>解析 slots=0:auto:1024,1:png:512,1003:jpeg:512（部位:格式:最大边）。
        /// slot 也可以写名字里的关键词（top/bot/bra/shorts/gloves/panst/socks/shoes_inner/shoes_outer）。
        /// 只写部位名时默认 auto/1024。返回 null = 没给 slots=，走原来的类型表流程。</summary>
        static Dictionary<int, Rule> ParseSlotRules(List<string> args)
        {
            string spec = null;
            for (int i = 0; i < args.Count; i++)
                if (args[i].ToLowerInvariant().StartsWith("slots=")) spec = args[i].Substring(6);
            if (spec == null) return null;
            var d = new Dictionary<int, Rule>();
            if (spec.Trim().Length == 0 || spec.Trim().ToLowerInvariant() == "all")
            {
                for (int sn = 0; sn < Card.ClothesSlotNames.Length; sn++)
                    d[Card.SlotKey(Card.ObjClothes, sn)] = new Rule("auto", 1024);
                return d;
            }
            foreach (var part in spec.Split(','))
            {
                var p = part.Trim();
                if (p.Length == 0) continue;
                var f = p.Split(':');
                int key = SlotKeyFromToken(f[0].Trim());
                if (key < 0) continue;
                d[key] = new Rule(NormFmt(f.Length > 1 ? f[1] : null), NormSize(f.Length > 2 ? f[2] : null, 1024));
            }
            return d;
        }

        /// <summary>命令行里写的格式名归一化成内部键（自动/原样不动/PNG/JPEG 也认）。</summary>
        static string NormFmt(string s)
        {
            string t = (s ?? "").Trim().ToLowerInvariant();
            if (t.Length == 0) return "auto";
            if (t == "自动" || t == "auto") return "auto";
            if (t == "原样不动" || t == "原样" || t == "keep") return "keep";
            if (t == "png") return "png";
            if (t == "jpeg" || t == "jpg") return "jpeg";
            return t;
        }

        /// <summary>命令行里的边长：不缩放/0 → 0。</summary>
        static int NormSize(string s, int dflt)
        {
            string t = (s ?? "").Trim();
            if (t.Length == 0) return dflt;
            if (t == "不缩放" || t == "原尺寸" || t == "无") return 0;
            int n;
            return int.TryParse(t, out n) ? n : dflt;
        }

        /// <summary>groups=body / groups=0,5 / groups=all → 组掩码（位 g = 第 g 组，0=角色本体）。
        /// 0 表示不限制。用掩码而不是"展开成部位规则"，这样组内的规则仍按类型表/参数走。</summary>
        /// <summary>批处理并行度：jobs=N &gt; 环境变量 KOITEX_JOBS &gt; 默认 min(4, 核数)。
        /// 不直接按核数开，是因为并发数真正受**内存**限制（一张 200 MB 的卡峰值约 1.1 GB）。</summary>
        static int ParseJobs(List<string> args, int cardCount)
        {
            int n = 0;
            foreach (var s in args)
            {
                string low = s.ToLowerInvariant();
                if (low.StartsWith("jobs=")) { int v; if (int.TryParse(s.Substring(5), out v)) n = v; }
            }
            if (n <= 0)
            {
                string e = Environment.GetEnvironmentVariable("KOITEX_JOBS");
                int v;
                if (!string.IsNullOrEmpty(e) && int.TryParse(e, out v)) n = v;
            }
            if (n <= 0) n = Math.Min(4, Environment.ProcessorCount);
            if (n < 1) n = 1;
            if (n > 32) n = 32;
            if (n > cardCount) n = Math.Max(1, cardCount);
            return n;
        }

        /// <summary>批处理里一张卡的产出（并行算完、串行打印，保证日志顺序与旧版一致）。</summary>
        sealed class BatchRow
        {
            public string Fn;          // 文件名
            public string Dst;         // 输出全路径
            public RepackResult R;     // 处理结果（Err != null 时为 null）
            public string Err;         // 读卡/处理时的异常信息
        }

        /// <summary>把命令行里的全局开关（pnga= / own= / ownmax= / premul= / denoise= …）应用到静态设置上。
        /// 2.14 之前叫 ApplyPngMax —— 名字早就不止管 PNG 了，删「PNG 极限压缩」时一并改名。</summary>
        static void ApplyGlobalFlags(List<string> args)
        {
            // 「独占贴图保护」：plan=/preset= 文件里带了 ownProtect/ownMax 就照它走；
            // 命令里显式写了 own=/ownmax= 的以命令行为准（命令行优先）。
            bool ownSet = false, fileOwn = false, fileOwnSeen = false;
            int fileMax = 4096;
            bool caSet = false, shSet = false, pctSet = false, modeSet = false;
            bool fileCa = false, fileCaSeen = false, fileShpSeen = false, fileModeExplicit = false;
            string fileSh = "", fileMode = "";
            int filePct = 100;
            Dictionary<string, Rule> tmpPlan; int tmpQ; bool tmpP;
            foreach (var s in args)
            {
                string lo = s.ToLowerInvariant();
                if (lo == "own=0" || lo == "own=1" || lo.StartsWith("ownmax=")) { ownSet = true; continue; }
                string pj = null;
                if (lo.StartsWith("plan=")) pj = s.Substring(5);
                else if (lo.StartsWith("preset=")) pj = s.Substring(7);
                if (pj == null) continue;
                string js = PresetIo.ReadJson(pj);
                bool on; int mx;
                if (PresetIo.TryReadOwnProtect(js, out on, out mx)) { fileOwn = on; fileMax = mx; fileOwnSeen = true; }
                // 预设里的「处理开关」也一并带上（colorArea / sharpen / sharpenPct / sharpenMode），
                // 这样命令行 preset=性能 与界面上选「性能」才是同一件事（否则 colorArea 会丢）。
                // v2.32：这里的 caSeen 以前接的是 TryReadPlanEx 的返回值 —— 那个返回值的意思是
                // **"预设里有没有类型表"**，不是"有没有 colorArea 字段"。于是"有类型表但没写 colorArea"
                // 的老预设会被当成 colorArea=false 照收，把 2.32 的新默认值悄悄关掉。
                // 实测抓到过：老预设跑出来逐字节等于旧核。现在改用带 colorAreaSeen 的重载。
                bool fca = false; string fsh = null; bool fcaSeen = false;
                bool hasPlan = PresetIo.TryReadPlanEx(js, out tmpPlan, out tmpQ, out tmpP, out fca, out fsh, out fcaSeen);
                if (hasPlan) { fileCa = fca; fileSh = fsh; fileCaSeen = fcaSeen; }
                { int fpct2; string fmode2; bool fexp; if (PresetIo.TryReadSharpenEx(js, out fpct2, out fmode2, out fexp)) { filePct = fpct2; fileMode = fmode2; fileModeExplicit = fexp; fileShpSeen = true; } }
            }
            if (fileOwnSeen && !ownSet) { TexTool.ProtectOwn = fileOwn; TexTool.ProtectOwnMax = fileMax; }
            foreach (var s in args)
            {
                string lo = s.ToLowerInvariant();
                if (lo.StartsWith("colorarea=")) caSet = true;
                if (lo.StartsWith("sharpen=")) shSet = true;
                if (lo.StartsWith("sharpenpct=")) pctSet = true;
                if (lo == "sharpcas=0" || lo == "sharpcas=1") modeSet = true;
            }
            if (fileCaSeen && !caSet) Resample.ColorMode = fileCa;
            if (fileCaSeen && !shSet && !string.IsNullOrEmpty(fileSh))
            {
                if (fileSh == "edge") { Resample.Sharpen = 0.6; Resample.SharpenEdgeMax = 2.5; }
                else { double v; if (double.TryParse(fileSh, out v)) { Resample.Sharpen = v; Resample.SharpenEdgeMax = 0; } }
            }
            if (fileShpSeen && !pctSet && filePct >= 0) Resample.SharpenPct = filePct > 200 ? 200 : filePct;
            if (fileShpSeen && !modeSet && fileModeExplicit && !string.IsNullOrEmpty(fileMode))
            { Resample.SharpMode = fileMode == "cas" ? "cas" : "edge"; Resample.SharpModeExplicit = true; }

            foreach (var s in args)
            {
                string low = s.ToLowerInvariant();
                if (low == "pnga=1") PngEnc.UseGrayAlpha = true;      // 灰度/灰度+alpha → 2/1 通道
                if (low == "pnga=0") PngEnc.UseGrayAlpha = false;
                if (low == "jpegopt=0") JpegOpt.Enabled = false;       // 关掉 JPEG 无损哈夫曼再优化
                if (low == "kernel=area") Resample.DetailMode = true;   // 数据贴图用面积平均降采样（默认已开）
                if (low == "kernel=bicubic") Resample.DetailMode = false; // 退回 GDI+ 双三次（旧行为）
                if (low == "colorarea=1") Resample.ColorMode = true;      // 彩色贴图(maintex 等)也用面积平均（2.32 起默认已开）
                if (low == "colorarea=0") Resample.ColorMode = false;     // 彩色贴图退回 GDI+ 双三次（2.31 及以前的行为）
                if (low == "premul=0") Resample.Premul = false;           // 关掉预乘 alpha 平均
                // v2.33 放大：up=0/2/4（全局倍率，默认 0 = 不放大）；upkernel= 选核；upmax= 改硬上限
                if (low.StartsWith("up=")) { int uv; if (int.TryParse(low.Substring(3), out uv)) Resample.UpGlobal = (uv >= 4) ? 4 : (uv >= 2 ? 2 : 0); }
                if (low.StartsWith("upkernel="))
                {
                    string uk = low.Substring(9);
                    if (Resample.IsUpKernel(uk)) Resample.UpKernel = uk;
                    else Cli.W("[警告] 不认识的放大核「" + uk + "」，用默认 " + Resample.UpKernel
                               + "（可选：" + string.Join(" / ", Resample.UpKernels) + "）");
                }
                if (low.StartsWith("upmax=")) { int uv; if (int.TryParse(low.Substring(6), out uv)) Resample.UpCeiling = uv; }
                if (low == "own=0") TexTool.ProtectOwn = false;           // 关掉「独占贴图保护」
                if (low == "own=1") TexTool.ProtectOwn = true;
                if (low.StartsWith("ownmax=")) { int ov; if (int.TryParse(low.Substring(7), out ov)) TexTool.ProtectOwnMax = ov; }   // 0 = 独占贴图完全不降采样
                if (low == "copyskips=1") SkipCopy.On = true;    // 处理不了的卡（不是卡片/结构异常/不匹配）原样复制到输出目录
                if (low == "copyskips=0") SkipCopy.On = false;
                if (low.StartsWith("denoise=")) Resample.Denoise = low.Substring(8);   // off/all/dirty
                if (low.StartsWith("deps=")) { double dv; if (double.TryParse(low.Substring(5), out dv)) Resample.DenoiseEps = dv; }
                if (low.StartsWith("dthr=")) { double dv; if (double.TryParse(low.Substring(5), out dv)) Resample.DirtyThreshold = dv; }
                if (low.StartsWith("sharpenpct=")) { int sv; if (int.TryParse(s.Substring(11), out sv)) Resample.SharpenPct = sv < 0 ? 0 : (sv > 500 ? 500 : sv); }
                if (low.StartsWith("forcejpg=")) { TexTool.ForceJpgClasses.Clear(); foreach (var tk in s.Substring(9).Split(',')) if (tk.Trim().Length > 0) TexTool.ForceJpgClasses.Add(tk.Trim().ToLowerInvariant()); }
                if (low == "nonalphajpeg=1") TexTool.NonalphaJpeg = true;   // 【测试】非 alpha shader 的贴图强制转 JPEG
                if (low == "nonalphajpeg=0") TexTool.NonalphaJpeg = false;
                if (low.StartsWith("forcejpgsafe=")) { int lv; if (int.TryParse(low.Substring(13), out lv)) TexTool.ForceJpgAlphaLevel = lv < 0 ? 0 : (lv > 2 ? 2 : lv); }
                if (low == "matcapjpg=1") TexTool.MatcapCircleJpeg = true;    // 内建判据：matcap 圆掩罩自动转 JPEG（默认开）
                if (low == "matcapjpg=0") TexTool.MatcapCircleJpeg = false;   // 关掉（对照实验用）
                if (low.StartsWith("struct=")) { double gv; if (double.TryParse(s.Substring(7), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out gv)) Resample.StructGamma = gv < 0 ? 0 : (gv > 1 ? 1 : gv); }
                if (low == "sharpcas=1") { Resample.SharpMode = "cas"; Resample.SharpModeExplicit = true; }
                if (low == "sharpcas=0") { Resample.SharpMode = "edge"; Resample.SharpModeExplicit = true; }
                if (low == "alphasharp=0") Resample.SharpAlphaData = false;
                if (low == "alphasharp=1") Resample.SharpAlphaData = true;
                if (low.StartsWith("sharpen="))
                {
                    string sv2 = low.Substring(8);
                    if (sv2 == "edge") { Resample.Sharpen = 0.6; Resample.SharpenEdgeMax = 2.5; }   // 边缘感知锐化
                    else { double sv; if (double.TryParse(sv2, out sv)) Resample.Sharpen = sv; }
                }
                                            }
        }

        static int ParseGroupMask(List<string> args)
        {
            string spec = null;
            foreach (var s in args)
                if (s.ToLowerInvariant().StartsWith("groups=")) spec = s.Substring(7).Trim();
            if (spec == null) return 0;
            string low = spec.ToLowerInvariant();
            if (low.Length == 0 || low == "all") return 0;
            if (low == "none") return -1;
            int mask = 0;
            foreach (var tk in spec.Split(','))
            {
                string t = tk.Trim().ToLowerInvariant();
                if (t.Length == 0) continue;
                if (t == "body" || t == "本体") { mask |= 1; continue; }
                if (t.StartsWith("g")) t = t.Substring(1);
                int g;
                if (int.TryParse(t, out g) && g >= 0 && g <= 30) mask |= (1 << g);
                else throw new ArgumentException("无效的人物卡组：" + tk);
            }
            return mask;
        }

        /// <summary>groups=body / groups=0,5 / groups=all：把"要压哪些组（角色本体 + 换装1..7）"
        /// 展开成「组·部位」规则（人物卡专用）。给了 groups= 就以它为准。</summary>
        static Dictionary<int, Rule> ExpandGroups(List<string> args, string cardPath, Dictionary<int, Rule> cur)
        {
            string spec = null;
            foreach (var s in args)
                if (s.ToLowerInvariant().StartsWith("groups=")) spec = s.Substring(7).Trim();
            if (spec == null || !File.Exists(cardPath)) return cur;
            var ps = TexTool.ScanParts(cardPath);
            if (ps.Err.Length > 0) return cur;
            var want = new List<int>();
            string low = spec.ToLowerInvariant();
            bool all = low.Length == 0 || low == "all";
            foreach (var tk in spec.Split(','))
            {
                string t = tk.Trim().ToLowerInvariant();
                if (t.Length == 0) continue;
                if (t == "body" || t == "本体" || t == "0") want.Add(0);
                else if (t.StartsWith("g")) { int g; if (int.TryParse(t.Substring(1), out g)) want.Add(g); }
                else { int g; if (int.TryParse(t, out g)) want.Add(g); }
            }
            var d = new Dictionary<int, Rule>();
            foreach (var pi in ps.Parts)
            {
                if (pi.Tex.Count == 0 || !Chara.IsCharaKey(pi.SlotKey)) continue;
                int g = Chara.KeyGroup(pi.SlotKey);
                if (!all && !want.Contains(g)) continue;
                d[pi.SlotKey] = new Rule("auto", 1024);
            }
            return d.Count > 0 ? d : cur;
        }

        /// <summary>preset= 指向的预设文件里的 JSON 文本（没给 / 读不出返回 null）。</summary>
        static string PresetJsonArg(List<string> args)
        {
            foreach (var s in args)
            {
                if (!s.ToLowerInvariant().StartsWith("preset=")) continue;
                string p = s.Substring(7);
                if (!File.Exists(p)) return null;
                return PresetIo.ReadJson(p);
            }
            return null;
        }

        /// <summary>preset=file.json → 预设对象（没给返回 null）。force=1/0 控制"不像同款也强制用通用设置"。</summary>
        static TexTool.Preset ParsePresetArg(List<string> args)
        {
            TexTool.Preset pf = null;
            bool force = false;
            foreach (var s in args)
            {
                string low = s.ToLowerInvariant();
                if (low.StartsWith("preset="))
                {
                    string p = s.Substring(7);
                    if (!File.Exists(p)) throw new FileNotFoundException("预设文件不存在: " + p);
                    pf = TexTool.PresetLoad(p);
                }
                else if (low == "force=1" || low == "force") force = true;
                else if (low.StartsWith("minmatch="))
                {
                    double m = double.Parse(s.Substring(9).Trim(), System.Globalization.CultureInfo.InvariantCulture);
                    if (m > 1) m /= 100.0;
                    if (pf != null) pf.MinMatch = m;
                }
            }
            if (pf != null) pf.ForceUniform = force;
            return pf;
        }

        /// <summary>slots=all（或 slots= 空）——需要按卡片实际部位展开。</summary>
        static bool SlotRulesWantsAll(List<string> args)
        {
            foreach (var s in args)
            {
                string low = s.ToLowerInvariant();
                if (!low.StartsWith("slots=")) continue;
                string spec = s.Substring(6).Trim().ToLowerInvariant();
                return spec.Length == 0 || spec == "all";
            }
            return false;
        }

        /// <summary>部位标识：数字（服装 0..8，饰品 1000+n）或名字关键词。</summary>
        static int SlotKeyFromToken(string tok)
        {
            if (IsAllDigits(tok))
            {
                int n = int.Parse(tok);
                return n >= 1000 ? n : Card.SlotKey(Card.ObjClothes, n);
            }
            string t = tok.ToLowerInvariant();
            if (t.StartsWith("acc"))                     // acc3 / acc_3
            {
                string dig = "";
                foreach (char c in t) if (c >= '0' && c <= '9') dig += c;
                if (dig.Length > 0) return 1000 + int.Parse(dig);
            }
            for (int sn = 0; sn < Card.ClothesSlotNames.Length; sn++)
            {
                string nm = Card.ClothesSlotNames[sn].ToLowerInvariant();
                if (nm.StartsWith(t) || nm.Contains(t)) return Card.SlotKey(Card.ObjClothes, sn);
            }
            return -1;
        }

        static void Usage()
        {
            Cli.W(@"KoiCardTexTool - Koikatsu 衣服卡贴图压缩工具（原生 EXE，不需要 Python）

GUI:   KoiCardTexTool.Desktop.exe                  （双击运行）

CLI:
  KoiCardTexTool.Desktop.exe scan     <card.png|目录> [...] [recurse=0] [log=out.txt]
  KoiCardTexTool.Desktop.exe parts    <card.png> [log=out.txt]
  KoiCardTexTool.Desktop.exe preset   <card.png> <out.json> [parts=部位:格式:最大边,...] [tex=TexID:格式:最大边,...]
                              [source=名字] [log=out.txt]
  KoiCardTexTool.Desktop.exe compress <in> <out> [max_size] [mode] [quality] [mask_size] [only=A,B] [texjobs=N] [adaptive=0|compact|balanced|quality]
                              [slots=部位:格式:最大边,...] [preset=preset.json] [log=out.txt]
  KoiCardTexTool.Desktop.exe batch    <in_dir> [out_dir] [max_size] [mode] [quality] [mask_size]
                              [plan=plan.json] [preset=preset.json] [recurse=0|1] [suffix=[zip]] [jobs=N] [texjobs=N] [adaptive=0|compact|balanced|quality] [log=out.txt]
  KoiCardTexTool.Desktop.exe extract  <card.png|目录> [out_dir] [recurse=0|1] [format=orig|png]
                              [purpose=all|clothes|accessory|body|referenced|orphan]
                              [overwrite=0|1] [flat=1] [manifest=0] [log=out.txt]
  KoiCardTexTool.Desktop.exe check    <in.png> [log=out.txt]
  KoiCardTexTool.Desktop.exe repair-length <in.png> <new.png> [log=out.txt]
  KoiCardTexTool.Desktop.exe delete   <in.png> <out.png> texids=6,7 | texids=orphans
                              [overwrite=1] [log=out.txt]

mode   = png | jpg | auto（默认）| maintex（只压 MainTex，其余贴图字节不动）
max_size / mask_size = 最长边上限，0 = 不缩放

preset = 预设：一张卡调好后导出的「部位规则 + 单张贴图规则 + 通用设置」，可套用到同款服装的其它卡
         （只有贴图不同的那种）。跨卡靠「部位|材质|属性」绑定签名匹配（材质名自动忽略
         .MECopyN 副本后缀），TexID 平移也能对上；对不上的会在日志里列出来。
         压之前先算「同款匹配度」：低于 minMatch（默认 0.5）就跳过不压，日志写明匹配度；
         加 force=1 则改用通用设置整卡压（不同款也能压，但只用通用设置，不套部位/单张规则）。
         导出: preset 卡A.png a.json parts=top:auto:512 tex=26:png:256 uniform=auto:1024 minmatch=0.5
         套用: batch D:\同款卡 preset=a.json        （不同款的卡会被跳过）
               batch D:\混装 preset=a.json force=1  （不同款的也按通用设置压）
         预设里的单张贴图规则优先级最高（压过部位规则与共用规则）。

parts  = 列出一张卡里每个部位有哪些贴图

slots= = 单服装卡细分压缩（只对单张卡生效）。部位写法：数字或名字关键词
         服装：0 top / 1 bot / 2 bra / 3 shorts / 4 gloves / 5 panst / 6 socks
               7 shoes_inner / 8 shoes_outer
         饰品：1000+n（acc3 等同于 1003）
         格式：keep | png | jpeg | auto（默认 auto）；最大边省略 = 1024
         例：slots=0:auto:1024,7:png:512     slots=top,bot,8:jpeg:2048
         没写进 slots= 的部位一律原样不动；被多个部位共用的贴图，
         必须那些部位**全部**写进 slots= 才会动，合并时格式取最保守、尺寸取最大。

batch 给目录时默认递归读所有子文件夹，输出按同样结构摆回去：
  · 省略 out_dir → 输出到 <in_dir>\<in_dir 的名字>[zip]\
  · 输出卡片名默认是「原名[zip].png」，用 suffix= 改（suffix= 空表示保持原名）
  · 以 [zip] 结尾的目录 / 带 .koicardtex-outdir 标记的目录不会被当作输入
  · recurse=0 只读顶层

extract = 把卡片里的贴图导出到磁盘（只读，不改卡片）：
  · 默认保持原格式（PNG/JPEG/HDR/EXR 原字节），按卡分目录，并写 manifest.csv
  · format=png 统一转 PNG（HDR 做色调映射；EXR 不支持）；flat=1 全部平铺到输出目录
  · purpose= 只导某一类：衣服 / 饰品 / 身体 / 有引用 / 未引用
  · 输出目录默认：目录 → <目录>\_textures，单卡 → <父目录>\_textures
  · manifest.csv 记录每张贴图的 TexID、类型、用途、尺寸、字节、槽位、材质、属性、文件
  · 例：extract D:\cards D:\tex purpose=clothes recurse=1
        extract card.png format=png overwrite=1

delete = 从卡片里物理删除指定贴图（同时清理材质绑定），另存为新卡：
  · texids= 逗号分隔的 TexID；texids=orphans 删除所有没有任何部位引用的贴图
  · 默认拒绝覆盖输入卡；确实要覆盖就加 overwrite=1（先备份）
  · 删除后自动复检：被删 TexID 不残留、无悬空引用、PNG 结构完整
  · 例：delete card.png out.png texids=6,7
        delete card.png out.png texids=orphans");
        }

        static int RunCli(string[] argv)
        {
            var a = new List<string>(argv);
            try
            {
                string logFile = null;
                for (int i = a.Count - 1; i >= 0; i--)
                    if (a[i].StartsWith("log=", StringComparison.OrdinalIgnoreCase))
                    {
                        logFile = a[i].Substring(4);
                        a.RemoveAt(i);
                    }
                if (logFile != null)
                {
                    if (Path.GetExtension(logFile).Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                        a.Exists(arg => File.Exists(arg) && CardOutput.Same(arg, logFile)) ||
                          (a.Count >= 3 && a[0].Equals("repair-length", StringComparison.OrdinalIgnoreCase)
                              && CardOutput.Same(a[2], logFile)))
                    { Cli.W("日志路径不能与卡片或输入文件相同"); return 1; }
                    Cli.File = new StreamWriter(logFile, false, new UTF8Encoding(false)) { AutoFlush = true };
                }
                if (a.Count == 0) { Usage(); return 1; }
                string cmd = a[0].ToLowerInvariant();

                int textureLimit = 0;
                AdaptiveMode? adaptive = null;
                if (cmd == "compress" || cmd == "batch")
                {
                    // Remove named options before interpreting the optional positional limits.
                    for (int i = a.Count - 1; i >= (cmd == "compress" ? 3 : 2); i--)
                    {
                        if (a[i].StartsWith("adaptive=", StringComparison.OrdinalIgnoreCase))
                        {
                            string choice = a[i].Substring(9);
                            if (adaptive.HasValue)
                                throw new ArgumentException("adaptive 只能指定一次");
                            adaptive = AdaptiveResolution.Parse(choice);
                            a.RemoveAt(i);
                            continue;
                        }
                        if (!a[i].StartsWith("texjobs=", StringComparison.OrdinalIgnoreCase)) continue;
                        if (textureLimit != 0 || !int.TryParse(a[i].Substring(8), out textureLimit) || textureLimit < 1)
                            throw new ArgumentException("texjobs 必须是一个正整数，且只能指定一次");
                        a.RemoveAt(i);
                    }
                }

                if (cmd == "check" || cmd == "repair-length")
                {
                    if (a.Count != (cmd == "check" ? 2 : 3)) { Usage(); return 1; }
                    return CardDiagnostics.Run(a[1], cmd == "check" ? null : a[2], Cli.W);
                }

                if (cmd == "scan")
                {
                    if (a.Count < 2) { Usage(); return 1; }
                    bool rec = true;
                    var paths = new List<string>();
                    for (int i = 1; i < a.Count; i++)
                    {
                        if (a[i].ToLowerInvariant().StartsWith("recurse=")) { rec = a[i].Substring(8) != "0"; continue; }
                        paths.Add(a[i]);
                    }
                    int total = 0;
                    bool anyDir = false;
                    foreach (var p in paths)
                    {
                        // 目录就递归读（跳过 [zip] 输出目录），文件就直接扫
                        var list = new List<string>();
                        if (Directory.Exists(p))
                        {
                            anyDir = true;
                            foreach (var cf in TexTool.Enumerate(p, TexTool.DefaultOut(p), rec))
                                list.Add(cf.Rel.Length > 0 ? Path.Combine(cf.Rel, Path.GetFileName(cf.Src)) : Path.GetFileName(cf.Src));
                            Cli.W(string.Format("{0}: 共 {1} 个 .png（{2}子文件夹）", p, list.Count, rec ? "含" : "不含"));
                        }
                        else list.Add(p);
                        foreach (var rel in list)
                        {
                            string full = Directory.Exists(p) ? Path.Combine(p, rel) : rel;
                            ScanResult s;
                            try { s = TexTool.Scan(full); }
                            catch (Exception ex) { Cli.W(rel + ": " + ex.Message); continue; }
                            if (s == null) { Cli.W(rel + ": 不是卡片"); continue; }
                            total += s.NTex;
                            Cli.W(string.Format("{0}: {1} 张贴图 / {2}", rel, s.NTex, TexTool.Human(s.Bytes)));
                            foreach (var c in Classes.Order)
                            {
                                long[] v;
                                if (s.Classes.TryGetValue(c, out v))
                                    Cli.W(string.Format("    {0,-10} {1,4} 张  {2,10}  最大 {3}px", c, v[0], TexTool.Human(v[1]), v[2]));
                            }
                        }
                    }
                    if (anyDir || paths.Count > 1) Cli.W(string.Format("合计 {0} 张贴图。", total));
                    return 0;
                }

                if (cmd == "extract")
                {
                    if (a.Count < 2) { Usage(); return 1; }
                    string input = a[1];
                    if (!File.Exists(input) && !Directory.Exists(input))
                    {
                        Cli.W("找不到输入：" + input);
                        return 1;
                    }
                    var opt = new TexTool.ExportOptions();
                    bool rec = true;
                    string outDir = null;
                    var unknown = new List<string>();
                    for (int i = 2; i < a.Count; i++)
                    {
                        string s = a[i];
                        string low = s.ToLowerInvariant();
                        if (low.StartsWith("recurse=")) { rec = low.Substring(8) != "0"; continue; }
                        if (low.StartsWith("format=")) { opt.Format = low.Substring(7).Trim(); continue; }
                        if (low.StartsWith("purpose=")) { opt.Purpose = low.Substring(8).Trim(); continue; }
                        if (low.StartsWith("overwrite=")) { opt.Overwrite = low.Substring(10) != "0"; continue; }
                        if (low.StartsWith("flat=")) { opt.PerCardFolder = low.Substring(5) != "1"; continue; }
                        if (low.StartsWith("manifest=")) { opt.WriteManifest = low.Substring(9) != "0"; continue; }
                        if (outDir == null && s.IndexOf('=') < 0) { outDir = s; continue; }
                        unknown.Add(s);
                    }
                    if (unknown.Count > 0) Cli.W("忽略不认识的参数：" + string.Join(" ", unknown.ToArray()));
                    string fmt = (opt.Format ?? "").Trim().ToLowerInvariant();
                    if (fmt != "orig" && fmt != "png") { Cli.W("format 只支持 orig / png"); return 1; }
                    opt.Format = fmt;
                    string purpose = (opt.Purpose ?? "").Trim().ToLowerInvariant();
                    if (purpose != "all" && purpose != "clothes" && purpose != "accessory"
                        && purpose != "body" && purpose != "referenced" && purpose != "orphan")
                    {
                        Cli.W("purpose 只支持 all / clothes / accessory / body / referenced / orphan");
                        return 1;
                    }
                    opt.Purpose = purpose;
                    opt.OutDir = string.IsNullOrEmpty(outDir) ? TexTool.DefaultExportOut(input) : outDir;

                    var cards = new List<string>();
                    if (Directory.Exists(input))
                    {
                        foreach (var cf in TexTool.Enumerate(input, opt.OutDir, rec)) cards.Add(cf.Src);
                        Cli.W(string.Format("{0}: 共 {1} 个 .png（{2}子文件夹）", input, cards.Count, rec ? "含" : "不含"));
                    }
                    else cards.Add(input);
                    if (cards.Count == 0) { Cli.W("没有找到卡片。"); return 1; }

                    Cli.W(string.Format("导出贴图 → {0}（格式 {1}，用途 {2}，{3}）",
                        opt.OutDir, opt.Format, opt.Purpose, opt.Overwrite ? "覆盖同名" : "跳过同名"));
                    var res = TexTool.ExportCards(cards, opt, null, delegate (string s) { Cli.W(s); });
                    Cli.W(string.Format("======== 导出汇总：卡片 {0} 张 / 贴图 {1} 张 / 跳过 {2} / 失败 {3}",
                        res.Cards, res.Files, res.Skipped, res.Failed));
                    Cli.W(string.Format("用途：衣服 {0} 张 / 饰品 {1} 张 / 身体 {2} 张 / 未引用 {3} 张",
                        res.Clothes, res.Accessory, res.Body, res.Orphan));
                    Cli.W(string.Format("写出 {0}；清单 {1}", TexTool.Human(res.Bytes), res.ManifestPath));
                    if (res.Errors.Count > 0)
                    {
                        Cli.W("错误：");
                        for (int i = 0; i < res.Errors.Count && i < 30; i++) Cli.W("  " + res.Errors[i]);
                        if (res.Errors.Count > 30) Cli.W(string.Format("  …共 {0} 条，见日志", res.Errors.Count));
                    }
                    return res.Failed > 0 ? 1 : 0;
                }

                if (cmd == "delete")
                {
                    if (a.Count < 3) { Usage(); return 1; }
                    string input = a[1], output = a[2];
                    if (!File.Exists(input)) { Cli.W("找不到输入卡：" + input); return 1; }
                    string idSpec = null;
                    bool overwrite = false;
                    for (int i = 3; i < a.Count; i++)
                    {
                        string low = a[i].ToLowerInvariant();
                        if (low.StartsWith("texids=")) { idSpec = a[i].Substring(7); continue; }
                        if (low.StartsWith("overwrite=")) { overwrite = low.Substring(10) != "0"; continue; }
                        Cli.W("忽略不认识的参数：" + a[i]);
                    }
                    if (string.IsNullOrEmpty(idSpec))
                    {
                        Cli.W("缺少 texids=（例如 texids=6,7 或 texids=orphans）");
                        return 1;
                    }
                    bool same = string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase);
                    if (same && !overwrite)
                    {
                        Cli.W("输出与输入相同。要覆盖原卡请加 overwrite=1（建议先备份）。");
                        return 1;
                    }

                    byte[] card;
                    try { card = File.ReadAllBytes(input); }
                    catch (Exception ex) { Cli.W("读取失败：" + ex.Message); return 1; }

                    var ids = new List<string>();
                    if (idSpec.Trim().Equals("orphans", StringComparison.OrdinalIgnoreCase))
                    {
                        var ps = TexTool.ScanParts(input);
                        if (!string.IsNullOrEmpty(ps.Err)) { Cli.W("读卡失败：" + ps.Err); return 1; }
                        foreach (var t in ps.Orphans) if (t.Id != null) ids.Add(t.Id.ToString());
                        Cli.W(string.Format("未引用贴图：{0} 张", ids.Count));
                        if (ids.Count == 0) { Cli.W("没有未引用贴图，未改动。"); return 0; }
                    }
                    else
                    {
                        foreach (var s in idSpec.Split(','))
                        {
                            string t = s.Trim();
                            if (t.Length > 0) ids.Add(t);
                        }
                    }
                    if (ids.Count == 0) { Cli.W("没有指定要删除的 TexID"); return 1; }

                    Cli.W(string.Format("删除贴图：{0}（{1}）", input, string.Join(",", ids.ToArray())));
                    var res = TexTool.RemoveTextures(card, ids);
                    if (!res.Ok) { Cli.W("失败：" + res.Error); return 1; }
                    foreach (var w in res.Warnings) Cli.W("警告：" + w);
                    if (res.Missing.Count > 0) Cli.W("卡里没找到：" + string.Join(",", res.Missing.ToArray()));
                    Cli.W(string.Format("字典删除 {0} 张 / 绑定引用删除 {1} 条", res.Removed, res.RemovedRefs));
                    Cli.W(string.Format("卡片 {0} → {1}", TexTool.Human(res.BytesBefore), TexTool.Human(res.BytesAfter)));

                    CardOutput.Write(output, res.Bytes);
                    var ps2 = TexTool.ScanParts(output);
                    if (string.IsNullOrEmpty(ps2.Err))
                        Cli.W(string.Format("输出卡：{0} 张贴图 / {1}；未引用 {2} 张",
                            ps2.NTex, TexTool.Human(ps2.Bytes), ps2.Orphans.Count));
                    else { Cli.W("输出卡复检失败：" + ps2.Err); return 1; }
                    return 0;
                }

                if (cmd == "blk")
                {
                    // 诊断：打印每张贴图的块状度（>0.5 视为疑似 JPEG 来源，即"脏源"）
                    if (a.Count < 2) { Cli.W("用法: blk <卡片> [阈值]"); return 1; }
                    double thr = 0.05;
                    if (a.Count > 2) double.TryParse(a[2], out thr);
                    var psc0 = TexTool.ScanParts(a[1]);
                    int hit = 0, done = 0;
                    foreach (var part in psc0.Parts)
                        foreach (var t in part.Tex)
                        {
                            done++;
                            try
                            {
                                byte[] raw = TexTool.TextureBytes(a[1], t.Id.ToString());
                                if (raw == null) continue;
                                using (var img = TexTool.LoadTextureImage(raw, out string err0))
                                {
                                    if (img == null) continue;
                                    using (var bm = new Bitmap(img))
                                    {
                                    double bk = Resample.Blockiness(bm);
                                    if (bk > thr)
                                    {
                                        hit++;
                                        Cli.W(string.Format("TexID {0,-5} {1,-10} {2}x{3}  块状度 {4:F3} {5}",
                                            t.Id, t.Cls, bm.Width, bm.Height, bk, bk > 0.5 ? "← 脏源" : ""));
                                    }
                                    }
                                }
                            }
                            catch { }
                        }
                    Cli.W(string.Format("共检查 {0} 张，块状度 > {1:F2} 的 {2} 张", done, thr, hit));
                    return 0;
                }

                if (cmd == "jpegopt")
                {
                    // 无损再优化的单文件自检：jpegopt <in.jpg> <out.jpg>
                    if (a.Count < 3) { Cli.W("用法: jpegopt <in.jpg> <out.jpg>"); return 1; }
                    byte[] src = File.ReadAllBytes(a[1]);
                    byte[] dst = JpegOpt.Optimize(src);
                    if (dst == null) { Cli.W("放弃：" + JpegOpt.LastReason + "（原 " + src.Length + " 字节）"); return 0; }
                    File.WriteAllBytes(a[2], dst);
                    Cli.W(string.Format("{0} → {1}   {2} → {3} 字节（{4:+#0.0%;-#0.0%}）", a[1], a[2], src.Length, dst.Length,
                        (double)(dst.Length - src.Length) / src.Length));
                    return 0;
                }

                if (cmd == "pngre")
                {
                    // 无损再压缩的单文件自检：pngre <输入.png> <输出.png> [pnga=0|1]
                    if (a.Count < 3) { Cli.W("用法: pngre <in.png> <out.png> [pnga=0|1]"); return 1; }
                    ApplyGlobalFlags(a);                       // 让 pnga= / own= 等开关在诊断命令里也生效
                    byte[] src = File.ReadAllBytes(a[1]);
                    string gk;
                    byte[] dst = PngEnc.Recompress(src, PngEnc.UseGrayAlpha, out gk);
                    if (dst == null) { Cli.W("再压缩失败（隔行/位深不支持/数据异常）→ 保持原样"); return 1; }
                    File.WriteAllBytes(a[2], dst);
                    Cli.W(string.Format("{0} → {1}   {2} → {3} 字节  ({4:+#0.0%;-#0.0%}）", a[1], a[2], src.Length, dst.Length, (double)(dst.Length - src.Length) / src.Length));
                    return 0;
                }

                if (cmd == "pngtest")
                {
                    // 对比 PNG 编码器：GDI+ vs 自写（自适应滤波 + zlib-ng SmallestSize）
                    if (a.Count < 3) { Cli.W("用法: pngtest <卡片> <TexID[,TexID...]>"); return 1; }
                    string card = a[1];
                    long g = 0, m = 0;
                    foreach (var tk in a[2].Split(','))
                    {
                        int tid; if (!int.TryParse(tk.Trim(), out tid)) continue;
                        byte[] raw = TexTool.TextureBytes(card, tid.ToString());
                        if (raw == null || raw.Length == 0) { Cli.W("TexID " + tid + ": 取不到"); continue; }
                        string err;
                        var img = TexTool.LoadTextureImage(raw, out err);
                        if (img == null) { Cli.W("TexID " + tid + ": 解码失败 " + err); continue; }
                        var bmp = new System.Drawing.Bitmap(img);
                        using (var ms = new MemoryStream()) { bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png); g += ms.Length; }
                        string info;
                        byte[] mine = PngEnc.Encode(bmp, out info);
                        m += mine.Length;
                        int gw; using (var ms2 = new MemoryStream()) { bmp.Save(ms2, System.Drawing.Imaging.ImageFormat.Png); gw = (int)ms2.Length; }
                        Cli.W(string.Format("TexID {0,-4} 原 {1,9}  GDI+ {2,9}  自写 {3,9}  ({4:+#0.0%;-#0.0%}）  {5}",
                            tid, raw.Length, gw, mine.Length, (double)(mine.Length - gw) / gw, info));
                        bmp.Dispose(); img.Dispose();
                    }
                    Cli.W(string.Format("合计：GDI+ {0}  自写 {1}  → {2:+#0.0%;-#0.0%}", g, m, g == 0 ? 0 : (double)(m - g) / g));
                    return 0;
                }

                if (cmd == "chara")
                {
                    // 列出人物卡的「角色本体 + 7 套换装 × 部位」，以及每处有多少张贴图
                    if (a.Count < 2) { Usage(); return 1; }
                    for (int ci2 = 1; ci2 < a.Count; ci2++)
                    {
                        string path = a[ci2];
                        if (!File.Exists(path)) { Cli.W("!! 找不到 " + path); continue; }
                        var psc = TexTool.ScanParts(path);
                        if (psc.Err.Length > 0) { Cli.W("[X] " + psc.Err); continue; }
                        var info = Card.ReadInfo(TexTool.Peek(path));
                        Cli.W(string.Format("{0}  〖{1}〗  名称：{2}",
                            Path.GetFileName(path), info.Tag, info.Name));
                        Cli.W(string.Format("  {0} 张贴图 / {1}；卡片 {2}", psc.NTex, TexTool.Human(psc.Bytes),
                            TexTool.Human(new FileInfo(path).Length)));
                        // 按组汇总
                        var byGroup = new List<int>();
                        foreach (var pi in psc.Parts)
                            if (pi.Tex.Count > 0)
                            {
                                int g = Chara.IsCharaKey(pi.SlotKey) ? Chara.KeyGroup(pi.SlotKey) : -1;
                                if (!byGroup.Contains(g)) byGroup.Add(g);
                            }
                        byGroup.Sort();
                        foreach (var g in byGroup)
                        {
                            int n = 0; long b = 0; var rows = new List<TexTool.PartInfo>();
                            foreach (var pi in psc.Parts)
                            {
                                int gg = Chara.IsCharaKey(pi.SlotKey) ? Chara.KeyGroup(pi.SlotKey) : -1;
                                if (gg != g || pi.Tex.Count == 0) continue;
                                n += pi.Tex.Count; b += pi.Bytes; rows.Add(pi);
                            }
                            Cli.W(string.Format("  【{0}】{1} 个部位 / {2} 张 / {3}",
                                g < 0 ? "?" : Chara.GroupName(g), rows.Count, n, TexTool.Human(b)));
                            foreach (var pi in rows)
                                Cli.W(string.Format("        {0,-34} {1,3} 张 {2,10}  材质 {3}",
                                    Chara.IsCharaKey(pi.SlotKey) ? Card.SlotName(Chara.KeySlot(pi.SlotKey)) : pi.Name,
                                    pi.Tex.Count, TexTool.Human(pi.Bytes), pi.MatText));
                        }
                        if (psc.Orphans.Count > 0)
                        {
                            long ob = 0;
                            foreach (var t in psc.Orphans) ob += t.Bytes;
                            Cli.W(string.Format("  没被任何材质引用的贴图 {0} 张 / {1}", psc.Orphans.Count, TexTool.Human(ob)));
                        }
                    }
                    return 0;
                }

                if (cmd == "parts")
                {
                    // 列出一张卡里每个部位有哪些贴图（与「按部位压缩」分页同一套数据）
                    if (a.Count < 2) { Usage(); return 1; }
                    var ps = TexTool.ScanParts(a[1]);
                    if (ps.Err.Length > 0) { Cli.W("[X] " + ps.Err); return 2; }
                    Cli.W(string.Format("{0}：{1} 张贴图 / {2}，有贴图的部位 {3} 个",
                        Path.GetFileName(a[1]), ps.NTex, TexTool.Human(ps.Bytes),
                        CountParts(ps)));
                    foreach (var pi in ps.Parts)
                    {
                        if (pi.Tex.Count == 0)
                        {
                            Cli.W(string.Format("  {0,-24} （这张卡没用到）", pi.Name));
                            continue;
                        }
                        Cli.W(string.Format("  {0,-24} {1,3} 张 {2,11}  独享 {3} 张/{4,10}  材质 {5}",
                            pi.Name, pi.Tex.Count, TexTool.Human(pi.Bytes), pi.OwnCount,
                            TexTool.Human(pi.OwnBytes), pi.MatText));
                        foreach (var t in pi.Tex)
                            Cli.W(string.Format("        TexID {0,-5} {1,-10} {2,-7} {3,10} {4,-5} {5}",
                                t.Id, t.Cls, t.Dim > 0 ? t.Dim + "px" : "?", TexTool.Human(t.Bytes),
                                t.Fmt, t.Shared ? ("共享: " + t.SlotNames) : "独享"));
                    }
                    if (ps.Orphans.Count > 0)
                    {
                        Cli.W(string.Format("  没被任何部位引用的贴图 {0} 张：", ps.Orphans.Count));
                        foreach (var t in ps.Orphans)
                            Cli.W(string.Format("        TexID {0,-5} {1,-10} {2,10}", t.Id, t.Cls, TexTool.Human(t.Bytes)));
                    }
                    return 0;
                }

                if (cmd == "preset")
                {
                    // 建预设：preset <card> <out.json> [parts=top:auto:512,...] [tex=18:png:256,...] [source=...]
                    if (a.Count < 3) { Usage(); return 1; }
                    string card = a[1], outJson = a[2];
                    bool isCharaCard = Chara.IsCharaCard(TexTool.Peek(card));
                    var pf = new TexTool.Preset { Source = Path.GetFileName(card), IsChara = isCharaCard };
                    var ps0 = TexTool.ScanParts(card);
                    if (ps0.Err.Length > 0) { Cli.W("[X] " + ps0.Err); return 2; }
                    // 整卡签名指纹（同款检测的基准）。人物卡只取「本体」签名：
                    // 换装/材质因卡而异，拿全量签名比会把不同角色卡的匹配度拉成 0。
                    var sigAll = Chara.IsCharaCard(TexTool.Peek(card))
                        ? Chara.BodySigs(TexTool.Peek(card))
                        : new HashSet<string>(StringComparer.Ordinal);
                    if (sigAll.Count == 0)
                        foreach (var tx in ps0.All) foreach (var sg in tx.Sigs) sigAll.Add(sg);
                    pf.SigSet = new List<string>(sigAll);
                    pf.SigSet.Sort(StringComparer.Ordinal);
                    foreach (var arg in a)
                    {
                        string low = arg.ToLowerInvariant();
                        if (low.StartsWith("parts="))
                        {
                            foreach (var part in arg.Substring(6).Split(','))
                            {
                                var f = part.Trim().Split(':');
                                if (f.Length == 0 || f[0].Trim().Length == 0) continue;
                                int k = SlotKeyFromToken(f[0].Trim());
                                if (k < 0) { Cli.W("[!] 认不出的部位：" + f[0]); continue; }
                                pf.Parts[k] = new Rule(NormFmt(f.Length > 1 ? f[1] : null), NormSize(f.Length > 2 ? f[2] : null, 1024));
                            }
                        }
                        else if (low.StartsWith("tex="))
                        {
                            foreach (var t in arg.Substring(4).Split(','))
                            {
                                var f = t.Trim().Split(':');
                                if (f.Length == 0 || f[0].Trim().Length == 0) continue;
                                string id = f[0].Trim();
                                var pt = new TexTool.PresetTex { Id = id, Rule = new Rule(NormFmt(f.Length > 1 ? f[1] : null), NormSize(f.Length > 2 ? f[2] : null, 1024)) };
                                foreach (var tx in ps0.All)
                                    if (tx.Id != null && tx.Id.ToString() == id) pt.Sigs = new List<string>(tx.Sigs);
                                if (pt.Sigs.Count == 0) Cli.W("[!] 卡片里没有 TexID " + id + "（这条也写进预设了，但套用时只能按编号认）");
                                pf.Textures.Add(pt);
                            }
                        }
                        else if (low.StartsWith("source=")) pf.Source = arg.Substring(7);
                        else if (low.StartsWith("uniform="))
                        {
                            var f = arg.Substring(8).Trim().Split(':');
                            pf.Uniform = new Rule(NormFmt(f.Length > 0 ? f[0] : null), NormSize(f.Length > 1 ? f[1] : null, 1024));
                        }
                        else if (low.StartsWith("minmatch="))
                        {
                            pf.MinMatch = double.Parse(arg.Substring(9).Trim(), System.Globalization.CultureInfo.InvariantCulture);
                            if (pf.MinMatch > 1) pf.MinMatch /= 100.0;      // 也允许写 50 表示 50%
                        }
                    }
                    TexTool.PresetSave(pf, outJson);
                    Cli.W(string.Format("已写出预设 {0}：部位规则 {1} 条，单贴图规则 {2} 条，整卡签名指纹 {3} 个，通用设置 {4}",
                        outJson, pf.Parts.Count, pf.Textures.Count, pf.SigSet.Count,
                        pf.Uniform == null ? "（无）" : pf.Uniform.Format + (pf.Uniform.Size > 0 ? "/" + pf.Uniform.Size : "/不缩放")));
                    foreach (var kv in pf.Parts)
                        Cli.W(string.Format("   部位 {0,-24} {1}{2}", Card.SlotName(kv.Key), kv.Value.Format,
                            kv.Value.Size > 0 ? "/" + kv.Value.Size : "/不缩放"));
                    foreach (var t in pf.Textures)
                        Cli.W(string.Format("   贴图 TexID {0,-6} {1}{2}  签名 {3}", t.Id,
                            t.Rule.Format, t.Rule.Size > 0 ? "/" + t.Rule.Size : "/不缩放",
                            t.Sigs.Count > 0 ? string.Join(" ; ", t.Sigs.ToArray()) : "（无）"));
                    return 0;
                }

                if (cmd == "compress")
                {
                    if (a.Count < 3) { Usage(); return 1; }
                    string src = a[1], dst = a[2];
                    int maxSize = a.Count > 3 ? int.Parse(a[3]) : 1024;
                    string mode = a.Count > 4 ? a[4].ToLowerInvariant() : "auto";
                    int quality = a.Count > 5 ? int.Parse(a[5]) : 90;
                    int maskSize = a.Count > 6 ? int.Parse(a[6]) : maxSize;
                    List<string> only = null;
                    for (int i = 7; i < a.Count; i++)
                        if (a[i].ToLowerInvariant().StartsWith("only="))
                        {
                            only = new List<string>();
                            foreach (var s in a[i].Substring(5).Split(','))
                                if (s.Trim().Length > 0) only.Add(s.Trim().ToLowerInvariant());
                        }
                    Dictionary<int, Rule> slotRules = ParseSlotRules(a);
                    TexTool.Preset pres = ParsePresetArg(a);
                    int gmask = ParseGroupMask(a);
                    ApplyGlobalFlags(a);
                    if (slotRules != null && SlotRulesWantsAll(a) && File.Exists(src))
                    {
                        // slots=all 必须按"这张卡里实际存在的部位"展开：
                        // 饰品槽是另一套编号（ObjectType 2），只覆盖 9 个服装槽会漏掉整块饰品。
                        var pss = TexTool.ScanParts(src);
                        var d = new Dictionary<int, Rule>();
                        foreach (var pi in pss.Parts)
                            if (pi.Tex.Count > 0) d[pi.SlotKey] = new Rule("auto", 1024);
                        if (d.Count > 0) slotRules = d;
                    }
                    if (mode == "maintex") { mode = "auto"; only = new List<string> { "maintex" }; }
                    string fname = Path.GetFileName(src);
                    Dictionary<string, Rule> planC = null;
                    for (int ci = 1; ci < a.Count; ci++)
                        if (a[ci].ToLowerInvariant().StartsWith("plan=")) planC = PlanIo.Load(a[ci].Substring(5));
                    // 只给了 preset= 时，用**预设里的类型表** —— 否则 preset 只带部位/单贴图规则，
                    // 类型表会悄悄退回位置参数的默认值，和"套用预设"的直觉不符（实测踩过）。
                    if (planC == null && pres != null)
                    {
                        string pj = PresetJsonArg(a);
                        Dictionary<string, Rule> pp; int pq; bool ppa;
                        if (!string.IsNullOrEmpty(pj) && PresetIo.TryReadPlan(pj, out pp, out pq, out ppa))
                        {
                            planC = pp;
                            Cli.W(string.Format("使用预设里的类型表（{0} 个类；未显式给 plan=）", pp.Count));
                        }
                    }
                    var r = TexTool.Repack(new ProcessingOptions(1, textureLimit, adaptive ?? AdaptiveMode.Off), src, dst, planC, maxSize, mode, quality, maskSize, only, true, slotRules, pres, gmask,
                                           delegate (string s) { Cli.W(s); }, null, null);
                    var partList1 = new List<string>();
                    foreach (var sk in r.Skipped) partList1.Add(fname + ": " + sk);
                    if (r.Rc == 0)
                    {
                        string msg;
                        bool ok = r.Verified(out msg);
                        Cli.W(ok ? "[OK] 校验通过: " + msg : "[X] 校验失败: " + msg);
                        if (r.Copied)
                        {
                            // 原样复制的卡不算"压缩成功"（体积没变），单独报一句
                            Cli.W("本卡没有压缩：处理不了 → 已原样复制到输出目录（体积不变）。");
                            TexTool.PrintSummary(Cli.W, 0, 0, 0, 0, 0, null, null, partList1);
                            return 0;
                        }
                        TexTool.PrintSummary(Cli.W, ok ? 1 : 0, 0, ok ? 0 : 1, r.CardBefore, r.CardAfter,
                            null, ok ? null : new List<string> { fname + " —— 产出校验失败: " + msg }, partList1);
                        return ok ? 0 : 1;
                    }
                    string why = string.IsNullOrEmpty(r.Reason) ? RepackResult.RcText(r.Rc) : r.Reason;
                    if (r.Rc == 6)
                    {
                        Cli.W("[跳过] " + why + "（要强行压就加 force=1，会改用预设里的通用设置）");
                        TexTool.PrintSummary(Cli.W, 0, 1, 0, 0, 0,
                            new List<string> { fname + " —— " + why }, null, partList1);
                        return 0;
                    }
                    Cli.W("[X] 失败 —— " + why);
                    TexTool.PrintSummary(Cli.W, 0, r.Rc == 3 ? 1 : 0, r.Rc == 3 ? 0 : 1, 0, 0,
                        r.Rc == 3 ? new List<string> { fname + " —— " + why } : null,
                        r.Rc == 3 ? null : new List<string> { fname + " —— " + why }, partList1);
                    return r.Rc;
                }

                if (cmd == "batch")
                {
                    if (a.Count < 2) { Usage(); return 1; }
                    string inDir = a[1];
                    var pos = new List<string>();
                    Dictionary<string, Rule> plan = null;
                    string suffix = "[zip]";                 // 输出卡片名：原名[zip].png
                    bool recurse = true;                     // 默认连子文件夹一起读
                    for (int i = 2; i < a.Count; i++)
                    {
                        string low = a[i].ToLowerInvariant();
                        if (low.StartsWith("plan=")) { plan = PlanIo.Load(a[i].Substring(5)); continue; }
                        if (low.StartsWith("recurse=")) { recurse = a[i].Substring(8) != "0"; continue; }
                        if (low.StartsWith("suffix=")) { suffix = a[i].Substring(7); continue; }
                        if (low.StartsWith("preset=")) continue;          // 由 ParsePresetArg 统一读
                        if (low.StartsWith("groups=") || low.StartsWith("jobs=")) continue;
                        if (low.StartsWith("force=") || low == "force") continue;
                        if (low.StartsWith("minmatch=")) continue;
                        if (low.StartsWith("log=")) continue;
                        pos.Add(a[i]);
                    }
                    if (!Directory.Exists(inDir)) { Cli.W("输入目录不存在: " + inDir); return 1; }
                    // 位置参数：out_dir(可省) max_size mode quality mask_size；纯数字的第一项按 max_size 认
                    string outDir = null;
                    if (pos.Count > 0 && !IsAllDigits(pos[0])) outDir = pos[0];
                    int pi = outDir == null ? 0 : 1;
                    if (outDir == null) outDir = TexTool.DefaultOut(inDir);
                    int maxSize = pos.Count > pi ? int.Parse(pos[pi]) : 1024; pi++;
                    string mode = pos.Count > pi ? pos[pi].ToLowerInvariant() : "auto"; pi++;
                    int quality = pos.Count > pi ? int.Parse(pos[pi]) : 90; pi++;
                    int maskSize = pos.Count > pi ? int.Parse(pos[pi]) : maxSize; pi++;
                    List<string> only = null;
                    if (mode == "maintex") { mode = "auto"; only = new List<string> { "maintex" }; }
                    TexTool.Preset presB = ParsePresetArg(a);
                    int gmaskB = ParseGroupMask(a);
                    ApplyGlobalFlags(a);
                    if (plan == null && presB != null)
                    {
                        string pj = PresetJsonArg(a);
                        Dictionary<string, Rule> pp; int pq; bool ppa;
                        if (!string.IsNullOrEmpty(pj) && PresetIo.TryReadPlan(pj, out pp, out pq, out ppa))
                        {
                            plan = pp;
                            Cli.W(string.Format("使用预设里的类型表（{0} 个类；未显式给 plan=）", pp.Count));
                        }
                    }
                    if (presB != null)
                        Cli.W(string.Format("套用预设：{0}（部位规则 {1} 条，单贴图规则 {2} 条，来自 {3}）",
                            "", presB.Parts.Count, presB.Textures.Count, presB.Source));
                    int presetHit = 0, presetMiss = 0;

                    var cards = TexTool.Enumerate(inDir, outDir, recurse);
                    Cli.W(string.Format("输入 {0}（{1}子文件夹）→ 输出 {2}",
                        inDir, recurse ? "含" : "不含", outDir));
                    Cli.W(string.Format("找到 {0} 个 .png；输出名后缀 \"{1}\"", cards.Count, suffix));
                    if (cards.Count == 0) Cli.W("（没有 .png 可处理）");
                    if (suffix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        throw new ArgumentException("文件名后缀无效");
                    var sources = cards.ConvertAll(c => c.Src);
                    var targets = cards.ConvertAll(c => Path.Combine(outDir, c.Rel,
                        Path.GetFileNameWithoutExtension(c.Src) + suffix + ".png"));
                    CardOutput.CheckBatch(sources, targets);
                    Directory.CreateDirectory(outDir);
                    if (!CardOutput.Same(inDir, outDir)) TexTool.MarkOut(outDir);
                    // ---- 卡级并行 ----
                    // 一张卡之间完全独立（各读各的卡、各写各的文件），所以可以并行跑。
                    // jobs 和 texjobs 是上限，实际并发由整批任务的 CPU 和内存预算决定。
                    var options = new ProcessingOptions(ParseJobs(a, cards.Count), textureLimit, adaptive ?? AdaptiveMode.Off);
                    int jobs = options.Workers.Cards;
                    if (jobs > 1)
                        Cli.W(string.Format("最多并行处理 {0} 张卡，按可用内存调整。可通过 jobs=N 限制并发。", jobs));
                    var outs = new BatchRow[cards.Count];
                    BatchScheduler.Run(cards.Count, options.Workers, index => cards[index].Src,
                        delegate (int ci)
                        {
                            var cf = cards[ci];
                            var o = new BatchRow();
                            o.Fn = Path.GetFileName(cf.Src);
                            string f = cf.Src;
                            o.Dst = targets[ci];
                            try
                            {
                                o.R = TexTool.Repack(options, f, o.Dst, plan, maxSize, mode, quality, maskSize, only, true,
                                                     null, presB, gmaskB, null, null, null);
                            }
                            catch (Exception ex)
                            {
                                // 连卡片都没读进来（权限/占用/坏文件）也要进失败清单
                                o.Err = ex.Message;
                            }
                            outs[ci] = o;
                        });

                    long tb = 0, ta = 0;
                    int nok = 0, nfail = 0, ncopy = 0;
                    var failList = new List<string>();
                    var skipList = new List<string>();
                    var partList = new List<string>();
                    foreach (var o in outs)
                    {
                        string fn = o.Fn;
                        if (o.Err != null)
                        {
                            Cli.W(string.Format("{0,-52} 失败 —— {1}", fn, o.Err));
                            failList.Add(fn + " —— 读取/处理时异常: " + o.Err);
                            nfail++;
                            continue;
                        }
                        var r = o.R;
                        string d = o.Dst;
                        presetHit += r.PresetMatched; presetMiss += r.PresetMissed.Count;
                        foreach (var sk in r.Skipped) partList.Add(fn + ": " + sk);
                        if (r.Rc == 3 || r.Rc == 6)
                        {
                            string why = string.IsNullOrEmpty(r.Reason) ? RepackResult.RcText(r.Rc) : r.Reason;
                            Cli.W(string.Format("{0,-52} 跳过（{1}）", fn, r.Rc == 6 ? "不是同款服装" : "无贴图"));
                            skipList.Add(fn + " —— " + why);
                            continue;
                        }
                        if (r.Rc != 0)
                        {
                            string why = string.IsNullOrEmpty(r.Reason) ? RepackResult.RcText(r.Rc) : r.Reason;
                            Cli.W(string.Format("{0,-52} 失败 —— {1}", fn, why));
                            failList.Add(fn + " —— " + why);
                            nfail++;
                            continue;
                        }
                        if (r.Copied)
                        {
                            // 【处理不了的卡直接复制】复制出来的是**原卡**，不算压缩产物：
                            // 不进成功数、也不计体积（否则汇总里会出现"压了但 0%"的假象）。
                            ncopy++;
                            Cli.W(string.Format("{0,-52} 原样复制（处理不了的卡，体积不变）", fn));
                            continue;
                        }
                        string msg;
                        bool ok = r.Verified(out msg);
                        if (ok) nok++; else nfail++;
                        tb += r.CardBefore; ta += r.CardAfter;
                        if (!ok) failList.Add(fn + " —— 产出校验失败: " + msg);
                        Cli.W(string.Format("{0,-52} {1,11} {2,11} {3,7:0.0}% jpg={4,-4} {5}",
                            fn, r.CardBefore, r.CardAfter,
                            100.0 * r.CardAfter / Math.Max(1, r.CardBefore), r.NJpg, ok ? "PASS" : "FAIL " + msg));
                    }
                    if (ncopy > 0) Cli.W(string.Format("其中 {0} 张是「处理不了的卡 → 原样复制」（未压缩，不计入上面的体积）。", ncopy));
                    Cli.W(string.Format("合计：成功 {0} / 失败 {1}；{2} -> {3}（{4:0.0}%）",
                        nok, nfail, tb, ta, 100.0 * ta / Math.Max(1, tb)));
                    if (presB != null)
                        Cli.W(string.Format("预设落地：命中 {0} 张单贴图规则；未匹配 {1} 张（换版本/换材质的卡会少一些，属正常）",
                            presetHit, presetMiss));
                    TexTool.PrintSummary(Cli.W, nok, skipList.Count, nfail, tb, ta, skipList, failList, partList);
                    Cli.W("输出目录: " + outDir);
                    return nfail > 0 ? 1 : 0;
                }

                if (cmd == "info")
                {
                    if (a.Count < 2) { Usage(); return 1; }
                    for (int i = 1; i < a.Count; i++)
                    {
                        ScanResult s = null;
                        try { s = TexTool.Scan(a[i]); } catch { }
                        Cli.W(TexTool.Describe(a[i], s, Card.ReadInfo(TexTool.Peek(a[i]))));
                    }
                    return 0;
                }

                if (cmd == "hdrtest")
                {
                    // 自检 Radiance RGBE 编解码：解码 → 同尺寸重编码 → 再解码，浮点必须逐位相同
                    if (a.Count < 2) { Usage(); return 1; }
                    byte[] raw = File.ReadAllBytes(a[1]);
                    Cli.W("isHdr=" + Hdr.IsHdr(raw) + " bytes=" + raw.Length);
                    int pw, ph;
                    Cli.W("peek=" + (Hdr.PeekSize(raw, out pw, out ph) ? pw + "x" + ph : "失败"));
                    var im = Hdr.Decode(raw);
                    double sum = 0, mx = double.MinValue, mn = double.MaxValue;
                    for (int i = 0; i < im.Rgb.Length; i++)
                    {
                        double v = im.Rgb[i];
                        sum += v; if (v > mx) mx = v; if (v < mn) mn = v;
                    }
                    Cli.W(string.Format("decode {0}x{1}  mean={2:0.000000} min={3:0.000000} max={4:0.0000} sum={5:0.0000}",
                        im.W, im.H, sum / im.Rgb.Length, mn, mx, sum));
                    var re = Hdr.Encode(im);
                    var im2 = Hdr.Decode(re);
                    bool same = im2.W == im.W && im2.H == im.H && im2.Rgb.Length == im.Rgb.Length;
                    int bad = 0;
                    if (same) for (int i = 0; i < im.Rgb.Length; i++) if (im.Rgb[i] != im2.Rgb[i]) bad++;
                    Cli.W(string.Format("roundtrip 同尺寸重编码: {0}（差异 {1} 个分量）编码后 {2} 字节（原 {3}）",
                        bad == 0 ? "逐位相同" : "不一致", bad, re.Length, raw.Length));
                    if (a.Count > 2)
                    {
                        int cap = a.Count > 3 ? int.Parse(a[3]) : 1024;
                        double sc = Math.Min(1.0, (double)cap / Math.Max(im.W, im.H));
                        var sm = Hdr.ResizeBox(im, Math.Max(1, (int)Math.Round(im.W * sc)), Math.Max(1, (int)Math.Round(im.H * sc)));
                        var enc = Hdr.Encode(sm);
                        var back = Hdr.Decode(enc);
                        double s2 = 0;
                        for (int i = 0; i < back.Rgb.Length; i++) s2 += back.Rgb[i];
                        Cli.W(string.Format("resize -> {0}x{1}  {2} 字节（再解码 {3}x{4} ok，sum={5:0.0000}）",
                            sm.W, sm.H, enc.Length, back.W, back.H, s2));
                        File.WriteAllBytes(a[2], enc);
                        Cli.W("已写出 " + a[2]);
                    }
                    return 0;
                }

                Usage();
                return 1;
            }
            catch (Exception ex)
            {
                Cli.W("[X] " + ex);
                return 2;
            }
        }
    }

    static class PlanIo
    {
        /// <summary>plan.json &lt;-&gt; Dictionary&lt;class, Rule&gt;（BCL 的 System.Text.Json，无外部依赖）</summary>
        public static Dictionary<string, Rule> Load(string path)
        {
            var plan = new Dictionary<string, Rule>();
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8)))
            {
                foreach (var p in doc.RootElement.EnumerateObject())
                    plan[p.Name] = TexTool.ReadRule(p.Value);
            }
            return plan;
        }

        public static void Save(Dictionary<string, Rule> plan, string path)
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            int i = 0;
            foreach (var kv in plan)
            {
                sb.AppendFormat("  \"{0}\": {{ \"format\": \"{1}\", \"size\": {2}{3} }}{4}\n",
                    kv.Key, kv.Value.Format, kv.Value.Size, TexTool.RuleExtraJson(kv.Value),
                    ++i < plan.Count ? "," : "");
            }
            sb.Append("}\n");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
    }
}

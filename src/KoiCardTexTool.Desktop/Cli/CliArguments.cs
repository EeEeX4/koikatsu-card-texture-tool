using System;
using System.Collections.Generic;
using System.IO;

namespace KoiCardTexTool
{
    internal static class CliArguments
    {
        internal static bool IsAllDigits(string s)
        {
            if (s.Length == 0) return false;
            foreach (char c in s) if (c < '0' || c > '9') return false;
            return true;
        }

        internal static int CountParts(TexTool.PartsScan ps)
        {
            int n = 0;
            foreach (var p in ps.Parts) if (p.Tex.Count > 0) n++;
            return n;
        }

        /// <summary>解析 slots=0:auto:1024,1:png:512,1003:jpeg:512（部位:格式:最大边）。
        /// slot 也可以写名字里的关键词（top/bot/bra/shorts/gloves/panst/socks/shoes_inner/shoes_outer）。
        /// 只写部位名时默认 auto/1024。返回 null = 没给 slots=，走原来的类型表流程。</summary>
        internal static Dictionary<int, Rule> ParseSlotRules(List<string> args)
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
        internal static string NormFmt(string s)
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
        internal static int NormSize(string s, int dflt)
        {
            string t = (s ?? "").Trim();
            if (t.Length == 0) return dflt;
            if (t == "不缩放" || t == "原尺寸" || t == "无") return 0;
            int n;
            return int.TryParse(t, out n) ? n : dflt;
        }

        /// <summary>批处理并行度：jobs=N &gt; 环境变量 KOITEX_JOBS &gt; 默认 min(4, 核数)。
        /// 不直接按核数开，是因为并发数真正受**内存**限制（一张 200 MB 的卡峰值约 1.1 GB）。</summary>
        internal static int ParseJobs(List<string> args, int cardCount)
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

        /// <summary>groups=body / groups=0,5 / groups=all → 组掩码（位 g = 第 g 组，0=角色本体）。
        /// 0 表示不限制。用掩码而不是"展开成部位规则"，这样组内的规则仍按类型表/参数走。</summary>
        internal static int ParseGroupMask(List<string> args)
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
        internal static Dictionary<int, Rule> ExpandGroups(List<string> args, string cardPath, Dictionary<int, Rule> cur)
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
        internal static string PresetJsonArg(List<string> args)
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
        internal static TexTool.Preset ParsePresetArg(List<string> args)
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
        internal static bool SlotRulesWantsAll(List<string> args)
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
        internal static int SlotKeyFromToken(string tok)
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

        internal static (int textureLimit, AdaptiveMode? adaptive, int memoryMiB) ParseLimits(List<string> a)
        {
            bool batch = a[0].Equals("batch", StringComparison.OrdinalIgnoreCase);
            int memoryMiB = 0;
            int textureLimit = 0;
            AdaptiveMode? adaptive = null;
            for (int i = a.Count - 1; i >= (batch ? 2 : 3); i--)
            {
                if (a[i].StartsWith("memorymb=", StringComparison.OrdinalIgnoreCase))
                {
                    if (!batch || memoryMiB != 0 || !int.TryParse(a[i].Substring(9), out memoryMiB)
                        || memoryMiB is < 128 or > 8192)
                        throw new ArgumentException("memorymb 仅适用于 batch，取值 128..8192 MiB，且只能指定一次");
                    a.RemoveAt(i);
                    continue;
                }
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
            return (textureLimit, adaptive, memoryMiB);
        }
    }
}

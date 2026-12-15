using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KoiCardTexTool
{
    // Command-line and WPF readers share the original JSON and embedded PNG format.
    static class PresetIo
    {
        public const string Marker = "KoiCardTexToolPreset1";

        public static string ReadJson(string path)
        {
            try
            {
                byte[] head = ReadHead(path, 32 * 1024 * 1024);
                int json = PayloadOffset(head);
                if (json > 0)
                {
                    int len = BitConverter.ToInt32(head, json - 4);
                    if (len <= 0) return null;
                    if (json + len <= head.Length) return Encoding.UTF8.GetString(head, json, len);
                    // 载荷比读到的头还长：按长度重新整份读
                    var all = File.ReadAllBytes(path);
                    int off = PayloadOffset(all);
                    if (off <= 0) return null;
                    len = BitConverter.ToInt32(all, off - 4);
                    if (len <= 0 || off + len > all.Length) return null;
                    return Encoding.UTF8.GetString(all, off, len);
                }
                return File.ReadAllText(path, Encoding.UTF8);      // 老式 .json 预设
            }
            catch { return null; }
        }

        /// <summary>文件里内嵌 JSON 的起始偏移；没有则 -1。只在头部里找标记，够用且不慢。</summary>
        static int PayloadOffset(byte[] b)
        {
            int end = 0;
            if (b.Length > 8 && b[0] == 0x89 && b[1] == 0x50) end = Card.PngEnd(b);
            int from = end > 0 ? end : 0;
            var mk = Encoding.ASCII.GetBytes(Marker);
            for (int i = from; i + mk.Length + 4 <= b.Length; i++)
            {
                if (b[i] != mk[0]) continue;
                bool ok = true;
                for (int k = 1; k < mk.Length; k++) if (b[i + k] != mk[k]) { ok = false; break; }
                if (!ok) continue;
                int off = i + mk.Length + 4;                 // 跳过标记 + int32 长度
                int len = BitConverter.ToInt32(b, i + mk.Length);
                if (len > 0 && off + len <= b.Length) return off;   // 长度对得上才认
            }
            return -1;
        }

        static byte[] ReadHead(string path, int max)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int n = (int)Math.Min(max, fs.Length);
                var buf = new byte[n];
                int got = 0;
                while (got < n)
                {
                    int r = fs.Read(buf, got, n - got);
                    if (r <= 0) break;
                    got += r;
                }
                if (got == n) return buf;
                var small = new byte[got];
                Array.Copy(buf, small, got);
                return small;
            }
        }

        /// <summary>从预设 JSON 里读出批量页需要的类型表 + 质量 + 保护 alpha。</summary>
        public static bool TryReadPlan(string json, out Dictionary<string, Rule> plan, out int quality, out bool protect)
        {
            bool ca; string sh;
            return TryReadPlanEx(json, out plan, out quality, out protect, out ca, out sh);
        }

        /// <summary>带"处理开关"的版本：colorArea / sharpen 决定彩色贴图是否也走面积平均+边缘感知锐化
        /// （「性能」预设靠这两个字段与「质量/仅优化」区分开；老预设没有这两个字段 → 取默认 = 不开）。
        /// v2.32：colorArea 的默认值已经从 false 改成 true（见 Resample.ColorMode），
        /// 需要区分"预设里写着 false"和"老预设根本没这个字段"的调用方请用下面那个带
        /// colorAreaSeen 的重载。</summary>
        public static bool TryReadPlanEx(string json, out Dictionary<string, Rule> plan, out int quality,
                                         out bool protect, out bool colorArea, out string sharpen)
        {
            bool seen;
            return TryReadPlanEx(json, out plan, out quality, out protect, out colorArea, out sharpen, out seen);
        }

        /// <summary>v2.32：额外报出「colorArea 字段到底在不在预设里」。
        ///
        /// 为什么需要：2.32 把这条的默认值从 false 翻成 true。老预设**根本没有这个字段**，
        /// 如果调用方照单全收 out 出来的默认值 false，「选中一个老预设」就会把新默认悄悄关掉。
        /// 命令行那条路本来就是"字段不在就不覆盖"（Program.cs 里看 caSeen），
        /// 界面必须和命令行一致，所以把"在不在"报出来。
        /// 和 sharpenModeExplicit 是同一套思路：老预设自动迁移到当前默认，用户明确写过的才照收。</summary>
        public static bool TryReadPlanEx(string json, out Dictionary<string, Rule> plan, out int quality,
                                         out bool protect, out bool colorArea, out string sharpen,
                                         out bool colorAreaSeen)
        {
            plan = new Dictionary<string, Rule>();
            quality = 90; protect = true; colorArea = false; sharpen = "";
            colorAreaSeen = false;
            try
            {
                using (var doc = System.Text.Json.JsonDocument.Parse(json))
                {
                    var root = doc.RootElement;
                    System.Text.Json.JsonElement v;
                    if (root.TryGetProperty("quality", out v) && v.ValueKind == System.Text.Json.JsonValueKind.Number)
                        quality = v.GetInt32();
                    if (root.TryGetProperty("protectAlpha", out v) &&
                        (v.ValueKind == System.Text.Json.JsonValueKind.True || v.ValueKind == System.Text.Json.JsonValueKind.False))
                        protect = v.GetBoolean();
                    if (root.TryGetProperty("colorArea", out v) &&
                        (v.ValueKind == System.Text.Json.JsonValueKind.True || v.ValueKind == System.Text.Json.JsonValueKind.False))
                    { colorArea = v.GetBoolean(); colorAreaSeen = true; }
                    if (root.TryGetProperty("sharpen", out v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                        sharpen = v.GetString();
                    if (root.TryGetProperty("plan", out v) && v.ValueKind == System.Text.Json.JsonValueKind.Object)
                        foreach (var p in v.EnumerateObject())
                            plan[p.Name] = PresetCodec.ReadRule(p.Value);
                    return plan.Count > 0;
                }
            }
            catch { return false; }
        }

        /// <summary>读预设里的「锐化强度 / 锐化方式」。
        ///
        /// **关于"谁说了算"**：`sharpenMode` 从 2.15 起才写进预设，而 2.15/2.16 的默认是 `edge` ——
        /// 所以那时候存下来的预设里写着 `edge` 的，多半只是"当时默认值"，不是用户真的挑过。
        /// 2.17 把默认换成 `cas` 之后，如果照单全收就会把这些老预设永远钉在 `edge` 上。
        ///
        /// 因此 2.17 起额外写一个 `sharpenModeExplicit` 标记：
        ///   · 标记为 true（用户在界面上动过方式下拉框 / 命令行写过 sharpcas=）→ 按预设里的值走；
        ///   · 没有标记、或标记为 false（老预设）→ **不覆盖**当前值（= 跟随当前默认）。
        /// 这样老预设就自动"迁移"到新默认，而用户明确选过的不会被悄悄改掉。</summary>
        public static bool TryReadSharpen(string json, out int pct, out string mode)
        {
            bool exp;
            return TryReadSharpenEx(json, out pct, out mode, out exp);
        }

        /// <summary>带「方式是否为用户明确指定」的版本。modeExplicit 表示调用方应不应该应用 mode。</summary>
        public static bool TryReadSharpenEx(string json, out int pct, out string mode, out bool modeExplicit)
        {
            pct = 100; mode = "edge"; modeExplicit = false;
            if (string.IsNullOrEmpty(json)) return false;
            try
            {
                using (var doc = System.Text.Json.JsonDocument.Parse(json))
                {
                    var root = doc.RootElement;
                    System.Text.Json.JsonElement v;
                    bool has = false;
                    if (root.TryGetProperty("sharpenPct", out v) && v.ValueKind == System.Text.Json.JsonValueKind.Number)
                    { pct = v.GetInt32(); has = true; }
                    if (root.TryGetProperty("sharpenMode", out v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                    { mode = v.GetString(); has = true; }
                    if (root.TryGetProperty("sharpenModeExplicit", out v) &&
                        (v.ValueKind == System.Text.Json.JsonValueKind.True || v.ValueKind == System.Text.Json.JsonValueKind.False))
                        modeExplicit = v.GetBoolean();
                    return has;
                }
            }
            catch { return false; }
        }

        /// <summary>读预设里的「独占贴图保护」设置。老预设没有这两个字段 → 返回 false（调用方保留界面上的当前值）。</summary>
        public static bool TryReadOwnProtect(string json, out bool ownProtect, out int ownMax)
        {
            ownProtect = true; ownMax = 4096;
            if (string.IsNullOrEmpty(json)) return false;
            try
            {
                using (var doc = System.Text.Json.JsonDocument.Parse(json))
                {
                    var root = doc.RootElement;
                    System.Text.Json.JsonElement v;
                    bool has = false;
                    if (root.TryGetProperty("ownProtect", out v) &&
                        (v.ValueKind == System.Text.Json.JsonValueKind.True || v.ValueKind == System.Text.Json.JsonValueKind.False))
                    { ownProtect = v.GetBoolean(); has = true; }
                    if (root.TryGetProperty("ownMax", out v) && v.ValueKind == System.Text.Json.JsonValueKind.Number)
                    { ownMax = v.GetInt32(); has = true; }
                    return has;
                }
            }
            catch { return false; }
        }
    }
}

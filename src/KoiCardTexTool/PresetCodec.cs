using System;
using System.IO;
using System.Text;
using static KoiCardTexTool.TexTool;

namespace KoiCardTexTool
{
    internal static class PresetCodec
    {
        /// <summary>把预设 JSON 读进来（System.Text.Json，无外部依赖）。</summary>
        internal static Preset Load(string path)
        {
            // 预设可能是「卡面 PNG + 内嵌 JSON」（PresetIo 存的），也可能是老的纯 .json
            string text = PresetIo.ReadJson(path);
            if (text == null) throw new IOException("读不出预设内容：" + path);
            return Parse(text);
        }

        /// <summary>从 JSON 文本读预设（PresetIo 也可以直接用）。</summary>
        internal static Preset Parse(string text)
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

        internal static Rule ReadRule(System.Text.Json.JsonElement o)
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
        internal static string RuleExtraJson(Rule r)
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
        internal static void Save(Preset pf, string path)
        {
            File.WriteAllText(path, Serialize(pf), new UTF8Encoding(false));
        }

        /// <summary>预设 → JSON 文本（PresetIo 包成「卡面 PNG + 内嵌 JSON」时要用）。</summary>
        internal static string Serialize(Preset pf)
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
    }
}

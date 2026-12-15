using System;
using System.Collections.Generic;
using System.IO;
using static KoiCardTexTool.CliArguments;

namespace KoiCardTexTool
{
    internal static class PresetCommands
    {
        internal static int Parts(List<string> a, CliOutput cli)
        {
            // 列出一张卡里每个部位有哪些贴图（与「按部位压缩」分页同一套数据）
            if (a.Count < 2) return cli.Usage();
            var ps = TexTool.ScanParts(a[1]);
            if (ps.Err.Length > 0) { cli.W("[X] " + ps.Err); return 2; }
            cli.W(string.Format("{0}：{1} 张贴图 / {2}，有贴图的部位 {3} 个",
                Path.GetFileName(a[1]), ps.NTex, TexTool.Human(ps.Bytes),
                CountParts(ps)));
            foreach (var pi in ps.Parts)
            {
                if (pi.Tex.Count == 0)
                {
                    cli.W(string.Format("  {0,-24} （这张卡没用到）", pi.Name));
                    continue;
                }
                cli.W(string.Format("  {0,-24} {1,3} 张 {2,11}  独享 {3} 张/{4,10}  材质 {5}",
                    pi.Name, pi.Tex.Count, TexTool.Human(pi.Bytes), pi.OwnCount,
                    TexTool.Human(pi.OwnBytes), pi.MatText));
                foreach (var t in pi.Tex)
                    cli.W(string.Format("        TexID {0,-5} {1,-10} {2,-7} {3,10} {4,-5} {5}",
                        t.Id, t.Cls, t.Dim > 0 ? t.Dim + "px" : "?", TexTool.Human(t.Bytes),
                        t.Fmt, t.Shared ? ("共享: " + t.SlotNames) : "独享"));
            }
            if (ps.Orphans.Count > 0)
            {
                cli.W(string.Format("  没被任何部位引用的贴图 {0} 张：", ps.Orphans.Count));
                foreach (var t in ps.Orphans)
                    cli.W(string.Format("        TexID {0,-5} {1,-10} {2,10}", t.Id, t.Cls, TexTool.Human(t.Bytes)));
            }
            return 0;
        }

        internal static int Preset(List<string> a, CliOutput cli)
        {
            // 建预设：preset <card> <out.json> [parts=top:auto:512,...] [tex=18:png:256,...] [source=...]
            if (a.Count < 3) return cli.Usage();
            string card = a[1], outJson = a[2];
            bool isCharaCard = Chara.IsCharaCard(TexTool.Peek(card));
            var pf = new TexTool.Preset { Source = Path.GetFileName(card), IsChara = isCharaCard };
            var ps0 = TexTool.ScanParts(card);
            if (ps0.Err.Length > 0) { cli.W("[X] " + ps0.Err); return 2; }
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
                        if (k < 0) { cli.W("[!] 认不出的部位：" + f[0]); continue; }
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
                        if (pt.Sigs.Count == 0) cli.W("[!] 卡片里没有 TexID " + id + "（这条也写进预设了，但套用时只能按编号认）");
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
            cli.W(string.Format("已写出预设 {0}：部位规则 {1} 条，单贴图规则 {2} 条，整卡签名指纹 {3} 个，通用设置 {4}",
                outJson, pf.Parts.Count, pf.Textures.Count, pf.SigSet.Count,
                pf.Uniform == null ? "（无）" : pf.Uniform.Format + (pf.Uniform.Size > 0 ? "/" + pf.Uniform.Size : "/不缩放")));
            foreach (var kv in pf.Parts)
                cli.W(string.Format("   部位 {0,-24} {1}{2}", Card.SlotName(kv.Key), kv.Value.Format,
                    kv.Value.Size > 0 ? "/" + kv.Value.Size : "/不缩放"));
            foreach (var t in pf.Textures)
                cli.W(string.Format("   贴图 TexID {0,-6} {1}{2}  签名 {3}", t.Id,
                    t.Rule.Format, t.Rule.Size > 0 ? "/" + t.Rule.Size : "/不缩放",
                    t.Sigs.Count > 0 ? string.Join(" ; ", t.Sigs.ToArray()) : "（无）"));
            return 0;
        }
    }
}

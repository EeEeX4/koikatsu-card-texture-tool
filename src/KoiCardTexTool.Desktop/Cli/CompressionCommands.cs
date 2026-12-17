using System;
using System.Collections.Generic;
using System.IO;
using static KoiCardTexTool.CliArguments;

namespace KoiCardTexTool
{
    internal static class CompressionCommands
    {
        internal static int Compress(List<string> a, CliOutput cli)
        {
            var (textureLimit, adaptive, _) = ParseLimits(a);
            if (a.Count < 3) return cli.Usage();
            string src = a[1], dst = a[2];
            var pos = a.GetRange(3, a.Count - 3);
            pos.RemoveAll(x => x.Contains('=') || x.Equals("force", StringComparison.OrdinalIgnoreCase));
            int maxSize = pos.Count > 0 ? int.Parse(pos[0]) : 1024;
            string mode = pos.Count > 1 ? pos[1].ToLowerInvariant() : "auto";
            int quality = pos.Count > 2 ? int.Parse(pos[2]) : 90;
            int maskSize = pos.Count > 3 ? int.Parse(pos[3]) : maxSize;
            List<string> only = null;
            for (int i = 3; i < a.Count; i++)
                if (a[i].ToLowerInvariant().StartsWith("only="))
                {
                    only = new List<string>();
                    foreach (var s in a[i].Substring(5).Split(','))
                        if (s.Trim().Length > 0) only.Add(s.Trim().ToLowerInvariant());
                }
            Dictionary<int, Rule> slotRules = ParseSlotRules(a);
            TexTool.Preset pres = ParsePresetArg(a);
            int gmask = ParseGroupMask(a);
            var options = CliProcessingOptions.Parse(a,
                new ProcessingOptions(1, textureLimit, adaptive ?? AdaptiveMode.Off), cli);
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
                    cli.W(string.Format("使用预设里的类型表（{0} 个类；未显式给 plan=）", pp.Count));
                }
            }
            var r = TexTool.RepackPrepared(options, src, dst, planC, maxSize, mode, quality, maskSize, only, true, slotRules, pres, gmask,
                                   delegate (string s) { cli.W(s); }, null, null);
            var partList1 = new List<string>();
            foreach (var sk in r.Skipped) partList1.Add(fname + ": " + sk);
            if (r.Rc == 0)
            {
                if (r.Copied)
                {
                    // 原样复制的卡不算"压缩成功"（体积没变），单独报一句
                    cli.W("本卡没有压缩：处理不了 → 已原样复制到输出目录（体积不变）。");
                    TexTool.PrintSummary(cli.W, 0, 0, 0, 0, 0, null, null, partList1);
                    cli.W("原样复制 1 张，不计入压缩收益。");
                    return 0;
                }
                bool ok = r.Verified(out string msg);
                cli.W(ok ? "[OK] 校验通过: " + msg : "[X] 校验失败: " + msg);
                TexTool.PrintSummary(cli.W, ok ? 1 : 0, 0, ok ? 0 : 1, r.CardBefore, r.CardAfter,
                    null, ok ? null : new List<string> { fname + " —— 产出校验失败: " + msg }, partList1);
                return ok ? 0 : 1;
            }
            string why = string.IsNullOrEmpty(r.Reason) ? RepackResult.RcText(r.Rc) : r.Reason;
            if (r.Rc == 6)
            {
                cli.W("[跳过] " + why + "（要强行压就加 force=1，会改用预设里的通用设置）");
                TexTool.PrintSummary(cli.W, 0, 1, 0, 0, 0,
                    new List<string> { fname + " —— " + why }, null, partList1);
                return 0;
            }
            cli.W("[X] 失败 —— " + why);
            TexTool.PrintSummary(cli.W, 0, r.Rc == 3 ? 1 : 0, r.Rc == 3 ? 0 : 1, 0, 0,
                r.Rc == 3 ? new List<string> { fname + " —— " + why } : null,
                r.Rc == 3 ? null : new List<string> { fname + " —— " + why }, partList1);
            return r.Rc;
        }
    }
}

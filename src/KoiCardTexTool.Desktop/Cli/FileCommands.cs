using System;
using System.Collections.Generic;
using System.IO;

namespace KoiCardTexTool
{
    internal static class FileCommands
    {
        internal static int Extract(List<string> a, CliOutput cli)
        {
            if (a.Count < 2) return cli.Usage();
            string input = a[1];
            if (!File.Exists(input) && !Directory.Exists(input))
            {
                cli.W("找不到输入：" + input);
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
            if (unknown.Count > 0) cli.W("忽略不认识的参数：" + string.Join(" ", unknown.ToArray()));
            string fmt = (opt.Format ?? "").Trim().ToLowerInvariant();
            if (fmt != "orig" && fmt != "png") { cli.W("format 只支持 orig / png"); return 1; }
            opt.Format = fmt;
            string purpose = (opt.Purpose ?? "").Trim().ToLowerInvariant();
            if (purpose != "all" && purpose != "clothes" && purpose != "accessory"
                && purpose != "body" && purpose != "referenced" && purpose != "orphan")
            {
                cli.W("purpose 只支持 all / clothes / accessory / body / referenced / orphan");
                return 1;
            }
            opt.Purpose = purpose;
            opt.OutDir = string.IsNullOrEmpty(outDir) ? TexTool.DefaultExportOut(input) : outDir;

            var cards = new List<string>();
            if (Directory.Exists(input))
            {
                foreach (var cf in TexTool.Enumerate(input, opt.OutDir, rec)) cards.Add(cf.Src);
                cli.W(string.Format("{0}: 共 {1} 个 .png（{2}子文件夹）", input, cards.Count, rec ? "含" : "不含"));
            }
            else cards.Add(input);
            if (cards.Count == 0) { cli.W("没有找到卡片。"); return 1; }

            cli.W(string.Format("导出贴图 → {0}（格式 {1}，用途 {2}，{3}）",
                opt.OutDir, opt.Format, opt.Purpose, opt.Overwrite ? "覆盖同名" : "跳过同名"));
            var res = TexTool.ExportCards(cards, opt, null, delegate (string s) { cli.W(s); });
            cli.W(string.Format("======== 导出汇总：卡片 {0} 张 / 贴图 {1} 张 / 跳过 {2} / 失败 {3}",
                res.Cards, res.Files, res.Skipped, res.Failed));
            cli.W(string.Format("用途：衣服 {0} 张 / 饰品 {1} 张 / 身体 {2} 张 / 未引用 {3} 张",
                res.Clothes, res.Accessory, res.Body, res.Orphan));
            cli.W(string.Format("写出 {0}；清单 {1}", TexTool.Human(res.Bytes), res.ManifestPath));
            if (res.Errors.Count > 0)
            {
                cli.W("错误：");
                for (int i = 0; i < res.Errors.Count && i < 30; i++) cli.W("  " + res.Errors[i]);
                if (res.Errors.Count > 30) cli.W(string.Format("  …共 {0} 条，见日志", res.Errors.Count));
            }
            return res.Failed > 0 ? 1 : 0;
        }

        internal static int Delete(List<string> a, CliOutput cli)
        {
            if (a.Count < 3) return cli.Usage();
            string input = a[1], output = a[2];
            if (!File.Exists(input)) { cli.W("找不到输入卡：" + input); return 1; }
            string idSpec = null;
            bool overwrite = false;
            for (int i = 3; i < a.Count; i++)
            {
                string low = a[i].ToLowerInvariant();
                if (low.StartsWith("texids=")) { idSpec = a[i].Substring(7); continue; }
                if (low.StartsWith("overwrite=")) { overwrite = low.Substring(10) != "0"; continue; }
                cli.W("忽略不认识的参数：" + a[i]);
            }
            if (string.IsNullOrEmpty(idSpec))
            {
                cli.W("缺少 texids=（例如 texids=6,7 或 texids=orphans）");
                return 1;
            }
            bool same = string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase);
            if (same && !overwrite)
            {
                cli.W("输出与输入相同。要覆盖原卡请加 overwrite=1（建议先备份）。");
                return 1;
            }

            byte[] card;
            try { card = File.ReadAllBytes(input); }
            catch (Exception ex) { cli.W("读取失败：" + ex.Message); return 1; }

            var ids = new List<string>();
            if (idSpec.Trim().Equals("orphans", StringComparison.OrdinalIgnoreCase))
            {
                var ps = TexTool.ScanParts(input);
                if (!string.IsNullOrEmpty(ps.Err)) { cli.W("读卡失败：" + ps.Err); return 1; }
                foreach (var t in ps.Orphans) if (t.Id != null) ids.Add(t.Id.ToString());
                cli.W(string.Format("未引用贴图：{0} 张", ids.Count));
                if (ids.Count == 0) { cli.W("没有未引用贴图，未改动。"); return 0; }
            }
            else
            {
                foreach (var s in idSpec.Split(','))
                {
                    string t = s.Trim();
                    if (t.Length > 0) ids.Add(t);
                }
            }
            if (ids.Count == 0) { cli.W("没有指定要删除的 TexID"); return 1; }

            cli.W(string.Format("删除贴图：{0}（{1}）", input, string.Join(",", ids.ToArray())));
            var res = TexTool.RemoveTextures(card, ids);
            if (!res.Ok) { cli.W("失败：" + res.Error); return 1; }
            foreach (var w in res.Warnings) cli.W("警告：" + w);
            if (res.Missing.Count > 0) cli.W("卡里没找到：" + string.Join(",", res.Missing.ToArray()));
            cli.W(string.Format("字典删除 {0} 张 / 绑定引用删除 {1} 条", res.Removed, res.RemovedRefs));
            cli.W(string.Format("卡片 {0} → {1}", TexTool.Human(res.BytesBefore), TexTool.Human(res.BytesAfter)));

            CardOutput.Write(output, res.Bytes);
            var ps2 = TexTool.ScanParts(output);
            if (string.IsNullOrEmpty(ps2.Err))
                cli.W(string.Format("输出卡：{0} 张贴图 / {1}；未引用 {2} 张",
                    ps2.NTex, TexTool.Human(ps2.Bytes), ps2.Orphans.Count));
            else { cli.W("输出卡复检失败：" + ps2.Err); return 1; }
            return 0;
        }
    }
}

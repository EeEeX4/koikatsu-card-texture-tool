using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;

namespace KoiCardTexTool
{
    internal static class CardCommands
    {
        internal static int Check(List<string> a, CliOutput cli)
        {
            string cmd = a[0].ToLowerInvariant();
            if (a.Count != (cmd == "check" ? 2 : 3)) return cli.Usage();
            return CardDiagnostics.Run(a[1], cmd == "check" ? null : a[2], cli.W);
        }

        internal static int Scan(List<string> a, CliOutput cli)
        {
            if (a.Count < 2) return cli.Usage();
            bool rec = true;
            var paths = new List<string>();
            for (int i = 1; i < a.Count; i++)
            {
                if (a[i].ToLowerInvariant().StartsWith("recurse=")) { rec = a[i].Substring(8) != "0"; continue; }
                paths.Add(a[i]);
            }
            if (paths.Count == 0) return cli.Usage();
            int total = 0, failed = 0;
            bool anyDir = false;
            foreach (var p in paths)
            {
                // 目录就递归读（跳过 [zip] 输出目录），文件就直接扫
                var list = new List<string>();
                if (Directory.Exists(p))
                {
                    anyDir = true;
                    foreach (var cf in TexTool.DiscoverCards(p, TexTool.DefaultOut(p), rec, default,
                        (dir, ex) => { failed++; cli.W(dir + ": " + ex.Message); }))
                        list.Add(cf.Rel.Length > 0 ? Path.Combine(cf.Rel, Path.GetFileName(cf.Src)) : Path.GetFileName(cf.Src));
                    cli.W(string.Format("{0}: 共 {1} 个 .png（{2}子文件夹）", p, list.Count, rec ? "含" : "不含"));
                }
                else list.Add(p);
                foreach (var rel in list)
                {
                    string full = Directory.Exists(p) ? Path.Combine(p, rel) : rel;
                    ScanResult s;
                    try { s = TexTool.Scan(full); }
                    catch (Exception ex) { failed++; cli.W(rel + ": " + ex.Message); continue; }
                    if (s == null) { failed++; cli.W(rel + ": 不是卡片"); continue; }
                    total += s.NTex;
                    cli.W(string.Format("{0}: {1} 张贴图 / {2}", rel, s.NTex, TexTool.Human(s.Bytes)));
                    foreach (var c in Classes.Order)
                    {
                        long[] v;
                        if (s.Classes.TryGetValue(c, out v))
                            cli.W(string.Format("    {0,-10} {1,4} 张  {2,10}  最大 {3}px", c, v[0], TexTool.Human(v[1]), v[2]));
                    }
                }
            }
            if (anyDir || paths.Count > 1) cli.W(string.Format("合计 {0} 张贴图。", total));
            if (failed > 0) cli.W($"扫描失败 {failed} 项。");
            return failed == 0 ? 0 : 1;
        }

        internal static int Blk(List<string> a, CliOutput cli)
        {
            // 诊断：打印每张贴图的块状度（>0.5 视为疑似 JPEG 来源，即"脏源"）
            if (a.Count < 2) { cli.W("用法: blk <卡片> [阈值]"); return 1; }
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
                                cli.W(string.Format("TexID {0,-5} {1,-10} {2}x{3}  块状度 {4:F3} {5}",
                                    t.Id, t.Cls, bm.Width, bm.Height, bk, bk > 0.5 ? "← 脏源" : ""));
                            }
                            }
                        }
                    }
                    catch { }
                }
            cli.W(string.Format("共检查 {0} 张，块状度 > {1:F2} 的 {2} 张", done, thr, hit));
            return 0;
        }

        internal static int InspectCharacter(List<string> a, CliOutput cli)
        {
            // 列出人物卡的「角色本体 + 7 套换装 × 部位」，以及每处有多少张贴图
            if (a.Count < 2) return cli.Usage();
            for (int ci2 = 1; ci2 < a.Count; ci2++)
            {
                string path = a[ci2];
                if (!File.Exists(path)) { cli.W("!! 找不到 " + path); continue; }
                var psc = TexTool.ScanParts(path);
                if (psc.Err.Length > 0) { cli.W("[X] " + psc.Err); continue; }
                var info = Card.ReadInfo(TexTool.Peek(path));
                cli.W(string.Format("{0}  〖{1}〗  名称：{2}",
                    Path.GetFileName(path), info.Tag, info.Name));
                cli.W(string.Format("  {0} 张贴图 / {1}；卡片 {2}", psc.NTex, TexTool.Human(psc.Bytes),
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
                    cli.W(string.Format("  【{0}】{1} 个部位 / {2} 张 / {3}",
                        g < 0 ? "?" : Chara.GroupName(g), rows.Count, n, TexTool.Human(b)));
                    foreach (var pi in rows)
                        cli.W(string.Format("        {0,-34} {1,3} 张 {2,10}  材质 {3}",
                            Chara.IsCharaKey(pi.SlotKey) ? Card.SlotName(Chara.KeySlot(pi.SlotKey)) : pi.Name,
                            pi.Tex.Count, TexTool.Human(pi.Bytes), pi.MatText));
                }
                if (psc.Orphans.Count > 0)
                {
                    long ob = 0;
                    foreach (var t in psc.Orphans) ob += t.Bytes;
                    cli.W(string.Format("  没被任何材质引用的贴图 {0} 张 / {1}", psc.Orphans.Count, TexTool.Human(ob)));
                }
            }
            return 0;
        }

        internal static int Info(List<string> a, CliOutput cli)
        {
            if (a.Count < 2) return cli.Usage();
            for (int i = 1; i < a.Count; i++)
            {
                ScanResult s = null;
                try { s = TexTool.Scan(a[i]); } catch { }
                cli.W(TexTool.Describe(a[i], s, Card.ReadInfo(TexTool.Peek(a[i]))));
            }
            return 0;
        }
    }
}

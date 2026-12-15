using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace KoiCardTexTool
{
    public static partial class TexTool
    {
        // ---------------------------------------------------------------- 导出贴图（v1.1）
        // 把卡片里的贴图按原格式（或统一 PNG）写到磁盘，并生成 manifest.csv。
        // 只读操作：不改卡片、不改任何源文件。批量入口与 GUI 共用这一套，
        // 保证命令行与界面导出的文件名、清单、统计完全一致。

        /// <summary>导出选项。默认值 = 保持原格式 / 全部用途 / 按卡分目录 / 写清单。</summary>
        public sealed class ExportOptions
        {
            public string OutDir = "";
            /// <summary>orig = 原字节原扩展名；png = 统一转 PNG（HDR 做色调映射，EXR 不支持）。</summary>
            public string Format = "orig";
            /// <summary>all | clothes | accessory | body | referenced | orphan</summary>
            public string Purpose = "all";
            public bool Overwrite = false;
            /// <summary>true = 每张卡一个子目录（默认）；false = 全部平铺到输出目录。</summary>
            public bool PerCardFolder = true;
            public bool WriteManifest = true;
            /// <summary>非空时只导出这些 TexID（界面「导出选中贴图」用）；null = 全部。</summary>
            public HashSet<string> OnlyIds = null;
        }

        /// <summary>一次导出（可能多张卡）的统计。</summary>
        public sealed class ExportResult
        {
            public int Cards, Files, Skipped, Failed;
            public int Clothes, Accessory, Body, Orphan;
            public long Bytes;                       // 实际写出的字节
            public string ManifestPath = "";
            public readonly List<string> Errors = new List<string>();
            internal readonly List<string> Lines = new List<string>();
            public bool Any { get { return Files > 0; } }
        }

        /// <summary>批量导出的默认输出目录：文件夹 → 文件夹\_textures；单卡 → 父目录\_textures。
        /// 与压缩的 DefaultOut 一样，结果留在源目录旁边，但用独立名字，不和压缩输出混在一起。</summary>
        public static string DefaultExportOut(string inputPath)
        {
            if (Directory.Exists(inputPath))
            {
                string name = Path.GetFileName(inputPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (name.Length == 0) name = "cards";
                return Path.Combine(Path.GetFullPath(inputPath), "_textures");
            }
            string parent = Path.GetDirectoryName(Path.GetFullPath(inputPath));
            return Path.Combine(parent ?? ".", "_textures");
        }

        /// <summary>把卡号/文件名里不能出现在 Windows 文件名里的字符换掉。卡片名是用户起的，
        /// 出现过 "White&Deep_Blue 2" 这种带 & 的（合法），也见过带冒号的（不合法）。</summary>
        public static string SafeFileName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "card";
            var bad = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(Array.IndexOf(bad, c) >= 0 ? '_' : c);
            string r = sb.ToString().Trim().TrimEnd('.');
            return r.Length == 0 ? "card" : r;
        }

        /// <summary>导出多张卡（路径由调用方给，CLI 用 Enumerate、GUI 用当前选中）。
        /// 单张卡失败不打断整批；返回统计与错误清单。progress(本卡第几张, 本卡总数, 描述)。</summary>
        public static ExportResult ExportCards(IList<string> cards, ExportOptions opt,
                                               Action<int, int, string> progress, Action<string> log)
        {
            if (log == null) log = delegate (string s) { };
            var res = new ExportResult();
            if (opt == null) opt = new ExportOptions();
            if (string.IsNullOrEmpty(opt.OutDir)) opt.OutDir = cards.Count == 1 ? DefaultExportOut(cards[0]) : ".";
            Directory.CreateDirectory(opt.OutDir);
            MarkOut(opt.OutDir);                       // 下次批量扫描不会把贴图目录当卡片
            if (opt.WriteManifest) res.ManifestPath = Path.Combine(opt.OutDir, "manifest.csv");

            var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var input in cards)
            {
                string stem = SafeFileName(Path.GetFileNameWithoutExtension(input));
                names.TryGetValue(stem, out int count);
                names[stem] = count + 1;
            }
            var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var input in cards) sources.Add(Path.GetFullPath(input));
            foreach (var card in cards)
            {
                res.Cards++;
                var ps = ScanParts(card);
                if (!string.IsNullOrEmpty(ps.Err))
                {
                    res.Failed++;
                    string e = Path.GetFileName(card) + "：" + ps.Err;
                    res.Errors.Add(e);
                    log("[跳过卡] " + e);
                    continue;
                }
                string cardName = Path.GetFileNameWithoutExtension(card);
                string safeName = SafeFileName(cardName);
                if (names[safeName] > 1)
                {
                    var fingerprint = System.Security.Cryptography.SHA256.HashData(
                        Encoding.UTF8.GetBytes(Path.GetFullPath(card).ToUpperInvariant()));
                    cardName += "_" + Convert.ToHexString(fingerprint, 0, 6);
                }
                string dir = opt.PerCardFolder
                    ? Path.Combine(opt.OutDir, SafeFileName(cardName))
                    : opt.OutDir;
                try { Directory.CreateDirectory(dir); }
                catch (Exception ex)
                {
                    res.Failed++;
                    string e = cardName + "：无法创建输出目录 —— " + ex.Message;
                    res.Errors.Add(e);
                    log("[失败] " + e);
                    continue;
                }

                int n = 0, total = ps.All.Count;
                int wrote = 0, skipped = 0, failed = 0;
                foreach (var t in ps.All)
                {
                    n++;
                    EnsureUse(t);
                    if (opt.OnlyIds != null && !opt.OnlyIds.Contains(t.Id == null ? "" : t.Id.ToString())) continue;
                    if (!PurposeMatches(t.Use, opt.Purpose)) continue;
                    if (progress != null) progress(n, total, cardName + " / TexID " + t.Id);
                    try
                    {
                        byte[] raw = ps.Raw != null ? TextureBytes(ps.Raw, t.Id) : TextureBytes(card, t.Id);
                        if (raw == null)
                        {
                            failed++;
                            res.Errors.Add(cardName + " / TexID " + t.Id + "：取不到贴图字节");
                            continue;
                        }
                        byte[] outBytes = raw;
                        TexFmt fmt = Sniff(raw);
                        string ext = ExtFor(fmt);
                        if (string.Equals(opt.Format, "png", StringComparison.OrdinalIgnoreCase))
                        {
                            string err;
                            outBytes = ToPng(raw, out err);
                            if (outBytes == null)
                            {
                                failed++;
                                res.Errors.Add(cardName + " / TexID " + t.Id + "：" + err);
                                continue;
                            }
                            ext = ".png";
                        }
                        string file = string.Format("{0}_{1}_{2}{3}",
                            t.Id, t.Cls.Length == 0 ? "other" : t.Cls, UseTag(t), ext);
                        if (!opt.PerCardFolder) file = SafeFileName(cardName) + "_" + file;
                        string dst = Path.Combine(dir, file);
                        if (sources.Contains(Path.GetFullPath(dst)) || !assigned.Add(dst))
                            throw new IOException("导出目标路径冲突：" + dst);
                        bool exists = File.Exists(dst);
                        if (exists && !opt.Overwrite)
                        {
                            if (!File.ReadAllBytes(dst).AsSpan().SequenceEqual(outBytes))
                                throw new IOException("已有不同内容的同名文件，未覆盖：" + dst);
                            skipped++;
                        }
                        else
                        {
                            File.WriteAllBytes(dst, outBytes);
                            wrote++;
                            res.Files++;
                            res.Bytes += outBytes.Length;
                            if ((t.Use & TexUse.Clothes) != 0) res.Clothes++;
                            if ((t.Use & TexUse.Accessory) != 0) res.Accessory++;
                            if ((t.Use & TexUse.Body) != 0) res.Body++;
                            if (t.Use == TexUse.None) res.Orphan++;
                        }
                        // 清单行即使跳过也写：这样「全部已存在」的重复导出不会把清单清空；
                        // 合并逻辑会按 (card, TexID) 去重，旧行只在本次没扫到时保留。
                        if (opt.WriteManifest)
                        {
                            int w, h;
                            DimsOf(raw, out w, out h);
                            res.Lines.Add(string.Join(",", new[] {
                                Csv(cardName), Csv(t.Id == null ? "" : t.Id.ToString()), Csv(t.Cls),
                                Csv(UseToken(t.SlotKeys)), Csv(t.Fmt), w.ToString(), h.ToString(),
                                raw.Length.ToString(), outBytes.Length.ToString(),
                                Csv(t.SlotNames), Csv(MaterialsFor(ps, t)), Csv(t.Props),
                                Csv(Path.GetRelativePath(opt.OutDir, dst))
                            }));
                        }
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        res.Errors.Add(cardName + " / TexID " + t.Id + "：" + ex.Message);
                    }
                }
                res.Skipped += skipped;
                res.Failed += failed;
                log(string.Format("{0}：导出 {1} 张 / 跳过 {2} 张 / 失败 {3} 张（贴图共 {4} 张）",
                    cardName, wrote, skipped, failed, total));
            }

                if (opt.WriteManifest && res.ManifestPath.Length > 0)
                {
                    try { WriteManifestMerged(res.ManifestPath, res.Lines); }
                    catch (Exception ex)
                    {
                        res.Failed++;
                        res.Errors.Add("manifest.csv 写入失败：" + ex.Message);
                    }
                }
            return res;
        }

        /// <summary>用途过滤。未知值按 all 处理（CLI 会先校验参数，这里只是兜底）。</summary>
        public static bool PurposeMatches(TexUse u, string purpose)
        {
            string p = (purpose ?? "all").Trim().ToLowerInvariant();
            if (p.Length == 0 || p == "all") return true;
            if (p == "clothes") return (u & TexUse.Clothes) != 0;
            if (p == "accessory") return (u & TexUse.Accessory) != 0;
            if (p == "body") return (u & TexUse.Body) != 0;
            if (p == "referenced") return u != TexUse.None;
            if (p == "orphan") return u == TexUse.None;
            return true;
        }

        /// <summary>老的缓存/其它构造点可能没填 Use —— 用的时候现算一次，别显示空白。</summary>
        static void EnsureUse(PartTex t)
        {
            if (string.IsNullOrEmpty(t.UseText)) { t.Use = UseOf(t.SlotKeys); t.UseText = UseLabel(t.SlotKeys); }
        }

        /// <summary>文件名里的用途/槽位片段：clothes_top+bra、accessory_acc3、clothes+accessory_top+acc1、body、orphan。</summary>
        static string UseTag(PartTex t)
        {
            var u = t.Use;
            var parts = new List<string>();
            if ((u & TexUse.Clothes) != 0) parts.Add("clothes");
            if ((u & TexUse.Accessory) != 0) parts.Add("accessory");
            if ((u & TexUse.Body) != 0) parts.Add("body");
            if (parts.Count == 0) parts.Add("orphan");
            var slots = new List<string>();
            foreach (var k in t.SlotKeys)
            {
                int raw = Chara.IsCharaKey(k) ? Chara.KeySlot(k) : k;
                int ot = Card.SlotObjType(raw), sn = Card.SlotIndex(raw);
                string s = ot == Card.ObjClothes
                    ? (sn >= 0 && sn < Card.ClothesSlotTokens.Length ? Card.ClothesSlotTokens[sn] : "slot" + sn)
                    : (ot == Card.ObjAccessory ? "acc" + sn : "body" + sn);
                if (!slots.Contains(s)) slots.Add(s);
            }
            return string.Join("+", parts.ToArray()) + (slots.Count > 0 ? "_" + string.Join("+", slots.ToArray()) : "");
        }

        static string ExtFor(TexFmt f)
        {
            switch (f)
            {
                case TexFmt.Png: return ".png";
                case TexFmt.Jpeg: return ".jpg";
                case TexFmt.Hdr: return ".hdr";
                case TexFmt.Exr: return ".exr";
            }
            return ".bin";
        }

        /// <summary>统一转 PNG。HDR 走 LoadTextureImage 的色调映射；EXR 本工具解不了，明确报错而不是写出坏图。</summary>
        static byte[] ToPng(byte[] raw, out string err)
        {
            err = "";
            if (Sniff(raw) == TexFmt.Exr) { err = "EXR 暂不支持转 PNG（可先用 orig 原样导出）"; return null; }
            using (var img = LoadTextureImage(raw, out err))
            {
                if (img == null) return null;
                using (var ms = new MemoryStream())
                {
                    img.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        /// <summary>贴图宽高（清单用）。HDR 读头，PNG/JPEG 走 GDI+；其它格式返回 0。</summary>
        static void DimsOf(byte[] raw, out int w, out int h)
        {
            w = h = 0;
            if (raw == null || raw.Length == 0) return;
            var f = Sniff(raw);
            if (f == TexFmt.Hdr)
            {
                try { Hdr.PeekSize(raw, out w, out h); } catch { w = h = 0; }
                return;
            }
            if (f != TexFmt.Png && f != TexFmt.Jpeg) return;
            try
            {
                using (var im = Image.FromStream(new MemoryStream(raw, false), false, false))
                { w = im.Width; h = im.Height; }
            }
            catch { w = h = 0; }
        }

        /// <summary>这张贴图所属部位的材质名（去重、排序）；没有部位引用时为空串。</summary>
        static string MaterialsFor(PartsScan ps, PartTex t)
        {
            var set = new List<string>();
            foreach (var p in ps.Parts)
            {
                if (!t.SlotKeys.Contains(p.SlotKey)) continue;
                foreach (var m in p.Materials)
                    if (!set.Contains(m)) set.Add(m);
            }
            set.Sort(StringComparer.Ordinal);
            return string.Join(",", set.ToArray());
        }

        /// <summary>CSV 字段转义：逗号/引号/换行都包起来。</summary>
        static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>把本次导出行合并进已有 manifest：同一 (card, TexID) 用本次的覆盖，
        /// 旧清单里本次没扫到的行保留 —— 重复导出（尤其全部跳过同名）不会把清单清空。</summary>
        static void WriteManifestMerged(string path, List<string> lines)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var l in lines)
            {
                var f = ParseCsvLine(l);
                keys.Add(f.Count > 1 ? f[0] + "\u0001" + f[1] : l);
            }
            var merged = new List<string>();
            if (File.Exists(path))
            {
                try
                {
                    foreach (var old in File.ReadAllLines(path))
                    {
                        if (old.Length == 0) continue;
                        var f = ParseCsvLine(old);
                        string first = f.Count > 0 ? f[0].TrimStart('\ufeff') : "";
                        if (f.Count > 1 && first == "card" && f[1] == "texid") continue;   // 表头
                        string k = f.Count > 1 ? first + "\u0001" + f[1] : old;
                        if (keys.Contains(k)) continue;                                      // 本次重新写
                        merged.Add(old);
                    }
                }
                catch { }
            }
            merged.AddRange(lines);
            var sb = new StringBuilder();
            sb.AppendLine("card,texid,class,use,format,width,height,bytes,out_bytes,slots,materials,properties,file");
            foreach (var l in merged) sb.AppendLine(l);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        /// <summary>最小 CSV 行解析（支持双引号包字段与 "" 转义），清单合并用。</summary>
        static List<string> ParseCsvLine(string line)
        {
            var res = new List<string>();
            var sb = new StringBuilder();
            bool q = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (q)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                        else q = false;
                    }
                    else sb.Append(c);
                }
                else
                {
                    if (c == '"') q = true;
                    else if (c == ',') { res.Add(sb.ToString()); sb.Length = 0; }
                    else sb.Append(c);
                }
            }
            res.Add(sb.ToString());
            return res;
        }
    }
}

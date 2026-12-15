using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KoiCardTexTool
{
    public static partial class TexTool
    {
        /// <summary>一张待处理卡片：Src = 完整路径，Rel = 相对输入根的子目录（"" = 顶层）。
        /// Rel 用来把输出按同样的目录结构摆回去。</summary>
        public class CardFile
        {
            public string Src;
            public string Rel;
        }

        /// <summary>输出目录标记文件名：递归读取时，见到这个文件就认定"这是我上次的输出目录"，跳过。
        /// 光靠目录名（[zip]）只能认出默认命名；用户自定义的 out_dir 名字千奇百怪，必须留标记。</summary>
        public const string OutMarker = ".koicardtex-outdir";

        /// <summary>在输出目录里放标记（失败就算了，不影响压缩）。</summary>
        public static void MarkOut(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string p = Path.Combine(dir, OutMarker);
                if (!File.Exists(p))
                    File.WriteAllText(p, "这个目录是 KoiCardTexTool 的输出目录。\r\n"
                        + "递归读取时会跳过它，避免把压缩过的卡再压一遍。\r\n", new UTF8Encoding(false));
            }
            catch { }
        }

        /// <summary>收集 root 下的 .png（递归）。会跳过两类目录，防止把自己的产出再压一遍：
        /// ① outDir 子树（默认输出就在输入文件夹里面，不排除会无限套娃）；
        /// ② 带输出标记的目录，以及任何以 [zip] 结尾的目录（本工具的输出目录命名约定）。</summary>
        public static List<CardFile> Enumerate(string root, string outDir, bool recurse)
        {
            var list = new List<CardFile>();
            if (!Directory.Exists(root)) return list;
            string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string ex = string.IsNullOrEmpty(outDir)
                ? null : Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            WalkDir(rootFull, rootFull, ex, recurse, list);
            list.Sort(delegate (CardFile x, CardFile y)
            {
                return string.Compare(Path.Combine(x.Rel, Path.GetFileName(x.Src)),
                                      Path.Combine(y.Rel, Path.GetFileName(y.Src)),
                                      StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        static void WalkDir(string rootFull, string dir, string exclude, bool recurse, List<CardFile> list)
        {
            string[] fs;
            try { fs = Directory.GetFiles(dir, "*.png"); } catch { fs = new string[0]; }
            foreach (var f in fs)
            {
                string d = Path.GetDirectoryName(f) ?? rootFull;
                string rel = d.Length > rootFull.Length
                    ? d.Substring(rootFull.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    : "";
                list.Add(new CardFile { Src = f, Rel = rel });
            }
            if (!recurse) return;
            string[] ds;
            try { ds = Directory.GetDirectories(dir); } catch { return; }
            foreach (var d in ds)
            {
                if (Path.GetFileName(d).EndsWith("[zip]", StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(Path.Combine(d, OutMarker))) continue;      // 上次跑出来的输出目录
                string full = Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (exclude != null &&
                    (string.Equals(full, exclude, StringComparison.OrdinalIgnoreCase) ||
                     full.StartsWith(exclude + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    continue;
                WalkDir(rootFull, d, exclude, recurse, list);
            }
        }

        /// <summary>输入文件夹 X → 输出目录 ``X\X[zip]``（结果留在源文件夹内部，源文件夹本身不乱）。
        /// 输入是文件时退回 ``父目录\压缩输出``。CLI 与 GUI 共用，保证两边默认值一致。</summary>
        public static string DefaultOut(string inputPath)
        {
            if (Directory.Exists(inputPath))
            {
                string name = Path.GetFileName(inputPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (name.Length == 0) name = "cards";       // 输入是 D:\ 这种根
                return Path.Combine(inputPath, name + "[zip]");
            }
            string parent = Path.GetDirectoryName(inputPath);
            return Path.Combine(parent ?? ".", "compressed");   // v1.0：默认输出目录改成英文
        }
    }
}

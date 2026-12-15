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

        internal const string DesktopOutputFolder = "KoiTexture-Output";

        public static List<CardFile> Enumerate(string root, string outDir, bool recurse) =>
            DiscoverCards(root, outDir, recurse, default, null);

        // Skip generated subtrees during traversal. An explicitly selected root still
        // works when it is a previous output or when its parent is the destination.
        internal static List<CardFile> DiscoverCards(string root, string outDir, bool recurse,
            System.Threading.CancellationToken token, Action<string, Exception> onError)
        {
            token.ThrowIfCancellationRequested();
            var files = new List<CardFile>();
            string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            string excluded = string.IsNullOrEmpty(outDir) ? null :
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(outDir));
            var pending = new Stack<string>();
            pending.Push(source);
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            while (pending.TryPop(out var dir))
            {
                token.ThrowIfCancellationRequested();
                string relative = dir == source ? "" : Path.GetRelativePath(source, dir);
                try
                {
                    foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options))
                    {
                        token.ThrowIfCancellationRequested();
                        if (entry is DirectoryInfo)
                        {
                            if (!recurse || entry.Name.EndsWith("[zip]", StringComparison.OrdinalIgnoreCase) ||
                                entry.Name.Equals(DesktopOutputFolder, StringComparison.OrdinalIgnoreCase) ||
                                entry.FullName.Equals(excluded, StringComparison.OrdinalIgnoreCase) ||
                                File.Exists(Path.Combine(entry.FullName, OutMarker))) continue;
                            pending.Push(entry.FullName);
                        }
                        else if (entry.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
                            files.Add(new CardFile { Src = entry.FullName, Rel = relative });
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    onError?.Invoke(dir, error);
                }
            }
            files.Sort((x, y) => StringComparer.OrdinalIgnoreCase.Compare(x.Src, y.Src));
            return files;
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

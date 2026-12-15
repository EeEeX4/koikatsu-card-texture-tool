using System;
using System.IO;

namespace KoiCardTexTool
{
    internal static class CardReader
    {
        internal static byte[] ReadAll(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long length = fs.Length;
                if (length > Array.MaxLength) throw new InvalidDataException("这张卡超过了工具可读取的大小。");
                var b = new byte[length];
                int off = 0;
                while (off < b.Length)
                {
                    int n = fs.Read(b, off, b.Length - off);
                    if (n <= 0) throw new EndOfStreamException("读取卡片时文件长度发生变化");
                    off += n;
                }
                if (fs.Length != length) throw new EndOfStreamException("读取卡片时文件长度发生变化");
                System.Threading.Interlocked.Increment(ref TexTool.FullReads);
                System.Threading.Interlocked.Add(ref TexTool.FullReadBytes, b.Length);
                return b;
            }
        }

        /// <summary>只读文件头部若干字节（判断卡种/读卡名用，不用把 270MB 全读进来）。</summary>
        internal static byte[] ReadHead(string path, int maxBytes)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int n = (int)Math.Min(maxBytes, fs.Length);
                    var b = new byte[n];
                    int off = 0;
                    while (off < n) { int k = fs.Read(b, off, n - off); if (k <= 0) break; off += k; }
                    if (off < n) Array.Resize(ref b, off);
                    return b;
                }
            }
            catch { return new byte[0]; }
        }

        // ---- 卡片字节缓存：扫描、缩略图预览、压缩可复用仍在内存中的原卡 ----
        // （人物卡动辄 230~270 MB，反复读盘会明显变慢；按 路径+修改时间+长度 判定有效性）
        static string cachePath;
        static long cacheTicks, cacheLen;
        static WeakReference<byte[]> cacheBytes;

        static readonly object cacheLock = new();
        internal static byte[] ReadAllCached(string path)
        {
            lock (cacheLock) return ReadCachedCore(path);
        }

        static byte[] ReadCachedCore(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                if (cacheBytes != null && path == cachePath && fi.LastWriteTimeUtc.Ticks == cacheTicks && fi.Length == cacheLen
                    && cacheBytes.TryGetTarget(out var cached))
                    return cached;
                var b = File.ReadAllBytes(path);
                System.Threading.Interlocked.Increment(ref TexTool.FullReads);
                System.Threading.Interlocked.Add(ref TexTool.FullReadBytes, b.Length);
                if (b.Length <= 400L * 1024 * 1024)          // 只缓存 400MB 以内，别把内存吃光
                {
                    cachePath = path; cacheTicks = fi.LastWriteTimeUtc.Ticks; cacheLen = fi.Length; cacheBytes = new(b);
                }
                else { cacheBytes = null; }
                return b;
            }
            catch { return ReadAll(path); }
        }

        /// <summary>读取整张卡片的原始字节。读取失败时返回空数组。</summary>
        internal static byte[] Peek(string path)
        {
            try { return ReadAll(path); }
            catch { return new byte[0]; }
        }

        /// <summary>只读**卡头**（默认前 1 MB）—— 判断"是不是卡片/哪种卡/卡名"只需要这一段。
        ///
        /// 为什么重要：卡里那个 PNG 缩略图的 IEND 实测都在 140~152 KB 处，
        /// 而 Card.ReadInfo 需要的 tag/版本/卡名/`§version` 全在它后面一点点。
        /// 以前这些判断一律走 Peek()（整读 270 MB），
        /// 而「导入时自动展开人物卡组过滤」一次要看 8 张卡 —— 那就是 2 GB 的读盘。
        /// 找不到 IEND（异常格式）时返回 null，调用方自己退回整读。</summary>
        internal static byte[] PeekHead(string path)
        {
            try
            {
                var b = ReadHead(path, 1 << 20);
                if (b.Length < 8) return null;
                return Card.PngEnd(b) < 0 ? null : b;
            }
            catch { return null; }
        }

        /// <summary>只要"是不是人物卡"：优先用卡头判断（读 1MB），判断不了才整读。</summary>
        internal static bool IsCharaCardFast(string path)
        {
            var h = PeekHead(path);
            if (h != null) return Chara.IsCharaCard(h);
            return Chara.IsCharaCard(Peek(path));
        }
    }
}

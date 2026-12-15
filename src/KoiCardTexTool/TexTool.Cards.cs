using System;

namespace KoiCardTexTool
{
    public static partial class TexTool
    {
        /// <summary>诊断用（v2.24）：整文件读取的次数与字节数 —— 用来定位"读卡慢"到底读了几遍。</summary>
        public static int FullReads;
        public static long FullReadBytes;

        /// <summary>只读文件头部若干字节（判断卡种/读卡名用，不用把 270MB 全读进来）。</summary>
        public static byte[] ReadHead(string path, int maxBytes) =>
            CardReader.ReadHead(path, maxBytes);

        public static byte[] ReadAllCached(string path) =>
            CardReader.ReadAllCached(path);

        /// <summary>读取整张卡片的原始字节。读取失败时返回空数组。</summary>
        public static byte[] Peek(string path) =>
            CardReader.Peek(path);

        /// <summary>只读**卡头**（默认前 1 MB）—— 判断"是不是卡片/哪种卡/卡名"只需要这一段。
        ///
        /// 为什么重要：卡里那个 PNG 缩略图的 IEND 实测都在 140~152 KB 处，
        /// 而 Card.ReadInfo 需要的 tag/版本/卡名/`§version` 全在它后面一点点。
        /// 以前这些判断一律走 Peek()（整读 270 MB），
        /// 而「导入时自动展开人物卡组过滤」一次要看 8 张卡 —— 那就是 2 GB 的读盘。
        /// 找不到 IEND（异常格式）时返回 null，调用方自己退回整读。</summary>
        public static byte[] PeekHead(string path) =>
            CardReader.PeekHead(path);

        /// <summary>只要"是不是人物卡"：优先用卡头判断（读 1MB），判断不了才整读。</summary>
        public static bool IsCharaCardFast(string path) =>
            CardReader.IsCharaCardFast(path);

        /// <summary>Structural check of a written card (mirrors the Python quick_verify).</summary>
        public static bool QuickVerify(string path, out string msg)
        {
            try
            {
                var document = CardDocument.Open(CardReader.ReadAll(path));
                return TextureVerifier.Verify(document.DictionaryMap, null, null, out msg);
            }
            catch (Exception ex) { msg = ex.Message; return false; }
        }
    }
}

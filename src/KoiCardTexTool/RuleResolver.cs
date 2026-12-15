using System;

namespace KoiCardTexTool
{
    internal static class RuleResolver
    {
        // Never discard the advanced options of a single match.
        internal static Rule Merge(Rule a, Rule b)
        {
            if (a == null) return b.Clone();
            return new Rule(Rank(b.Format) < Rank(a.Format) ? b.Format : a.Format,
                a.Size == 0 || b.Size == 0 ? 0 : Math.Max(a.Size, b.Size))
            {
                SharpenPct = MergePct(a.SharpenPct, b.SharpenPct),
                SharpenMode = a.SharpenMode == b.SharpenMode ? a.SharpenMode : "",
                GrayA = a.GrayA == b.GrayA ? a.GrayA : -1,
                Up = a.Up == b.Up ? a.Up : (a.Up < 0 || b.Up < 0 ? -1 : Math.Min(a.Up, b.Up))
            };
        }

        /// <summary>锐化强度合并：任一为 -1（跟随）→ 跟随；否则取较小者（保守）。
        /// 0 是有效值（明确"这张不锐化"），不能被当成"没设"。</summary>
        static int MergePct(int a, int b)
        {
            if (a < 0 || b < 0) return -1;
            return Math.Min(a, b);
        }

        /// <summary>格式的"保守程度"，数字越小越保守（越不容易掉画质）。</summary>
        static int Rank(string fmt)
        {
            if (fmt == "keep") return 0;
            if (fmt == "png") return 1;
            if (fmt == "auto") return 2;
            if (fmt == "jpeg" || fmt == "jpg") return 3;
            return 2;
        }

    }
}

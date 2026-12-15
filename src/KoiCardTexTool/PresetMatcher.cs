using System;
using static KoiCardTexTool.TexTool;

namespace KoiCardTexTool
{
    internal static class PresetMatcher
    {
        // Matching never copies a source file. The pipeline decides whether a rejected
        // card should be skipped or copied, and suppresses all writes for previews.
        internal static bool TryMatch(Preset preset, byte[] b, RepackResult res, Action<string> log,
            out bool uniformMode, out string skipHint)
        {
            uniformMode = false;
            skipHint = "";
            if (preset == null) return true;
            bool cardIsChara = Chara.IsCharaCard(b);
            if (preset.IsChara != cardIsChara)
            {
                // 种类都不同（人物卡预设套衣服卡 / 反之）→ 直接跳过，别硬套
                res.Reason = string.Format("预设是{0}，本卡是{1}",
                    preset.IsChara ? "人物卡预设" : "衣服卡预设", cardIsChara ? "人物卡" : "衣服卡");
                return false;
            }
            if (cardIsChara)
            {
                // 人物卡：预设的「组·部位」规则是通用的（哪套衣服、哪个部位），跟具体穿什么无关，
                // 不再做同款检测 —— 之前拿签名重叠度去比，两张不同角色卡只有 28.6%，会被误跳过。
                log("  [人物卡] 按预设的「组·部位」规则处理（人物卡之间不做同款检测）");
                return true;
            }

            double sc = preset.Score(Preset.CardSigs(b));
            res.OutfitScore = sc;
            if (sc < preset.MinMatch)
            {
                if (preset.ForceUniform && preset.Uniform != null && preset.Uniform.Format != "keep")
                {
                    uniformMode = true;
                    log(string.Format("  [不匹配服装] 与预设匹配度 {0:0.0}%（低于 {1:0.0}%）→ 按通用设置 {2}{3} 整卡压",
                        sc * 100, preset.MinMatch * 100, preset.Uniform.Format,
                        preset.Uniform.Size > 0 ? "/" + preset.Uniform.Size : "/不缩放"));
                    return true;
                }
                res.Reason = preset.ForceUniform
                    ? string.Format("与预设不是同款服装（匹配度 {0:0.0}%），且没有可用的通用设置", sc * 100)
                    : string.Format("与预设不是同款服装（匹配度 {0:0.0}%，要求 ≥{1:0.0}%）",
                                    sc * 100, preset.MinMatch * 100);
                skipHint = preset.ForceUniform
                    ? " —— 如要压，命令行加 force=1（改用预设里的通用设置）"
                    : " —— 如要原样保留这张卡，勾上「不匹配的服装直接复制到输出目录」";
                return false;
            }
            log(string.Format("  [同款] 与预设匹配度 {0:0.0}% ✓ 按预设的部位/单张贴图规则处理", sc * 100));
            return true;
        }
    }
}

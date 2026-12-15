using System;
using System.Collections.Generic;
using static KoiCardTexTool.TexTool;

namespace KoiCardTexTool
{
    internal static class RepackDiagnostics
    {
        internal static List<string> Collect(TexJob[] jobs, RepackResult res, Action<string> log)
        {
            var usedPresetTex = new List<string>();
            // Keep diagnostics in dictionary order regardless of worker completion order.
            for (int i = 0; i < jobs.Length; i++)
            {
                var j = jobs[i];
                foreach (var ln in j.Lines) log(ln);
                res.Metrics.Add(j.Metrics);
                res.Stats.Add(j.St);
                if (j.St.Fmt == "JPEG") res.NJpg++;
                else if (j.St.Fmt == "PNG") res.NPng++;
                else if (j.St.Fmt == "HDR") res.NHdr++;
                else if (j.St.Fmt == "keep") res.NKeep++;
                res.NSame += j.NSame; res.PngPacked += j.PngPacked; res.PngSaved += j.PngSaved;
                res.NKeepOpt += j.NKeepOpt; res.KeepOptSaved += j.KeepOptSaved;
                res.NOwnProtected += j.NOwnProtected;
                res.NShaderJpeg += j.NShaderJpeg;
                res.NForcedAlphaLost += j.NForcedAlphaLost;
                res.NGrayAlpha += j.NGrayAlpha; res.GrayAlphaSaved += j.GrayAlphaSaved;
                foreach (var g in j.GrayAlphaIds) res.GrayAlphaIds.Add(g);
                // v2.33 放大
                res.NUp += j.NUp; res.NUpBlockedData += j.NUpBlockedData; res.NUpBlockedCap += j.NUpBlockedCap;
                res.UpPixelsBefore += j.UpPixelsBefore; res.UpPixelsAfter += j.UpPixelsAfter;
                foreach (var u in j.UpIds) res.UpIds.Add(u);
                foreach (var s in j.Skipped) res.Skipped.Add(s);
                res.PresetMatched += j.PresetMatched;
                usedPresetTex.AddRange(j.UsedTex);
                res.TDecode += j.TDecode; res.TResize += j.TResize; res.TPng += j.TPng;
                res.TJpg += j.TJpg; res.TReopt += j.TReopt;
            }
            return usedPresetTex;
        }

        internal static void Report(RepackResult res, ProcessingOptions options, int quality, Preset preset,
            Dictionary<object, List<string>> texSigs, List<string> usedPresetTex, Action<string> log)
        {
            log(string.Format("{0,-10} {1,-9} {2,-11} {3,-11} {4,11} {5,11}  {6,-6} {7,-20} {8}",
                "id", "class", "before", "after", "bytes(in)", "bytes(out)", "fmt", "mode", "bound properties"));
            foreach (var s in res.Stats)
                log(string.Format("{0,-10} {1,-9} {2,-11} {3,-11} {4,11} {5,11}  {6,-6} {7,-20} {8}",
                    s.Id, s.Cls, s.Before, s.After, s.InBytes, s.OutBytes, s.Fmt, s.Mode,
                    s.Props.Length > 56 ? s.Props.Substring(0, 56) : s.Props));
            res.NTex = res.Stats.Count;
            if (preset != null && preset.Textures.Count > 0)
            {
                // 预设里哪些单贴图规则在本卡没落地（换版本/换材质时会有）——不静默吞掉
                foreach (var pt in preset.Textures)
                {
                    bool hit = usedPresetTex.Contains(pt.Id);
                    if (!hit && texSigs != null)
                        foreach (var s in pt.Sigs)
                            foreach (var kv in texSigs)
                                if (kv.Value.Contains(s)) { hit = true; break; }
                    if (!hit) res.PresetMissed.Add("TexID " + pt.Id + "（" + string.Join("；", pt.Sigs.ToArray()) + "）");
                }
                log(string.Format("预设：命中 {0} 张单贴图规则；未匹配 {1} 张{2}",
                    res.PresetMatched, res.PresetMissed.Count,
                    res.PresetMissed.Count > 0 ? " —— " + string.Join(" / ", res.PresetMissed.ToArray()) : ""));
            }
            log(string.Format("贴图 {0} 张：JPEG {1} / PNG {2} / HDR {3} / 原样 {4}（q{5}）",
                res.NTex, res.NJpg, res.NPng, res.NHdr, res.NKeep, quality));
            if (res.NSame > 0)
                log(string.Format("  （另有 {0} 张按规则重编码了，但没比原字节更小 → 保留原字节，卡片不会变大）", res.NSame));
            if (res.PngPacked > 0)
                log(string.Format("  （其中 {0} 张 PNG 换用自写编码器：自适应滤波 + zlib-ng，无损再省 {1}）",
                    res.PngPacked, Human(res.PngSaved)));
            if (res.NOwnProtected > 0)
                log(string.Format("  （其中 {0} 张是「独占贴图」（只被一个部位引用），已按 {1} 的放宽上限处理）",
                    res.NOwnProtected, options.ProtectOwnMax > 0 ? options.ProtectOwnMax + "px" : "原尺寸"));
            if (res.NKeepOpt > 0)
                log(string.Format("  （另有 {0} 张走「不经 GDI+ 的纯无损路径」：直接对原字节做无损再压缩+降通道，省 {1}，像素逐位不变）",
                    res.NKeepOpt, Human(res.KeepOptSaved)));
            var metrics = res.Metrics;
            int dAreaU = metrics.AreaUsed, dSharpU = metrics.SharpUsed;
            int dDen = metrics.Denoised, dDirt = metrics.DirtSeen;
            int dJpU = metrics.JpegUsed; long dJpS = metrics.JpegSaved;
            if (options.Denoise != "off")
                log(string.Format("  （降噪模式 {0}：命中脏源 {1} 张，实际降噪 {2} 张）",
                    options.Denoise, dDirt, dDen));
            if (dAreaU > 0)
                log(string.Format("  （其中 {0} 张数据贴图走了面积平均{1}）",
                    dAreaU, dSharpU > 0 ? " + 低分辨率域轻度锐化" : ""));
            if (dJpU > 0)
                log(string.Format("  （其中 {0} 张 JPEG 做了无损哈夫曼再优化，省 {1}，像素逐位不变）",
                    dJpU, Human(dJpS)));
            if (res.NGrayAlpha > 0)
                log(string.Format("  （另有 {0} 张是灰度/灰度+alpha，改成 2/1 通道无损存储，省 {1}：TexID {2}）",
                    res.NGrayAlpha, Human(res.GrayAlphaSaved), string.Join(", ", res.GrayAlphaIds.ToArray())));
            if (res.NUp > 0)
                log(string.Format("  【放大】{0} 张真放大了（{1} 核，像素 {2} -> {3}，{4:0.0} 倍）：TexID {5}",
                    res.NUp, options.UpKernel, res.UpPixelsBefore, res.UpPixelsAfter,
                    (double)res.UpPixelsAfter / Math.Max(1, res.UpPixelsBefore),
                    string.Join(", ", res.UpIds.ToArray())));
            if (res.NUpBlockedData > 0 || res.NUpBlockedCap > 0)
                log(string.Format("  【放大】被挡下 {0} 张（数据贴图 {1} 张——法线/掩罩/高度放大没有意义且体积 ×3；"
                    + "上限装不下 {2} 张——{3}）",
                    res.NUpBlockedData + res.NUpBlockedCap, res.NUpBlockedData, res.NUpBlockedCap,
                    options.UpCeiling > 0 ? "放大会越过「最大边」或 " + options.UpCeiling + "px 硬上限"
                                          : "放大会越过「最大边」"));
            log(string.Format("贴图载荷: {0} -> {1} 字节（{2:0.00} MB -> {3:0.00} MB）",
                res.PayloadBefore, res.PayloadAfter, res.PayloadBefore / 1048576.0, res.PayloadAfter / 1048576.0));
            log(string.Format("卡片: {0} -> {1} 字节（{2:0.0}%）", res.CardBefore, res.CardAfter,
                100.0 * res.CardAfter / Math.Max(1, res.CardBefore)));
            if (res.NShaderJpeg > 0)
                log(string.Format("  [测试] 强制转 JPEG {0} 张，其中 alpha 非平坦（**丢了 alpha**）{1} 张",
                    res.NShaderJpeg, res.NForcedAlphaLost));
            if (Environment.GetEnvironmentVariable("KOITEX_TIME") == "1")
            {
                double tot = res.TDecode + res.TResize + res.TPng + res.TJpg + res.TReopt;
                log("  [耗时] 解码+分析 " + res.TDecode.ToString("0") + "ms / 重采样 " + res.TResize.ToString("0")
                    + "ms / PNG编码 " + res.TPng.ToString("0") + "ms / JPEG编码 " + res.TJpg.ToString("0")
                    + "ms / 无损再优化 " + res.TReopt.ToString("0") + "ms / 打包 " + res.TPack.ToString("0")
                    + "ms ｜ 合计 " + tot.ToString("0") + "ms（贴图 " + res.NTex + " 张）");
                log("  [耗时·PNG内部] 解压 " + metrics.TInflate.ToString("0") + "ms / 反滤波+自适应滤波 "
                    + metrics.TFilter.ToString("0") + "ms / deflate " + metrics.TDeflate.ToString("0")
                    + "ms / 其余 " + (res.TReopt - metrics.TInflate - metrics.TFilter - metrics.TDeflate).ToString("0")
                    + "ms ｜ Recompress " + metrics.NRecomp + " 次，Pack " + metrics.NPack + " 次");
                log("  [耗时·PNG量] 送 deflate 扫描线 " + (metrics.TDeflateBytes / 1048576.0).ToString("0.0")
                    + " MB；灰度优先救回 " + metrics.GraySkippedColor + " 次（省掉整轮彩色版滤波+deflate）");
            }
        }
    }
}

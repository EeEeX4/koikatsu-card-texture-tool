using System;
using System.Collections.Generic;
using System.IO;
using static KoiCardTexTool.TexTool;

namespace KoiCardTexTool
{
    // One instance per card and pass. All mutable execution state is local to Run.
    internal sealed class RepackPipeline(ProcessingOptions options, string src, string dst,
        Dictionary<string, Rule> plan, int maxSize, string mode, int quality, int maskSize, List<string> only,
        Dictionary<int, Rule> requestedSlots, Preset preset, int charaGroupMask, Action<string> log,
        Action<int, int> progress, Func<bool> cancel, bool preview)
    {
        internal RepackResult Run(byte[] snapshot = null, PreviewCache cache = null)
        {
            var slotRules = requestedSlots;
            if (slotRules == null && preset != null && preset.Parts.Count > 0)
                slotRules = preset.Parts;
            var res = new RepackResult();
            byte[] b = snapshot ?? CardReader.ReadAll(src);
            res.CardBefore = b.Length;

            int end = Card.PngEnd(b);
            if (end < 0)
            {
                if (!preview && SkipCopy.TryCopy(src, dst, res, log, "不是卡片（没有 PNG/IEND 结构）", b, cancel, options.CopySkipped)) return res;
                log("不是卡片（没有 PNG/IEND 结构）: " + src);
                res.Rc = 2; res.Reason = RepackResult.RcText(2); return res;
            }

            CardDocument document;
            try { document = CardDocument.Open(b); }
            catch (InvalidDataException ex) when (!preview && options.CopySkipped)
            {
                // Only an input parse failure qualifies. Never turn cancellation,
                // write errors or failed output verification into successful copies.
                SkipCopy.TryCopy(src, dst, res, log, ex.Message, b, cancel, options.CopySkipped);
                return res;
            }
            if (!PresetMatcher.TryMatch(preset, b, res, log, out bool uniformMode, out string hint))
            {
                if (!preview && SkipCopy.TryCopy(src, dst, res, log, res.Reason, b, cancel, options.CopySkipped)) return res;
                res.Rc = 6;
                log("  [跳过] " + res.Reason + hint);
                return res;
            }

            var bin = document.DictionaryBin;
            var dic = document.DictionaryMap;
            if (dic == null)
            {
                res.Rc = 3; res.Reason = RepackResult.RcText(3);
                if (!preview && SkipCopy.TryCopy(src, dst, res, log, res.Reason, b, cancel, options.CopySkipped)) return res;
                return res;
            }

            var props = Card.TextureProperties(b);
            res.PayloadBefore = bin.Len;

            // 按部位/按组模式才需要：贴图 → 拥有它的键（衣服卡=槽位键，人物卡=组·部位键）
            // 「独占贴图保护」也需要它（要数一张贴图被几个部位引用），所以把它加进条件
            bool charaCard = Chara.IsCharaCard(b);
            Dictionary<object, List<int>> texSlots = null;
            Dictionary<object, List<string>> texSigs = null;
            if (slotRules != null || charaGroupMask != 0 || (preset != null && preset.Textures.Count > 0) || options.ProtectOwn)
            {
                texSlots = TexKeys(b, charaCard);
                if (charaCard && (slotRules != null || charaGroupMask != 0))
                    log(string.Format("  [人物卡] 角色本体 + {0} 套换装：{1} 张贴图 / {2} 个「组·部位」组合",
                        Chara.CoordNames.Length,
                        (texSlots.Count), CountKeys(texSlots)));
            }
            if (preset != null && preset.Textures.Count > 0)
                texSigs = SigMap(b, charaCard);
            Dictionary<object, List<string>> texShaders = options.NonalphaJpeg ? TexShaders(b) : null;   // 仅测试开关打开时才建
            var rules = new TextureRules(dic, props, plan, only, charaCard, charaGroupMask,
                texSlots, slotRules, preset, texSigs, uniformMode);
            var jobs = Encode(rules, dic.Keys.Count, b.Length, texSlots, texShaders, cache);
            var usedPresetTex = RepackDiagnostics.Collect(jobs, res, log);
            CardOutput.FinishRepack(document, jobs, res, dst, preview, cancel);
            RepackDiagnostics.Report(res, options, quality, preset, texSigs, usedPresetTex, log);
            res.Rc = 0;
            return res;
        }

        TexJob[] Encode(TextureRules rules, int total, int cardBytes, Dictionary<object, List<int>> texSlots,
            Dictionary<object, List<string>> texShaders, PreviewCache cache)
        {
            var (texN, rowWorkers) = options.Workers.ForCard(total, cardBytes, BatchScheduler.Available());
            if (texN > 1) log(string.Format("  贴图级并行：{0} 路（KOITEX_TEXJOBS / texjobs=N 可改）", texN));
            // Dispose all retained images before the writer assembles the card.
            using var sources = new RetrySources(64L * 1024 * 1024 / options.Workers.Cards);
            var encoder = new TextureEncoder(options, mode, maxSize, maskSize, quality, rowWorkers, texSlots, texShaders, sources, cache);
            var candidates = new TexJob[total];
            var jobs = TextureScheduler.Run(total, texN, (index, stopped) =>
            {
                var full = encoder.Encode(rules.Resolve(index), stopped);
                if (full == null || full.ErrorGain <= 0) return full;
                var baseline = full.Baseline;
                full.Baseline = null;
                candidates[index] = full;
                return baseline;
            }, progress, cancel);
            if (options.Adaptive == AdaptiveMode.Balanced)
                TextureBudget.Apply(jobs, candidates,
                    i => encoder.Encode(rules.Resolve(i), () => cancel?.Invoke() == true, candidates[i]), log, cancel);

            if (options.Adaptive == AdaptiveMode.Balanced)
                log($"  [reuse] decoded={sources.Hits} directPng={sources.DirectPngTrials}");
            return jobs;
        }

        /// <summary>统计出现了多少个不同的键（组·部位）。</summary>
        static int CountKeys(Dictionary<object, List<int>> d)
        {
            var s = new HashSet<int>();
            foreach (var kv in d) foreach (var k in kv.Value) s.Add(k);
            return s.Count;
        }
    }
}

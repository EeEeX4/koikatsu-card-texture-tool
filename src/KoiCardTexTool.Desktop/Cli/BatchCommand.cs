using System;
using System.Collections.Generic;
using System.IO;
using static KoiCardTexTool.CliArguments;

namespace KoiCardTexTool
{
    internal static class BatchCommand
    {
        internal static int Run(List<string> a, CliOutput cli)
        {
            var (textureLimit, adaptive, memoryMiB) = ParseLimits(a);
            if (a.Count < 2) return cli.Usage();
            string inDir = a[1];
            var pos = new List<string>();
            Dictionary<string, Rule> plan = null;
            string suffix = "[zip]";                 // 输出卡片名：原名[zip].png
            bool recurse = true;                     // 默认连子文件夹一起读
            for (int i = 2; i < a.Count; i++)
            {
                string low = a[i].ToLowerInvariant();
                if (low.StartsWith("plan=")) { plan = PlanIo.Load(a[i].Substring(5)); continue; }
                if (low.StartsWith("recurse=")) { recurse = a[i].Substring(8) != "0"; continue; }
                if (low.StartsWith("suffix=")) { suffix = a[i].Substring(7); continue; }
                if (low.StartsWith("preset=")) continue;          // 由 ParsePresetArg 统一读
                if (low.StartsWith("groups=") || low.StartsWith("jobs=")) continue;
                if (low.StartsWith("force=") || low == "force") continue;
                if (low.StartsWith("minmatch=")) continue;
                if (CliProcessingOptions.IsSwitch(low)) continue;
                pos.Add(a[i]);
            }
            if (!Directory.Exists(inDir)) { cli.W("输入目录不存在: " + inDir); return 1; }
            // 位置参数：out_dir(可省) max_size mode quality mask_size；纯数字的第一项按 max_size 认
            string outDir = null;
            if (pos.Count > 0 && !IsAllDigits(pos[0])) outDir = pos[0];
            int pi = outDir == null ? 0 : 1;
            if (outDir == null) outDir = TexTool.DefaultOut(inDir);
            int maxSize = pos.Count > pi ? int.Parse(pos[pi]) : 1024; pi++;
            string mode = pos.Count > pi ? pos[pi].ToLowerInvariant() : "auto"; pi++;
            int quality = pos.Count > pi ? int.Parse(pos[pi]) : 90; pi++;
            int maskSize = pos.Count > pi ? int.Parse(pos[pi]) : maxSize; pi++;
            List<string> only = null;
            if (mode == "maintex") { mode = "auto"; only = new List<string> { "maintex" }; }
            TexTool.Preset presB = ParsePresetArg(a);
            int gmaskB = ParseGroupMask(a);
            if (plan == null && presB != null)
            {
                string pj = PresetJsonArg(a);
                Dictionary<string, Rule> pp; int pq; bool ppa;
                if (!string.IsNullOrEmpty(pj) && PresetIo.TryReadPlan(pj, out pp, out pq, out ppa))
                {
                    plan = pp;
                    cli.W(string.Format("使用预设里的类型表（{0} 个类；未显式给 plan=）", pp.Count));
                }
            }
            if (presB != null)
                cli.W(string.Format("套用预设：{0}（部位规则 {1} 条，单贴图规则 {2} 条，来自 {3}）",
                    "", presB.Parts.Count, presB.Textures.Count, presB.Source));

            var unreadable = new List<string>();
            var cards = TexTool.DiscoverCards(inDir, outDir, recurse, default,
                (path, error) => unreadable.Add(path + " —— " + error.Message));
            var options = CliProcessingOptions.Parse(a, new ProcessingOptions(
                ParseJobs(a, cards.Count), textureLimit, adaptive ?? AdaptiveMode.Off, memoryMiB), cli);
            cli.W(string.Format("输入 {0}（{1}子文件夹）→ 输出 {2}",
                inDir, recurse ? "含" : "不含", outDir));
            cli.W(string.Format("找到 {0} 个 .png；输出名后缀 \"{1}\"", cards.Count, suffix));
            if (cards.Count == 0) cli.W("（没有 .png 可处理）");
            if (suffix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("文件名后缀无效");
            var sources = cards.ConvertAll(c => c.Src);
            var targets = cards.ConvertAll(c => Path.Combine(outDir, c.Rel,
                Path.GetFileNameWithoutExtension(c.Src) + suffix + ".png"));
            sources.AddRange(CommandLine.NamedInputs(a));
            CardOutput.CheckBatch(sources, targets);
            Directory.CreateDirectory(outDir);
            if (!CardOutput.Same(inDir, outDir)) TexTool.MarkOut(outDir);
            // ---- 卡级并行 ----
            // jobs 和 texjobs 是上限，实际并发由整批任务的 CPU 和内存预算决定。
            int jobs = options.Workers.Cards;
            if (jobs > 1)
                cli.W(string.Format("最多并行处理 {0} 张卡，按可用内存调整。可通过 jobs=N 限制并发。", jobs));
            var outs = new BatchRow[cards.Count];
            var progressLock = new object();
            int completed = 0, interval = Math.Max(1, cards.Count / 100);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            BatchScheduler.Run(cards.Count, options.Workers, index => cards[index].Src,
                delegate (int ci)
                {
                    string f = cards[ci].Src;
                    var o = new BatchRow { Fn = Path.Combine(cards[ci].Rel, Path.GetFileName(f)) };

                    try
                    {
                        o.Record(TexTool.RepackPrepared(options, f, targets[ci], plan, maxSize, mode, quality, maskSize, only, true,
                                             null, presB, gmaskB, null, null, null));
                    }
                    catch (Exception ex)
                    {
                        // 连卡片都没读进来（权限/占用/坏文件）也要进失败清单
                        o.Err = ex.Message;
                    }
                    outs[ci] = o;
                    // Keep the detailed report in input order, but signal liveness on long batches.
                    if (cards.Count > 1)
                    {
                        lock (progressLock)
                        {
                            completed++;
                            if (completed == 1 || completed == cards.Count || completed % interval == 0 ||
                                timer.Elapsed.TotalSeconds >= 10)
                            {
                                cli.W($"[进度] {completed}/{cards.Count} · 已处理 {o.Fn}");
                                timer.Restart();
                            }
                        }
                    }
                });
            int code = PrintReport(outs, presB != null, outDir, cli);
            foreach (string error in unreadable) cli.W("[未扫描目录] " + error);
            return unreadable.Count == 0 ? code : 1;
        }

        // Only keep the data needed for ordered reporting, not every texture's statistics.
        sealed class BatchRow
        {
            public string Fn, Err, Reason, Message;
            public int Rc, NJpg, PresetMatched, PresetMissCount;
            public bool Copied, Verified;
            public long CardBefore, CardAfter;
            public List<string> Skipped;

            public void Record(RepackResult result)
            {
                Rc = result.Rc;
                Reason = result.Reason;
                Copied = result.Copied;
                PresetMatched = result.PresetMatched;
                PresetMissCount = result.PresetMissed.Count;
                Skipped = result.Skipped;
                NJpg = result.NJpg;
                CardBefore = result.CardBefore;
                CardAfter = result.CardAfter;
                if (Rc == 0 && !Copied) Verified = result.Verified(out Message);
            }
        }

        static int PrintReport(BatchRow[] outs, bool hasPreset, string outDir, CliOutput cli)
        {
            int presetHit = 0, presetMiss = 0;
            long tb = 0, ta = 0;
            int nok = 0, nfail = 0, ncopy = 0;
            var failList = new List<string>();
            var skipList = new List<string>();
            var partList = new List<string>();
            foreach (var r in outs)
            {
                string fn = r.Fn;
                if (r.Err != null)
                {
                    cli.W(string.Format("{0,-52} 失败 —— {1}", fn, r.Err));
                    failList.Add(fn + " —— 读取/处理时异常: " + r.Err);
                    nfail++;
                    continue;
                }
                presetHit += r.PresetMatched; presetMiss += r.PresetMissCount;
                foreach (var sk in r.Skipped) partList.Add(fn + ": " + sk);
                if (r.Rc == 3 || r.Rc == 6)
                {
                    string why = string.IsNullOrEmpty(r.Reason) ? RepackResult.RcText(r.Rc) : r.Reason;
                    cli.W(string.Format("{0,-52} 跳过（{1}）", fn, r.Rc == 6 ? "不是同款服装" : "无贴图"));
                    skipList.Add(fn + " —— " + why);
                    continue;
                }
                if (r.Rc != 0)
                {
                    string why = string.IsNullOrEmpty(r.Reason) ? RepackResult.RcText(r.Rc) : r.Reason;
                    cli.W(string.Format("{0,-52} 失败 —— {1}", fn, why));
                    failList.Add(fn + " —— " + why);
                    nfail++;
                    continue;
                }
                if (r.Copied)
                {
                    // 【处理不了的卡直接复制】复制出来的是**原卡**，不算压缩产物：
                    // 不进成功数、也不计体积（否则汇总里会出现"压了但 0%"的假象）。
                    ncopy++;
                    cli.W(string.Format("{0,-52} 原样复制（处理不了的卡，体积不变）", fn));
                    continue;
                }
                string msg = r.Message;
                bool ok = r.Verified;
                if (ok) nok++; else nfail++;
                tb += r.CardBefore; ta += r.CardAfter;
                if (!ok) failList.Add(fn + " —— 产出校验失败: " + msg);
                cli.W(string.Format("{0,-52} {1,11} {2,11} {3,7:0.0}% jpg={4,-4} {5}",
                    fn, r.CardBefore, r.CardAfter,
                    100.0 * r.CardAfter / Math.Max(1, r.CardBefore), r.NJpg, ok ? "PASS" : "FAIL " + msg));
            }
            cli.W(string.Format("合计：成功 {0} / 失败 {1}；{2} -> {3}（{4:0.0}%）",
                nok, nfail, tb, ta, 100.0 * ta / Math.Max(1, tb)));
            if (hasPreset)
                cli.W(string.Format("预设落地：命中 {0} 张单贴图规则；未匹配 {1} 张（换版本/换材质的卡会少一些，属正常）",
                    presetHit, presetMiss));
            TexTool.PrintSummary(cli.W, nok, skipList.Count, nfail, tb, ta, skipList, failList, partList);
            if (ncopy > 0) cli.W($"原样复制 {ncopy} 张，不计入压缩收益。");
            cli.W("输出目录: " + outDir);
            return nfail > 0 ? 1 : 0;
        }
    }
}

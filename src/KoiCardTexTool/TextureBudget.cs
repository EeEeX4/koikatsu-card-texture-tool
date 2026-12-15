using System;
using System.Collections.Generic;

namespace KoiCardTexTool
{
    // One decision per texture, after final PNG/JPEG optimization. No shared worker state.
    internal static class TextureBudget
    {
        internal readonly record struct Offer(int Index, TexJob Job, long Cost, double Gain);

        internal readonly record struct Sample(int Edge, int Full, bool Flat, bool Gray, bool Half, bool Circle);

        // Interpolate encoded bytes against pixel area. Leave headroom for non-linear
        // compression. Only measured sizes participate in the final allocation.
        internal static int RetrySize(int edge, int full, long cost, long available)
        {
            int midpoint = edge + (full - edge) / 2;
            if (full - edge < 64 || edge <= 0 || cost <= 0 || available >= cost) return midpoint;
            double fraction = Math.Clamp(.84 * available / cost, 0, .8);
            double pixels = edge * (double)edge + fraction * (full - edge) * (full + edge);
            int target = (int)Math.Sqrt(pixels) / 32 * 32;
            return Math.Clamp(target, edge, full - 1);
        }

        internal static long Allowance(TexJob[] baseline)
        {
            long bytes = 0;
            foreach (var job in baseline)
                if (job.St.Fmt != "keep") bytes += job.St.OutBytes;
            return bytes / 4;
        }

        internal static void Apply(TexJob[] jobs, TexJob[] candidates, Func<int, TexJob> smaller,
                                   Action<string> log, Func<bool> cancel)
        {
            long limit = Allowance(jobs);
            var offers = new List<Offer>();
            for (int i = 0; i < jobs.Length; i++)
            {
                var candidate = candidates[i];
                if (candidate != null)
                    offers.Add(new Offer(i, candidate, candidate.St.OutBytes - jobs[i].St.OutBytes, candidate.ErrorGain));
            }
            if (offers.Count == 0) return;
            var baseline = (TexJob[])jobs.Clone();
            long remaining = Greedy(jobs, offers, limit);
            var alternatives = new List<Offer>();
            foreach (var offer in offers)
            {
                if (cancel?.Invoke() == true) throw new OperationCanceledException();
                int i = offer.Index;
                if (jobs[i] == offer.Job || remaining <= 0) continue;
                var sample = offer.Job.Sample;
                // Preserve the midpoint for marginal gains (below three times
                // the absolute MAE threshold). A small resize may lose the entire gain.
                offer.Job.RetryEdge = offer.Gain < 1.5 ? sample.Edge + (sample.Full - sample.Edge) / 2 :
                    RetrySize(sample.Edge, sample.Full, offer.Cost, remaining);
                if (sample.Edge > 0 && offer.Job.RetryEdge <= sample.Edge) continue;
                var trial = smaller(i) ?? throw new OperationCanceledException();
                if (trial.ErrorGain <= 0 || trial.Skipped.Count != 0)
                    CountWork(jobs[i], trial);
                else
                    alternatives.Add(new Offer(i, trial, trial.St.OutBytes - jobs[i].St.OutBytes, trial.ErrorGain));
            }
            remaining = Greedy(jobs, alternatives, remaining);
            remaining = Improve(jobs, baseline, offers, alternatives, limit, remaining, cancel);
            foreach (var alt in alternatives)
                if (jobs[alt.Index] != alt.Job) CountWork(jobs[alt.Index], alt.Job);
            int selected = 0;
            foreach (var offer in offers)
            {
                int i = offer.Index;
                var job = jobs[i];
                if (job != baseline[i]) CountWork(job, baseline[i]);
                if (job != offer.Job) CountWork(job, offer.Job);
                if (job.ErrorGain > 0) selected++;
                string choice = job == baseline[i] ? "base" : job == offer.Job ? "full" : "retry";
                job.St.Choice = choice;
                job.Lines.Add($"  [budget] TexID {job.Key} full={offer.Cost} fullGain={offer.Gain:F3} selected={job.St.After} cost={job.St.OutBytes - baseline[i].St.OutBytes} gain={job.ErrorGain:F3} choice={choice} retryEdge={offer.Job.RetryEdge} saved={job.St.InBytes - job.St.OutBytes}");
                candidates[i] = null;
            }
            log($"  [budget] extra={limit - remaining} limit={limit} selected={selected}/{offers.Count}");
        }

        internal static bool SourcePixels(TexJob job) =>
            job.St.Fmt is "orig" or "PNG*" or "JPEG*";

        // Preserve timings for discarded encodings, but only count selected output bytes.
        internal static void CountWork(TexJob winner, TexJob other)
        {
            winner.TDecode += other.TDecode;
            winner.TResize += other.TResize;
            winner.TPng += other.TPng;
            winner.TJpg += other.TJpg;
            winner.TReopt += other.TReopt;
            winner.Metrics.TInflate += other.Metrics.TInflate;
            winner.Metrics.TFilter += other.Metrics.TFilter;
            winner.Metrics.TDeflate += other.Metrics.TDeflate;
            winner.Metrics.TDeflateBytes += other.Metrics.TDeflateBytes;
        }

        // Keep only non-dominated (byte cost, total gain) pairs. The bounded fallback
        // avoids an exponential frontier on unusually large dictionaries.
        sealed record State(long Cost, double Gain, State Parent, Offer Pick);

        // Keep the feasible greedy solution on large inputs. No additional encodes
        // are requested here. Multiple sizes of one texture are mutually exclusive.
        internal static long Improve(TexJob[] jobs, TexJob[] baseline, List<Offer> full,
            List<Offer> retries, long limit, long remaining, Func<bool> cancel)
        {
            if (full.Count > 128) return remaining;
            var groups = new SortedDictionary<int, List<Offer>>();
            long minimum = 0;
            foreach (var item in full) groups.Add(item.Index, new List<Offer> { item });
            foreach (var item in retries) groups[item.Index].Add(item);
            foreach (var pair in groups)
            {
                pair.Value.Add(new Offer(pair.Key, baseline[pair.Key], 0, 0));
                pair.Value.Sort((a, b) => a.Cost.CompareTo(b.Cost));
                minimum += pair.Value[0].Cost;
            }
            var frontier = new List<State> { new State(minimum, 0, null, default) };
            foreach (var choices in groups.Values)
            {
                if (cancel?.Invoke() == true) throw new OperationCanceledException();
                var merged = new List<State>(frontier.Count * choices.Count);
                foreach (var item in choices)
                foreach (var prev in frontier)
                {
                    long cost = prev.Cost + item.Cost - choices[0].Cost;
                    if (cost > limit) break;
                    merged.Add(new State(cost, prev.Gain + item.Gain, prev, item));
                }
                merged.Sort((a, b) =>
                {
                    int byCost = a.Cost.CompareTo(b.Cost);
                    if (byCost != 0) return byCost;
                    int byGain = b.Gain.CompareTo(a.Gain);
                    return byGain != 0 ? byGain : a.Pick.Cost.CompareTo(b.Pick.Cost);
                });
                frontier.Clear();
                foreach (var state in merged)
                {
                    if (frontier.Count > 0 && frontier[^1].Gain >= state.Gain) continue;
                    frontier.Add(state);
                    if (frontier.Count > 2048) return remaining;
                }
            }
            var best = frontier[^1];
            double current = 0;
            foreach (int i in groups.Keys) current += jobs[i].ErrorGain;
            if (best.Gain < current || (best.Gain == current && best.Cost >= limit - remaining)) return remaining;
            for (var node = best; node.Parent != null; node = node.Parent)
                jobs[node.Pick.Index] = node.Pick.Job;
            return limit - best.Cost;
        }

        private static long Greedy(TexJob[] jobs, List<Offer> offers, long remaining)
        {
            // A single full-size offer per texture is tried first. Reduced trials are
            // offered only for rejected textures, so a choice cannot be charged twice.
            offers.Sort((a, b) =>
            {
                double sa = a.Cost <= 0 ? double.PositiveInfinity : a.Gain / a.Cost;
                double sb = b.Cost <= 0 ? double.PositiveInfinity : b.Gain / b.Cost;
                int order = sb.CompareTo(sa);
                return order != 0 ? order : a.Index.CompareTo(b.Index);
            });
            foreach (var offer in offers)
            {
                if (offer.Cost > remaining || offer.Gain <= 0) continue;
                jobs[offer.Index] = offer.Job;
                remaining -= offer.Cost;
            }
            return remaining;
        }
    }
}

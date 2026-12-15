using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace KoiCardTexTool
{
    // Lifetime: one immutable card and one plan. Only resolution changes between passes.
    // Cache encoded pixels, never mutable jobs, budget decisions, or cross-card state.
    internal sealed class PreviewCache
    {
        internal readonly record struct Key(int Offset, int Length, int Width, int Height, bool OriginalPng, bool Direct = false);
        readonly record struct Value(byte[] Bytes, string Format, string Before, string After, string Mode, bool PreferPacked);
        readonly Dictionary<Key, Value> entries = new();
        readonly Dictionary<(int Offset, AdaptiveMode Mode), Key> targets = new();
        readonly long limit;
        internal long Retained { get; private set; }
        internal int Hits { get; private set; }

        internal PreviewCache(long maxBytes = 32L * 1024 * 1024) => limit = maxBytes;

        // Project later output sizes while the compact pass still owns the decoded image.
        // Balanced colour trials must run even if the baseline image is cached.
        internal void RememberTarget(int offset, AdaptiveMode mode, Key key)
        {
            lock (entries)
                if (targets.Count < 8192) targets.TryAdd((offset, mode), key);
        }

        internal bool TryReuse(int offset, AdaptiveMode mode, TexJob job)
        {
            Key key;
            lock (entries)
                if (!targets.TryGetValue((offset, mode), out key)) return false;
            return TryUse(key, job);
        }

        internal bool TryUse(Key key, TexJob job)
        {
            lock (entries)
            {
                if (!entries.TryGetValue(key, out var item)) return false;
                job.Out = item.Bytes;
                job.St.OutBytes = item.Bytes?.Length ?? key.Length;
                job.St.Fmt = item.Format;
                job.St.Before = item.Before;
                job.St.After = item.After;
                job.St.Mode = item.Mode;
                job.St.PreferPacked = item.PreferPacked;
                Hits++;
                return true;
            }
        }

        internal void Store(Key key, TexJob job)
        {
            if (job.Skipped.Count != 0) return;
            int size = job.Out?.Length ?? 0;
            lock (entries)
            {
                if (entries.Count >= 4096 || size > limit - Retained) return;
                if (entries.TryAdd(key, new Value(job.Out, job.St.Fmt, job.St.Before, job.St.After, job.St.Mode, job.St.PreferPacked)))
                    Retained += size;
            }
        }
    }

    public static partial class TexTool
    {
        internal static RepackResult[] CompareSizes(string src, Dictionary<string, Rule> plan, int quality,
            int groups, ProcessingOptions settings, Action<int> starting, CancellationToken cancel,
            out int cacheHits, Action<int, int, int> progress = null)
        {
            cacheHits = 0;
            cancel.ThrowIfCancellationRequested();
            byte[] bytes = CardReader.ReadAll(src);
            var cache = new PreviewCache();
            var results = new RepackResult[3];
            for (int i = 0; i < results.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                starting?.Invoke(i);
                cancel.ThrowIfCancellationRequested();
                var options = settings.WithMode((AdaptiveMode)(i + 1));
                int pass = i;
                var result = new RepackPipeline(options, src, null, plan, 1024, "auto", quality, 1024, null, null,
                    null, groups, _ => { }, progress == null ? null : (done, total) => progress(pass, done, total),
                    () => cancel.IsCancellationRequested, true).Run(bytes, cache);
                cancel.ThrowIfCancellationRequested();
                if (result.Rc != 0) throw new InvalidDataException(result.Reason);
                results[i] = result;
            }
            cacheHits = cache.Hits;
            return results;
        }
    }
}

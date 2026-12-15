using System;
using System.Collections.Generic;
using System.IO;

namespace KoiCardTexTool
{
    public static partial class TexTool
    {
        // ---------------------------------------------------------------- 删除贴图（v1.1）
        // 物理删除：从 TextureDictionary 移除指定 TexID，同时把 MaterialTexturePropertyList
        // 里引用这些 TexID 的条目删掉。不重新序列化整张卡 —— 用 MpSpan 切出每个条目的原始
        // 字节再拼接，float 宽度/字段顺序/未知字段都不会被改动。
        // 只改两个 bin 的载荷与 bin 头，其余字节按原偏移原样复制。

        /// <summary>一次删除的结果。<see cref="Bytes"/> 为 null 表示失败（看 Error）。</summary>
        public sealed class RemoveResult
        {
            public byte[] Bytes;
            public int Removed;                 // 从字典里删掉的 TexID 数
            public int RemovedRefs;             // 从绑定表里删掉的引用条数
            public long BytesBefore, BytesAfter;
            public readonly List<string> Missing = new List<string>();   // 请求了但卡里没有的 TexID
            public readonly List<string> Warnings = new List<string>();
            public string Error = "";
            public bool Ok { get { return Error.Length == 0 && Bytes != null; } }
        }

        sealed class BinReplace
        {
            public int Start, End;
            public byte[] NewBytes;
        }

        /// <summary>从卡片字节里删除指定 TexID（字典 + 绑定表），返回新字节与自检结果。
        /// 原字节不会被修改；失败时 Bytes = null。删除全部贴图是允许的（日志会提示）。</summary>
        public static RemoveResult RemoveTextures(byte[] card, ICollection<string> texIds)
        {
            try { return RemoveCore(card, texIds); }
            catch (Exception ex) { return new RemoveResult { Error = ex.Message }; }
        }

        static RemoveResult RemoveCore(byte[] card, ICollection<string> texIds)
        {
            var res = new RemoveResult();
            if (card == null || card.Length == 0) { res.Error = "卡片为空"; return res; }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (texIds != null)
                foreach (var s in texIds)
                    if (!string.IsNullOrEmpty(s)) ids.Add(s.Trim());
            if (ids.Count == 0) { res.Error = "没有指定要删除的 TexID"; return res; }
            var document = CardDocument.Open(card);
            if (document.DictionaryMap == null) { res.Error = "没有 MaterialEditor 贴图字典"; return res; }
            res.BytesBefore = card.Length;

            var reps = new List<BinReplace>();
            var found = new HashSet<string>(StringComparer.Ordinal);
            int removedRefs = 0;

            // Parse the two target fields once. A missing optional binding table is valid.
            void Filter(BinRef bin, bool bindings)
            {
                var spans = bindings ? MP.ArraySpans(card, bin.Off, out _, out _)
                                     : MP.MapSpans(card, bin.Off, out _, out _);
                var keep = new List<MpSpan>();
                foreach (var span in spans)
                {
                    int q = span.Start;
                    object item = MP.Read(card, ref q);
                    if (bindings && item is not MMap)
                        throw new InvalidDataException("不支持的贴图绑定条目");
                    string id = (bindings ? ((MMap)item).Get("TexID") : item)?.ToString();
                    if (id == null || !ids.Contains(id)) { keep.Add(span); continue; }
                    found.Add(id);
                    if (bindings) removedRefs++;
                    else res.Removed++;
                }
                if (keep.Count == spans.Count) return;
                reps.Add(new BinReplace
                {
                    Start = bin.Off - bin.HeaderLen,
                    End = bin.Off + bin.Len,
                    NewBytes = BuildBinPayload(bindings ? MP.ArrayHeader(keep.Count) : MP.MapHeader(keep.Count), card, keep)
                });
            }
            Filter(document.DictionaryBin, false);
            int binding = document.Field("MaterialTexturePropertyList");
            if (binding >= 0 && MP.Read(card, ref binding) is BinRef refs) Filter(refs, true);

            foreach (var id in ids) if (!found.Contains(id)) res.Missing.Add(id);
            res.RemovedRefs = removedRefs;
            if (reps.Count == 0)
            {
                res.Bytes = card;                 // 没找到：原样返回，调用方按 Missing 提示
                res.BytesAfter = card.Length;
                return res;
            }

            // ---- 3) 按偏移升序拼接（区间不能重叠）----
            reps.Sort(delegate (BinReplace a, BinReplace b) { return a.Start.CompareTo(b.Start); });
            for (int i = 1; i < reps.Count; i++)
                if (reps[i].Start < reps[i - 1].End) { res.Error = "内部错误：替换区间重叠"; return res; }
            long newLen = card.Length;
            foreach (var r in reps) newLen += (long)r.NewBytes.Length - (r.End - r.Start);
            if (newLen <= 0 || newLen > int.MaxValue) { res.Error = "新卡片长度异常（" + newLen + "）"; return res; }
            var outBytes = new byte[newLen];
            int w = 0, cur = 0;
            foreach (var r in reps)
            {
                if (r.Start < cur || r.End > card.Length || r.Start >= r.End) { res.Error = "内部错误：替换区间越界"; return res; }
                Buffer.BlockCopy(card, cur, outBytes, w, r.Start - cur); w += r.Start - cur;
                Buffer.BlockCopy(r.NewBytes, 0, outBytes, w, r.NewBytes.Length); w += r.NewBytes.Length;
                cur = r.End;
            }
            Buffer.BlockCopy(card, cur, outBytes, w, card.Length - cur); w += card.Length - cur;
            if (w != outBytes.Length) { res.Error = "内部错误：输出长度不一致"; return res; }

            outBytes = document.Finish(outBytes, reps[0].Start, reps[reps.Count - 1].End, ids);

            // ---- 4) 写出前自检 ----
            string err = VerifyRemoval(outBytes, ids, res.Warnings);
            if (!string.IsNullOrEmpty(err)) { res.Error = "自检失败：" + err; return res; }
            res.Bytes = outBytes;
            res.BytesAfter = outBytes.Length;
            return res;
        }

        /// <summary>用「新头部 + 保留条目的原始字节」拼一个 bin32 载荷。</summary>
        static byte[] BuildBinPayload(byte[] header, byte[] card, List<MpSpan> keep)
        {
            long n = 5L + header.Length;
            foreach (var sp in keep) n += sp.End - sp.Start;
            if (n > int.MaxValue) throw new InvalidOperationException("载荷过大");
            var o = new byte[(int)n];
            var bh = MP.Bin32Header((int)(n - 5));
            Buffer.BlockCopy(bh, 0, o, 0, 5);
            int w = 5;
            Buffer.BlockCopy(header, 0, o, w, header.Length); w += header.Length;
            foreach (var sp in keep)
            {
                int len = sp.End - sp.Start;
                Buffer.BlockCopy(card, sp.Start, o, w, len); w += len;
            }
            return o;
        }

        /// <summary>删除后的结构自检：PNG 完整、被删 TexID 不残留在字典/绑定表。
        /// 原卡本来就有的悬空引用只记警告，不算失败。</summary>
        static string VerifyRemoval(byte[] card, HashSet<string> removed, List<string> warnings)
        {
            if (Card.PngEnd(card) < 0) return "PNG/IEND 结构损坏";
            var document = CardDocument.Open(card);
            var dict = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in document.DictionaryMap.Keys) dict.Add(key.ToString());
            var dangling = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in Chara.Bindings(card))
            {
                string id = row.TexId.ToString();
                if (removed.Contains(id)) return "TexID " + id + " 仍被绑定表引用";
                if (!dict.Contains(id)) dangling.Add(id);
            }
            foreach (var id in removed) if (dict.Contains(id)) return "TexID " + id + " 仍在字典里";
            if (dangling.Count > 0 && warnings != null)
            {
                var l = new List<string>(dangling);
                l.Sort(StringComparer.Ordinal);
                if (l.Count > 12) l.RemoveRange(12, l.Count - 12);
                warnings.Add("新卡仍有 " + dangling.Count + " 个悬空引用（原卡可能就有）：" + string.Join(",", l.ToArray()));
            }
            return "";
        }
    }
}

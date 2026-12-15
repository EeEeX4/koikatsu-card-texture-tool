using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace KoiCardTexTool
{
    // One read-only view per input buffer. All offsets are absolute offsets into that buffer.
    internal sealed class CardDocument
    {
        const string Plugin = "com.deathweasel.bepinex.materialeditor";
        static readonly ConditionalWeakTable<byte[], CardDocument> Cache = new();
        public static CardDocument Open(byte[] bytes) => Cache.GetValue(bytes, b => new CardDocument(new CardBuffer(b)));

        readonly CardBuffer card;
        readonly Dictionary<string, int> fields = new(StringComparer.Ordinal);
        readonly Dictionary<long, BinRef> textures = new();
        readonly int start, end, header;
        readonly bool coordinate;
        internal readonly BinRef DictionaryBin;
        internal readonly MMap DictionaryMap;
        internal int Field(string key) =>
            fields.TryGetValue(key, out int p) ? p : -1;

        internal byte[] Texture(object id) =>
            long.TryParse(id?.ToString(), out long n) && textures.TryGetValue(n, out var item)
                ? item.Bytes() : null;

        static void Require(bool ok, string why)
        {
            if (!ok) throw new InvalidDataException(why);
        }

        int Length(ref int p)
        {
            Require(card.Length - p >= 4, "卡片缺少长度字段");
            int n = BitConverter.ToInt32(card.Slice(p, 4));
            p += 4;
            Require(n >= 0 && n <= card.Length - p, "卡片数据长度越界");
            return n;
        }

        string Text(ref int p)
        {
            int n = 0;
            for (int shift = 0; shift <= 28 && p < card.Length; shift += 7)
            {
                byte c = card[p++];
                Require(shift != 28 || c <= 7, "卡片字符串长度无效");
                n |= (c & 127) << shift;
                if (c >= 128) continue;
                Require(n <= card.Length - p && n <= 1024 * 1024, "卡片字符串越界");
                string s = Encoding.UTF8.GetString(card.Slice(p, n));
                p += n;
                return s;
            }
            throw new InvalidDataException("卡片字符串已截断");
        }

        // Diagnostics may consider a single oversized coordinate length. Normal Open stays strict.
        internal static CardDocument Inspect(byte[] bytes) => new(new CardBuffer(bytes), true);
        internal int? StaleLengthField { get; }

        CardDocument(CardBuffer bytes, bool inspect = false)
        {
            card = bytes;
            int p = Card.PngEnd(card);
            Require(p >= 0 && card.Length - p >= 4, "没有有效卡片数据");
            int product = BitConverter.ToInt32(card.Slice(p, 4));
            p += 4;
            string tag = Text(ref p);
            string version = Text(ref p);
            coordinate = tag.Contains("KoiKatuClothes", StringComparison.OrdinalIgnoreCase);
            Require(coordinate || tag.Contains("KoiKatuChara", StringComparison.OrdinalIgnoreCase),
                    "不支持的卡片类型");
            if (coordinate) Text(ref p); // coordinate name
            int first = Length(ref p); // face PNG or coordinate payload
            p += first;
            if (coordinate && p == card.Length) return;
            if (coordinate)
            {
                Require(Text(ref p) == "KKEx" && card.Length - p >= 4, "服装卡扩展标记无效");
                Require(BitConverter.ToInt32(card.Slice(p, 4)) == 3, "不支持的服装卡 KKEx 版本");
                p += 4;
                Require(card.Length - p >= 4, "服装卡缺少 KKEx 长度");
                int size = BitConverter.ToInt32(card.Slice(p, 4));
                start = p + 4;
                end = card.Length;
                if (size != end - start)
                {
                    Require(inspect && product == 100 && tag == "【KoiKatuClothes】" && version == "0.0.0" &&
                            first > 0 && size > end - start && end > start, "服装卡 KKEx 长度与文件不符");
                    StaleLengthField = p;
                }
            }
            else
            {
                int size = Length(ref p);
                header = p;
                int limit = p + size;
                Require(MP.Skip(card, p, limit) == limit && card.Length - limit >= 8, "人物卡块表长度无效");
                var table = (MP.Read(card, ref p) as MMap)?.Get("lstInfo") as MArr;
                Require(table != null && p == limit, "人物卡缺少块表");
                long total = BitConverter.ToInt64(card.Slice(p, 8));
                p += 8;
                Require(total == card.Length - p, "人物卡数据总长不符");
                var ranges = new List<(int at, int size)>();
                foreach (var item in table.Items)
                {
                    var blk = item as MMap;
                    if (blk?.Get("pos") is not long pos || blk.Get("size") is not long length)
                        throw new InvalidDataException("人物卡块表字段无效");
                    Require(pos >= 0 && pos <= total && length >= 0 && length <= total - pos, "人物卡块越界");
                    if (length > 0) ranges.Add(((int)pos, (int)length));
                    if (blk.Get("name") as string != "KKEx") continue;
                    Require(blk.Get("version") as string == "3", "不支持的人物卡 KKEx 版本");
                    Require(start == 0, "发现多个 KKEx 块");
                    start = p + (int)pos;
                    end = start + (int)length;
                }
                // ExtendedSave computes the block base by subtracting the sum of all sizes.
                ranges.Sort();
                int last = 0;
                foreach (var r in ranges)
                {
                    Require(r.at == last, "人物卡块重叠或存在空隙");
                    last = r.at + r.size;
                }
                Require(last == total, "人物卡块表未覆盖全部数据");
                if (start == 0) return;
            }
            if (start == end) return;
            int plugin = Value(start, end, Plugin);
            if (plugin < 0 || card[plugin] == 0xc0) return;
            var pair = MP.ArraySpans(card, plugin, out int count, out _);
            Require(count >= 2, "MaterialEditor 插件结构异常");
            var data = pair[1];
            if (card[data.Start] == 0xc0) return;
            foreach (var entry in Map(data.Start, data.End))
            {
                int q = entry.Start;
                string key = MP.Read(card, ref q) as string;
                if (key != "TextureDictionary" && key != "MaterialTexturePropertyList" && key != "MaterialShaderList") continue;
                Require(fields.TryAdd(key, q), "MaterialEditor 字段重复");
                if (card[q] == 0xc0) continue;
                var bin = MP.Read(card, ref q) as BinRef;
                Require(bin != null && q == entry.End && MP.Skip(card, bin.Off, q) == q,
                        "MaterialEditor 载荷长度无效");
                if (key == "TextureDictionary")
                {
                    DictionaryBin = bin;
                    int at = bin.Off;
                    DictionaryMap = MP.Read(card, ref at) as MMap;
                    Require(DictionaryMap != null && at == q, "贴图字典结构无效");
                    for (int i = 0; i < DictionaryMap.Keys.Count; i++)
                    {
                        if (DictionaryMap.Keys[i] is not long id || DictionaryMap.Vals[i] is not BinRef texture ||
                            !textures.TryAdd(id, texture))
                            throw new InvalidDataException("不支持的贴图条目或重复 ID");
                    }
                }
                else
                {
                    byte marker = card[bin.Off];
                    Require((marker >= 0x90 && marker <= 0x9f) || marker == 0xdc || marker == 0xdd,
                            "MaterialEditor 列表结构无效");
                }
            }
        }

        List<MpSpan> Map(int p, int limit)
        {
            Require(MP.Skip(card, p, limit) == limit, "MessagePack 映射长度不符");
            return MP.MapSpans(card, p, out _, out _);
        }

        int Value(int map, int limit, string name)
        {
            int found = -1;
            foreach (var item in Map(map, limit))
            {
                int q = item.Start;
                if (MP.Read(card, ref q) as string != name) continue;
                Require(found < 0, "重复的 MaterialEditor 插件");
                found = q;
            }
            return found;
        }

        // Build an ordered scatter/gather list without allocating a second card-sized buffer.
        internal CardWritePlan Plan(TexJob[] jobs, out int payloadSize)
        {
            Require(DictionaryMap != null && jobs.Length == DictionaryMap.Keys.Count, "贴图任务数量不符");
            int size = DictionaryBin.Len;
            bool changed = false;
            for (int i = 0; i < jobs.Length; i++)
            {
                Require(Equals(jobs[i].Key, DictionaryMap.Keys[i]), "贴图任务顺序错误");
                if (jobs[i].Out == null) continue;
                changed = true;
                var old = (BinRef)DictionaryMap.Vals[i];
                size = checked(size - old.HeaderLen - old.Len + 5 + jobs[i].Out.Length);
            }
            payloadSize = size;
            var plan = new CardWritePlan(card.Bytes);
            if (!changed) return plan;

            int at = DictionaryBin.Off - DictionaryBin.HeaderLen;
            int delta = checked(size - DictionaryBin.Len + 5 - DictionaryBin.HeaderLen);
            if (delta != 0)
            {
                if (coordinate)
                    plan.Replace(start - 4, start, BitConverter.GetBytes(checked(end - start + delta)));
                else
                {
                    var table = CardHeader.BuildHeader(card.Bytes, header, at, delta, out int dataStart);
                    Require(table != null, "无法安全重写人物卡块表");
                    plan.Replace(header - 4, dataStart, table);
                }
            }
            plan.Replace(at, DictionaryBin.Off, MP.Bin32Header(size));
            for (int i = 0; i < jobs.Length; i++)
            {
                byte[] bytes = jobs[i].Out;
                if (bytes == null) continue;
                var old = (BinRef)DictionaryMap.Vals[i];
                plan.Replace(old.Off - old.HeaderLen, old.Off + old.Len, MP.Bin32Header(bytes.Length), bytes);
            }
            return plan;
        }

        // Read the actual temp file with the same bounded parser before publishing it.
        internal void CheckOutput(Stream file, TexJob[] jobs, int payloadSize)
        {
            var after = new CardDocument(new CardBuffer(file));
            Require(after.DictionaryBin?.Len == payloadSize && after.textures.Count == jobs.Length,
                    "写回后贴图字典长度或数量不符");
            int delta = payloadSize - DictionaryBin.Len + after.DictionaryBin.HeaderLen - DictionaryBin.HeaderLen;
            Require(after.end - after.start == end - start + delta, "写回后 KKEx 长度异常");
            for (int i = 0; i < jobs.Length; i++)
            {
                var old = (BinRef)DictionaryMap.Vals[i];
                Require(Equals(after.DictionaryMap.Keys[i], jobs[i].Key) &&
                        ((BinRef)after.DictionaryMap.Vals[i]).Len == (jobs[i].Out?.Length ?? old.Len),
                        "写回后贴图 ID 或长度不符");
            }
        }

        internal void CheckLengthRepair(Stream file)
        {
            var after = new CardDocument(new CardBuffer(file));
            Require(after.start == start && after.end == end && after.DictionaryMap != null &&
                    after.textures.Count == textures.Count, "修复后复核失败");
        }

        // Only edits within this document's validated KKEx are accepted.
        internal byte[] Finish(byte[] output, int firstEdit, int oldEnd, ISet<string> removed = null)
        {
            Require(DictionaryMap != null && start <= firstEdit && firstEdit < oldEnd && oldEnd <= end,
                    "修改范围超出 KKEx");
            int delta = output.Length - card.Length;
            if (coordinate)
                BitConverter.TryWriteBytes(output.AsSpan(start - 4, 4), checked(end - start + delta));
            else if (delta != 0)
                output = CardHeader.UpdateAt(output, header, firstEdit, delta);

            var after = Open(output);
            Require(after.DictionaryMap != null && after.end - after.start == end - start + delta,
                    "写回后字典或 KKEx 长度异常");
            int kept = 0;
            foreach (var pair in textures)
            {
                if (removed != null && removed.Contains(pair.Key.ToString())) continue;
                kept++;
                if (!after.textures.TryGetValue(pair.Key, out var item))
                    throw new InvalidDataException("写回后贴图 ID 丢失");
                if (removed != null)
                    Require(card.Slice(pair.Value.Off, pair.Value.Len).SequenceEqual(output.AsSpan(item.Off, item.Len)),
                            "保留的贴图内容发生变化");
            }
            Require(after.textures.Count == kept, "写回后贴图数量不符");
            return output;
        }
    }
}

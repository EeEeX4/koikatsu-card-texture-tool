using System;
using System.Collections.Generic;
using System.Text;

namespace KoiCardTexTool
{
    /// <summary>Reference to a msgpack bin32 payload inside the card byte array.</summary>
    public sealed class BinRef
    {
        public int Off;
        public int Len;
        /// <summary>载荷前面的 bin 头字节数：bin8=2 / bin16=3 / bin32=5。
        /// 删除贴图要重写这些小载荷（如 MaterialTexturePropertyList），必须知道原头长度。</summary>
        public int HeaderLen = 5;
        public byte[] B;
        public byte[] Bytes()
        {
            var o = new byte[Len];
            Buffer.BlockCopy(B, Off, o, 0, Len);
            return o;
        }
    }

    /// <summary>msgpack 值在字节数组里的区间 [Start, End)。删除贴图时按「原始条目字节」拼接，
    /// 不重新序列化 —— 保留 float 宽度、字段顺序与未知字段。</summary>
    public sealed class MpSpan
    {
        public int Start, End;
    }

    /// <summary>Minimal msgpack map (keys may be strings or ints, so no dictionary comparer games).</summary>
    public sealed class MMap
    {
        public readonly List<object> Keys = new List<object>();
        public readonly List<object> Vals = new List<object>();
        public object Get(string k)
        {
            for (int i = 0; i < Keys.Count; i++)
                if (Keys[i] as string == k) return Vals[i];
            return null;
        }
    }

    public sealed class MArr
    {
        public readonly List<object> Items = new List<object>();
    }

    /// <summary>Just enough MessagePack to read the MaterialEditor blobs and locate nested bins.</summary>
    public static class MP
    {
        public static object Read(byte[] b, ref int p) => Read(new CardBuffer(b), ref p);
        public static int Skip(byte[] b, int p) => Skip(new CardBuffer(b), p);
        internal static int Skip(byte[] b, int p, int end) => Skip(new CardBuffer(b), p, end);
        public static List<MpSpan> MapSpans(byte[] b, int payloadOff, out int count, out int headerEnd) =>
            MapSpans(new CardBuffer(b), payloadOff, out count, out headerEnd);
        public static List<MpSpan> ArraySpans(byte[] b, int payloadOff, out int count, out int headerEnd) =>
            ArraySpans(new CardBuffer(b), payloadOff, out count, out headerEnd);

        internal static object Read(CardBuffer b, ref int p) => Read(b, ref p, 0);

        static object Read(CardBuffer b, ref int p, int depth)
        {
            if (depth > 96) throw new InvalidOperationException("MessagePack nesting too deep");
            byte c = b[p++];
            if (c <= 0x7f) return (long)c;
            if (c >= 0xe0) return (long)(sbyte)c;
            if (c >= 0xa0 && c <= 0xbf) return Str(b, ref p, c & 0x1f);
            if (c >= 0x90 && c <= 0x9f) return Arr(b, ref p, depth, c & 0x0f);
            if (c >= 0x80 && c <= 0x8f) return Map(b, ref p, depth, c & 0x0f);
            switch (c)
            {
                case 0xc0: return null;
                case 0xc2: return false;
                case 0xc3: return true;
                case 0xc4: return Bin(b, ref p, (int)U(b, ref p, 1), 2);
                case 0xc5: return Bin(b, ref p, (int)U(b, ref p, 2), 3);
                case 0xc6: return Bin(b, ref p, (int)U(b, ref p, 4), 5);
                case 0xca: { var v = BitConverter.ToSingle(b.Slice(p, 4)); p += 4; return (double)v; }
                case 0xcb: { var v = BitConverter.ToDouble(b.Slice(p, 8)); p += 8; return v; }
                case 0xcc: return (long)U(b, ref p, 1);
                case 0xcd: return (long)U(b, ref p, 2);
                case 0xce: return (long)U(b, ref p, 4);
                case 0xcf: return (long)U(b, ref p, 8);
                case 0xd0: return (long)(sbyte)U(b, ref p, 1);
                case 0xd1: return (long)(short)U(b, ref p, 2);
                case 0xd2: return (long)(int)U(b, ref p, 4);
                case 0xd3: return (long)U(b, ref p, 8);
                case 0xd9: return Str(b, ref p, (int)U(b, ref p, 1));
                case 0xda: return Str(b, ref p, (int)U(b, ref p, 2));
                case 0xdb: return Str(b, ref p, (int)U(b, ref p, 4));
                case 0xdc: return Arr(b, ref p, depth, (int)U(b, ref p, 2));
                case 0xdd: return Arr(b, ref p, depth, (int)U(b, ref p, 4));
                case 0xde: return Map(b, ref p, depth, (int)U(b, ref p, 2));
                case 0xdf: return Map(b, ref p, depth, (int)U(b, ref p, 4));
            }
            throw new InvalidOperationException(string.Format("unknown msgpack byte 0x{0:X2} at {1}", c, p - 1));
        }

        /// <summary>跳过 p 处的一个 msgpack 值，返回其后的位置（不分配对象、不解释内容）。
        /// 删除贴图时用它切出「每个条目/元素的原始字节」，再按原样拼接，避免整份重新序列化。
        /// 支持 ext 类型（现有 <see cref="Read"/> 不解析 ext，但扫描不能因此中断）。</summary>
        internal static int Skip(CardBuffer b, int p) => Skip(b, p, b.Length);

        // Skip exactly one object within its parent. Never trust a declared count as an allocation size.
        internal static int Skip(CardBuffer b, int p, int end, int depth = 0)
        {
            if (p < 0 || p >= end || end > b.Length || depth > 96)
                throw new InvalidOperationException("Invalid MessagePack boundary or nesting");
            byte c = b[p++];
            if (c <= 0x7f || c >= 0xe0 || c == 0xc0 || c == 0xc2 || c == 0xc3) return p;
            long bytes = 0, objects = 0;
            if (c < 0x90) objects = (c & 15) * 2;
            else if (c < 0xa0) objects = c & 15;
            else if (c < 0xc0) bytes = c & 31;
            else
            {
                int width = c switch {
                    0xc4 or 0xc7 or 0xd9 => 1,
                    0xc5 or 0xc8 or 0xda or 0xdc or 0xde => 2,
                    0xc6 or 0xc9 or 0xdb or 0xdd or 0xdf => 4,
                    _ => 0
                };
                if (width > end - p) throw new InvalidOperationException("Truncated MessagePack length");
                long length = (long)U(b, ref p, width);
                switch (c)
                {
                    case 0xdc: case 0xdd: objects = length; break;
                    case 0xde: case 0xdf: objects = 2 * length; break;
                    case 0xc7: case 0xc8: case 0xc9: bytes = length + 1; break;
                    case 0xd4: case 0xd5: case 0xd6: case 0xd7: case 0xd8: bytes = 1 + (1 << (c - 0xd4)); break;
                    case 0xcc: case 0xcd: case 0xce: case 0xcf:
                    case 0xd0: case 0xd1: case 0xd2: case 0xd3: bytes = 1 << (c & 3); break;
                    case 0xca: bytes = 4; break;
                    case 0xcb: bytes = 8; break;
                    case 0xc1: throw new InvalidOperationException("Reserved MessagePack code");
                    default: bytes = length; break;
                }
            }
            if (bytes > end - p || objects > end - p) throw new InvalidOperationException("MessagePack exceeds parent");
            for (long i = 0; i < objects; i++) p = Skip(b, p, end, depth + 1);
            return p + (int)bytes;
        }

        /// <summary>读 map 头，返回每个「键+值」条目的原始字节区间 [Start, End)。
        /// headerEnd = 第一项起点（重写时用新 header 替换 payloadOff..headerEnd）。</summary>
        internal static List<MpSpan> MapSpans(CardBuffer b, int payloadOff, out int count, out int headerEnd)
        {
            int p = payloadOff;
            byte c = b[p++];
            int n;
            if (c >= 0x80 && c <= 0x8f) n = c & 0x0f;
            else if (c == 0xde) n = (int)U(b, ref p, 2);
            else if (c == 0xdf) n = (int)U(b, ref p, 4);
            else throw new InvalidOperationException("不是 msgpack map");
            headerEnd = p;
            count = n;
            if (n < 0 || n > b.Length - p) throw new InvalidOperationException("Invalid count");
            var list = new List<MpSpan>(Math.Min(n, 4096));
            for (int i = 0; i < n; i++)
            {
                int s = p;
                p = Skip(b, p);          // key
                p = Skip(b, p);          // value
                list.Add(new MpSpan { Start = s, End = p });
            }
            return list;
        }

        /// <summary>读 array 头，返回每个元素的原始字节区间。语义同 <see cref="MapSpans"/>。</summary>
        internal static List<MpSpan> ArraySpans(CardBuffer b, int payloadOff, out int count, out int headerEnd)
        {
            int p = payloadOff;
            byte c = b[p++];
            int n;
            if (c >= 0x90 && c <= 0x9f) n = c & 0x0f;
            else if (c == 0xdc) n = (int)U(b, ref p, 2);
            else if (c == 0xdd) n = (int)U(b, ref p, 4);
            else throw new InvalidOperationException("不是 msgpack array");
            headerEnd = p;
            count = n;
            if (n < 0 || n > b.Length - p) throw new InvalidOperationException("Invalid count");
            var list = new List<MpSpan>(Math.Min(n, 4096));
            for (int i = 0; i < n; i++)
            {
                int s = p;
                p = Skip(b, p);
                list.Add(new MpSpan { Start = s, End = p });
            }
            return list;
        }

        static ulong U(CardBuffer b, ref int p, int n)
        {
            ulong v = 0;
            for (int i = 0; i < n; i++) v = (v << 8) | b[p + i];
            p += n;
            return v;
        }

        static string Str(CardBuffer b, ref int p, int n)
        {
            var s = Encoding.UTF8.GetString(b.Slice(p, n));
            p += n;
            return s;
        }

        static BinRef Bin(CardBuffer b, ref int p, int n, int hdr)
        {
            if (n < 0 || n > b.Length - p) throw new InvalidOperationException("Invalid bin length");
            var r = new BinRef { B = b.Bytes, Off = p, Len = n, HeaderLen = hdr };
            p += n;
            return r;
        }

        static MArr Arr(CardBuffer b, ref int p, int depth, int n)
        {
            var a = new MArr();
            for (int i = 0; i < n; i++) a.Items.Add(Read(b, ref p, depth + 1));
            return a;
        }

        static MMap Map(CardBuffer b, ref int p, int depth, int n)
        {
            var m = new MMap();
            for (int i = 0; i < n; i++)
            {
                m.Keys.Add(Read(b, ref p, depth + 1));
                m.Vals.Add(Read(b, ref p, depth + 1));
            }
            return m;
        }

        // ---- writing ----
        public static byte[] MapHeader(int n)
        {
            if (n <= 15) return new byte[] { (byte)(0x80 | n) };
            if (n <= 0xffff) return new byte[] { 0xde, (byte)(n >> 8), (byte)n };
            return new byte[] { 0xdf, (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n };
        }

        public static byte[] ArrayHeader(int n)
        {
            if (n <= 15) return new byte[] { (byte)(0x90 | n) };
            if (n <= 0xffff) return new byte[] { 0xdc, (byte)(n >> 8), (byte)n };
            return new byte[] { 0xdd, (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n };
        }

        public static byte[] Int(long v)
        {
            if (v >= 0 && v <= 0x7f) return new byte[] { (byte)v };
            if (v >= 0 && v <= 0xff) return new byte[] { 0xcc, (byte)v };
            if (v >= 0 && v <= 0xffff) return new byte[] { 0xcd, (byte)(v >> 8), (byte)v };
            return new byte[] { 0xce, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
        }

        public static byte[] Bin32Header(int len)
        {
            return new byte[] { 0xc6, (byte)(len >> 24), (byte)(len >> 16), (byte)(len >> 8), (byte)len };
        }

        /// <summary>Replace the bin at <paramref name="bin"/> (whatever header form it had: bin8/16/32) with
        /// <paramref name="payload"/>, written as a bin32. Returns the new array; <paramref name="spliceAt"/> is
        /// where it starts to differ from <paramref name="b"/> (the start of the old bin header).</summary>
        public static byte[] ReplaceBin(byte[] b, BinRef bin, byte[] payload, out int spliceAt)
        {
            spliceAt = bin.Off - bin.HeaderLen;           // not a fixed 5: a bin8/bin16 header is shorter
            int tail = bin.Off + bin.Len;
            var o = new byte[spliceAt + 5 + payload.Length + (b.Length - tail)];
            Buffer.BlockCopy(b, 0, o, 0, spliceAt);
            Buffer.BlockCopy(Bin32Header(payload.Length), 0, o, spliceAt, 5);
            Buffer.BlockCopy(payload, 0, o, spliceAt + 5, payload.Length);
            Buffer.BlockCopy(b, tail, o, spliceAt + 5 + payload.Length, b.Length - tail);
            return o;
        }

        public static byte[] Bin32(byte[] data)
        {
            var o = new byte[5 + data.Length];
            o[0] = 0xc6;
            o[1] = (byte)(data.Length >> 24);
            o[2] = (byte)(data.Length >> 16);
            o[3] = (byte)(data.Length >> 8);
            o[4] = (byte)data.Length;
            Buffer.BlockCopy(data, 0, o, 5, data.Length);
            return o;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace KoiCardTexTool
{
    public sealed class ScanResult
    {
        public int NTex;
        public long Bytes;
        public readonly Dictionary<string, long[]> Classes = new Dictionary<string, long[]>(); // [count, bytes, maxdim]
        public readonly Dictionary<object, List<string>> Props = new Dictionary<object, List<string>>();
    }

    public static partial class TexTool
    {
        /// <summary>取一张贴图的原始字节（给缩略图预览用）。返回 null 表示没有这张/读不了。</summary>
        public static byte[] TextureBytes(string path, object texId)
        {
            try
            {
                byte[] b = ReadAllCached(path);
                return TextureBytes(b, texId);
            }
            catch { return null; }
        }

        /// <summary>同上，但直接用在内存里的卡字节 —— 界面刚读完卡时**不要**再按路径读一遍。</summary>
        public static byte[] TextureBytes(byte[] b, object texId)
        {
            try
            {
                return b == null ? null : CardDocument.Open(b).Texture(texId);
            }
            catch { return null; }
        }

        /// <summary>给预览用：把贴图字节解成 Image（PNG/JPEG 走 GDI+，HDR 走自己的解码器 + 色调映射）。</summary>
        public static Image LoadTextureImage(byte[] raw, out string err)
        {
            err = "";
            if (raw == null || raw.Length == 0) { err = "取不到贴图字节"; return null; }
            var fmt = Sniff(raw);
            try
            {
                if (fmt == TexFmt.Hdr) return HdrToBitmap(Hdr.Decode(raw));
                if (fmt == TexFmt.Png || fmt == TexFmt.Jpeg)
                {
                    var ms = new MemoryStream(raw, false);
                    return Image.FromStream(ms);
                }
                err = "这个格式（" + FmtName(fmt) + "）本工具不预览";
                return null;
            }
            catch (Exception ex) { err = ex.Message; return null; }
        }

        /// <summary>HDR 是线性浮点，不能当普通图看：x/(1+x) 色调映射后再转 sRGB 画成 8 位位图。</summary>
        public static Image HdrToBitmap(Hdr.Image h)
        {
            var bmp = new Bitmap(h.W, h.H, PixelFormat.Format24bppRgb);
            var bd = bmp.LockBits(new Rectangle(0, 0, h.W, h.H), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                unsafe
                {
                    for (int y = 0; y < h.H; y++)
                    {
                        byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                        for (int x = 0; x < h.W; x++)
                        {
                            int si = (y * h.W + x) * 3;
                            for (int c = 0; c < 3; c++)
                            {
                                float v = h.Rgb[si + c];
                                if (v < 0f) v = 0f;
                                float t = v / (1f + v);
                                int b8 = (int)(Math.Pow(t, 1.0 / 2.2) * 255f + 0.5f);
                                if (b8 < 0) b8 = 0;
                                if (b8 > 255) b8 = 255;
                                row[x * 3 + (2 - c)] = (byte)b8;      // GDI+ 位图是 BGR
                            }
                        }
                    }
                }
            }
            finally { bmp.UnlockBits(bd); }
            return bmp;
        }

        public static ScanResult Scan(string path)
        {
            byte[] b = CardReader.ReadAll(path);
            int end = Card.PngEnd(b);
            if (end < 0) return null;
            if (!Card.ReadInfo(b).IsCard) return null;
            var dic = CardDocument.Open(b).DictionaryMap;
            if (dic == null) return new ScanResult { NTex = 0 };
            var props = Card.TextureProperties(b);
            var res = new ScanResult();
            for (int i = 0; i < dic.Keys.Count; i++)
            {
                var v = dic.Vals[i] as BinRef;
                if (v == null) continue;
                List<string> pl;
                if (!props.TryGetValue(dic.Keys[i], out pl)) pl = new List<string>();
                string cls = Classes.Classify(pl);
                int dim = DimOf(v.Bytes());
                long[] a;
                if (!res.Classes.TryGetValue(cls, out a)) { a = new long[3]; res.Classes[cls] = a; }
                a[0]++; a[1] += v.Len; if (dim > a[2]) a[2] = dim;
                res.Bytes += v.Len;
                res.NTex++;
            }
            return res;
        }

        // ---------------------------------------------------------------- 格式识别
        // 衣服卡里的贴图不一定是 PNG：实测有 Radiance HDR（lilToon 的 ReflectionCubeTex，
        // 4096x2160 展开环境图）。GDI+ 解不了 HDR，照着"一定是 PNG/JPEG"去解码会
        // 直接抛 ArgumentException: Parameter is not valid. 并废掉整张卡。

        public enum TexFmt { Png, Jpeg, Hdr, Exr, Unknown }

        internal static TexFmt Sniff(BinRef item)
        {
            // The longest signature (Radiance) only inspects the first 64 bytes.
            return Sniff(item.B.AsSpan(item.Off, Math.Min(item.Len, 64)).ToArray());
        }

        public static TexFmt Sniff(byte[] raw)
        {
            if (raw == null || raw.Length < 4) return TexFmt.Unknown;
            if (raw.Length > 8 && raw[0] == 0x89 && raw[1] == 0x50 && raw[2] == 0x4E && raw[3] == 0x47) return TexFmt.Png;
            if (raw[0] == 0xFF && raw[1] == 0xD8 && raw[2] == 0xFF) return TexFmt.Jpeg;
            if (Hdr.IsHdr(raw)) return TexFmt.Hdr;
            if (raw[0] == 0x76 && raw[1] == 0x2F && raw[2] == 0x31 && raw[3] == 0x01) return TexFmt.Exr;
            return TexFmt.Unknown;
        }

        public static string FmtName(TexFmt f)
        {
            switch (f)
            {
                case TexFmt.Png: return "PNG";
                case TexFmt.Jpeg: return "JPEG";
                case TexFmt.Hdr: return "HDR";
                case TexFmt.Exr: return "EXR";
            }
            return "未知格式";
        }

        /// <summary>最长边（拿不到返回 0）。HDR 读头部分辨率行，PNG/JPEG 用 GDI+。</summary>
        public static int DimOf(byte[] raw)
        {
            var f = Sniff(raw);
            if (f == TexFmt.Hdr)
            {
                try { int w, h; return Hdr.PeekSize(raw, out w, out h) ? Math.Max(w, h) : 0; }
                catch { return 0; }
            }
            if (f != TexFmt.Png && f != TexFmt.Jpeg) return 0;
            try { using (var im = Image.FromStream(new MemoryStream(raw, false), false, false)) return Math.Max(im.Width, im.Height); }
            catch { return 0; }
        }

        /// <summary>卡信息 + 贴图分类统计，供拖入时"直接读取"或 info 命令打印。</summary>
        public static string Describe(string path, ScanResult scan, Card.Info info)
        {
            var sb = new StringBuilder();
            string fn = Path.GetFileName(path);
            if (info == null || !info.IsCard)
            {
                if (info != null && info.PngMissing.Length > 0) sb.AppendLine(fn + "：" + info.PngMissing);
                else if (info != null) sb.AppendLine(fn + "：像是卡片但标识是 " + info.Tag);
            }
            if (info != null && info.IsCard)
                sb.AppendLine(string.Format("{0}  〖{1}〗 版本 {2} / 数据 {3}  名称：{4}  部件 {5} 个",
                    fn, info.Tag.Replace("【", "").Replace("】", ""), info.HeaderVersion, info.DataVersion,
                    info.Name, info.Parts));
            if (scan == null) { sb.Append(fn + "：无法读取"); return sb.ToString(); }
            if (scan.NTex == 0) { sb.AppendLine(fn + "：这张卡没有内嵌贴图（普通卡），无可压缩内容"); return sb.ToString(); }
            sb.AppendLine(string.Format("  贴图 {0} 张 / {1}", scan.NTex, Human(scan.Bytes)));
            foreach (var c in Classes.Order)
            {
                long[] v;
                if (scan.Classes.TryGetValue(c, out v) && v[0] > 0)
                    sb.AppendLine(string.Format("    {0,-10} {1,4} 张  {2,10}  最大 {3}px", c, v[0], Human(v[1]), v[2]));
            }
            return sb.ToString().TrimEnd();
        }
    }
}

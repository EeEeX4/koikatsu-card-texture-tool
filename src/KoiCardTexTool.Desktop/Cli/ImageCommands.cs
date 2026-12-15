using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;

namespace KoiCardTexTool
{
    internal static class ImageCommands
    {
        internal static int OptimizeJpeg(List<string> a, CliOutput cli)
        {
            // 无损再优化的单文件自检：jpegopt <in.jpg> <out.jpg>
            if (a.Count < 3) { cli.W("用法: jpegopt <in.jpg> <out.jpg>"); return 1; }
            byte[] src = File.ReadAllBytes(a[1]);
            byte[] dst = JpegOpt.Optimize(src);
            if (dst == null) { cli.W("放弃：" + JpegOpt.LastReason + "（原 " + src.Length + " 字节）"); return 0; }
            File.WriteAllBytes(a[2], dst);
            cli.W(string.Format("{0} → {1}   {2} → {3} 字节（{4:+#0.0%;-#0.0%}）", a[1], a[2], src.Length, dst.Length,
                (double)(dst.Length - src.Length) / src.Length));
            return 0;
        }

        internal static int PngRe(List<string> a, CliOutput cli)
        {
            // 无损再压缩的单文件自检：pngre <输入.png> <输出.png> [pnga=0|1]
            if (a.Count < 3) { cli.W("用法: pngre <in.png> <out.png> [pnga=0|1]"); return 1; }
            var options = CliProcessingOptions.Parse(a, new ProcessingOptions(), cli);                       // 让 pnga= / own= 等开关在诊断命令里也生效
            byte[] src = File.ReadAllBytes(a[1]);
            string gk;
            byte[] dst = PngEnc.Recompress(src, options.UseGrayAlpha, out gk);
            if (dst == null) { cli.W("再压缩失败（隔行/位深不支持/数据异常）→ 保持原样"); return 1; }
            File.WriteAllBytes(a[2], dst);
            cli.W(string.Format("{0} → {1}   {2} → {3} 字节  ({4:+#0.0%;-#0.0%}）", a[1], a[2], src.Length, dst.Length, (double)(dst.Length - src.Length) / src.Length));
            return 0;
        }

        internal static int PngTest(List<string> a, CliOutput cli)
        {
            // 对比 PNG 编码器：GDI+ vs 自写（自适应滤波 + zlib-ng SmallestSize）
            if (a.Count < 3) { cli.W("用法: pngtest <卡片> <TexID[,TexID...]>"); return 1; }
            string card = a[1];
            long g = 0, m = 0;
            foreach (var tk in a[2].Split(','))
            {
                int tid; if (!int.TryParse(tk.Trim(), out tid)) continue;
                byte[] raw = TexTool.TextureBytes(card, tid.ToString());
                if (raw == null || raw.Length == 0) { cli.W("TexID " + tid + ": 取不到"); continue; }
                string err;
                var img = TexTool.LoadTextureImage(raw, out err);
                if (img == null) { cli.W("TexID " + tid + ": 解码失败 " + err); continue; }
                var bmp = new System.Drawing.Bitmap(img);
                using (var ms = new MemoryStream()) { bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png); g += ms.Length; }
                string info;
                byte[] mine = PngEnc.Encode(bmp, out info);
                m += mine.Length;
                int gw; using (var ms2 = new MemoryStream()) { bmp.Save(ms2, System.Drawing.Imaging.ImageFormat.Png); gw = (int)ms2.Length; }
                cli.W(string.Format("TexID {0,-4} 原 {1,9}  GDI+ {2,9}  自写 {3,9}  ({4:+#0.0%;-#0.0%}）  {5}",
                    tid, raw.Length, gw, mine.Length, (double)(mine.Length - gw) / gw, info));
                bmp.Dispose(); img.Dispose();
            }
            cli.W(string.Format("合计：GDI+ {0}  自写 {1}  → {2:+#0.0%;-#0.0%}", g, m, g == 0 ? 0 : (double)(m - g) / g));
            return 0;
        }

        internal static int HdrTest(List<string> a, CliOutput cli)
        {
            // 自检 Radiance RGBE 编解码：解码 → 同尺寸重编码 → 再解码，浮点必须逐位相同
            if (a.Count < 2) return cli.Usage();
            byte[] raw = File.ReadAllBytes(a[1]);
            cli.W("isHdr=" + Hdr.IsHdr(raw) + " bytes=" + raw.Length);
            int pw, ph;
            cli.W("peek=" + (Hdr.PeekSize(raw, out pw, out ph) ? pw + "x" + ph : "失败"));
            var im = Hdr.Decode(raw);
            double sum = 0, mx = double.MinValue, mn = double.MaxValue;
            for (int i = 0; i < im.Rgb.Length; i++)
            {
                double v = im.Rgb[i];
                sum += v; if (v > mx) mx = v; if (v < mn) mn = v;
            }
            cli.W(string.Format("decode {0}x{1}  mean={2:0.000000} min={3:0.000000} max={4:0.0000} sum={5:0.0000}",
                im.W, im.H, sum / im.Rgb.Length, mn, mx, sum));
            var re = Hdr.Encode(im);
            var im2 = Hdr.Decode(re);
            bool same = im2.W == im.W && im2.H == im.H && im2.Rgb.Length == im.Rgb.Length;
            int bad = 0;
            if (same) for (int i = 0; i < im.Rgb.Length; i++) if (im.Rgb[i] != im2.Rgb[i]) bad++;
            cli.W(string.Format("roundtrip 同尺寸重编码: {0}（差异 {1} 个分量）编码后 {2} 字节（原 {3}）",
                bad == 0 ? "逐位相同" : "不一致", bad, re.Length, raw.Length));
            if (a.Count > 2)
            {
                int cap = a.Count > 3 ? int.Parse(a[3]) : 1024;
                double sc = Math.Min(1.0, (double)cap / Math.Max(im.W, im.H));
                var sm = Hdr.ResizeBox(im, Math.Max(1, (int)Math.Round(im.W * sc)), Math.Max(1, (int)Math.Round(im.H * sc)));
                var enc = Hdr.Encode(sm);
                var back = Hdr.Decode(enc);
                double s2 = 0;
                for (int i = 0; i < back.Rgb.Length; i++) s2 += back.Rgb[i];
                cli.W(string.Format("resize -> {0}x{1}  {2} 字节（再解码 {3}x{4} ok，sum={5:0.0000}）",
                    sm.W, sm.H, enc.Length, back.W, back.H, s2));
                File.WriteAllBytes(a[2], enc);
                cli.W("已写出 " + a[2]);
            }
            return 0;
        }
    }
}

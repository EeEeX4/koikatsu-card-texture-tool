using System;
using System.Drawing;
using System.IO;
using static KoiCardTexTool.TexTool;

namespace KoiCardTexTool
{
    internal static class TextureVerifier
    {
        internal static bool Verify(MMap dic, TexJob[] jobs, Func<bool> cancel, out string msg)
        {
            if (dic == null) { msg = "无贴图字典"; return false; }
            int n = 0, nHdr = 0, nOther = 0;
            for (int i = 0; i < dic.Keys.Count; i++)
            {
                if (cancel?.Invoke() == true) throw new OperationCanceledException();
                byte[] replacement = jobs?[i].Out;
                var v = replacement == null ? (BinRef)dic.Vals[i] : new BinRef { B = replacement, Len = replacement.Length };
                var fmt = Sniff(v);
                if (fmt == TexFmt.Png || fmt == TexFmt.Jpeg)
                {
                    try
                    {
                        using var stream = new MemoryStream(v.B, v.Off, v.Len, false);
                        using var im = Image.FromStream(stream, false, false);
                        int width = im.Width;
                        if (jobs?[i].St.Choice == "custom-keep")
                            jobs[i].St.Before = jobs[i].St.After = $"{width}x{im.Height}";
                    }
                    catch (Exception ex) { msg = "TexID " + dic.Keys[i] + " 无法解码: " + ex.Message; return false; }
                }
                else if (fmt == TexFmt.Hdr)
                {
                    // HDR 走自己的解码器整张解一遍，能解通才算这一步通过
                    try
                    {
                        var im = Hdr.Decode(v.Bytes());
                        if (im.W <= 0 || im.H <= 0) { msg = "TexID " + dic.Keys[i] + " HDR 尺寸异常"; return false; }
                        if (jobs?[i].St.Choice == "custom-keep")
                            jobs[i].St.Before = jobs[i].St.After = $"{im.W}x{im.H}";
                    }
                    catch (Exception ex) { msg = "TexID " + dic.Keys[i] + " HDR 解码失败: " + ex.Message; return false; }
                    nHdr++;
                }
                else nOther++;                       // EXR/其它：不认识的格式只做存在性检查，不动它
                n++;
            }
            msg = (n - nOther) + " 张贴图可解码";
            if (nHdr > 0) msg += "（HDR " + nHdr + " 张按 RGBE 整张解码校验）";
            if (nOther > 0) msg += "；另有 " + nOther + " 张为不认识的格式（未改动）";
            return true;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Collections.Frozen;

namespace KoiCardTexTool
{
    internal static class CliProcessingOptions
    {
        // A relative output directory may contain '='. Skip only known processing switches.
        internal static bool IsSwitch(string token)
        {
            int separator = token.IndexOf('=');
            return separator > 0 && token[..separator] is
                "alphasharp" or "colorarea" or "copyskips" or "denoise" or "deps" or "dthr" or
                "forcejpg" or "forcejpgsafe" or "jpegopt" or "kernel" or "matcapjpg" or
                "nonalphajpeg" or "own" or "ownmax" or "pnga" or "premul" or "sharpcas" or
                "sharpen" or "sharpenpct" or "struct" or "up" or "upkernel" or "upmax";
        }

        internal static ProcessingOptions Parse(List<string> args, ProcessingOptions settings, CliOutput cli)
        {
            // 「独占贴图保护」：plan=/preset= 文件里带了 ownProtect/ownMax 就照它走；
            // 命令里显式写了 own=/ownmax= 的以命令行为准（命令行优先）。
            bool ownSet = false, fileOwn = false, fileOwnSeen = false;
            int fileMax = 4096;
            bool caSet = false, shSet = false, pctSet = false, modeSet = false;
            bool fileCa = false, fileCaSeen = false, fileShpSeen = false, fileModeExplicit = false;
            string fileSh = "", fileMode = "";
            int filePct = 100;
            Dictionary<string, Rule> tmpPlan; int tmpQ; bool tmpP;
            foreach (var s in args)
            {
                string lo = s.ToLowerInvariant();
                if (lo == "own=0" || lo == "own=1" || lo.StartsWith("ownmax=")) { ownSet = true; continue; }
                string pj = null;
                if (lo.StartsWith("plan=")) pj = s.Substring(5);
                else if (lo.StartsWith("preset=")) pj = s.Substring(7);
                if (pj == null) continue;
                string js = PresetIo.ReadJson(pj);
                bool on; int mx;
                if (PresetIo.TryReadOwnProtect(js, out on, out mx)) { fileOwn = on; fileMax = mx; fileOwnSeen = true; }
                // 预设里的「处理开关」也一并带上（colorArea / sharpen / sharpenPct / sharpenMode），
                // 这样命令行 preset=性能 与界面上选「性能」才是同一件事（否则 colorArea 会丢）。
                // v2.32：这里的 caSeen 以前接的是 TryReadPlanEx 的返回值 —— 那个返回值的意思是
                // **"预设里有没有类型表"**，不是"有没有 colorArea 字段"。于是"有类型表但没写 colorArea"
                // 的老预设会被当成 colorArea=false 照收，把 2.32 的新默认值悄悄关掉。
                // 实测抓到过：老预设跑出来逐字节等于旧核。现在改用带 colorAreaSeen 的重载。
                bool fca = false; string fsh = null; bool fcaSeen = false;
                bool hasPlan = PresetIo.TryReadPlanEx(js, out tmpPlan, out tmpQ, out tmpP, out fca, out fsh, out fcaSeen);
                if (hasPlan) { fileCa = fca; fileSh = fsh; fileCaSeen = fcaSeen; }
                { int fpct2; string fmode2; bool fexp; if (PresetIo.TryReadSharpenEx(js, out fpct2, out fmode2, out fexp)) { filePct = fpct2; fileMode = fmode2; fileModeExplicit = fexp; fileShpSeen = true; } }
            }
            if (fileOwnSeen && !ownSet) settings = settings with { ProtectOwn = fileOwn, ProtectOwnMax = fileMax };
            foreach (var s in args)
            {
                string lo = s.ToLowerInvariant();
                if (lo.StartsWith("colorarea=")) caSet = true;
                if (lo.StartsWith("sharpen=")) shSet = true;
                if (lo.StartsWith("sharpenpct=")) pctSet = true;
                if (lo == "sharpcas=0" || lo == "sharpcas=1") modeSet = true;
            }
            if (fileCaSeen && !caSet) settings = settings with { ColorMode = fileCa };
            if (fileCaSeen && !shSet && !string.IsNullOrEmpty(fileSh))
            {
                if (fileSh == "edge") settings = settings with { Sharpen = 0.6, SharpenEdgeMax = 2.5 };
                else { double v; if (double.TryParse(fileSh, out v)) settings = settings with { Sharpen = v, SharpenEdgeMax = 0 }; }
            }
            if (fileShpSeen && !pctSet && filePct >= 0) settings = settings with { SharpenPct = filePct > 200 ? 200 : filePct };
            if (fileShpSeen && !modeSet && fileModeExplicit && !string.IsNullOrEmpty(fileMode))
            { settings = settings with { SharpMode = fileMode == "cas" ? "cas" : "edge" }; }

            foreach (var s in args)
            {
                string low = s.ToLowerInvariant();
                if (low == "pnga=1") settings = settings with { UseGrayAlpha = true };      // 灰度/灰度+alpha → 2/1 通道
                if (low == "pnga=0") settings = settings with { UseGrayAlpha = false };
                if (low == "jpegopt=0") settings = settings with { OptimizeJpeg = false };       // 关掉 JPEG 无损哈夫曼再优化
                if (low == "kernel=area") settings = settings with { DetailMode = true };   // 数据贴图用面积平均降采样（默认已开）
                if (low == "kernel=bicubic") settings = settings with { DetailMode = false }; // 退回 GDI+ 双三次（旧行为）
                if (low == "colorarea=1") settings = settings with { ColorMode = true };      // 彩色贴图(maintex 等)也用面积平均（2.32 起默认已开）
                if (low == "colorarea=0") settings = settings with { ColorMode = false };     // 彩色贴图退回 GDI+ 双三次（2.31 及以前的行为）
                if (low == "premul=0") settings = settings with { Premul = false };           // 关掉预乘 alpha 平均
                // v2.33 放大：up=0/2/4（全局倍率，默认 0 = 不放大）；upkernel= 选核；upmax= 改硬上限
                if (low.StartsWith("up=")) { int uv; if (int.TryParse(low.Substring(3), out uv)) settings = settings with { UpGlobal = (uv >= 4) ? 4 : (uv >= 2 ? 2 : 0) }; }
                if (low.StartsWith("upkernel="))
                {
                    string uk = low.Substring(9);
                    if (Resample.IsUpKernel(uk)) settings = settings with { UpKernel = uk };
                    else cli.W("[警告] 不认识的放大核「" + uk + "」，用默认 " + settings.UpKernel
                               + "（可选：" + string.Join(" / ", Resample.UpKernels) + "）");
                }
                if (low.StartsWith("upmax=")) { int uv; if (int.TryParse(low.Substring(6), out uv)) settings = settings with { UpCeiling = uv }; }
                if (low == "own=0") settings = settings with { ProtectOwn = false };           // 关掉「独占贴图保护」
                if (low == "own=1") settings = settings with { ProtectOwn = true };
                if (low.StartsWith("ownmax=")) { int ov; if (int.TryParse(low.Substring(7), out ov)) settings = settings with { ProtectOwnMax = ov }; }   // 0 = 独占贴图完全不降采样
                if (low == "copyskips=1") settings = settings with { CopySkipped = true };    // 处理不了的卡（不是卡片/结构异常/不匹配）原样复制到输出目录
                if (low == "copyskips=0") settings = settings with { CopySkipped = false };
                if (low.StartsWith("denoise=")) settings = settings with { Denoise = low.Substring(8) };   // off/all/dirty
                if (low.StartsWith("deps=")) { double dv; if (double.TryParse(low.Substring(5), out dv)) settings = settings with { DenoiseEps = dv }; }
                if (low.StartsWith("dthr=")) { double dv; if (double.TryParse(low.Substring(5), out dv)) settings = settings with { DirtyThreshold = dv }; }
                if (low.StartsWith("sharpenpct=")) { int sv; if (int.TryParse(s.Substring(11), out sv)) settings = settings with { SharpenPct = sv < 0 ? 0 : (sv > 500 ? 500 : sv) }; }
                if (low.StartsWith("forcejpg="))
                    settings = settings with { ForceJpgClasses = low.Substring(9)
                        .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                        .ToFrozenSet(StringComparer.Ordinal) };
                if (low == "nonalphajpeg=1") settings = settings with { NonalphaJpeg = true };   // 【测试】非 alpha shader 的贴图强制转 JPEG
                if (low == "nonalphajpeg=0") settings = settings with { NonalphaJpeg = false };
                if (low.StartsWith("forcejpgsafe=")) { int lv; if (int.TryParse(low.Substring(13), out lv)) settings = settings with { ForceJpgAlphaLevel = lv < 0 ? 0 : (lv > 2 ? 2 : lv) }; }
                if (low == "matcapjpg=1") settings = settings with { MatcapCircleJpeg = true };    // 内建判据：matcap 圆掩罩自动转 JPEG（默认开）
                if (low == "matcapjpg=0") settings = settings with { MatcapCircleJpeg = false };   // 关掉（对照实验用）
                if (low.StartsWith("struct=")) { double gv; if (double.TryParse(s.Substring(7), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out gv)) settings = settings with { StructGamma = gv < 0 ? 0 : (gv > 1 ? 1 : gv) }; }
                if (low == "sharpcas=1") { settings = settings with { SharpMode = "cas" }; }
                if (low == "sharpcas=0") { settings = settings with { SharpMode = "edge" }; }
                if (low == "alphasharp=0") settings = settings with { SharpenAlpha = false };
                if (low == "alphasharp=1") settings = settings with { SharpenAlpha = true };
                if (low.StartsWith("sharpen="))
                {
                    string sv2 = low.Substring(8);
                    if (sv2 == "edge") settings = settings with { Sharpen = 0.6, SharpenEdgeMax = 2.5 };   // 边缘感知锐化
                    else { double sv; if (double.TryParse(sv2, out sv)) settings = settings with { Sharpen = sv }; }
                }
            }
            return settings;
        }
    }
}

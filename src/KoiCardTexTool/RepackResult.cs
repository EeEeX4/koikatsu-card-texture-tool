using System;
using System.Collections.Generic;

namespace KoiCardTexTool
{
    public sealed class TexStat
    {
        public object Id;
        public string Cls = "", Before = "-", After = "-", Fmt = "", Mode = "", Props = "-";
        public long InBytes, OutBytes;
        internal bool PreferPacked;
        internal double? EncodedMae;
        internal string Choice, SourceFormat, Protection;
    }

    /// <summary>一张贴图的处理产出（贴图级并行的单位）。所有原本写进 RepackResult 的计数都先记在这里，
    /// 等串行收尾时再按原顺序合并 —— 这样并行度不影响任何输出。</summary>
    public sealed class TexJob
    {
        internal readonly TextureMetrics Metrics = new();
        public object Key;
        internal double ErrorGain, InitialError, EncodedBaseline;
        internal TextureBudget.Sample Sample;
        internal int RetryEdge;
        internal TexJob Baseline;
        internal TexJob BeforeTrial()
        {
            var job = new TexJob
            {
                Key = Key, St = new TexStat { Protection = St.Protection, SourceFormat = St.SourceFormat, Id = St.Id, Cls = St.Cls, InBytes = St.InBytes, Props = St.Props },
                NShaderJpeg = NShaderJpeg, NForcedAlphaLost = NForcedAlphaLost, NOwnProtected = NOwnProtected,
                NUpBlockedCap = NUpBlockedCap, NUpBlockedData = NUpBlockedData, PresetMatched = PresetMatched
            };
            job.Lines.AddRange(Lines);
            job.UsedTex.AddRange(UsedTex);
            job.Skipped.AddRange(Skipped);
            return job;
        }
        public byte[] Out;
        public TexStat St;
        public readonly List<string> Lines = new List<string>();        // 这一张要打的日志（按原顺序缓冲）
        public readonly List<string> Skipped = new List<string>();
        public readonly List<string> GrayAlphaIds = new List<string>();
        public readonly List<string> UsedTex = new List<string>();
        public int NSame, PngPacked, NKeepOpt, NOwnProtected, NGrayAlpha, PresetMatched, NShaderJpeg, NForcedAlphaLost;
        public long PngSaved, KeepOptSaved, GrayAlphaSaved;
        public double TDecode, TResize, TPng, TJpg, TReopt;
        // v2.33 放大：真的放大了几张 / 被挡下几张（数据类、上限装不下），以及放大过的 TexID（审计用）
        public int NUp, NUpBlocked, NUpBlockedData, NUpBlockedCap;
        public long UpPixelsBefore, UpPixelsAfter;
        public readonly List<string> UpIds = new List<string>();
    }

    public sealed class RepackResult
    {
        internal readonly TextureMetrics Metrics = new();
        public string Verification = "";
        public bool Verified(out string message)
        {
            message = Verification;
            return Rc == 0 && !string.IsNullOrEmpty(Verification);
        }
        public int Rc;
        internal int? FileErrorCode;
        public int NTex, NJpg, NPng, NKeep, NHdr;
        /// <summary>分阶段耗时（毫秒，仅诊断用；KOITEX_TIME=1 时打印）。</summary>
        public double TDecode, TResize, TPng, TJpg, TReopt, TPack;
        /// <summary>有几张 PNG 换用了自写编码器、一共省了多少字节（无损）。</summary>
        public int PngPacked;
        public long PngSaved;
        /// <summary>有几张改成了灰度/灰度+alpha 通道、省了多少（无损；只对"每个像素 R==G==B"的贴图生效）。</summary>
        public int NGrayAlpha;
        public long GrayAlphaSaved;
        public readonly List<string> GrayAlphaIds = new List<string>();
        /// <summary>真的解码重编码过、但结果没比原字节更小 → 保留原字节的那几张（和"没打算动"的 NKeep 不是一回事）。</summary>
        public int NSame;
        public int NKeepOpt;                 // "原图更小、差点逐字节沿用"但被我们无损优化过的张数
        public int NOwnProtected;            // 因「独占贴图保护」被放宽上限的张数
        public int NShaderJpeg;              // 【测试】被强制转成 JPEG 的张数
        public int NForcedAlphaLost;         // 【测试】其中 alpha 非平坦（会丢 alpha）的张数
        public long KeepOptSaved;            // 这一步省下的字节（像素逐位不变）
        /// <summary>v2.33 放大：真的放大了几张、被挡下几张（哪一类原因），以及放大过的 TexID。</summary>
        public int NUp, NUpBlocked, NUpBlockedData, NUpBlockedCap;
        public long UpPixelsBefore, UpPixelsAfter;
        public readonly List<string> UpIds = new List<string>();
        public long CardBefore, CardAfter, PayloadBefore, PayloadAfter;
        /// <summary>【不匹配/处理不了的卡直接复制】本卡没有压缩，而是原样复制到了输出目录。
        /// 此时 Rc == 0 且 CardAfter == CardBefore（体积不变），但**不算"压缩成功"**，
        /// 汇总里单独记一笔，免得看起来像"压了但没变小"。</summary>
        public bool Copied;
        /// <summary>Rc != 0 时的一句话原因（汇总日志要用），成功时为空。</summary>
        public string Reason = "";
        /// <summary>被跳过的贴图：形如 "TexID 6 (HDR): 原因"。这些贴图原样保留，卡片本身仍算成功。</summary>
        public readonly List<string> Skipped = new List<string>();
        /// <summary>预设命中了几张单贴图规则 / 预设里哪些单贴图规则在本卡没找到对应贴图。</summary>
        public int PresetMatched;
        public readonly List<string> PresetMissed = new List<string>();
        /// <summary>与预设的"同款匹配度"（0~1；没套预设时是 1）。</summary>
        public double OutfitScore = 1.0;
        public readonly List<TexStat> Stats = new List<TexStat>();
        /// <summary>返回码 → 人话。</summary>
        public static string RcText(int rc)
        {
            switch (rc)
            {
                case 0: return "成功";
                case 2: return "不是服装卡（没有 PNG/IEND 结构）";
                case 3: return "卡里没有贴图（没有 MaterialEditor TextureDictionary）";
                case 4: return "卡片结构异常（TextureDictionary 不是预期结构）";
                case 5: return "已取消";
                case 6: return "与预设不是同款服装，已跳过";
            }
            return "未知返回码 " + rc;
        }
    }
}

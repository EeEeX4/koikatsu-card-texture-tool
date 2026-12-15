using System;
using System.Collections.Generic;

namespace KoiCardTexTool
{
    /// <summary>一条贴图规则：格式 + 最大边，外加三项**可按部位/按贴图单独指定**的处理方式。
    ///
    /// 三项的"跟随"用哨兵值表示（-1 / 空串），表示"用界面上那套全局设置"：
    ///   SharpenPct  -1 = 跟随全局锐化强度（0 表示这张不锐化）
    ///   SharpenMode "" = 跟随全局锐化方式（cas | edge）
    ///   GrayA       -1 = 跟随全局「灰度用 2 通道」
    /// 这样老预设/老 plan（没这三个字段）读进来就是"全部跟随"，行为与以前完全一致。</summary>
    public sealed class Rule
    {
        public string Format = "keep";   // keep | png | jpeg | auto
        public int Size = 0;             // max edge, 0 = do not rescale
        public int SharpenPct = -1;      // -1 = 跟随全局；0 = 这张不锐化
        public string SharpenMode = "";  // "" = 跟随全局；cas | edge
        public int GrayA = -1;           // -1 = 跟随全局；0 = 关；1 = 开
        /// <summary>放大倍率（v2.33）：-1 = 跟随全局；0 = 不放大；2 = ×2；4 = ×4。
        /// 只对**彩色类**生效（法线/掩罩/高度忽略并记一行日志）。
        /// 放大要受「最大边」和 Resample.UpCeiling 双上限约束：装不下就降级（×4→×2→不放大）。</summary>
        public int Up = -1;
        public Rule() { }
        public Rule(string f, int s) { Format = f; Size = s; }
        public Rule Clone()
        {
            return new Rule(Format, Size) { SharpenPct = SharpenPct, SharpenMode = SharpenMode, GrayA = GrayA, Up = Up };
        }
        /// <summary>四项都是"跟随"吗？（决定要不要写进 JSON）</summary>
        public bool AllFollow { get { return SharpenPct < 0 && string.IsNullOrEmpty(SharpenMode) && GrayA < 0 && Up < 0; } }
    }

    public static class Classes
    {
        public static readonly string[] Order =
        {
            "maintex", "normal", "mask", "height", "emission", "reflection", "matcap", "highcolor", "other"
        };

        public static string Label(string c)
        {
            switch (c)
            {
                case "maintex": return "主贴图 MainTex（衣服主体颜色）";
                case "normal": return "法线贴图 Normal/Bump";
                case "mask": return "遮罩 Mask";
                case "height": return "高度/视差 Parallax/Height";
                case "emission": return "发光 Emission";
                case "reflection": return "反射 Reflection";
                case "matcap": return "材质球 MatCap";
                case "highcolor": return "高光色 HighColor";
                default: return "其它 / 未分类";
            }
        }

        /// <summary>短标签（下拉框用；完整标签见 <see cref="Label"/>）。</summary>
        public static string Short(string c)
        {
            switch (c)
            {
                case "maintex": return "主贴图";
                case "normal": return "法线贴图";
                case "mask": return "遮罩";
                case "height": return "高度/视差";
                case "emission": return "发光";
                case "reflection": return "反射";
                case "matcap": return "材质球";
                case "highcolor": return "高光色";
                default: return "其它/未分类";
            }
        }

        public static string Note(string c)
        {
            switch (c)
            {
                case "maintex": return "JPEG 安全（无 alpha 时），压缩收益最大";
                case "normal": return "JPEG 会产生明暗色带，建议原样或只降分辨率";
                case "mask": return "JPEG 噪声变成阴影条带，建议原样";
                case "height": return "凹凸细节，建议原样";
                case "emission": return "发光图，JPEG 一般可行";
                case "reflection": return "反射图，通常很小";
                case "matcap": return "球面高光图，JPEG 一般可行";
                case "highcolor": return "高光颜色图，JPEG 一般可行";
                default: return "无法判定的贴图，默认不动最安全";
            }
        }

        /// <summary>Classify by shader property name (first rule hit wins) - never by TexID.
        /// 法线/遮罩/高度 优先（怕 JPEG），其余按 MainTex 优先，这样"主贴图"行覆盖所有含 MainTex 的贴图。</summary>
        public static string Classify(List<string> props)
        {
            string[] order = { "mask", "normal", "height", "maintex", "emission", "reflection", "matcap", "highcolor" };
            foreach (var key in order)
            {
                foreach (var p0 in props)
                {
                    string p = (p0 ?? "").ToLowerInvariant();
                    switch (key)
                    {
                        case "mask": if (p.Contains("mask")) return key; break;
                        case "normal": if (p.Contains("normal") || p.Contains("bump")) return key; break;
                        case "height": if (p.Contains("parallax") || p.Contains("height")) return key; break;
                        case "emission": if (p.Contains("emission") || p.Contains("emitt")) return key; break;
                        case "reflection": if (p.Contains("reflection") || p.Contains("reflective")) return key; break;
                        case "matcap": if (p.Contains("matcap")) return key; break;
                        case "highcolor": if (p.Contains("highcolor") || p.Contains("high_color")) return key; break;
                        case "maintex": if (p.Contains("maintex") || p.Contains("main_tex")) return key; break;
                    }
                }
            }
            return "other";
        }

        public static Dictionary<string, Rule> DefaultPlan()
        {
            var plan = new Dictionary<string, Rule>();
            foreach (var c in Order) plan[c] = new Rule("keep", 0);
            plan["maintex"] = new Rule("auto", 1024);
            return plan;
        }

        public static bool IsNoop(Dictionary<string, Rule> plan)
        {
            foreach (var kv in plan) if (kv.Value.Format != "keep") return false;
            return true;
        }
    }
}

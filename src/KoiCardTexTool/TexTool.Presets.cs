using System;
using System.Collections.Generic;

namespace KoiCardTexTool
{
    public static partial class TexTool
    {
        /// <summary>预设里的一张单贴图规则。</summary>
        public sealed class PresetTex
        {
            public string Id = "";
            public List<string> Sigs = new List<string>();
            public Rule Rule;
        }

        /// <summary>导出/套用的预设：部位规则 + 单张贴图规则 + 通用设置。</summary>
        public sealed class Preset
        {
            public string Source = "";
            public Dictionary<int, Rule> Parts = new Dictionary<int, Rule>();
            public List<PresetTex> Textures = new List<PresetTex>();

            // ---- 通用设置：**只用于不匹配的服装**（勾了强制时）----
            /// <summary>通用规则：与预设不是同款服装、又勾了「不匹配服装使用通用设置压缩」时，
            /// 整卡按它压。同款卡永远用部位/单张贴图规则，通用设置不参与。</summary>
            public Rule Uniform;
            /// <summary>运行时开关（不写进 JSON）：不匹配的服装是否用通用设置压。</summary>
            public bool ForceUniform;
            /// <summary>整卡的绑定签名指纹（同款检测用）。只写部位规则、没有单张贴图规则时，
            /// 单靠 Textures 里那几条签名算不出匹配度，必须单独存一份整卡指纹。</summary>
            public List<string> SigSet = new List<string>();
            /// <summary>预设来源是人物卡还是衣服卡。人物卡的「组·部位」规则与具体穿什么衣服无关，
            /// 所以人物卡预设套到任何人物卡上直接放行；只有种类不同（人物卡↔衣服卡）才判不匹配。</summary>
            public bool IsChara;
            /// <summary>判定"同款服装"的最低匹配度（写进 JSON，可手改）。</summary>
            public double MinMatch = 0.5;

            /// <summary>找出套用到某张贴图上的全部预设规则（可能多条 → 由调用方按保守规则合并）。</summary>
            public List<Rule> Match(object id, List<string> sigs)
            {
                var res = new List<Rule>();
                string ids = id == null ? "" : id.ToString();
                foreach (var t in Textures)
                {
                    if (t.Rule == null) continue;
                    bool hit = false;
                    if (t.Id == ids && (sigs == null || sigs.Count == 0 || t.Sigs.Count == 0))
                        hit = true;                                 // 没有签名信息时只能按编号认
                    if (!hit && sigs != null)
                        foreach (var s in t.Sigs)
                            if (sigs.Contains(s)) { hit = true; break; }   // 绑定级命中（跨版本也能对上）
                    if (hit) res.Add(t.Rule);
                }
                return res;
            }

            /// <summary>预设涉及的全部绑定签名：优先用整卡指纹，没有就退回单张贴图规则里的签名。</summary>
            public HashSet<string> AllSigs()
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                if (SigSet.Count > 0) foreach (var s in SigSet) set.Add(s);
                else foreach (var t in Textures) foreach (var s in t.Sigs) set.Add(s);
                return set;
            }

            /// <summary>目标卡片的全部绑定签名。</summary>
            public static HashSet<string> CardSigs(byte[] b)
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                foreach (var kv in TextureSigs(b)) foreach (var s in kv.Value) set.Add(s);
                return set;
            }

            /// <summary>同款判定：预设签名里有多少比例能在目标卡上找到（0~1）。</summary>
            public double Score(HashSet<string> cardSigs)
            {
                var mine = AllSigs();
                if (mine.Count == 0) return 1.0;                 // 没记签名（老预设）→ 不拦
                if (cardSigs == null) return 0.0;
                int hit = 0;
                foreach (var s in mine) if (cardSigs.Contains(s)) hit++;
                return (double)hit / mine.Count;
            }
        }

        /// <summary>把预设 JSON 读进来（System.Text.Json，无外部依赖）。</summary>
        public static Preset PresetLoad(string path) =>
            PresetCodec.Load(path);

        /// <summary>从 JSON 文本读预设（PresetIo 也可以直接用）。</summary>
        public static Preset PresetLoadText(string text) =>
            PresetCodec.Parse(text);

        public static Rule ReadRule(System.Text.Json.JsonElement o) =>
            PresetCodec.ReadRule(o);

        /// <summary>把四项"按贴图处理方式"追加进一段 JSON 对象（都是"跟随"时什么都不写，
        /// 这样生成的 plan/预设跟以前逐字节一样，老工具也读得懂）。</summary>
        public static string RuleExtraJson(Rule r) =>
            PresetCodec.RuleExtraJson(r);

        /// <summary>导出预设 JSON（人可读、可手改）。</summary>
        public static void PresetSave(Preset pf, string path) =>
            PresetCodec.Save(pf, path);

        /// <summary>预设 → JSON 文本（PresetIo 包成「卡面 PNG + 内嵌 JSON」时要用）。</summary>
        public static string PresetJson(Preset pf) =>
            PresetCodec.Serialize(pf);
    }
}

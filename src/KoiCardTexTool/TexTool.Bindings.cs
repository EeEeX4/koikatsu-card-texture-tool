using System;
using System.Collections.Generic;

namespace KoiCardTexTool
{
    public static partial class TexTool
    {
        /// <summary>按部位压缩时，把各部位对同一张贴图的要求合并成一条规则。
        /// 规则：拥有它的部位必须**全部**启用（有一个没启用/选了「原样不动」就整张不动），
        /// 合并时格式取最保守（PNG < 自动 < JPEG）、尺寸取最大（更保外观）。
        /// 返回 false 表示这张贴图不该动，why 说明原因。</summary>
        public static bool MergeSlotRules(List<int> owners, Dictionary<int, Rule> slotRules,
                                          out Rule merged, out string why)
        {
            merged = null; why = "";
            if (owners == null || owners.Count == 0) { why = "没有任何部位引用它"; return false; }
            var off = new List<string>();
            Rule best = null;
            foreach (var sk in owners)
            {
                Rule r;
                if (slotRules == null || !slotRules.TryGetValue(sk, out r) || r == null)
                { off.Add(KName(sk) + "(未启用)"); continue; }
                if (r.Format == "keep") { off.Add(KName(sk) + "(原样不动)"); continue; }
                best = RuleResolver.Merge(best, r);
            }
            if (off.Count > 0) { why = "被 " + string.Join("、", off.ToArray()) + " 共用，那些部位选择不动它"; return false; }
            merged = best;
            return best != null;
        }

        /// <summary>槽位 → 名字（日志用）。人物卡的键（≥100000）会带上组名。</summary>
        public static string KName(int key)
        {
            return Chara.IsCharaKey(key) ? Chara.KeyName(key) : Card.SlotName(key);
        }

        /// <summary>槽位 → 名字（日志用）。</summary>
        internal static List<string> OwnerNames(List<int> keys)
        {
            var l = new List<string>();
            if (keys == null) return l;
            foreach (var k in keys) l.Add(KName(k));
            return l;
        }

        /// <summary>贴图 → 拥有它的键列表。衣服卡用「槽位键」，人物卡用「组·部位键」。</summary>
        public static Dictionary<object, List<int>> TexKeys(byte[] b, bool chara)
        {
            var d = new Dictionary<object, List<int>>();
            if (chara)
            {
                foreach (var bd in Chara.Bindings(b))
                {
                    List<int> l;
                    if (!d.TryGetValue(bd.TexId, out l)) { l = new List<int>(); d[bd.TexId] = l; }
                    if (!l.Contains(bd.Key)) l.Add(bd.Key);
                }
                return d;
            }
            foreach (var bd in Card.SlotBindings(b))
            {
                List<int> l;
                if (!d.TryGetValue(bd.TexId, out l)) { l = new List<int>(); d[bd.TexId] = l; }
                if (!l.Contains(bd.SlotKey)) l.Add(bd.SlotKey);
            }
            return d;
        }

        /// <summary>每张贴图的绑定签名集合（人物卡按「组·部位|材质|属性」）。</summary>
        public static Dictionary<object, List<string>> SigMap(byte[] b, bool chara)
        {
            if (!chara) return TextureSigs(b);
            var d = new Dictionary<object, List<string>>();
            foreach (var bd in Chara.Bindings(b))
            {
                List<string> l;
                if (!d.TryGetValue(bd.TexId, out l)) { l = new List<string>(); d[bd.TexId] = l; }
                string s = Chara.KeyName(bd.Key) + "|" + NormMaterial(bd.Material) + "|" + (bd.Property ?? "");
                if (!l.Contains(s)) l.Add(s);
                if (bd.ObjType >= 3)                       // 本体贴图再加一条不带组名的签名，便于跨卡匹配
                {
                    string s2 = Chara.BodySig(bd);
                    if (!l.Contains(s2)) l.Add(s2);
                }
            }
            foreach (var k in new List<object>(d.Keys)) d[k].Sort(StringComparer.Ordinal);
            return d;
        }

        // ---------------------------------------------------------------- 预设（可导出、可套用到同款服装）
        // 「同款服装、只有贴图不同」的卡之间，TexID 会平移、材质会多出 .MECopy1 副本，
        // 但「哪个部位、哪个材质、哪个属性用哪张贴图」这套绑定关系是一致的 → 用它当跨卡匹配键。
        // 实测三张 KKCoordeF 参考卡：卡1↔卡3 有 78 个 TexID 绑定完全一致；
        // 卡1↔卡2（早期版本）TexID 集合都不同、53 个共有里 14 个绑定不同，
        // 但按「部位|材质|属性」签名匹配仍有 59 个能对上，且签名无重复。

        /// <summary>材质名归一化：去掉 MaterialEditor 的 ".MECopyN" 副本后缀（同款服装不同版本的主要差异）。</summary>
        public static string NormMaterial(string m)
        {
            if (string.IsNullOrEmpty(m)) return "";
            int i = m.LastIndexOf(".MECopy", StringComparison.OrdinalIgnoreCase);
            if (i <= 0) return m;
            for (int k = i + 7; k < m.Length; k++)
                if (m[k] < '0' || m[k] > '9') return m;          // .MECopy 后面不是纯数字 → 不是副本后缀
            return m.Substring(0, i);
        }

        /// <summary>每张贴图被哪些 shader 用到（读 MaterialShaderList + 贴图绑定关联起来）。
        /// key = TexID；值 = 用到它的所有 shader 名（去重）。缺数据时返回空表。</summary>
        public static Dictionary<object, List<string>> TexShaders(byte[] b)
        {
            var d = new Dictionary<object, List<string>>();
            var mats = Card.MaterialShaders(b);
            if (mats.Count == 0) return d;
            var byKey = new Dictionary<string, string>();
            foreach (var m in mats)
            {
                // 同一 (槽位,材质名) 可能有多条（不同 RenderQueue），取第一条即可
                string k = m.SlotKey + "|" + NormMaterial(m.Material);
                if (!byKey.ContainsKey(k)) byKey[k] = m.Shader;
            }
            foreach (var bd in Card.SlotBindings(b))
            {
                string sh;
                if (!byKey.TryGetValue(bd.SlotKey + "|" + NormMaterial(bd.Material), out sh)) continue;
                if (string.IsNullOrEmpty(sh)) continue;
                List<string> l;
                if (!d.TryGetValue(bd.TexId, out l)) { l = new List<string>(); d[bd.TexId] = l; }
                if (!l.Contains(sh)) l.Add(sh);
            }
            foreach (var k in new List<object>(d.Keys)) d[k].Sort(StringComparer.Ordinal);
            return d;
        }

        /// <summary>该贴图是否"完全不含 alpha 着色器"。texShaders 为空（读不到 shader）时返回 false（保守）。</summary>
        static bool AllShadersNonAlpha(Dictionary<object, List<string>> texShaders, object key)
        {
            List<string> names;
            if (texShaders == null || !texShaders.TryGetValue(key, out names) || names.Count == 0) return false;
            foreach (var n in names)
                if (n != null && n.ToLowerInvariant().Contains("alpha")) return false;
            return true;
        }

        /// <summary>一条绑定的签名：部位|材质(去副本后缀)|属性。</summary>
        public static string BindingSig(int slotKey, string material, string prop)
        {
            return Card.SlotKey2Text(slotKey) + "|" + NormMaterial(material) + "|" + (prop ?? "");
        }

        /// <summary>每张贴图的绑定签名集合（去重排序）。</summary>
        public static Dictionary<object, List<string>> TextureSigs(byte[] b)
        {
            var d = new Dictionary<object, List<string>>();
            foreach (var bd in Card.SlotBindings(b))
            {
                List<string> l;
                if (!d.TryGetValue(bd.TexId, out l)) { l = new List<string>(); d[bd.TexId] = l; }
                string s = BindingSig(bd.SlotKey, bd.Material, bd.Property);
                if (!l.Contains(s)) l.Add(s);
            }
            foreach (var k in new List<object>(d.Keys)) d[k].Sort(StringComparer.Ordinal);
            return d;
        }
    }
}

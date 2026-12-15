using System;
using System.Collections.Generic;
using static KoiCardTexTool.TexTool;

namespace KoiCardTexTool
{
    internal readonly record struct TextureDecision(TexJob Job, BinRef Source, TexFmt Format,
        List<string> Properties, Rule Rule, bool Keep);

    // One immutable set of bindings per card. No image decoding or scheduling here.
    internal sealed class TextureRules(MMap dic, Dictionary<object, List<string>> props,
        Dictionary<string, Rule> plan, List<string> only, bool charaCard, int charaGroupMask,
        Dictionary<object, List<int>> texSlots, Dictionary<int, Rule> slotRules,
        Preset preset, Dictionary<object, List<string>> texSigs, bool uniformMode)
    {
        internal TextureDecision Resolve(int i)
        {
            object key = dic.Keys[i];
            var j = new TexJob { Key = key };
            Action<string> lg = delegate (string s) { if (s != null) j.Lines.Add(s); };

            var v = dic.Vals[i] as BinRef;
            TexFmt fmt = Sniff(v);
            List<string> pl;
            if (!props.TryGetValue(key, out pl)) pl = new List<string>();
            string cls = Classes.Classify(pl);
            string pstr = Card.PropsToString(pl);

            Rule rule = null;
            plan?.TryGetValue(cls, out rule);

            bool keep = false;
            if (rule != null) keep = rule.Format == "keep";
            else if (only != null)
            {
                keep = true;
                foreach (var sub in only)
                    foreach (var p0 in pl)
                        if ((p0 ?? "").ToLowerInvariant().Contains(sub)) { keep = false; break; }
            }

            bool excluded = charaCard && charaGroupMask == -1;
            // 人物卡组过滤：拥有它的组必须**全部**在掩码里，否则原样不动
            if (charaGroupMask != 0 && charaCard)
            {
                List<int> own = null;
                if (texSlots != null) texSlots.TryGetValue(key, out own);
                var off = new List<string>();
                if (own != null)
                    foreach (var sk in own)
                    {
                        int g = Chara.KeyGroup(sk);
                        if (g < 0 || g > 30 || (charaGroupMask & (1 << g)) == 0) off.Add(KName(sk));
                    }
                if (off.Count > 0)
                {
                    excluded = true;
                    lg(string.Format("  [组过滤] TexID {0}: 属于未选中的 {1} —— 原样保留", key, string.Join("、", off.ToArray())));
                    j.Skipped.Add(string.Format("TexID {0} ({1}, {2}): 属于未选中的组", key, FmtName(fmt), Human(v.Len)));
                }
            }

            // 通用设置（整卡统一 / 不像同款强制）：先给整卡一个默认规则，再让部位/单张规则覆盖
            if (uniformMode)
            {
                keep = preset.Uniform.Format == "keep";
                rule = preset.Uniform.Clone();
            }

            // 按部位模式：这张贴图的规则改由「拥有它的部位」决定（整卡统一时部位表不参与）
            if (slotRules != null && !uniformMode)
            {
                List<int> owners = null;
                if (texSlots != null) texSlots.TryGetValue(key, out owners);
                Rule merged; string why;
                if (MergeSlotRules(owners, slotRules, out merged, out why))
                {
                    keep = false;
                    rule = merged;                      // 覆盖类型表来的规则
                    if (owners != null && owners.Count > 1)
                        lg(string.Format("  [共用] TexID {0}: {1} 张部位共享 → 按 {2}{3} 处理",
                            key, owners.Count, merged.Format,
                            merged.Size > 0 ? "/" + merged.Size : ""));
                }
                else
                {
                    keep = true;
                    string ownerTxt = owners == null || owners.Count == 0
                        ? "没有任何部位引用" : string.Join(" + ", OwnerNames(owners).ToArray());
                    lg(string.Format("  [保留] TexID {0}: {1} —— {2}", key, ownerTxt, why));
                    j.Skipped.Add(string.Format("TexID {0} ({1}, {2}): {3}", key, FmtName(fmt),
                        Human(v.Len), why));
                }
            }

            // 预设里的「单张贴图规则」优先级最高：用户明确点过这一张，就不受部位/共用规则约束
            // （强制套用通用设置时不用预设的单张规则 —— 那是给同款服装的，套到别的衣服上没意义）
            if (preset != null && preset.Textures.Count > 0 && !uniformMode)
            {
                List<string> sg = null;
                if (texSigs != null) texSigs.TryGetValue(key, out sg);
                var hits = preset.Match(key, sg);
                if (hits.Count > 0)
                {
                    Rule best = null;
                    foreach (var h in hits) best = RuleResolver.Merge(best, h);
                    rule = best;
                    keep = best.Format == "keep";
                    j.PresetMatched++;
                    if (j.UsedTex != null) j.UsedTex.Add(key.ToString());
                    lg(string.Format("  [预设] TexID {0}: 单张指定 {1}{2}", key, best.Format,
                        best.Size > 0 ? "/" + best.Size : "/不缩放"));
                }
            }

            if (excluded) keep = true;
            j.St = new TexStat { SourceFormat = FmtName(fmt), Id = key, Cls = cls, InBytes = v.Len, Props = pstr };
            var st = j.St;
            if (keep)
            {
                st.Fmt = "keep"; st.Mode = cls + "/原样"; st.OutBytes = v.Len;
            }
            return new TextureDecision(j, v, fmt, pl, rule, keep);
        }
    }
}

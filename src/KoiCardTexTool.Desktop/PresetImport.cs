using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace KoiCardTexTool.Desktop;

// Only translate fields with a WPF equivalent. Never fall back to a numeric texture ID.
internal sealed class PresetImport
{
    readonly TexTool.Preset source;
    readonly int[] edges;
    readonly Dictionary<string, Rule> types = new();
    readonly int? quality;
    readonly bool? own;
    readonly bool batch;
    internal bool HasSettings => quality.HasValue || own.HasValue;
    internal bool HasRules => types.Count + source.Parts.Count + source.Textures.Count > 0;
    internal string Summary => "旧格式导入" + (quality.HasValue ? $"  ·  JPEG {quality}" : "") +
        (own.HasValue ? $"  ·  独占保护{(own.Value ? "开" : "关")}" : "") +
        "。保留当前档位，仅导入上述全局参数和可匹配的上限、格式。锐化、放大与通用回退不迁移。";

    internal PresetImport(string json, JsonElement root, int[] edges)
    {
        this.edges = edges;
        source = TexTool.PresetLoadText(json);
        if (root.TryGetProperty("quality", out var q))
        {
            if (!q.TryGetInt32(out int value) || value is < 1 or > 100)
                throw new InvalidDataException("JPEG 质量必须在 1 到 100 之间。");
            quality = value;
        }
        if (root.TryGetProperty("ownProtect", out var enabled)) own = enabled.GetBoolean();
        batch = root.TryGetProperty("presetKind", out var kind) && kind.GetString() == "batch";
        if (root.TryGetProperty("plan", out var plan))
            foreach (var item in plan.EnumerateObject()) types.Add(item.Name, TexTool.ReadRule(item.Value));
        if (!HasSettings && !HasRules) throw new InvalidDataException("该预设没有可迁移的设置。");
    }

    internal void Apply(WorkspaceViewModel vm)
    {
        if (quality.HasValue) vm.Quality = quality.Value;
        if (own.HasValue) vm.Own = own.Value;
    }

    internal PresetMatch[] Match(IReadOnlyList<TextureEntry> entries)
    {
        var rows = new List<PresetMatch>();
        var targets = entries.Where(e => e.IsCharacter == source.IsChara).ToArray();
        var signatures = targets.SelectMany(e => e.ImportSignatures).ToHashSet(StringComparer.Ordinal);
        bool compatible = source.IsChara || source.AllSigs().Count > 0 &&
            source.Score(signatures) >= Math.Max(.5, source.MinMatch);
        var claimed = new HashSet<long>();

        void Add(string label, Rule rule, TextureEntry target = null, string issue = null)
        {
            var keep = rule.Format == "keep";
            bool supported = keep || rule.Format is "auto" or "png" && edges.Contains(rule.Size) &&
                rule.SharpenPct < 0 && string.IsNullOrEmpty(rule.SharpenMode) && rule.GrayA < 0 && rule.Up <= 0;
            string action = keep ? "原样保留" : $"{rule.Format} · {rule.Size} px";
            if (!supported) issue = "不支持该规则";
            if (target != null) claimed.Add(target.Id);
            rows.Add(new(0, issue == null ? target?.Id : null, action,
                target == null ? "—" : string.Join("、", target.Parts), issue ?? "已匹配",
                new TextureOverride(rule.Format, keep ? 0 : rule.Size)) { Label = label });
        }

        foreach (var texture in source.Textures)
        {
            var keys = texture.Sigs.ToHashSet(StringComparer.Ordinal);
            bool complete = keys.Count > 0 && keys.All(s => s.Split('|') is [_, { Length: > 0 }, { Length: > 0 }]);
            var candidates = complete ? targets.Where(e => keys.SetEquals(e.ImportSignatures)).ToArray() : [];
            if (candidates.Length == 1) Add(texture.Id, texture.Rule, candidates[0]);
            else Add(texture.Id, texture.Rule, null, !complete ? "绑定不完整" :
                candidates.Length > 1 ? "匹配不唯一" : "无匹配");
        }
        foreach (var (key, rule) in source.Parts)
        {
            string name = TexTool.KName(key);
            var candidates = targets.Where(e => e.SlotKeys.Contains(key)).ToArray();
            if (candidates.Length == 0 || !compatible) Add(name, rule, null, "无匹配");
            else foreach (var entry in candidates)
            {
                if (claimed.Contains(entry.Id)) continue;
                Add(name, rule, entry, entry.SlotKeys.Length == 1 ? null : "共享部位");
            }
        }
        foreach (var (type, rule) in types)
        {
            var candidates = (batch ? entries : targets).Where(e => e.ClassKey == type).ToArray();
            if (candidates.Length == 0) Add(type, rule, null, "无匹配");
            else foreach (var entry in candidates)
                if (!claimed.Contains(entry.Id)) Add(type, rule, entry);
        }
        return PresetStore.ResolveConflicts(rows);
    }
}

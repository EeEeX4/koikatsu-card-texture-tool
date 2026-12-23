// Adapted from KoiCardTexTool.Desktop 2.0.0 PresetStore, PresetImport and TextureCatalog (MIT). No WPF dependency.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KoiCardTexTool.Worker;

internal sealed record ProfileSettings(int Mode, int FixedEdge, int Quality, bool LimitEnabled, int Limit, bool Own)
{
    internal bool Valid(int[] edges) => Mode is >= 0 and <= 3 && Quality is >= 1 and <= 100 &&
        edges.Contains(FixedEdge) && edges.Contains(Limit);


}

internal sealed record SavedRule(long Id, string BindingHash, string ContentHash, bool Unique, string Format, int Limit);
internal sealed record RulePreset(string Schema, ProfileSettings Settings, bool Character, SavedRule[] Rules)
{
    [JsonIgnore] internal PresetImport Import { get; init; }
}
internal sealed record PresetMatch(long Source, long? Target, string Description, string Part, string Status, TextureOverride Rule)
{
    public string Label { get; init; } = Source.ToString();
}

internal static class PresetStore
{
    const string Schema = "KoiCardTexTool.Desktop/1";
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, IgnoreReadOnlyProperties = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false
    };

    // Only fingerprints leave the application. No source paths, image bytes or material names.
    static string Fingerprint(IEnumerable<string> signatures)
    {
        var sorted = signatures.Distinct().Order(StringComparer.Ordinal).ToArray();
        if (sorted.Length == 0) return "";
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(sorted)));
    }

    internal static RulePreset Read(string path, int[] edges)
    {
        if (new FileInfo(path).Length > 32 * 1024 * 1024) throw new InvalidDataException("预设过大，请选择 JSON 或带预设的 PNG。");
        string data = PresetIo.ReadJson(path) ?? throw new InvalidDataException("无法读取预设。");
        if (!data.TrimStart().StartsWith('{')) throw new InvalidDataException("文件中没有工具可识别的预设。");
        using var doc = JsonDocument.Parse(data, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("tool", out var tool) &&
            tool.GetString() == "KoiCardTexTool" && root.TryGetProperty("version", out var oldVersion) &&
            oldVersion.GetInt32() is 1 or 2)
            return new RulePreset("import", null, false, []) { Import = new PresetImport(data, root, edges) };
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("schema", out var version) || version.ValueKind != JsonValueKind.String || version.GetString() != Schema)
            throw new InvalidDataException("请选择工具保存的 JSON 或内嵌预设的 PNG 文件。");
        var file = JsonSerializer.Deserialize<RulePreset>(data, Json);
        static bool ValidHash(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
        if (file?.Settings is not { } s || !s.Valid(edges) || file.Rules == null ||
            file.Rules.Any(r => r == null || r.Format is not ("keep" or "png" or "auto") ||
                r.Limit != 0 && !edges.Contains(r.Limit) || !ValidHash(r.ContentHash) ||
                r.BindingHash != "" && !ValidHash(r.BindingHash)) ||
            file.Rules.Select(r => r.Id).Distinct().Count() != file.Rules.Length)
            throw new InvalidDataException("预设包含重复编号、无效参数或缺失的贴图指纹。");
        return file;
    }

    internal static PresetMatch[] Match(RulePreset preset, IReadOnlyList<TextureEntry> entries)
    {
        if (preset.Import != null) return preset.Import.Match(entries);
        var groups = entries.Where(e => e.IsCharacter == preset.Character).ToLookup(e => Fingerprint(e.Signatures));
        var matches = new List<PresetMatch>();
        foreach (var rule in preset.Rules)
        {
            var candidates = groups[rule.BindingHash].ToArray();
            var same = candidates.Where(e => e.ContentHash == rule.ContentHash).ToArray();
            TextureEntry target = null;
            string status = "无匹配";
            if (same.Length == 1) { target = same[0]; status = "内容一致"; }
            else if (same.Length == 0 && candidates.Length == 1 && rule.Unique && rule.BindingHash.Length > 0)
            {
                target = candidates[0];
                status = "绑定一致";
            }
            else if (candidates.Length > 1) status = "匹配不唯一";
            string action = rule.Format switch { "keep" => "原样保留", "png" => "PNG", _ => "自动" };
            if (rule.Limit > 0 && rule.Format != "keep") action += $" ≤ {rule.Limit} px";
            matches.Add(new(rule.Id, target?.Id, action, target == null ? "—" : string.Join("、", target.Parts),
                status, new TextureOverride(rule.Format, rule.Limit)));
        }
        return ResolveConflicts(matches);
    }

    internal static PresetMatch[] ResolveConflicts(List<PresetMatch> matches)
    {
        // Never silently resolve a many-to-one mapping by iteration order.
        var conflicts = matches.Where(m => m.Target != null).GroupBy(m => m.Target.Value)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return matches.Select(m => m.Target is long id && conflicts.Contains(id)
            ? m with { Target = null, Status = "规则冲突" } : m).ToArray();
    }
}

// Only translate fields with a WPF equivalent. Never fall back to a numeric texture ID.
internal sealed class PresetImport
{
    readonly TexTool.Preset source;
    readonly int[] edges;
    readonly Dictionary<string, Rule> types = new();
    internal readonly int? quality;
    internal readonly bool? own;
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

internal sealed record TextureEntry(long Id, string[] Parts, string[] Signatures, bool IsCharacter,
    string ContentHash, int[] SlotKeys, string ClassKey, string[] ImportSignatures);

internal static class DesktopProfile
{
    internal static ProfileSettings Apply(string path, byte[] bytes, Dictionary<long,TextureOverride> overrides)
    {
        var file = PresetStore.Read(path, [256,512,1024,2048,4096,8192]);
        var settings = file.Settings ?? new ProfileSettings(2,1024,file.Import.quality ?? 90,false,1024,file.Import.own ?? false);
        if (file.Rules.Length == 0 && file.Import?.HasRules != true) return settings;
        var matches = PresetStore.Match(file, Entries(bytes));
        var unmatched = matches.Where(m => !m.Target.HasValue).ToArray();
        if (unmatched.Length > 0 || matches.Length == 0)
            throw new InvalidDataException($"预设有 {unmatched.Length} 条规则未能安全匹配，请在桌面版核对后重试。");
        foreach (var match in matches) overrides.TryAdd(match.Target.Value,match.Rule);
        return settings;
    }

    static IReadOnlyList<TextureEntry> Entries(byte[] bytes)
    {
        var map = CardDocument.Open(bytes).DictionaryMap;
        if (map == null || map.Keys.Count == 0) return Array.Empty<TextureEntry>();
        bool character = Chara.IsCharaCard(bytes);
        var bindings = (character
            ? Chara.Bindings(bytes).Select(b => (b.TexId, Key: b.Key, b.Material, b.Property))
            : Card.SlotBindings(bytes).Select(b => (b.TexId, Key: b.SlotKey, b.Material, b.Property)))
            .ToLookup(b => b.TexId);
        var properties = Card.TextureProperties(bytes);
        var entries = new List<TextureEntry>(map.Keys.Count);
        for (int i = 0; i < map.Keys.Count; i++)
        {
            long id = (long)map.Keys[i];
            var item = (BinRef)map.Vals[i];
            var owners = bindings[id];
            var keys = owners.Select(b => b.Key).Distinct().Order().ToArray();
            var parts = keys.Length > 0
                ? keys.Select(TexTool.KName).Distinct().ToArray()
                : new[] { "未引用" };
            // Packed keys include the outfit. Length-prefix material names to avoid delimiter collisions.
            var signatures = owners.Select(b =>
            {
                string material = TexTool.NormMaterial(b.Material);
                return FormattableString.Invariant($"{b.Key}|{material.Length}:{material}|{b.Property}");
            }).Distinct().Order(StringComparer.Ordinal).ToArray();
            if (!properties.TryGetValue(id, out var props)) props = new List<string>();
            var importSignatures = owners.SelectMany(b =>
            {
                if (!character) return new[] { TexTool.BindingSig(b.Key, b.Material, b.Property) };
                string full = $"{Chara.KeyName(b.Key)}|{TexTool.NormMaterial(b.Material)}|{b.Property}";
                return Card.SlotObjType(Chara.KeySlot(b.Key)) >= 3
                    ? new[] { full, TexTool.BindingSig(Chara.KeySlot(b.Key), b.Material, b.Property) }
                    : new[] { full };
            }).Distinct().ToArray();
            entries.Add(new TextureEntry(id, parts, signatures, character, Convert.ToHexString(SHA256.HashData(item.B.AsSpan(item.Off, item.Len))),
                keys, Classes.Classify(props), importSignatures));
        }
        return entries;
    }
}

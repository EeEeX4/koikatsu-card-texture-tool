using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KoiCardTexTool.Desktop;

internal sealed record ProfileSettings(int Mode, int FixedEdge, int Quality, bool LimitEnabled, int Limit, bool Own)
{
    internal static ProfileSettings Capture(WorkspaceViewModel vm) =>
        new(vm.Mode, vm.Edge, vm.Quality, vm.LimitEnabled, vm.Limit, vm.Own);

    public string Summary => Texts.Get(Mode switch { 0 => "Fixed", 1 => "Compact", 2 => "Balanced", 3 => "Quality", _ => "Unknown" }) + "   ·   " +
        (Mode == 0 ? $"{FixedEdge} px" : LimitEnabled ? $"{Texts.Get("Auto")} ≤ {Limit} px" : Texts.Get("AutoSize")) +
        $"   ·   JPEG {Quality}" + (Mode != 0 && Own ? "   ·   " + Texts.Get("OwnActive") : "");

    internal bool Valid(int[] edges) => Mode is >= 0 and <= 3 && Quality is >= 1 and <= 100 &&
        edges.Contains(FixedEdge) && edges.Contains(Limit);

    internal void Apply(WorkspaceViewModel vm)
    {
        vm.Mode = Mode;
        vm.Edge = FixedEdge;
        vm.Quality = Quality;
        vm.Limit = Limit;
        vm.LimitEnabled = LimitEnabled;
        vm.Own = Own;
    }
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

    internal static RulePreset Capture(WorkspaceViewModel vm, bool includeRules)
    {
        var saved = new List<SavedRule>();
        var entries = vm.Editor.Entries;
        if (includeRules && vm.Selected is { } card && card.Rules.Count > 0)
        {
            card.CheckSource();
            var byId = entries.ToDictionary(e => e.Id);
            var hashes = entries.ToLookup(e => Fingerprint(e.Signatures));
            foreach (var (id, rule) in card.Rules.OrderBy(r => r.Key))
            {
                if (!byId.TryGetValue(id, out var entry)) throw new InvalidOperationException("请等贴图加载完成后再保存。");
                string key = Fingerprint(entry.Signatures);
                bool unique = key.Length != 0 && hashes[key].Count() == 1 &&
                    entry.Signatures.All(s => !s.Contains("|0:|", StringComparison.Ordinal));
                saved.Add(new(id, key, entry.ContentHash, unique, rule.Format, rule.Limit));
            }
        }
        return new RulePreset(Schema, ProfileSettings.Capture(vm), entries.FirstOrDefault()?.IsCharacter == true, saved.ToArray());
    }

    internal static void Save(string path, RulePreset preset)
    {
        if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请以 .json 扩展名保存预设。");
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), $".kk-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, preset, Json);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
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

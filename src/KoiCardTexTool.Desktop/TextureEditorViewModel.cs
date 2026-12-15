#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KoiCardTexTool.Desktop;

internal sealed class TextureRow(TextureEntry entry, CardItem card) : ObservableModel
{
    public TextureEntry Entry { get; } = entry;
    public string Parts => string.Join("、", Entry.Parts);
    public string Size => FormatBytes(Entry.Bytes);
    public bool Shared => Entry.Parts.Length > 1 || Entry.Groups.Length > 1;
    public bool Custom => card.Rules.ContainsKey(Entry.Id);
    internal TextureOverride Rule => card.Rules.TryGetValue(Entry.Id, out var value)
        ? value : new TextureOverride("auto", 0);
    public string Label
    {
        get
        {
            if (!Custom) return "跟随全局";
            if (Rule.Format == "keep") return "原样保留";
            string format = Rule.Format == "png" ? "PNG" : "自动";
            return Rule.Limit > 0 ? $"{format} · ≤ {Rule.Limit}" : format;
        }
    }
    internal void Refresh()
    {
        Notify(nameof(Custom));
        Notify(nameof(Label));
    }
}

internal sealed class TextureEditorViewModel(WorkspaceViewModel owner) : ObservableModel
{
    const string AllGroups = "全部分组", AllParts = "全部部位", AllKinds = "全部类型";
    readonly SemaphoreSlim loader = new(1, 1);
    CancellationTokenSource? loading;
    CardItem? card;
    TextureRow[] all = [];
    bool active, onlyCustom;
    string search = "", group = AllGroups, part = AllParts, kind = AllKinds, message = "";
    int formatIndex, limitIndex;
    TextureRow? current;

    public WorkspaceViewModel Workspace => owner;
    public bool Active
    {
        get => active;
        set { if (Set(ref active, value)) CardChanged(); }
    }
    internal IReadOnlyList<TextureEntry> Entries { get; private set; } = [];
    public string[] Groups { get; private set; } = [AllGroups];
    public bool HasGroups => Groups.Length > 1;
    public string Group
    {
        get => group;
        set
        {
            if (value == null || !Groups.Contains(value) || !Set(ref group, value)) return;
            UpdateParts();
            Notify(nameof(CanIsolate));
            Filter();
        }
    }
    public string[] Parts { get; private set; } = [AllParts];
    public string[] Kinds { get; private set; } = [AllKinds];
    public string Part
    {
        get => part;
        set { if (value != null && Set(ref part, value)) Filter(); }
    }
    public string Kind
    {
        get => kind;
        set { if (value != null && Set(ref kind, value)) Filter(); }
    }
    public string Search
    {
        get => search;
        set { if (Set(ref search, value ?? "")) Filter(); }
    }
    public bool OnlyCustom
    {
        get => onlyCustom;
        set { if (Set(ref onlyCustom, value)) Filter(); }
    }
    public TextureRow[] Rows { get; private set; } = [];
    public string Summary => Texts.F("Shown", Rows.Length, all.Length, FormatBytes(Rows.Sum(row => (long)row.Entry.Bytes)));
    public string RuleSummary => Texts.F("Overrides", card?.Rules.Count ?? 0);
    public bool CanUndo => card?.PreviousRules != null;
    public bool CanReset => card?.Rules.Count > 0;
    public string EmptyMessage => message.Length > 0 ? message : Rows.Length == 0 ? "没有符合筛选条件的贴图" : "";
    public string ApplyLabel => Texts.F("ApplyFiltered", Rows.Length);
    public TextureRow? Current
    {
        get => current;
        set
        {
            if (Set(ref current, value))
            {
                Notify(nameof(HasCurrent));
                ResetDraft();
            }
        }
    }
    public bool HasCurrent => Current != null;
    public string[] Formats { get; } = ["自动选择格式", "使用 PNG", "原样保留"];
    public string[] Limits { get; } = ["跟随全局", .. owner.Edges.Select(edge => $"{edge} px")];
    public int FormatIndex
    {
        get => formatIndex;
        set
        {
            if (value < 0 || value >= Formats.Length || !Set(ref formatIndex, value)) return;
            Notify(nameof(CanLimit));
            Notify(nameof(Hint));
        }
    }
    public int LimitIndex
    {
        get => limitIndex;
        set { if (value >= 0 && value < Limits.Length) Set(ref limitIndex, value); }
    }
    public bool CanLimit => FormatIndex != 2;
    public string Hint => FormatIndex switch
    {
        2 => "保持原始字节，跳过压缩和所有尺寸上限。",
        1 => "PNG 保留透明度，文件可能增大。HDR 保持原格式。",
        _ => "单图上限与全局上限同时启用时，取较小值。"
    };
    public string DraftLabel => Texts.T(Formats[FormatIndex]) + (CanLimit ? $" · {Texts.T(Limits[LimitIndex])}" : "");

    internal void CardChanged()
    {
        if (!Active || owner.Selected != card)
        {
            loading?.Cancel();
            loading = null;
        }
        if (card != owner.Selected)
        {
            card = owner.Selected;
            SetRows([], card == null ? "请先在压缩队列中添加并选择卡片" : "");
        }
        if (!Active || loading != null || all.Length > 0) return;
        if (card == null)
        {
            SetRows([], "请先在压缩队列中添加并选择卡片");
            return;
        }
        loading = new CancellationTokenSource();
        _ = LoadAsync(card, loading);
    }

    async Task LoadAsync(CardItem source, CancellationTokenSource request)
    {
        SetRows([], "正在读取贴图和部位…");
        try
        {
            var token = request.Token;
            await loader.WaitAsync(token);
            try
            {
                var entries = await Task.Run(() =>
                {
                    source.CheckSource();
                    return TextureCatalog.Load(source.Path, token);
                }, token);
                token.ThrowIfCancellationRequested();
                var rows = entries.OrderByDescending(t => t.Bytes).ThenBy(t => t.Id)
                    .Select(t => new TextureRow(t, source)).ToArray();
                SetRows(rows, rows.Length == 0 ? "这张卡没有可管理的贴图" : "");
            }
            finally { loader.Release(); }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (loading == request) SetRows([], "读取失败 · " + ex.Message);
        }
        finally
        {
            if (loading == request) loading = null;
            request.Dispose();
        }
    }

    void SetRows(TextureRow[] items, string status)
    {
        all = items;
        message = status;
        Entries = items.Select(r => r.Entry).ToArray();
        Notify(nameof(Entries));
        Groups = Entries.Any(e => e.IsCharacter)
            ? [AllGroups, .. Enumerable.Range(0, Chara.CoordNames.Length + 1).Select(Chara.GroupName)
                .Union(Entries.SelectMany(e => e.Groups))]
            : [AllGroups];
        Notify(nameof(Groups));
        Notify(nameof(HasGroups));
        Kinds = [AllKinds, .. items.Select(r => r.Entry.Kind).Distinct().Order()];
        Notify(nameof(Kinds));
        ClearFilters();
    }

    void UpdateParts()
    {
        // Chara.KeyName qualifies every part with its owning group. Keep the full list on the row.
        Parts = [AllParts, .. Entries.SelectMany(e => e.Parts)
            .Where(name => Group == AllGroups || name.StartsWith(Group + " · ", StringComparison.Ordinal))
            .Distinct().Order()];
        if (!Parts.Contains(part)) part = AllParts;
        Notify(nameof(Parts));
        Notify(nameof(Part));
    }

    internal void ClearFilters()
    {
        group = AllGroups;
        part = AllParts;
        kind = AllKinds;
        onlyCustom = false;
        search = "";
        Notify(nameof(Group));
        Notify(nameof(CanIsolate));
        UpdateParts();
        Notify(nameof(Kind));
        Notify(nameof(Search));
        Notify(nameof(OnlyCustom));
        Filter();
    }

    void Filter()
    {
        var selected = Current;
        string term = Search.Trim();
        bool byId = long.TryParse(term, out long id);
        Rows = all.Where(r =>
            (Group == AllGroups || r.Entry.Groups.Contains(Group)) &&
            (!OnlyCustom || r.Custom) &&
            (Part == AllParts || r.Entry.Parts.Contains(Part)) &&
            (Kind == AllKinds || r.Entry.Kind == Kind) &&
            (byId ? r.Entry.Id == id : term.Length == 0 ||
             r.Entry.Properties.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             r.Entry.Format.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             r.Parts.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
        Notify(nameof(Rows));
        Current = selected != null && Rows.Contains(selected) ? selected : Rows.FirstOrDefault();
        Notify(nameof(EmptyMessage));
        Notify(nameof(Summary));
        Notify(nameof(RuleSummary));
        Notify(nameof(CanUndo));
        Notify(nameof(CanReset));
        Notify(nameof(ApplyLabel));
    }

    void ResetDraft()
    {
        var rule = Current?.Rule ?? default;
        FormatIndex = rule.Format switch { "keep" => 2, "png" => 1, _ => 0 };
        LimitIndex = Array.IndexOf(owner.Edges, rule.Limit) + 1;
    }

    internal void Apply(bool filtered)
    {
        if (Current == null || card == null || owner.IsBusy) return;
        var next = new Dictionary<long, TextureOverride>(card.Rules);
        var rule = new TextureOverride(FormatIndex switch { 1 => "png", 2 => "keep", _ => "auto" },
            !CanLimit || LimitIndex == 0 ? 0 : owner.Edges[LimitIndex - 1]);
        TextureRow[] targets = filtered ? Rows : [Current];
        foreach (var row in targets)
        {
            if (rule.Format == "auto" && rule.Limit == 0) next.Remove(row.Entry.Id);
            else next[row.Entry.Id] = rule;
        }
        Commit(next);
    }

    public bool CanIsolate => Group != AllGroups && Entries.Any(e => e.Groups.Length == 1 && e.Groups[0] == Group);

    internal void IsolateGroup()
    {
        if (!CanIsolate) return;
        var next = new Dictionary<long, TextureOverride>();
        foreach (var entry in Entries)
        {
            if (entry.Groups.Length != 1 || entry.Groups[0] != Group)
                next[entry.Id] = new TextureOverride("keep", 0);
        }
        Commit(next);
    }

    internal void ImportRules(IReadOnlyDictionary<long, TextureOverride> replacements)
    {
        if (card == null || replacements.Count == 0) return;
        var next = new Dictionary<long, TextureOverride>(card.Rules);
        foreach (var entry in Entries)
        {
            if (!replacements.TryGetValue(entry.Id, out var rule)) continue;
            if (rule.Format == "auto" && rule.Limit == 0) next.Remove(entry.Id);
            else next[entry.Id] = rule;
        }
        Commit(next);
    }

    internal void ClearCard() => Commit(new Dictionary<long, TextureOverride>());
    internal void Undo()
    {
        if (card?.PreviousRules is { } previous) Commit(previous, true);
    }

    void Commit(IReadOnlyDictionary<long, TextureOverride> next, bool undo = false)
    {
        if (card == null || !Active || owner.IsBusy || owner.Selected != card) return;
        if (next.Count == card.Rules.Count && next.All(pair =>
            card.Rules.TryGetValue(pair.Key, out var value) && value == pair.Value)) return;
        owner.EditRules(card, next, undo);
        foreach (var row in all) row.Refresh();
        Filter();
        ResetDraft();
    }
}

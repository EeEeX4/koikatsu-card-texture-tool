using System;
using System.IO;
using System.Linq;

namespace KoiCardTexTool.Desktop;

internal sealed class PresetViewModel : ObservableModel
{
    readonly WorkspaceViewModel workspace;
    RulePreset preset;
    string fileName = "", message = "";
    bool useSettings = true, useRules = true, includeRules = true;

    internal PresetViewModel(WorkspaceViewModel workspace)
    {
        this.workspace = workspace;
        workspace.Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TextureEditorViewModel.Entries)) Refresh();
        };
        workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(workspace.Selected)) Refresh();
            if (e.PropertyName is nameof(workspace.Mode) or nameof(workspace.Edge) or nameof(workspace.Quality)
                or nameof(workspace.Own) or nameof(workspace.AdaptiveLimit)) Notify(nameof(CurrentSettings));
            if (e.PropertyName == nameof(workspace.IsBusy)) Notify(nameof(CanApply));
        };
    }

    public WorkspaceViewModel Workspace => workspace;
    public string CurrentSettings => ProfileSettings.Capture(workspace).Summary;
    public string FileName => preset == null ? "尚未打开预设" : fileName;
    public bool HasSettings => preset != null && (preset.Import?.HasSettings ?? true);
    public string Settings => preset?.Import?.Summary ?? preset?.Settings?.Summary ?? "可先保存当前设置，也可以打开 JSON 或 PNG 预设。";
    public string Message { get => message; internal set => Set(ref message, value); }
    public bool IncludeRules { get => includeRules; set => Set(ref includeRules, value); }
    public bool UseSettings
    {
        get => useSettings;
        set { if (Set(ref useSettings, value)) Notify(nameof(CanApply)); }
    }
    public bool UseRules
    {
        get => useRules;
        set { if (Set(ref useRules, value)) Notify(nameof(CanApply)); }
    }
    public PresetMatch[] Matches { get; private set; } = [];
    public bool HasRules => Matches.Length > 0;
    public bool CanApply => !workspace.IsBusy && preset != null &&
        (!UseRules || !HasRules || workspace.Editor.Entries.Count > 0) &&
        (UseSettings || UseRules && Matches.Any(m => m.Target != null));
    public string Summary => !HasRules ? "没有单图规则" : workspace.Editor.Entries.Count == 0 ?
        "请先选择有贴图的卡片并等待读取，或取消勾选合并规则。" :
        $"共 {Matches.Length} 条   ·   匹配 {Matches.Count(m => m.Target != null)} 条   ·   跳过 {Matches.Count(m => m.Target == null)} 条";
    public string EmptyText => HasRules ? "" : preset == null ? "打开预设后，在这里核对贴图匹配情况。" : "此预设只包含全局压缩设置。";

    internal void Save(string path)
    {
        var file = PresetStore.Capture(workspace, IncludeRules);
        PresetStore.Save(path, file);
        Show(file, path);
        Message = $"已保存 {file.Rules.Length} 条单图规则及全局设置。";
    }

    internal void Open(string path)
    {
        var file = PresetStore.Read(path, workspace.Edges);
        Show(file, path);
    }

    void Show(RulePreset file, string path)
    {
        preset = file;
        fileName = Path.GetFileName(path);
        Notify(nameof(FileName));
        Notify(nameof(Settings));
        Notify(nameof(HasSettings));
        UseSettings = HasSettings;
        UseRules = file.Import?.HasRules ?? file.Rules.Length > 0;
        Refresh();
    }

    void Refresh()
    {
        Message = "";
        Matches = preset == null ? [] : PresetStore.Match(preset, workspace.Editor.Entries);
        Notify(nameof(Matches));
        Notify(nameof(Summary));
        Notify(nameof(EmptyText));
        Notify(nameof(HasRules));
        Notify(nameof(CanApply));
    }

    internal void Apply()
    {
        if (!CanApply || !workspace.Editor.Active) return;
        var changes = Matches.Where(m => UseRules && m.Target.HasValue)
            .ToDictionary(m => m.Target.Value, m => m.Rule);
        if (changes.Count > 0) workspace.Selected.CheckSource();
        if (UseSettings)
        {
            if (preset.Import != null) preset.Import.Apply(workspace);
            else preset.Settings.Apply(workspace);
        }
        if (changes.Count > 0) workspace.Editor.ImportRules(changes);
        Message = (UseSettings ? "已应用全局设置。" : "") +
            (UseRules && HasRules ? $"已匹配 {changes.Count} 条，跳过 {Matches.Length - changes.Count} 条。" : "") +
            "可回到队列试算。";
    }
}

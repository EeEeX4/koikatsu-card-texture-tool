#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace KoiCardTexTool.Desktop;

internal abstract class ObservableModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void RefreshLabels() => Notify("");
    protected void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(name);
        return true;
    }

    protected static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        int index = 0;
        while (size >= 1024 && index < units.Length - 1)
        {
            size /= 1024;
            index++;
        }
        return size >= 100 ? $"{size:0} {units[index]}" : $"{size:0.##} {units[index]}";
    }
}

internal sealed class CardItem(string path, long bytes, DateTime modified, CardCover info) : ObservableModel
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    internal DateTime Modified => modified;
    internal long Bytes { get; } = bytes;
    public string Size => FormatBytes(Bytes);
    public string Kind => info.Kind;
    bool marked = true;
    public bool Marked { get => marked; set { if (Set(ref marked, value)) MarkChanged?.Invoke(); } }
    internal Action? MarkChanged { get; set; }
    internal Task<BitmapSource?> LargeCoverAsync() => info.DecodeAsync(Path, 1600);
    internal string Problem => info.Problem;
    public bool CanRepair => State == "可修复";
    public bool NeedsAttention => CanRepair || Problem.Length > 0 || State.EndsWith("失败", StringComparison.Ordinal);
    public bool HasMessage => Message.Length > 0 && Message != Output;
    private bool requested;
    private BitmapSource? cover;
    public BitmapSource? Cover
    {
        get
        {
            if (!requested)
            {
                requested = true;
                _ = LoadAsync();
            }
            return cover;
        }
    }

    async Task LoadAsync()
    {
        cover = await info.DecodeAsync(Path);
        Notify(nameof(Cover));
    }

    internal IReadOnlyDictionary<long, TextureOverride> Rules { get; private set; } = new Dictionary<long, TextureOverride>();
    internal IReadOnlyDictionary<long, TextureOverride>? PreviousRules { get; private set; }
    public string RuleLabel => Rules.Count == 0 ? "" : "  ·  " + Texts.F("RuleNumber", Rules.Count);
    internal void CheckSource()
    {
        var file = new FileInfo(Path);
        if (!file.Exists || file.Length != Bytes || file.LastWriteTimeUtc != modified)
            throw new IOException("原卡已变更或移走，请从队列移除后重新添加。");
    }

    internal void ReplaceRules(IReadOnlyDictionary<long, TextureOverride> next, bool undo)
    {
        PreviousRules = undo ? null : Rules;
        Rules = next;
        Notify(nameof(RuleLabel));
        Result(null);
        Update("待处理", Rules.Count == 0 ? "" : $"已设置 {Rules.Count} 张贴图的独立规则，下次试算和压缩时生效。");
    }
    public string State { get; private set; } = info.Problem.Length == 0 ? "待压缩" : "无法压缩";
    public string Output { get; private set; } = "";
    public string After { get; private set; } = "—";
    public string Saved { get; private set; } = "—";
    public string Message { get; private set; } = info.Problem;
    public IReadOnlyList<DetailRow> Rows { get; private set; } = [];

    internal void Update(string state, string message = "")
    {
        State = state;
        Message = message;
        Notify(nameof(State));
        Notify(nameof(Message));
        Notify(nameof(HasMessage));
        Notify(nameof(NeedsAttention));
        Notify(nameof(CanRepair));
    }

    private ProfileSettings? resultProfile;
    private int resized;
    public string ResultSettings => resultProfile == null ? "" : resultProfile.Summary + RuleLabel;
    public string ResultSummary => Output.Length == 0 ? "" : Texts.F("ResultRowCount", Rows.Count, resized, Size, After);

    internal void Result(RunResult? result, ProfileSettings? settings = null)
    {
        Output = result?.Output ?? "";
        After = result == null ? "—" : FormatBytes(result.Bytes);
        Saved = result == null || Bytes == 0 ? "—" : $"{1 - (double)result.Bytes / Bytes:0.#%}";
        Rows = result?.Rows ?? [];
        resultProfile = settings;
        resized = Rows.Count(row => row.Before != row.After);
        Notify(nameof(ResultSettings));
        Notify(nameof(ResultSummary));
        Notify(nameof(Output));
        Notify(nameof(After));
        Notify(nameof(Saved));
        Notify(nameof(Rows));
    }
}

internal sealed partial class WorkspaceViewModel : ObservableModel
{
    private sealed class Command(Action run, Func<bool> enabled) : ICommand
    {
        public bool CanExecute(object? parameter) => enabled();
        public void Execute(object? parameter)
        {
            if (enabled()) run();
        }
        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }
    }

    private const string OutputFolder = "KoiTexture-Output";
    private CancellationTokenSource? active;
    private CardItem? selected;
    private int mode = 2, edge = 512, limit = 2048, quality = 90;
    private bool own, recursive = true;
    private string outputDirectory = "", status = "";
    private double progress;
    private int revision;
    private BatchReport? report;
    public BatchReport? Report
    {
        get => report;
        private set
        {
            if (!Set(ref report, value)) return;
            Notify(nameof(ShowReport));
            Notify(nameof(CanReveal));
            Notify(nameof(ShowOptions));
            Notify(nameof(CanRetry));
        }
    }
    public bool ShowReport => Report != null;
    public bool ShowOptions => Report == null;
    public bool Empty => Cards.Count == 0;
    public bool HasCards => !Empty;
    public bool HasPreview => estimates != null;
    public bool ShowStatus => IsBusy || Status.Length > 0;
    public string StartLabel => Empty ? "开始压缩" : MarkedCount == 0 ? Texts.Get("PickCards") : !Cards.Any(c => c.Marked && c.Problem.Length == 0) ?
        Texts.Get("InvalidBatch") : Texts.F("StartN", MarkedCount);
    public string AdvancedLabel => Mode == 0 ? $"{Texts.Get("Fixed")} · {Edge} px" :
        AdaptiveLimit > 0 ? $"≤ {Limit} px" : Own || Quality != 90 ? "已自定义" : "";
    public bool FixedMode
    {
        get => Mode == 0;
        set { if (value != FixedMode) Mode = value ? 0 : 2; }
    }
    public void DismissReport() => Report = null;

    private long[]? estimates;

    public ObservableCollection<CardItem> Cards { get; } = new();
    public CardItem? Selected
    {
        get => selected;
        set
        {
            if (selected == value) return;
            if (selected != null) selected.PropertyChanged -= CurrentChanged;
            Set(ref selected, value);
            if (selected != null) selected.PropertyChanged += CurrentChanged;
            Editor.CardChanged();
            Notify(nameof(HasSelection));
            Notify(nameof(CanReveal));
            Notify(nameof(HasResult));
            CommandManager.InvalidateRequerySuggested();
        }
    }
    private bool rememberSettings = true, rememberQueue;
    private int pendingCount;
    public bool RememberSettings { get => rememberSettings; set => Set(ref rememberSettings, value); }
    public bool RememberQueue { get => rememberQueue; set => Set(ref rememberQueue, value); }
    internal int PendingCount
    {
        get => pendingCount;
        set
        {
            if (!Set(ref pendingCount, value)) return;
            Notify(nameof(HasPending));
            Notify(nameof(PendingLabel));
        }
    }
    public bool HasPending => PendingCount > 0;
    public string PendingLabel => Texts.F("RecoverN", PendingCount);
    internal void Inform(string message) => Status = message;

    internal async Task<int> RestoreAsync(IReadOnlyDictionary<string, PendingCard> candidates)
    {
        int restored = -1;
        await RunAsync(async token =>
        {
            Status = "正在核对上次的卡片…";
            var cards = await Task.Run(() =>
            {
                var items = new List<CardItem>();
                foreach (var entry in candidates.Values)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var file = new FileInfo(entry.Path);
                        if (!file.Exists || file.Length != entry.Bytes || file.LastWriteTimeUtc != entry.Modified) continue;
                        var item = new CardItem(file.FullName, entry.Bytes, entry.Modified, CardCover.Inspect(file.FullName));
                        if (item.Problem.Length > 0) continue;
                        if (entry.Rules.Count > 0) item.ReplaceRules(entry.Rules, true);
                        items.Add(item);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
                }
                return items;
            }, token);
            token.ThrowIfCancellationRequested();
            foreach (var card in cards) Cards.Add(card);
            Selected ??= cards.FirstOrDefault();
            restored = cards.Count;
            QueueChanged("已恢复上次的队列");
        });
        return restored;
    }

    public bool HasSelection => Selected != null;
    internal string RevealPath => Report is { SingleFolderOutput.Length: > 0 } r ? r.SingleFolderOutput : Selected?.Output ?? "";
    public bool CanReveal => RevealPath.Length > 0;
    public bool HasResult => Selected is { Output.Length: > 0 };
    private void CurrentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CardItem.Output))
        {
            Notify(nameof(HasResult));
            Notify(nameof(CanReveal));
        }
    }

    private void Option<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Set(ref field, value, name)) ResetPreview();
    }
    public int[] Edges { get; } = [256, 512, 1024, 2048, 4096, 8192];
    private bool limitEnabled;
    public int Mode
    {
        get => mode;
        set
        {
            if (value is < 0 or > 3 || !Set(ref mode, value)) return;
            DismissReport();
            Notify(nameof(FixedMode));
            Notify(nameof(AdvancedLabel));
            Notify(nameof(ModeHint));
            Notify(nameof(IsAdaptive));
        }
    }
    public bool IsAdaptive => Mode != 0;
    public bool LimitEnabled { get => limitEnabled; set => SetLimit(ref limitEnabled, value); }
    public int Limit { get => limit; set => SetLimit(ref limit, value); }
    public int AdaptiveLimit => LimitEnabled ? Limit : 0;

    private void SetLimit<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        int previous = AdaptiveLimit;
        if (!Set(ref field, value, name) || previous == AdaptiveLimit) return;
        Notify(nameof(AdaptiveLimit));
        ResetPreview();
    }
    public string ModeHint => Mode switch
    {
        1 => "优先减小体积，按贴图内容自动调整尺寸。",
        2 => "综合体积和编码误差，优先保护蕾丝、网格与细线。",
        3 => "偏重细节保留，允许使用更大的贴图。",
        _ => "统一限制长边，原样保留的贴图除外。"
    };
    public int Edge { get => edge; set { if (Set(ref edge, value)) Notify(nameof(AdvancedLabel)); } }
    public int Quality { get => quality; set => Option(ref quality, value); }
    public bool Own { get => own; set => Option(ref own, value); }
    public bool Recursive { get => recursive; set => Set(ref recursive, value); }
    public string OutputDirectory { get => outputDirectory; set { if (Set(ref outputDirectory, value ?? "")) Notify(nameof(OutputHint)); } }
    public string OutputHint => string.IsNullOrWhiteSpace(OutputDirectory)
        ? "原卡旁的 KoiTexture-Output" : OutputDirectory;
    private Func<string>? localizedStatus;
    public string Status
    {
        get => localizedStatus?.Invoke() ?? status;
        private set
        {
            localizedStatus = null;
            status = value;
            Notify(nameof(Status));
            Notify(nameof(ShowStatus));
        }
    }
    private void SetStatus(Func<string> formatter)
    {
        localizedStatus = formatter;
        Notify(nameof(Status));
        Notify(nameof(ShowStatus));
    }
    public bool IsBusy => active != null;
    public double Progress { get => progress; private set { if (Set(ref progress, value)) Notify(nameof(Percent)); } }
    public string TotalText => Texts.F("Scope", MarkedCount, Cards.Count, FormatBytes(Cards.Where(c => c.Marked).Sum(c => c.Bytes)));
    public string PreviewLabel => estimates == null ? "试算后显示预计体积" : estimatedCount == MarkedCount ? "预计总量" : Texts.F("Partial", estimatedCount);
    private int estimatedCount;
    private long estimatedInput;
    private string Benefit(int index)
    {
        if (estimates == null || estimatedInput <= 0) return "";
        double change = (double)estimates[index] / estimatedInput - 1;
        return change switch
        {
            < -0.0005 => Texts.F("SavedPct", $"{-change:0.#%}"),
            > 0.0005 => Texts.F("GrewPct", $"{change:0.#%}"),
            _ => "持平"
        };
    }
    public string CompactBenefit => Benefit(0);
    public string BalancedBenefit => Benefit(1);
    public string QualityBenefit => Benefit(2);
    public string PreviewCompact => Estimate(0);
    public string PreviewBalanced => Estimate(1);
    public string PreviewQuality => Estimate(2);
    private string Estimate(int i) => estimates == null ? "—" : FormatBytes(estimates[i]);

    private void ShowPreview(long[]? totals)
    {
        estimates = totals;
        Notify(nameof(HasPreview));
        Notify(nameof(CompactBenefit));
        Notify(nameof(BalancedBenefit));
        Notify(nameof(QualityBenefit));
        Notify(nameof(PreviewLabel));
        Notify(nameof(PreviewCompact));
        Notify(nameof(PreviewBalanced));
        Notify(nameof(PreviewQuality));
    }

    private void ResetPreview()
    {
        DismissReport();
        Notify(nameof(AdvancedLabel));
        revision++;
        ShowPreview(null);
    }

    public ICommand PreviewCommand { get; }
    public ICommand CompressCommand { get; }
    public ICommand CheckCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand CancelCommand { get; }

    public TextureEditorViewModel Editor { get; }
    public PresetViewModel Presets { get; }

    internal void EditRules(CardItem card, IReadOnlyDictionary<long, TextureOverride> rules, bool undo = false)
    {
        if (IsBusy || card != Selected) return;
        card.ReplaceRules(rules, undo);
        ResetPreview();
        Progress = 0;
        Status = $"{card.Name} · {card.Rules.Count} 张贴图使用独立规则，重新试算可查看预计体积";
    }

    public WorkspaceViewModel()
    {
        InitQueue();
        Cards.CollectionChanged += (_, e) =>
        {
            Notify(nameof(Empty));
            Notify(nameof(HasCards));
            if (e.NewItems != null) foreach (CardItem card in e.NewItems) card.MarkChanged = MarkChanged;
        };
        Editor = new TextureEditorViewModel(this);
        Presets = new PresetViewModel(this);
        bool Ready() => !IsBusy && Cards.Count > 0;
        ICommand Batch(string action) => new Command(() => _ = RunAsync(t => ProcessAsync(action, t)),
            () => Ready() && Cards.Any(c => c.Marked && (action == "检查" || c.Problem.Length == 0)));
        PreviewCommand = Batch("试算");
        CompressCommand = Batch("压缩");
        CheckCommand = Batch("检查");
        CancelCommand = new Command(() =>
        {
            Status = "正在取消，请等待当前操作结束…";
            active!.Cancel();
            CommandManager.InvalidateRequerySuggested();
        }, () => active is { IsCancellationRequested: false });
        ClearCommand = new Command(() =>
        {
            Selected = null;
            Cards.Clear();
            Search = "";
            Filter = 0;
            QueueChanged("已清空队列");
        }, Ready);
        RemoveCommand = new Command(() =>
        {
            int index = Cards.IndexOf(Selected!);
            Cards.RemoveAt(index);
            Selected = Cards.Count == 0 ? null : Cards[Math.Min(index, Cards.Count - 1)];
            QueueChanged("已移除选中项");
        }, () => Ready() && Selected != null && Cards.Contains(Selected));
    }

    private void QueueChanged(string message)
    {
        retry.Clear();
        ResetPreview();
        RefreshQueue();
        NotifyScope();
        Progress = 0;
        Status = message;
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        using var source = new CancellationTokenSource();
        active = source;
        BeginFeedback();
        Notify(nameof(IsBusy));
        CommandManager.InvalidateRequerySuggested();
        Progress = 0;
        try
        {
            await work(source.Token);
            Progress = 100;
        }
        catch (OperationCanceledException) { Status = "已取消，已完成的结果已保留"; }
        catch (Exception ex) { Status = $"操作失败 · {ex.Message}"; }
        finally
        {
            active = null;
            EndFeedback();
            RefreshQueue();
            NotifyScope();
            Notify(nameof(IsBusy));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    internal Task RepairAsync(CardItem card, string destination) => RunAsync(async token =>
    {
        Status = "正在验证修复条件…";
        await Task.Run(() => CardTools.Inspect(card, destination, token), token);
        card.Update("已另存", $"修复副本已保存到 {destination}。队列中仍是原卡，请添加新副本进行压缩。");
        Status = "已另存修复副本，原卡未改动";
    });

    internal Task ExtractAsync(CardItem card, long[] ids, string parent) => RunAsync(async token =>
    {
        Status = $"正在导出 {ids.Length} 张原图…";
        string folder = await Task.Run(() => CardTools.Extract(card, ids, parent, token), token);
        Status = $"已导出 {ids.Length} 张原图 · {folder}";
    });

    internal Task RemoveFromCopyAsync(CardItem card, long[] ids, string destination) => RunAsync(async token =>
    {
        Status = "正在生成副本并检查贴图引用…";
        await Task.Run(() => CardTools.RemoveFromCopy(card, ids, destination, token), token);
        Status = $"已从副本移除 {ids.Length} 张贴图，原卡未改动 · {destination}";
    });

    internal Task ExportAsync(CardItem card, long id, string destination) => RunAsync(async token =>
    {
        Status = $"正在导出原图 · TexID {id}";
        await Task.Run(() =>
        {
            card.CheckSource();
            TextureCatalog.Export(card.Path, id, destination, token);
        }, token);
        Status = $"已导出原图 · {destination}";
    });

    public Task ImportAsync(IEnumerable<string> paths) => RunAsync(async token =>
    {
        Status = "正在查找卡片…";
        bool recurse = Recursive;
        string output = OutputDirectory.Trim();
        var inputs = paths.ToArray();
        var known = Cards.Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int failed = 0;
        string error = "";
        var found = await Task.Run(() =>
        {
            var items = new List<CardItem>();
            var explicitFiles = inputs.Where(File.Exists).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string? excluded = output.Length == 0 ? null : Path.GetFullPath(output);
            if (excluded != null && !Path.EndsInDirectorySeparator(excluded)) excluded += Path.DirectorySeparatorChar;
            foreach (var file in EngineService.Discover(inputs, recurse, token))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(file);
                    string full = info.FullName;
                    if (!explicitFiles.Contains(full) && (info.DirectoryName!.Split(Path.DirectorySeparatorChar)
                        .Contains(OutputFolder, StringComparer.OrdinalIgnoreCase)
                        || (excluded != null && full.StartsWith(excluded, StringComparison.OrdinalIgnoreCase)))) continue;
                    if (!known.Add(full)) continue;
                    items.Add(new CardItem(full, info.Length, info.LastWriteTimeUtc, CardCover.Inspect(full)));
                }
                catch (Exception ex) { failed++; error = ex.Message; }
            }
            return items;
        }, token);
        token.ThrowIfCancellationRequested();
        if (found.Count > 0)
        {
            search = "";
            filter = 0;
            Notify(nameof(Search));
            Notify(nameof(Filter));
            QueueChanged("正在添加卡片…");
            for (int i = 0; i < found.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                Cards.Add(found[i]);
                Selected ??= found[i];
                if ((i + 1) % 100 == 0)
                {
                    Notify(nameof(TotalText));
                    Progress = 100d * (i + 1) / found.Count;
                    await Task.Yield();
                }
            }
            Notify(nameof(TotalText));
        }
        int issues = found.Count(c => c.NeedsAttention);
        if (issues > 0) Selected = found.First(c => c.NeedsAttention);
        Status = failed > 0 ? $"新增 {found.Count} 张，读取失败 {failed} 张 · {error}"
            : found.Count == 0 ? "未找到新的卡片，已跳过重复项和输出目录" : issues > 0 ? Texts.F("IssuesN", issues) : "";
    });

    private async Task ProcessAsync(string action, CancellationToken token, CardItem[]? pending = null)
    {
        var batch = pending ?? Cards.Where(c => c.Marked).ToArray();
        if (batch.Length == 0) return;
        retry.Clear();
        int m = Mode, e = Edge, adaptiveLimit = AdaptiveLimit, q = Quality;
        bool o = Own;
        string output = OutputDirectory.Trim();
        DismissReport();
        if (action == "试算") ResetPreview();
        int version = revision, failed = 0;
        long[] totals = new long[3];
        long includedBytes = 0;
        var settings = ProfileSettings.Capture(this);
        int completed = 0;
        long producedBytes = 0;
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CardItem? firstOutput = null;
        if (action == "压缩")
            foreach (var item in batch)
            {
                item.Result(null);
                item.Update("等待中", item.Problem);
            }
        void Finish(bool cancelled)
        {
            if (action != "压缩") return;
            if (firstOutput != null && (!HasResult || !batch.Contains(Selected!))) Selected = firstOutput;
            foreach (var item in batch)
                if (item.Output.Length == 0 && item.Problem.Length == 0) retry.Add(item);
            if (cancelled)
                foreach (var item in batch.Where(c => c.State == "等待中")) item.Update("未处理", item.Problem);
            Report = new BatchReport(includedBytes, producedBytes, completed, failed,
                batch.Length - completed - failed, cancelled, destinations.Count, firstOutput?.Output ?? "");
        }
        for (int i = 0; i < batch.Length; i++)
        {
            if (token.IsCancellationRequested) Finish(true);
            token.ThrowIfCancellationRequested();
            var card = batch[i];
            string position = $"{i + 1}/{batch.Length} · {card.Name}";
            SetStatus(() => $"{Texts.T(action + "中")} {position}");
            var progress = TextureUpdates(i, batch.Length, action == "试算", token);
            card.Update(action + "中");
            try
            {
                string path = card.Path;
                var rules = card.Rules;
                card.CheckSource();
                if (card.Problem.Length > 0) throw new InvalidDataException(card.Problem);
                if (action == "试算")
                {
                    var sizes = await Task.Run(() => EngineService.Preview(path, adaptiveLimit, q, o, token, rules, progress), token);
                    for (int k = 0; k < 3; k++) totals[k] += sizes[k];
                    includedBytes += card.Bytes;
                    card.Update("已试算");
                }
                else if (action == "检查")
                {
                    var check = await Task.Run(() => CardTools.Inspect(card, null, token), token);
                    if (check.Code == 3)
                    {
                        failed++;
                        card.Update("可修复", "服装卡的长度记录与实际数据不一致。可以另存修复副本，原卡不会改变。");
                    }
                    else card.Update("已检查", check.Textures == null ? "结构正常，未发现可压缩的贴图。"
                        : $"结构和引用正常，{check.Textures} 张贴图可读取。");
                }
                else
                {
                    string folder = output.Length > 0 ? output : Path.Combine(Path.GetDirectoryName(path)!, OutputFolder);
                    var result = await Task.Run(() =>
                        EngineService.Compress(path, folder, m, m == 0 ? e : adaptiveLimit, q, m != 0 && o, token, rules, progress), token);
                    card.Result(result, settings);
                    card.Update("已压缩", result.Output);
                    firstOutput ??= card;
                    completed++;
                    includedBytes += card.Bytes;
                    producedBytes += result.Bytes;
                    destinations.Add(Path.GetDirectoryName(result.Output)!);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                card.Update("已取消");
                Finish(true);
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                string reason = card.Problem.Length > 0 ? card.Problem : ex is UnauthorizedAccessException ?
                    "无法读取卡片或写入文件。请检查文件权限，或更改保存位置。" : ex.Message;
                if (reason.Contains("KKEx 长度")) reason += "。请在工具箱中选择“检查与修复”。";
                card.Update(action + "失败", reason);
            }
            progressRun++;
            Progress = 100d * (i + 1) / batch.Length;
        }
        if (action == "试算" && failed < batch.Length && version == revision)
        {
            estimatedCount = batch.Length - failed;
            estimatedInput = includedBytes;
            ShowPreview(totals);
        }
        Finish(false);
        if (action == "检查" && failed > 0)
            Selected = batch.FirstOrDefault(c => c.CanRepair) ?? batch.FirstOrDefault(c => c.NeedsAttention);
        int succeeded = batch.Length - failed;
        bool stale = action == "试算" && version != revision;
        SetStatus(() => (action == "检查" ? Texts.F("CheckCounts", succeeded, failed)
            : Texts.F("ActionCounts", Texts.T(action), succeeded, failed)) + (stale ? Texts.Get("Recheck") : ""));
    }
}

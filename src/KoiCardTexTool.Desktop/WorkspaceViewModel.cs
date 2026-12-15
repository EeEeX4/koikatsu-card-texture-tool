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

    private const string OutputFolder = TexTool.DesktopOutputFolder;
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
            Notify(nameof(OpenLabel));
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
            Notify(nameof(OpenLabel));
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
    internal string RevealPath => Report?.OutputFor(Selected) ?? Selected?.Output ?? "";
    public string OpenLabel => Report?.LabelFor(Selected) ?? Texts.Get("OpenOutput");
    public bool CanReveal => RevealPath.Length > 0;
    public bool HasResult => Selected is { Output.Length: > 0 };
    private void CurrentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CardItem.Output))
        {
            Notify(nameof(HasResult));
            Notify(nameof(CanReveal));
            Notify(nameof(OpenLabel));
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
        ICommand Batch(BatchAction action) => new Command(() => _ = RunAsync(t => ProcessAsync(action, t)),
            () => Ready() && Cards.Any(c => c.Marked && (action == BatchAction.Check || c.Problem.Length == 0)));
        PreviewCommand = Batch(BatchAction.Estimate);
        CompressCommand = Batch(BatchAction.Compress);
        CheckCommand = Batch(BatchAction.Check);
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
        card.Update(CardState.SavedCopy, $"修复副本已保存到 {destination}。队列中仍是原卡，请添加新副本进行压缩。");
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
        // An invalid save path should not prevent importing or inspecting the sources.
        if (output.Length != 0)
        {
            try { output = Path.GetFullPath(output); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { output = ""; }
        }
        var inputs = paths.ToArray();
        var known = Cards.Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int failed = 0;
        string error = "", failedPath = "";
        var found = await Task.Run(() =>
        {
            var items = new List<CardItem>();
            void RecordError(string path, Exception ex)
            {
                failed++;
                failedPath = path;
                error = Texts.ErrorLabel(ex);
            }
            foreach (var file in EngineService.Discover(inputs, recurse, token, output, RecordError))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(file);
                    string full = info.FullName;
                    if (!known.Add(full)) continue;
                    items.Add(new CardItem(full, info.Length, info.LastWriteTimeUtc, CardCover.Inspect(full)));
                }
                catch (Exception ex) { RecordError(file, ex); }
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
        if (failed > 0)
        {
            int added = found.Count;
            SetStatus(() => Texts.F("ImportErrors", added, failed, $"{failedPath} · {Texts.T(error)}"));
        }
        else Status = found.Count == 0 ? "未找到新的卡片，已跳过重复项和输出目录" : issues > 0 ? Texts.F("IssuesN", issues) : "";
    });

    private async Task ProcessAsync(BatchAction action, CancellationToken token, CardItem[]? pending = null)
    {
        var batch = pending ?? Cards.Where(c => c.Marked).ToArray();
        if (batch.Length == 0) return;
        int m = Mode, e = Edge, adaptiveLimit = AdaptiveLimit, q = Quality;
        bool o = Own;
        string output = OutputDirectory.Trim();
        DismissReport();
        if (action == BatchAction.Estimate) ResetPreview();
        int version = revision, failed = 0;
        long[] totals = new long[3];
        long includedBytes = 0;
        var settings = ProfileSettings.Capture(this);
        var (running, failure, verb) = action switch
        {
            BatchAction.Check => (CardState.Checking, CardState.CheckFailed, "CheckVerb"),
            BatchAction.Estimate => (CardState.Estimating, CardState.PreviewFailed, "EstimateVerb"),
            BatchAction.Compress => (CardState.Encoding, CardState.FailedCard, "CompressVerb"),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        CardItem? firstOutput = null;
        if (action == BatchAction.Compress)
            foreach (var item in batch)
            {
                item.Result(null);
                item.Update(CardState.Waiting, item.Problem);
            }
        void Finish(bool cancelled)
        {
            if (action != BatchAction.Compress) return;
            if (firstOutput != null && (!HasResult || !batch.Contains(Selected!))) Selected = firstOutput;
            if (cancelled)
                foreach (var item in batch.Where(c => c.State == CardState.Waiting)) item.Update(CardState.NotRun, item.Problem);
            Report = BatchReport.FromCompression(batch, cancelled);
        }
        for (int i = 0; i < batch.Length; i++)
        {
            // Invalid cards can fail synchronously. Give input and Cancel a turn even then.
            if (i > 0 && i % 32 == 0) await System.Windows.Threading.Dispatcher.Yield(
                System.Windows.Threading.DispatcherPriority.Background);
            if (token.IsCancellationRequested) Finish(true);
            token.ThrowIfCancellationRequested();
            var card = batch[i];
            string position = $"{i + 1}/{batch.Length} · {card.Name}";
            SetStatus(() => $"{Texts.Get(running.ToString())} {position}");
            var progress = TextureUpdates(i, batch.Length, action == BatchAction.Estimate, token);
            card.Update(running);
            try
            {
                string path = card.Path;
                var rules = card.Rules;
                card.CheckSource();
                if (card.Problem.Length > 0) throw new InvalidDataException(card.Problem);
                if (action == BatchAction.Estimate)
                {
                    var sizes = await Task.Run(() => EngineService.Preview(path, adaptiveLimit, q, o, token, rules, progress), token);
                    card.CheckSource();
                    for (int k = 0; k < 3; k++) totals[k] += sizes[k];
                    includedBytes += card.Bytes;
                    card.Update(CardState.EstimatedCard);
                }
                else if (action == BatchAction.Check)
                {
                    var check = await Task.Run(() => CardTools.Inspect(card, null, token), token);
                    if (check.Code == 3)
                    {
                        failed++;
                        card.Update(CardState.Repairable, "服装卡的长度记录与实际数据不一致。可以另存修复副本，原卡不会改变。");
                    }
                    else card.Update(CardState.Checked, check.Textures == null ? "结构正常，未发现可压缩的贴图。"
                        : $"结构和引用正常，{check.Textures} 张贴图可读取。");
                }
                else
                {
                    string folder = output.Length > 0 ? output : Path.Combine(Path.GetDirectoryName(path)!, OutputFolder);
                    var result = await Task.Run(() =>
                        EngineService.Compress(path, folder, m, m == 0 ? e : adaptiveLimit, q, m != 0 && o, token, rules, progress, card.CheckSource), token);
                    card.Result(result, settings);
                    card.Update(CardState.DoneCard, result.Output);
                    firstOutput ??= card;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                card.Update(CardState.Cancelled);
                Finish(true);
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                string reason = card.Problem.Length > 0 ? card.Problem : Texts.ErrorLabel(ex);
                if (reason.Contains("KKEx 长度")) reason += "。请在工具箱中选择“检查与修复”。";
                card.Update(failure, reason);
            }
            progressRun++;
            Progress = 100d * (i + 1) / batch.Length;
        }
        if (action == BatchAction.Estimate && failed < batch.Length && version == revision)
        {
            estimatedCount = batch.Length - failed;
            estimatedInput = includedBytes;
            ShowPreview(totals);
        }
        Finish(false);
        if (action == BatchAction.Check && failed > 0)
            Selected = batch.FirstOrDefault(c => c.CanRepair) ?? batch.FirstOrDefault(c => c.NeedsAttention);
        int succeeded = batch.Length - failed;
        bool stale = action == BatchAction.Estimate && version != revision;
        SetStatus(() => (action == BatchAction.Check ? Texts.F("CheckCounts", succeeded, failed)
            : Texts.F("ActionCounts", Texts.Get(verb), succeeded, failed)) + (stale ? Texts.Get("Recheck") : ""));
    }
}

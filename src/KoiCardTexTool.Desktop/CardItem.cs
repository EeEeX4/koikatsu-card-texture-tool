#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace KoiCardTexTool.Desktop;

// The display converter resolves these stable identifiers in Strings.tsv.
// Workflow and filters operate on the enum values, never the translated labels.
internal enum CardKind { Character, Outfit, Plain, TooBig, Unknown, Unverified }
internal enum CardState
{
    Pending, Invalid, Idle, Waiting, NotRun, Cancelled,
    Checking, Checked, CheckFailed, Repairable, SavedCopy,
    Estimating, EstimatedCard, PreviewFailed,
    Encoding, DoneCard, FailedCard
}

internal sealed class CardItem(string path, long bytes, DateTime modified, CardCover info) : ObservableModel
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    internal DateTime Modified => modified;
    internal long Bytes { get; } = bytes;
    public string Size => FormatBytes(Bytes);
    public CardKind Kind => info.Kind;
    bool marked = true;
    public bool Marked { get => marked; set { if (Set(ref marked, value)) MarkChanged?.Invoke(); } }
    internal Action? MarkChanged { get; set; }
    internal Task<BitmapSource?> LargeCoverAsync() => info.DecodeAsync(Path, 1600);
    internal string Problem => info.Problem;
    public bool CanRepair => State == CardState.Repairable;
    public bool NeedsAttention => CanRepair || Problem.Length > 0 ||
        State is CardState.FailedCard or CardState.PreviewFailed or CardState.CheckFailed;
    public bool HasMessage => Message.Length > 0 && Message != Output;
    private bool requested;
    private WeakReference<BitmapSource>? cover;
    public BitmapSource? Cover
    {
        get
        {
            // A visible Image owns its source. Off-screen rows can decode again after collection.
            if (cover != null && cover.TryGetTarget(out var cached)) return cached;
            if (!requested)
            {
                requested = true;
                _ = LoadAsync();
            }
            return null;
        }
    }

    async Task LoadAsync()
    {
        var image = await info.DecodeAsync(Path);
        if (image != null)
        {
            cover = new(image);
            requested = false;
        }
        // Failed decodes stay marked as requested to avoid an endless binding retry.
        Notify(nameof(Cover));
        GC.KeepAlive(image);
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
        Update(CardState.Idle, Rules.Count == 0 ? "" : $"已设置 {Rules.Count} 张贴图的独立规则，下次试算和压缩时生效。");
    }
    public CardState State { get; private set; } = info.Problem.Length == 0 ? CardState.Pending : CardState.Invalid;
    public string Output { get; private set; } = "";
    internal long OutputBytes { get; private set; }
    public string After { get; private set; } = "—";
    public string Saved { get; private set; } = "—";
    public string Message { get; private set; } = info.Problem;
    public IReadOnlyList<DetailRow> Rows { get; private set; } = [];

    internal void Update(CardState state, string message = "")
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
        OutputBytes = result?.Bytes ?? 0;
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

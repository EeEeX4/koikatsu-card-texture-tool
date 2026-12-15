#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Input;
using System.Windows.Threading;

namespace KoiCardTexTool.Desktop;

internal sealed partial class WorkspaceViewModel
{
    const int PageSize = 6;
    private int page, filter;
    private bool gallery, marking;
    private string search = "";
    private CardItem[] matches = [];
    private readonly Stopwatch elapsed = new();
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private Func<string>? stage;
    private int progressRun;

    public bool Gallery
    {
        get => gallery;
        set
        {
            if (!Set(ref gallery, value)) return;
            Notify(nameof(ListMode));
            RefreshQueue();
        }
    }
    public bool ListMode => !Gallery;
    public string Search
    {
        get => search;
        set { if (Set(ref search, value ?? "")) RefreshQueue(true); }
    }
    public int Filter
    {
        get => filter;
        set { if (value >= 0 && Set(ref filter, value)) RefreshQueue(true); }
    }
    public bool HasMatches => matches.Length > 0;
    public bool NoMatches => !HasMatches;
    public CardItem[] Matches => matches;
    public CardItem[] Tiles => matches.Skip(page * PageSize).Take(PageSize).ToArray();
    public bool PreviousPage => page > 0;
    public bool NextPage => (page + 1) * PageSize < matches.Length;
    public string PageNumber => $"{page + 1} / {Math.Max(1, (matches.Length + PageSize - 1) / PageSize)}";
    public bool AllMarked => HasCards && Cards.All(c => c.Marked);
    public bool? SelectionState => AllMarked ? true : Cards.Any(c => c.Marked) ? null : false;
    public int MarkedCount => Cards.Count(c => c.Marked);
    public bool Editable => !IsBusy;
    public bool CanRetry => !IsBusy && Report is { RetryItems.Length: > 0 };
    public ICommand RetryCommand { get; private set; } = null!;
    public string Stage => stage?.Invoke() ?? "";
    public string ScopeHint
    {
        get
        {
            int hidden = MarkedCount - matches.Count(c => c.Marked);
            return hidden > 0 ? Texts.F("HiddenN", hidden) : Texts.Get("ScopeHint");
        }
    }
    public string RetryLabel => Texts.F("RetryN", Report?.RetryItems.Length ?? 0);
    private void SetStage(Func<string>? formatter)
    {
        stage = formatter;
        Notify(nameof(Stage));
    }
    public string Elapsed => $"{Math.Floor(elapsed.Elapsed.TotalMinutes):00}:{elapsed.Elapsed.Seconds:00}";
    public string Percent => $"{Math.Floor(Progress)}%";

    private void InitQueue()
    {
        clock.Tick += (_, _) => Notify(nameof(Elapsed));
        RetryCommand = new Command(() =>
        {
            if (Report?.RetryItems is { Length: > 0 } pending)
                _ = RunAsync(token => ProcessAsync(BatchAction.Compress, token, pending));
        }, () => CanRetry);
    }

    private void RefreshQueue(bool reset = false)
    {
        string term = Search.Trim();
        matches = Cards.Where(c => (term.Length == 0 || c.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)) &&
            Filter switch
            {
                1 => c.Kind == CardKind.Character,
                2 => c.Kind == CardKind.Outfit,
                3 => c.NeedsAttention,
                4 => c.Output.Length != 0,
                5 => c.Output.Length == 0 && !c.NeedsAttention,
                _ => true
            }).ToArray();
        var focus = Selected;
        if (reset || focus == null || !matches.Contains(focus)) focus = matches.FirstOrDefault();
        page = focus == null ? 0 : Array.IndexOf(matches, focus) / PageSize;
        Notify(nameof(Matches));
        Notify(nameof(HasMatches));
        Notify(nameof(NoMatches));
        Notify(nameof(ScopeHint));
        RefreshPage(focus);
    }

    private void RefreshPage(CardItem? focus)
    {
        Notify(nameof(Tiles));
        Notify(nameof(PageNumber));
        Notify(nameof(PreviousPage));
        Notify(nameof(NextPage));
        if (Selected == focus) Notify(nameof(Selected));
        else Selected = focus;
    }

    internal void FocusFailure()
    {
        if (IsBusy || Report is not { HasFailures: true } report) return;
        var target = report.NextFailure(Selected!);
        Search = "";
        Filter = 3;
        Selected = target;
        RefreshQueue();
    }

    internal void MovePage(int step)
    {
        int index = page + step;
        if (index < 0 || index * PageSize >= matches.Length) return;
        page = index;
        RefreshPage(matches[page * PageSize]);
    }

    internal void MarkCards(bool onlyMatches)
    {
        if (IsBusy || onlyMatches && !HasMatches) return;
        bool mark = !AllMarked;
        var subset = onlyMatches ? matches.ToHashSet() : null;
        marking = true;
        try
        {
            foreach (var card in Cards) card.Marked = subset?.Contains(card) ?? mark;
        }
        finally { marking = false; }
        MarkChanged();
    }

    private void MarkChanged()
    {
        if (marking) return;
        ResetPreview();
        NotifyScope();
        CommandManager.InvalidateRequerySuggested();
    }

    void NotifyScope()
    {
        Notify(nameof(ScopeHint));
        Notify(nameof(AllMarked));
        Notify(nameof(SelectionState));
        Notify(nameof(MarkedCount));
        Notify(nameof(StartLabel));
        Notify(nameof(TotalText));
    }

    internal void LanguageChanged()
    {
        NotifyScope();
        Notify(nameof(PreviewLabel));
        Notify(nameof(AdvancedLabel));
        Notify(nameof(PendingLabel));
        Notify(nameof(RetryLabel));
        Notify(nameof(Stage));
        Notify(nameof(Status));
        Notify(nameof(CompactBenefit));
        Notify(nameof(BalancedBenefit));
        Notify(nameof(QualityBenefit));
        foreach (var card in Cards) card.RefreshLabels();
        Editor.RefreshLabels();
        Presets.RefreshLabels();
        Notify(nameof(OpenLabel));
        Report?.RefreshLabels();
    }

    private void BeginFeedback()
    {
        elapsed.Restart();
        clock.Start();
        SetStage(null);
        Notify(nameof(Elapsed));
        Notify(nameof(Editable));
        Notify(nameof(CanRetry));
        Notify(nameof(ShowStatus));
    }

    private void EndFeedback()
    {
        progressRun++;
        clock.Stop();
        elapsed.Stop();
        NotifyScope();
        SetStage(null);
        Notify(nameof(Editable));
        Notify(nameof(CanRetry));
        Notify(nameof(RetryLabel));
        Notify(nameof(ShowStatus));
    }

    // Work completes on multiple encoder threads. Deliver only the current card's
    // notifications to the UI and reserve the end of each pass for verification.
    private Action<int, int, int> TextureUpdates(int cardIndex, int count, bool preview, CancellationToken token)
    {
        int run = ++progressRun;
        int passes = preview ? 3 : 1;
        SetStage(() => Texts.Get("Reading"));
        IProgress<(int pass, int done, int total)> observer = new Progress<(int pass, int done, int total)>(p =>
        {
            if (run != progressRun || token.IsCancellationRequested || p.total <= 0) return;
            double fraction = (p.pass + .92 * p.done / p.total) / passes;
            Progress = Math.Max(Progress, 100d * (cardIndex + fraction) / count);
            SetStage(() => (preview ? Texts.Get(new[] { "Compact", "Balanced", "Quality" }[p.pass]) + " · " : "") +
                (p.done == p.total ? Texts.Get("Finishing") : Texts.F("Textures", p.done, p.total)));
        });
        var throttle = Stopwatch.StartNew();
        return (pass, done, total) =>
        {
            if (done > 1 && done < total && throttle.ElapsedMilliseconds < 60) return;
            throttle.Restart();
            observer.Report((pass, done, total));
        };
    }
}

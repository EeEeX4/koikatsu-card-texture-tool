using System;
using System.IO;
using System.Linq;

namespace KoiCardTexTool.Desktop;

internal enum BatchAction { Check, Estimate, Compress }

internal sealed class BatchReport(long before, long after, int completed, int failed, int pending, bool cancelled,
    int folders, CardItem[] writtenCards, CardItem[] failedCards, CardItem[] retryItems) : ObservableModel
{
    // Snapshot this run only. Later searches or selections cannot extend a retry.
    internal CardItem[] RetryItems { get; } = retryItems;
    internal static BatchReport FromCompression(CardItem[] cards, bool cancelled)
    {
        var written = cards.Where(c => c.State == CardState.DoneCard).ToArray();
        var failures = cards.Where(c => c.State == CardState.FailedCard).ToArray();
        int folders = written.Select(c => Path.GetDirectoryName(c.Output)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var retry = cards.Where(c => c.Problem.Length == 0 &&
            c.State is CardState.FailedCard or CardState.Cancelled or CardState.NotRun).ToArray();
        return new BatchReport(written.Sum(c => c.Bytes), written.Sum(c => c.OutputBytes), written.Length,
            failures.Length, cards.Length - written.Length - failures.Length, cancelled, folders, written, failures, retry);
    }

    public int Completed => completed;
    public int Failed => failed;
    public bool HasFailures => failed > 0;
    internal CardItem NextFailure(CardItem selected)
    {
        int index = Array.IndexOf(failedCards, selected);
        return failedCards[(index + 1) % failedCards.Length];
    }
    // The queue filter may hide every completed card.
    internal string OutputFor(CardItem selected) =>
        folders > 1 && Array.IndexOf(writtenCards, selected) >= 0
            ? selected.Output : writtenCards.FirstOrDefault()?.Output ?? "";
    internal string LabelFor(CardItem selected) => Texts.Get(folders <= 1 ? "OpenOutput" :
        Array.IndexOf(writtenCards, selected) >= 0 ? "OpenOne" : "OpenFirst");
    public bool HasOutput => completed > 0;
    public string Title => Texts.Get(cancelled ? "Stopped" : failed == 0 ? "Finished" : HasOutput ? "PartialRun" : "Failed");
    public string Counts => Texts.F("Counts", completed, failed) + (pending > 0 ? Texts.F("Remaining", pending) : "");
    public string Benefit => before == after ? Texts.Get("Unchanged") : Texts.Get(before > after ? "Savings" : "Larger") + " " + FormatBytes(Math.Abs(before - after));
    public string Volumes => $"{FormatBytes(before)}   →   {FormatBytes(after)}";
    public string Rate => before == 0 ? "" : Texts.Get(before >= after ? "Smaller" : "Larger") + " " + $"{Math.Abs(1 - (double)after / before):0.#%}";
    public double Retained => before == 0 ? 0 : Math.Min(100, 100d * after / before);
    public string Note => !HasOutput ? Texts.Get("NoOutput") :
        Texts.Get("SafeReport") + (folders > 1 ? Texts.F("Folders", folders) : "");
}

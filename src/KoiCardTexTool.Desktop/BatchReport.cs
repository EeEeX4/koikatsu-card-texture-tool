using System;

namespace KoiCardTexTool.Desktop;

internal sealed class BatchReport(long before, long after, int completed, int failed, int pending, bool cancelled,
    int folders, string output) : ObservableModel
{
    public int Completed => completed;
    public int Failed => failed;
    // The queue filter may hide every completed card.
    internal string SingleFolderOutput => folders == 1 ? output : "";
    public bool HasOutput => completed > 0;
    public string Title => cancelled ? "已停止压缩" : failed == 0 ? "压缩完成" : HasOutput ? "部分卡片未完成" : "未能压缩卡片";
    public string Counts => Texts.F("Counts", completed, failed) + (pending > 0 ? Texts.F("Remaining", pending) : "");
    public string Benefit => before == after ? Texts.Get("Unchanged") : Texts.Get(before > after ? "Savings" : "Larger") + " " + FormatBytes(Math.Abs(before - after));
    public string Volumes => $"{FormatBytes(before)}   →   {FormatBytes(after)}";
    public string Rate => before == 0 ? "" : Texts.Get(before >= after ? "Smaller" : "Larger") + " " + $"{Math.Abs(1 - (double)after / before):0.#%}";
    public double Retained => before == 0 ? 0 : Math.Min(100, 100d * after / before);
    public string Note => !HasOutput ? Texts.Get("NoOutput") :
        Texts.Get("SafeReport") + (folders > 1 ? Texts.F("Folders", folders) : "");
    public string OpenLabel => folders > 1 ? "打开所选卡片的文件夹" : "打开输出文件夹";
}

using System;

namespace KoiCardTexTool.Desktop;

internal sealed class BatchReport(long before, long after, int completed, int failed, int pending, bool cancelled,
    int folders) : ObservableModel
{
    public int Completed => completed;
    public int Failed => failed;
    public bool HasOutput => completed > 0;
    public string Title => cancelled ? "已停止压缩" : failed == 0 ? "压缩完成" : HasOutput ? "部分卡片未完成" : "未能压缩卡片";
    public string Counts => $"成功 {completed} 张   ·   失败 {failed} 张" + (pending > 0 ? $"   ·   未完成 {pending} 张" : "");
    public string Benefit => before == after ? "体积未变" : (before > after ? "节省 " : "增加 ") + FormatBytes(Math.Abs(before - after));
    public string Volumes => $"{FormatBytes(before)}   →   {FormatBytes(after)}";
    public string Rate => before == 0 ? "" : (before >= after ? "减少 " : "增加 ") + $"{Math.Abs(1 - (double)after / before):0.#%}";
    public double Retained => before == 0 ? 0 : Math.Min(100, 100d * after / before);
    public string Note => !HasOutput ? "原文件保持不变。选中卡片可查看具体原因。" :
        "只统计本次成功的卡片。原文件已保留。" + (folders > 1 ? $" 新卡分布在 {folders} 个文件夹中，选中卡片可打开对应位置。" : "");
    public string OpenLabel => folders > 1 ? "打开所选卡片的文件夹" : "打开输出文件夹";
}

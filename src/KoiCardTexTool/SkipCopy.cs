using System;
using System.IO;

namespace KoiCardTexTool
{
    /// <summary>【不匹配/处理不了的卡 → 直接复制】的开关（命令行 `copyskips=1`）。
    /// 打开后，本来会"跳过不处理"的卡（不是卡片 / 结构异常 / 与预设不匹配）不再报错跳过，
    /// 而是把**原文件**复制到输出目录，方便"一批卡里混了几张处理不了的"时输出目录仍然完整。
    /// 复制出来的卡不会被压缩，体积与原来一样。</summary>
    public static class SkipCopy
    {
        public static readonly bool On = false;
        /// <summary>这次运行一共复制了几张（汇总用）。</summary>
        [ThreadStatic] public static int Count;

        /// <summary>把跳过改成"复制过去"。返回 true 表示已复制（调用方直接返回 res）。</summary>
        public static bool TryCopy(string src, string dst, RepackResult res, Action<string> log, string why, byte[] original, Func<bool> cancel, bool? copy = null)
        {
            if (!(copy ?? On)) return false;
            try
            {
                // Never replace a previous good output with an unprocessable input.
                // Repeating an unchanged batch may reuse a byte-identical copy.
                var plan = new CardWritePlan(original);
                if (File.Exists(dst))
                {
                    using var existing = File.OpenRead(dst);
                    try { plan.Compare(existing, cancel); }
                    catch (IOException ex) { throw new IOException("已有不同内容的同名输出，未覆盖：" + dst, ex); }
                }
                else CardOutput.Write(dst, plan, cancel, null, overwrite: false);
                res.Verification = "原样复制";
                Count++;
                res.Rc = 0; res.Copied = true; res.Reason = "";
                long n = 0; try { n = new FileInfo(src).Length; } catch { }
                res.CardBefore = res.CardAfter = n;
                log(string.Format("  [直接复制] {0} —— 原样复制到输出目录（不压缩）", why));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                res.Rc = 7; res.Reason = "复制失败：" + ex.Message;
                log("  [X] 复制失败：" + ex.Message);
            }
            return true;
        }
    }
}

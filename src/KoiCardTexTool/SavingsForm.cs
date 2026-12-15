using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KoiCardTexTool
{
    internal sealed class SavingsForm : Form
    {
        readonly ThemedCombo source = new() { Name = "previewSource", Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList, DropDownWidth = 690 };
        readonly Button run = new() { Name = "measure", AutoSize = true, Text = L.T("测算三档") };
        readonly Button apply = new() { Name = "applyMode", AutoSize = true, Text = L.T("应用所选档位") };
        readonly List<string> failures = new();
        readonly Button details = new() { Name = "previewFailures", AutoSize = true, Visible = false,
            Text = L.T("未计入明细…") };
        readonly Button close = new() { AutoSize = true, Text = L.T("关闭") };
        readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        readonly ProgressBar bar = new() { Dock = DockStyle.Fill, Height = 10 };
        readonly Label[] sizes = new Label[3], savings = new Label[3];
        readonly RadioButton[] choices = new RadioButton[3];
        readonly List<TexTool.CardFile> files;
        readonly Dictionary<string, Rule> plan;
        readonly int quality, groups;
        CancellationTokenSource operation;
        internal int SelectedMode => Array.FindIndex(choices, c => c?.Checked == true) + 1;

        static Label Cell(string text, bool number = false) => new()
        {
            Text = text, Dock = DockStyle.Fill, AutoEllipsis = true,
            TextAlign = number ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft
        };

        internal SavingsForm(List<TexTool.CardFile> inputs, Dictionary<string, Rule> rules, int q, int groupMask, int selected)
        {
            files = inputs; plan = rules; quality = q; groups = groupMask;
            MainForm.SetAppIcon(this);
            Text = L.T("压缩收益预览");
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(824, 390);
            MinimumSize = new Size(810, 418);
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 10,
                Padding = new Padding(18, 12, 18, 12), AutoScroll = true };
            foreach (int width in new[] { 20, 32, 19, 29 })
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
            foreach (int height in new[] { 33, 38, 32, 43, 43, 43, 35, 13, 36, 46 })
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            void Span(Control c, int row)
            {
                grid.Controls.Add(c, 0, row);
                grid.SetColumnSpan(c, 4);
            }
            Span(Cell(L.T("使用首页当前设置试算，不写入卡片。应用档位后仍需点击开始压缩。")), 0);
            source.BeginUpdate();
            if (files.Count > 1) source.Items.Add(L.F("全部 {0} 张卡", files.Count));
            foreach (var file in files) source.Items.Add(Path.GetFileName(file.Src) + "    ·    " + Path.GetDirectoryName(file.Src));
            source.EndUpdate();
            source.SelectedIndex = files.Count > 1 ? 1 : 0;
            Span(source, 1);
            string[] headers = { "档位", "分辨率策略", "预计大小", "预计节省" };
            for (int c = 0; c < 4; c++) grid.Controls.Add(Cell(L.T(headers[c]), c >= 2), c, 2);
            string[] names = { "极致压缩", "均衡模式", "画质优先" };
            string[] desc = { "优先缩小，保护密集透明边缘", "按误差分配 25% 贴图预算", "优先保留纹理与数据细节" };
            for (int i = 0; i < 3; i++)
            {
                choices[i] = new RadioButton { Name = "preset" + (i + 1), Text = L.T(names[i]),
                    Checked = selected == i + 1, Dock = DockStyle.Fill };
                choices[i].CheckedChanged += (_, _) => apply.Enabled = operation == null && SelectedMode > 0;
                grid.Controls.Add(choices[i], 0, i + 3);
                grid.Controls.Add(Cell(L.T(desc[i])), 1, i + 3);
                grid.Controls.Add(sizes[i] = Cell("—", true), 2, i + 3);
                grid.Controls.Add(savings[i] = Cell("—", true), 3, i + 3);
            }
            Span(Cell(L.T("尺寸为基准值。试算会实际编码，耗时取决于卡片大小和数量。")), 6);
            Span(bar, 7);
            Span(status, 8);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            actions.Controls.AddRange(new Control[] { close, apply, run, details });
            Span(actions, 9);
            Controls.Add(grid);
            Theme.Apply(this);
            Shown += (_, _) => Theme.ApplyNative(this, this);
            apply.Enabled = selected > 0;
            apply.Click += (_, _) => DialogResult = DialogResult.OK;
            details.Click += (_, _) =>
            {
                using var dialog = new Form
                {
                    Text = L.T("未计入的文件"), ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent,
                    ClientSize = new Size(720, 330), MinimumSize = new Size(460, 240), AutoScaleMode = AutoScaleMode.Dpi
                };
                var text = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
                    ScrollBars = ScrollBars.Both, WordWrap = false, Lines = failures.ToArray() };
                dialog.Controls.Add(text);
                Theme.Apply(dialog);
                dialog.Shown += (_, _) => { Theme.ApplyNative(dialog, dialog); text.Select(0, 0); };
                dialog.ShowDialog(this);
            };
            close.Click += (_, _) => Close();
            run.Click += async (_, _) => { if (operation != null) operation.Cancel(); else await MeasureAsync(); };
            FormClosing += (_, e) => { if (operation != null) { operation.Cancel(); e.Cancel = true; } };
            source.SelectedIndexChanged += (_, _) => ResetResults();
            ResetResults();
        }

        static string Amount(long bytes) => Math.Abs(bytes) switch
        {
            < 1024 => $"{bytes:N0} B",
            < 1048576 => $"{bytes / 1024.0:N1} KiB",
            >= 1073741824 => $"{bytes / 1073741824.0:N2} GiB",
            _ => $"{bytes / 1048576.0:N2} MiB"
        };

        void ResetResults()
        {
            foreach (var cell in sizes) cell.Text = "—";
            foreach (var cell in savings) cell.Text = "—";
            failures.Clear();
            details.Visible = false;
            bar.Value = 0;
            status.Text = L.F("JPEG 质量 {0} · 请选择卡片并测算", quality);
        }

        internal async Task MeasureAsync()
        {
            if (operation != null) return;
            ResetResults();
            using var cts = new CancellationTokenSource();
            operation = cts;
            source.Enabled = apply.Enabled = close.Enabled = false;
            run.Text = L.T("取消");
            try
            {
                int index = source.SelectedIndex - (files.Count > 1 ? 1 : 0);
                var input = index < 0 ? files : new List<TexTool.CardFile> { files[index] };
                bar.Maximum = checked(3 * input.Count);
                var settings = new ProcessingOptions();
                long total = 0;
                var output = new long[3];
                int warnings = 0, completed = 0;
                foreach (var card in input)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    int start = bar.Value;
                    string name = Path.GetFileName(card.Src);
                    void Starting(int mode)
                    {
                        BeginInvoke(new Action(() =>
                        {
                            if (operation != cts || cts.IsCancellationRequested || bar.Value > start + mode) return;
                            bar.Value = start + mode;
                            status.Text = $"{choices[mode].Text}   {start + mode + 1}/{bar.Maximum}   {name}";
                        }));
                    }
                    RepackResult[] results;
                    try
                    {
                        results = await Task.Run(() => TexTool.CompareSizes(card.Src, plan, quality, groups,
                            settings, Starting, cts.Token, out _));
                    }
                    catch (Exception ex) when (ex is InvalidDataException || ex is IOException ||
                        ex is UnauthorizedAccessException || ex is ArgumentException || ex is OverflowException ||
                        ex is InvalidOperationException || ex is IndexOutOfRangeException)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        failures.Add(card.Src + "    " + ex.Message);
                        bar.Value = start + 3;
                        continue;
                    }
                    cts.Token.ThrowIfCancellationRequested();
                    completed++;
                    total += results[0].CardBefore;
                    for (int k = 0; k < 3; k++)
                    {
                        output[k] += results[k].CardAfter;
                        warnings += results[k].Skipped.Count;
                        sizes[k].Text = Amount(output[k]);
                        savings[k].Text = $"{Amount(total - output[k])}   {(total - output[k]) / (double)Math.Max(1, total):P1}";
                    }
                    bar.Value = start + 3;
                }
                details.Visible = failures.Count > 0;
                status.Text = (failures.Count == 0
                    ? L.F("原卡合计 {0} · JPEG 质量 {1}", Amount(total), quality)
                    : L.F("已计入 {0}/{1} 张 · 原卡合计 {2} · 未计入 {3} 张", completed, input.Count,
                        Amount(total), failures.Count))
                    + (warnings == 0 ? "" : L.T(" · 部分贴图被跳过"));
            }
            catch (OperationCanceledException) { ResetResults(); status.Text = L.T("已停止测算"); }
            catch (Exception ex) { ResetResults(); status.Text = ex.Message; }
            finally
            {
                operation = null;
                run.Text = L.T("测算三档");
                source.Enabled = close.Enabled = true;
                apply.Enabled = SelectedMode > 0;
            }
        }
    }
}

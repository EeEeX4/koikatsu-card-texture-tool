using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KoiCardTexTool
{
    // A single-file workflow independent of the main window's batch and output settings.
    internal sealed class CardCheckForm : Form
    {
        readonly Button choose = ActionButton("choose", "选择卡片…");
        readonly Button again = ActionButton("again", "重新检查");
        readonly Button save = ActionButton("saveCopy", "另存修复副本…");
        readonly Button close = ActionButton("closeCheck", "关闭");
        readonly TextBox path = new() { Name = "source", ReadOnly = true };
        readonly Label status = new() { Name = "status", AutoSize = true, Margin = new Padding(3, 15, 3, 8) };
        readonly TextBox details = new() { Name = "details", ReadOnly = true, Multiline = true,
            ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, WordWrap = true };
        readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Visible = false };
        CancellationTokenSource operation;

        static Button ActionButton(string name, string text) => new()
        {
            Name = name, Text = L.T(text), AutoSize = true, Padding = new Padding(6, 3, 6, 3)
        };

        internal CardCheckForm(string initial)
        {
            MainForm.SetAppIcon(this);
            Text = L.T("卡片检查与修复");
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(660, 330);
            MinimumSize = new Size(550, 330);
            AllowDrop = true;

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16),
                ColumnCount = 2, RowCount = 5 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 12));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 6, 0, 0) };
            actions.Controls.AddRange(new Control[] { close, save, again });
            path.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            path.PlaceholderText = L.T("选择或拖入一张 PNG 卡片");
            grid.Controls.Add(path, 0, 0);
            grid.Controls.Add(choose, 1, 0);
            grid.Controls.Add(status, 0, 1);
            grid.Controls.Add(details, 0, 2);
            grid.Controls.Add(progress, 0, 3);
            grid.Controls.Add(actions, 0, 4);
            foreach (Control item in new Control[] { status, details, progress, actions })
                grid.SetColumnSpan(item, 2);
            Controls.Add(grid);
            status.Font = new Font(Font.FontFamily, Font.Size + 2, FontStyle.Bold);
            status.Text = L.T("选择或拖入一张 PNG 卡片");
            details.Text = L.T("检查不会修改原卡。只有服装卡的 KKEx 长度可以安全修正时，才能另存副本。");
            save.Enabled = again.Enabled = false;
            CancelButton = close;
            Theme.Apply(this);

            Shown += async (_, _) =>
            {
                Theme.ApplyNative(this, this);
                if (IsCardFile(initial)) await RunAsync(initial);
            };
            choose.Click += async (_, _) =>
            {
                using var picker = new OpenFileDialog { Filter = "PNG|*.png", CheckFileExists = true,
                    Title = L.T("选择卡片…") };
                if (Directory.Exists(initial)) picker.InitialDirectory = initial;
                if (picker.ShowDialog(this) == DialogResult.OK) await RunAsync(picker.FileName);
            };
            again.Click += async (_, _) => await RunAsync(path.Text);
            save.Click += async (_, _) =>
            {
                using var picker = new SaveFileDialog { Filter = "PNG|*.png", DefaultExt = "png",
                    Title = L.T("另存修复副本…"), InitialDirectory = Path.GetDirectoryName(path.Text),
                    FileName = Path.GetFileNameWithoutExtension(path.Text) + "-repaired.png",
                    OverwritePrompt = false };
                picker.FileOk += (_, e) =>
                {
                    if (!File.Exists(picker.FileName) && IsPng(picker.FileName)) return;
                    e.Cancel = true;
                    MessageBox.Show(this, L.T("请选择尚不存在的 PNG 文件。"), Text, MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                };
                if (picker.ShowDialog(this) == DialogResult.OK) await RunAsync(path.Text, picker.FileName);
            };
            DragEnter += (_, e) => e.Effect = Dropped(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
            DragDrop += async (_, e) => { if (Dropped(e) is string file) await RunAsync(file); };
            close.Click += (_, _) => Close();
            FormClosing += (_, e) =>
            {
                if (operation == null || e.CloseReason != CloseReason.UserClosing) return;
                e.Cancel = true;
                operation.Cancel();
                close.Enabled = false;
                status.Text = L.T("正在停止…");
            };
        }

        static bool IsPng(string file) => string.Equals(Path.GetExtension(file), ".png", StringComparison.OrdinalIgnoreCase);
        static bool IsCardFile(string file) => IsPng(file) && File.Exists(file);
        string Dropped(DragEventArgs e) =>
            operation == null && e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files &&
            IsCardFile(files[0]) ? files[0] : null;

        internal async Task RunAsync(string input, string destination = null)
        {
            if (operation != null) return;
            using var source = new CancellationTokenSource();
            operation = source;
            path.Text = input;
            path.Select(path.TextLength, 0);
            path.ScrollToCaret();
            save.Enabled = choose.Enabled = again.Enabled = false;
            close.Text = L.T("取消");
            progress.Style = ProgressBarStyle.Marquee;
            progress.Visible = true;
            status.Text = L.T(destination == null ? "正在检查卡片…" : "正在复核并另存…");
            details.Text = L.T("检查不会修改原卡。只有服装卡的 KKEx 长度可以安全修正时，才能另存副本。");
            try
            {
                // Re-read and validate on save, even if a previous check passed for this path.
                var result = await Task.Run(() => CardDiagnostics.Inspect(input, destination, _ => { },
                    () => source.IsCancellationRequested));
                if (IsDisposed) return;
                save.Enabled = result.Code == 3;
                switch (result.Code)
                {
                    case 0 when destination != null:
                        status.Text = L.T("已保存修复副本");
                        details.Text = destination + Environment.NewLine + L.T("原卡未修改。");
                        break;
                    case 0:
                        status.Text = L.T(result.Textures == null ? "外层结构检查通过" : "检查通过");
                        details.Text = result.Textures == null ? L.T("未识别到 MaterialEditor 贴图字典。")
                            : L.F("贴图数量：{0}。结构和贴图引用检查通过。", result.Textures);
                        break;
                    case 3:
                        status.Text = L.T("可以修正服装卡长度");
                        details.Text = L.F("KKEx 声明 {0:N0} 字节，实际 {1:N0} 字节。共 {2} 张贴图。",
                            result.Declared, result.Actual, result.Textures) + Environment.NewLine +
                            L.T("仅修正长度字段，无法找回丢失的数据。请选择新的文件名。");
                        break;
                    case 5:
                        status.Text = L.T("操作已取消");
                        details.Text = L.T("原卡未修改。");
                        break;
                    default:
                        Failed(destination, result.Error);
                        break;
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed) Failed(destination, ex.Message);
            }
            finally
            {
                operation = null;
                if (!IsDisposed)
                {
                    progress.Visible = false;
                    choose.Enabled = again.Enabled = close.Enabled = true;
                    close.Text = L.T("关闭");
                }
            }
        }

        void Failed(string destination, string error)
        {
            save.Enabled = false;
            status.Text = L.T(destination == null ? "检查未通过" : "未能保存副本");
            details.Text = L.T("无法处理此卡片。请检查文件路径和卡片格式。") + Environment.NewLine + L.Tr(error);
        }
    }
}

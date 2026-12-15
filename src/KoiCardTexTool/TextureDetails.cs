using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace KoiCardTexTool
{
    internal sealed class TextureDetails : Form
    {
        internal sealed record CardRows(string Source, List<TexStat> Stats);
        readonly DataGridView grid = new()
        {
            Name = "textureRows", Dock = DockStyle.Fill, ReadOnly = true, RowHeadersVisible = false,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToOrderColumns = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
        };
        readonly ThemedCombo cards = new() { Name = "detailCard", DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill, DropDownWidth = 760 };
        readonly CheckBox changed = new() { Name = "changedOnly", Text = L.T("仅看尺寸变化"), AutoSize = true };
        readonly Label summary = new() { AutoSize = true, Anchor = AnchorStyles.Left };
        readonly List<CardRows> results;

        internal TextureDetails(List<CardRows> rows)
        {
            results = rows;
            Text = L.T("上次压缩明细");
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(680, 380);
            ClientSize = new Size(1130, 570);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10),
                ColumnCount = 2, RowCount = 4 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);
            layout.Controls.Add(cards, 0, 0);
            layout.Controls.Add(changed, 1, 0);
            layout.Controls.Add(summary, 0, 1);
            layout.SetColumnSpan(summary, 2);
            layout.Controls.Add(grid, 0, 2);
            layout.SetColumnSpan(grid, 2);
            layout.Controls.Add(new Label { AutoSize = true, Anchor = AnchorStyles.Left,
                Text = L.T("MAE 越低越接近原图，— 表示未测。体积仅统计表中贴图。") }, 0, 3);
            var close = new Button { Text = L.T("关闭"), AutoSize = true, DialogResult = DialogResult.Cancel };
            layout.Controls.Add(close, 1, 3);
            CancelButton = close;
            void Column(string name, string title, int width, Type type = null)
            {
                var column = new DataGridViewTextBoxColumn { Name = name, HeaderText = L.T(title),
                    Width = width, ValueType = type ?? typeof(string), SortMode = DataGridViewColumnSortMode.Automatic };
                if (type != null)
                {
                    column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                    column.DefaultCellStyle.Format = type == typeof(long) ? "N0" : "N3";
                    column.DefaultCellStyle.NullValue = "—";
                }
                grid.Columns.Add(column);
            }
            Column("id", "TexID", 65);
            Column("cls", "贴图类别", 105);
            Column("before", "原尺寸", 100);
            Column("after", "输出尺寸", 100);
            Column("fmt", "输出格式", 90);
            Column("input", "原始 B", 100, typeof(long));
            Column("output", "输出 B", 100, typeof(long));
            Column("saved", "节省 B", 100, typeof(long));
            Column("error", "MAE", 80, typeof(double));
            Column("why", "处理依据", 180);
            Column("protection", "细节保护", 150);
            Column("props", "材质属性", 260);
            for (int i = 0; i < rows.Count; i++)
                cards.Items.Add($"{i + 1}   {Path.GetFileName(rows[i].Source)}   ·   {rows[i].Source}");
            cards.SelectedIndexChanged += (_, _) => RefreshRows();
            changed.CheckedChanged += (_, _) => RefreshRows();
            if (rows.Count > 0) cards.SelectedIndex = 0;
            Theme.Apply(this);
            Shown += (_, _) => Theme.ApplyNative(this, this);
        }

        internal static string Reason(TexStat stat) => L.T(stat.Choice switch
        {
            "failed" => "解码失败，保留原图",
            "unsupported" => "不支持的格式",
            "base" => "预算分配后保留初选",
            "full" => "采用较大候选",
            "retry" => "采用中间尺寸",
            "error" => "编码后收益不足",
            "source" => "保留源像素",
            _ when stat.Fmt == "keep" => "按规则保留",
            _ when stat.Fmt == "orig" => "沿用原数据",
            _ when stat.Fmt.EndsWith("*", StringComparison.Ordinal) => "保留源像素",
            _ => "按设置处理"
        });

        internal static string Protection(TexStat stat) => stat.Protection switch
        {
            "mesh" => L.T("密集镂空"),
            "alpha" => L.T("透明细线"),
            "ink" => L.T("明暗细线"),
            _ => "—"
        };

        void RefreshRows()
        {
            grid.Rows.Clear();
            if (cards.SelectedIndex < 0) return;
            long input = 0, output = 0;
            foreach (var s in results[cards.SelectedIndex].Stats)
            {
                if (changed.Checked && (s.Before == s.After || s.Before == "-" || s.After == "-")) continue;
                input += s.InBytes;
                output += s.OutBytes;
                grid.Rows.Add(s.Id?.ToString(), s.Cls, s.Before, s.After,
                    s.Fmt is "keep" or "orig" ? s.SourceFormat ?? s.Fmt : s.Fmt.TrimEnd('*'), s.InBytes, s.OutBytes,
                    s.InBytes - s.OutBytes, s.EncodedMae, Reason(s), Protection(s), s.Props);
            }
            summary.Text = L.F("显示 {0} 张贴图    {1} → {2}    节省 {3} B",
                grid.Rows.Count, TexTool.Human(input), TexTool.Human(output), (input - output).ToString("N0"));
        }
    }

    public sealed partial class MainForm
    {
        readonly List<TextureDetails.CardRows>[] lastRows = { new(), new(), new() };
        readonly Button[] detailButtons = new Button[3];

        Button DetailButton(int tab)
        {
            var button = new Button { Name = "details" + tab, AutoSize = true, Enabled = false, Text = "压缩明细…" };
            detailButtons[tab - 1] = button;
            button.Click += (_, _) =>
            {
                using var form = new TextureDetails(new List<TextureDetails.CardRows>(lastRows[tab - 1]));
                form.ShowDialog(this);
            };
            return button;
        }

        void ClearDetails(int tab)
        {
            lastRows[tab - 1].Clear();
            detailButtons[tab - 1].Enabled = false;
        }

        void PublishDetails(int tab, string path, RepackResult result)
        {
            if (!result.Copied && result.Stats.Count > 0)
                Post("textureDetails", tab, new TextureDetails.CardRows(path, result.Stats));
        }
    }
}

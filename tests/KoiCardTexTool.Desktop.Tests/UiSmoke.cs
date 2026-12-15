using System;
using System.IO;
using System.Linq;
using KoiCardTexTool;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KoiCardTexTool.Desktop;

internal static class UiSmoke
{
    // Use a dispatcher for WPF bindings and asynchronous commands. No visible windows.
    internal static void Run(string path, string root, string sample)
    {
        Exception failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.InvokeAsync(async () =>
            {
                try { await Verify(path, root, sample); }
                catch (Exception e) { failure = e; }
                finally { dispatcher.InvokeShutdown(); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw new InvalidOperationException("Desktop smoke test failed", failure);
    }

    internal static void VerifyClassic()
    {
        Exception failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                using var form = new KoiCardTexTool.MainForm();
                Require(form.Controls.Count > 0, "classic controls");
            }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw new InvalidOperationException("Classic UI initialization failed", failure);
        Console.WriteLine("Classic window initialized");
    }

    static void Require(bool ok, string context)
    {
        if (!ok) throw new InvalidOperationException(context);
    }

    static async Task Until(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (!done())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(30);
        }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    static async Task Layout(MainWindow window, string name)
    {
        var view = (FrameworkElement)window.Content;
        var size = new Size(1160, 755);
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var directory = Environment.GetEnvironmentVariable("KOITEX_UI_SNAPSHOTS");
        if (string.IsNullOrEmpty(directory)) return;
        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, name + ".png"));
        encoder.Save(stream);
    }

    static async Task VerifyEditor(MainWindow window, WorkspaceViewModel vm, string root)
    {
        vm.ClearCommand.Execute(null);
        string multi = Path.Combine(root, "overrides", "multi.png");
        string sibling = Path.Combine(root, "other.png");
        File.Copy(multi, sibling);
        await vm.ImportAsync([multi, sibling]);
        vm.Selected = vm.Cards.Single(c => c.Path == multi);
        var card = vm.Selected;
        var other = vm.Cards.Single(c => c != card);
        vm.PreviewCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(vm.PreviewBalanced != "—", vm.Status);

        window.EditorPage.IsSelected = true;
        var editor = vm.Editor;
        var panel = window.Browser;
        await Until(() => editor.Rows.Length == 4);
        await Layout(window, "library");
        Require(editor.Active && panel.Table.Items.Count == 4 && editor.Current != null, "editor data binding");
        editor.Search = "1";
        Require(editor.Rows.Length == 1 && editor.Current.Entry.Id == 1, "exact numeric TexID filter");
        editor.ClearFilters();
        panel.KindFilter.SelectedItem = "主贴图";
        Require(editor.Rows.Length == 2, "texture class filter");
        editor.ClearFilters();
        panel.PartFilter.SelectedItem = editor.Rows.Single(r => r.Entry.Id == 4).Entry.Parts.Single();
        Require(editor.Rows.Length == 1, "part filter");
        panel.FormatChoice.SelectedIndex = 2;
        Require(!editor.CanLimit, "keep mode allows size changes");
        panel.ApplyOne.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Require(card.Rules.Count == 1 && vm.PreviewBalanced == "—", "custom rule failed to invalidate estimate");
        long kept = editor.Current.Entry.Id;
        editor.ClearFilters();
        panel.SearchBox.Text = "JPEG";
        await Until(() => editor.Rows.Length == 1);
        Require(editor.Current.Entry.Format == "JPEG", "search did not match image type");
        editor.ClearFilters();
        panel.FormatChoice.SelectedIndex = 1;
        panel.LimitChoice.SelectedIndex = 1;
        editor.Apply(true);
        Require(card.Rules.Count == 4 && card.Rules.Values.All(r => r.Limit == 256), "apply to filtered rows");
        editor.Undo();
        Require(card.Rules.Count == 1 && card.Rules[kept].Format == "keep", "undo bulk edit");
        editor.OnlyCustom = true;
        Require(editor.Rows.Length == 1 && editor.Current.Entry.Id == kept, "custom filter");
        panel.SourcePicker.SelectedItem = other;
        await Until(() => vm.Selected == other && editor.Rows.Length == 4);
        Require(editor.Rows.All(row => !row.Custom), "same TexID on another card inherited a rule");
        vm.Selected = card;
        vm.Selected = other;
        vm.Selected = card;
        await Until(() => editor.Rows.Length == 4);
        Require(editor.Rows.Single(row => row.Custom).Entry.Id == kept, "stale scan replaced active card");
        editor.Current = editor.Rows.Single(row => row.Entry.Id == 1);
        Require(editor.Current.Shared, "shared texture warning missing");
        panel.FormatChoice.SelectedIndex = 1;
        panel.LimitChoice.SelectedIndex = 1;
        editor.Apply(false);
        await Layout(window, "rules");
        var exported = Path.Combine(root, "export.png");
        await vm.ExportAsync(card, 1, exported);
        Require(CardDocument.Open(File.ReadAllBytes(multi)).Texture(1L).SequenceEqual(File.ReadAllBytes(exported)),
            "export must preserve the embedded file");
        await vm.ExportAsync(card, 2, exported);
        Require(vm.Status.Contains("已存在") && CardDocument.Open(File.ReadAllBytes(multi)).Texture(1L)
            .SequenceEqual(File.ReadAllBytes(exported)), "export overwrote an existing file");
        window.QueuePage.IsSelected = true;
        Require(!editor.Active && card.Rules.Count == 2, "leaving editor discarded edits");
        vm.Selected = other;
        vm.RemoveCommand.Execute(null);
        vm.Mode = 2;
        vm.PreviewCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        vm.CompressCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(card.Output.Length > 0 && card.After == vm.PreviewBalanced &&
            card.Rows.Count(row => row.Decision.StartsWith("逐张")) == 2, vm.Status + card.Message);
        var source = CardDocument.Open(File.ReadAllBytes(multi));
        var result = CardDocument.Open(File.ReadAllBytes(card.Output));
        Require(source.Texture(kept).SequenceEqual(result.Texture(kept)), "UI keep changed original texture");
        Require(card.Rows.Single(row => row.Id == kept.ToString()).After == "688x344", "missing kept dimensions");
        window.DetailsPage.IsSelected = true;
        await Layout(window, "ruled-details");
        window.EditorPage.IsSelected = true;
        editor.ClearCard();
        Require(card.Rules.Count == 0 && !vm.HasResult && vm.PreviewBalanced == "—", "clear rules left stale output");
        editor.Undo();
        Require(card.Rules.Count == 2, "undo clear");
        File.SetLastWriteTimeUtc(multi, DateTime.UtcNow.AddMinutes(-10));
        vm.CompressCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(card.State == "压缩失败" && card.Message.Contains("原卡已变更"), "changed source was accepted");
        Console.WriteLine("WPF editor passed filters, isolation, overrides, undo, output checks and source-change guard");
    }

    static async Task Verify(string path, string root, string sample)
    {
        var window = new MainWindow([]);
        var vm = (WorkspaceViewModel)window.DataContext;
        await Layout(window, "empty");
        Require(window.Modes.SelectedIndex == 2 && (int)window.EdgeBox.SelectedItem == 512, "default controls");
        Require(vm.Edge == 512 && !vm.LimitEnabled && vm.Limit == 2048 && vm.AdaptiveLimit == 0,
            "automatic defaults");
        Require(!window.Advanced.IsExpanded && window.LimitToggle.IsChecked == false
            && (int)window.LimitBox.SelectedItem == 2048, "advanced defaults");
        Require(!vm.CompressCommand.CanExecute(null), "empty queue");
        vm.OutputDirectory = Path.Combine(root, "ui");
        await vm.ImportAsync([path, path]);
        await Layout(window, "queue");
        Require(vm.Cards.Count == 1 && window.Queue.SelectedItem == vm.Cards[0], "import and select");
        vm.PreviewCommand.Execute(null);
        Require(vm.IsBusy && !vm.CompressCommand.CanExecute(null), "prevent concurrent operations");
        await Until(() => !vm.IsBusy);
        Require(vm.PreviewBalanced != "—" && vm.BalancedBenefit.Length > 0, vm.Status);

        string benefit = vm.BalancedBenefit;
        window.Modes.SelectedIndex = 1;
        Require(vm.Mode == 1 && vm.PreviewBalanced != "—", "switching mode cleared preview");
        window.Modes.SelectedIndex = 2;
        vm.CompressCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(vm.HasResult && vm.Selected.After == vm.PreviewBalanced && vm.Selected.Rows.Count > 0,
            vm.Status + vm.Selected?.Message);
        Require(vm.Selected.ResultSettings.Contains("逐图自动选择") && vm.Selected.ResultSummary.Length > 0,
            "missing resolution summary");
        await Layout(window, "result");
        window.DetailsPage.IsSelected = true;
        await Layout(window, "details");
        Require(window.Textures.Items.Count == vm.Selected.Rows.Count, "detail grid");
        var compare = new CompareWindow(path, vm.Selected.Output);
        var images = (CompareViewModel)compare.DataContext;
        long id = long.Parse(vm.Selected.Rows[0].Id);
        await images.LoadAsync(path, vm.Selected.Output, id);
        Require(images.Ids.Length > 0 && images.Ids[images.Selected] == id, images.Status);
        for (int mode = 0; mode < 3; mode++)
        {
            images.Mode = mode;
            await Until(() => images.Right != null || images.Status.Contains("无法预览"));
            Require(images.Right != null && (images.Left == null) == (mode == 2), images.Status);
        }
        compare.Close();
        window.GuidePage.IsSelected = true;
        await Layout(window, "guide");
        vm.Quality = 85;
        Require(vm.PreviewBalanced == "—", "stale preview after quality change");
        vm.CompressCommand.Execute(null);
        vm.CancelCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(vm.Status.Contains("已取消") && Directory.GetFiles(vm.OutputDirectory).Length == 1, "cancel");
        vm.Quality = 90;
        await vm.ImportAsync([Path.Combine(root, "invalid.PNG")]);
        vm.PreviewCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(vm.Cards.Count == 2 && vm.Cards[1].State == "试算失败" && vm.PreviewBalanced != "—"
            && vm.BalancedBenefit == benefit && vm.PreviewLabel.Contains("1 张"), "partial batch estimate");
        window.Pages.SelectedIndex = 0;
        window.Advanced.IsExpanded = true;
        window.LimitToggle.IsChecked = true;
        Require(vm.LimitEnabled && vm.AdaptiveLimit == 2048 && vm.PreviewBalanced == "—",
            "enabling limit retained stale preview");
        vm.ClearCommand.Execute(null);
        Require(!vm.HasSelection && vm.Cards.Count == 0, "clear");
        await vm.ImportAsync([sample]);
        window.LimitBox.SelectedItem = 256;
        Require(vm.AdaptiveLimit == 256, "manual ceiling binding");
        vm.PreviewCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        var estimate = vm.PreviewQuality;
        Require(estimate != "—", vm.Status);
        window.Modes.SelectedIndex = 0;
        window.EdgeBox.SelectedItem = 1024;
        await Layout(window, "fixed");
        Require(window.FixedPanel.Visibility == Visibility.Visible && window.Advanced.Visibility == Visibility.Collapsed,
            "fixed mode controls");
        Require(vm.Mode == 0 && vm.Edge == 1024 && vm.Limit == 256, "independent fixed edge");
        window.Modes.SelectedIndex = 3;
        Require(vm.Mode == 3 && vm.AdaptiveLimit == 256 && vm.PreviewQuality == estimate,
            "switching modes lost ceiling or preview");
        vm.CompressCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(vm.HasResult && vm.Selected.After == estimate && vm.Selected.Rows.Count == 1,
            "limited estimate mismatch");
        Require(vm.Selected.ResultSettings.Contains("256 px"), "missing manual limit in detail summary");
        Require(int.Parse(vm.Selected.Rows[0].After.Split('x')[0]) <= 256, "UI ignored ceiling");
        await Layout(window, "advanced");
        Require(window.FixedPanel.Visibility == Visibility.Collapsed && window.Advanced.Visibility == Visibility.Visible,
            "adaptive mode controls");
        window.LimitBox.SelectedItem = 512;
        Require(vm.AdaptiveLimit == 512 && vm.PreviewQuality == "—", "stale preview after limit change");
        vm.PreviewCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(vm.PreviewQuality != "—", vm.Status);
        window.LimitToggle.IsChecked = false;
        Require(vm.AdaptiveLimit == 0 && vm.Limit == 512 && vm.Edge == 1024 && vm.PreviewQuality == "—",
            "disabling ceiling lost settings or retained stale preview");
        await VerifyEditor(window, vm, root);
        window.Close();
        Console.WriteLine("WPF queue, preview, compression, detail, comparison and cancellation passed");
    }
}

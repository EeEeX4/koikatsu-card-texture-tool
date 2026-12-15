using System;
using System.IO;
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
        window.Pages.SelectedIndex = 1;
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
        window.Pages.SelectedIndex = 2;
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
        window.Close();
        Console.WriteLine("WPF queue, preview, compression, detail, comparison and cancellation passed");
    }
}

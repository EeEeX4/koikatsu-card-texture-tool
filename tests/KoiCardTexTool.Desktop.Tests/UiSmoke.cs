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

    static async Task Layout(MainWindow window, string name, int width = 1160, int height = 755)
    {
        var view = (FrameworkElement)window.Content;
        var size = new Size(width, height);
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

    static async Task VerifyGallery(MainWindow window, WorkspaceViewModel vm, string root)
    {
        window.QueuePage.IsSelected = true;
        vm.ClearCommand.Execute(null);
        vm.Mode = 2;
        vm.OutputDirectory = Path.Combine(root, "gallery-out");
        var input = Directory.CreateDirectory(Path.Combine(root, "gallery")).FullName;
        var texture = SampleCard.Swatch(0);
        var paths = Enumerable.Range(1, 8).Select(i =>
        {
            var name = (i <= 2 ? "Azure" : "Meadow") + $" {i:00}.png";
            string path = Path.Combine(input, name);
            File.WriteAllBytes(path, SampleCard.Pack(SampleCard.Landscape(i), texture));
            return path;
        }).ToArray();
        await vm.ImportAsync(paths);
        vm.Gallery = true;
        await Until(() => vm.Tiles.All(c => c.Cover != null));
        await Layout(window, "gallery");
        Require(window.GalleryView.Items.Count == 6 && vm.AllMarked && vm.NextPage && window.CheckAllCards.IsChecked == true,
            "gallery first page");
        var light = ((SolidColorBrush)window.FindResource("Accent")).Color;
        Require(light.B > light.R && light.R > light.G &&
            ((SolidColorBrush)window.FindResource("HeaderBrush")).Color == Colors.White, "light violet palette");
        vm.MovePage(1);
        await Layout(window, "gallery-last");
        Require(vm.PreviousPage && vm.Tiles.Length == 2 && vm.Selected == vm.Tiles[0], "gallery last page");
        vm.Filter = 1;
        Require(vm.NoMatches && vm.Selected == null && vm.MarkedCount == 8, "empty type filter");
        vm.Filter = 2;
        vm.Search = "azure";
        vm.MarkCards(true);
        Require(vm.MarkedCount == 2 && vm.Matches.Length == 2, "marked search results");
        vm.Search = "";
        vm.Filter = 0;
        var viewer = new CoverWindow(vm.Matches, vm.Selected);
        await Task.WhenAll(viewer.MoveAsync(0), viewer.MoveAsync(1));
        Require(viewer.Picture.Source != null && viewer.FileName.Text == vm.Matches[1].Name &&
            viewer.Picture.Source.Width > 112, "gallery enlarged cover");
        viewer.Close();
        for (int i = 1; i <= 3; i++)
        {
            window.LanguagePicker.SelectedIndex = i;
            window.SetTheme(i == 2);
            await Layout(window, "gallery-" + new[] { "zh", "en", "ja", "ko" }[i]);
            Require(window.CheckAllCards.IsChecked == null && vm.SelectionState == null,
                "partial selection not reflected in header");
            var accent = ((SolidColorBrush)window.FindResource("Accent")).Color;
            Require(i == 2 ? accent.G > accent.B : accent == light, "theme change did not update resources");
            foreach (var key in Enum.GetNames<CardKind>().Concat(Enum.GetNames<CardState>()))
                Require(!string.IsNullOrWhiteSpace(Texts.Get(key)), "missing label " + key);
            Require(vm.MarkedCount == 2 && vm.Matches.Length == 8 && vm.StartLabel == Texts.F("StartN", 2)
                && Texts.Live.Index == i && !vm.StartLabel.Contains("压缩"), "switch language and preserve scope");
        }
        window.LanguagePicker.SelectedIndex = 1;
        vm.Gallery = false;
        await Layout(window, "small-en", 932, 590);
        window.LanguagePicker.SelectedIndex = 0;
        vm.MarkCards(false);
        vm.MarkCards(false);
        Require(vm.SelectionState == false && vm.MarkedCount == 0 && !vm.CompressCommand.CanExecute(null), "clear checked cards");
        vm.Search = "azure";
        vm.MarkCards(true);
        vm.Search = "meadow";
        Require(vm.ScopeHint.Contains('2') && vm.Matches.All(c => !c.Marked), "hidden selection count");
        await Layout(window, "hidden");
        var first = vm.Cards.Single(c => c.Path == paths[0]);
        var second = vm.Cards.Single(c => c.Path == paths[1]);
        var passes = new System.Collections.Concurrent.ConcurrentDictionary<int, int>();
        await Task.Run(() => EngineService.Preview(first.Path, 0, 90, false, CancellationToken.None,
            progress: (pass, done, total) => { if (total > 0 && done == total) passes[pass] = done; }));
        Require(passes.Count == 3, "missing preview pass updates");
        bool live = false;
        void Watch(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(vm.Progress) && vm.Progress is > 0 and < 50 && vm.IsBusy) live = true;
        }
        vm.PropertyChanged += Watch;
        var saved = File.ReadAllBytes(second.Path);
        File.AppendAllText(second.Path, "changed");
        vm.CompressCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        vm.PropertyChanged -= Watch;
        Require(live && vm.Report.Completed == 1 && vm.Report.Failed == 1 && vm.CanRetry &&
            File.Exists(first.Output) && vm.Cards.Count(c => c.Output.Length > 0) == 1, "partial batch with live progress");
        Require(vm.RevealPath == first.Output && !vm.HasResult, "output hidden by search");
        Require(vm.Report.RetryItems.SequenceEqual([second]), "retry snapshot contains wrong cards");
        window.LanguagePicker.SelectedIndex = 1;
        await Layout(window, "result-en");
        Require(window.FailureButton.Visibility == Visibility.Visible,
            "missing failure navigation");
        window.FailureButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await Layout(window, "failure-en", 1040, 680);
        Require(vm.Search == "" && vm.Filter == 3 && vm.Selected == second && second.HasMessage &&
            vm.Matches.SequenceEqual([second]) && vm.MarkedCount == 2 && vm.CanRetry,
            "navigating to hidden failure changed retry scope");
        Require(vm.RevealPath == first.Output, "failed selection lost the successful output");
        Require(!vm.Status.Contains("成功") && !vm.Report.Counts.Contains("成功"), "stale translated report");
        window.LanguagePicker.SelectedIndex = 0;
        var output = first.Output;
        File.WriteAllBytes(second.Path, saved);
        File.SetLastWriteTimeUtc(second.Path, second.Modified);
        vm.Search = "";
        window.LanguagePicker.SelectedIndex = 3;
        vm.Filter = 3;
        Require(vm.Matches.SequenceEqual([second]) && second.NeedsAttention && vm.CanRetry, "localized failure filter");
        vm.Filter = 0;
        window.LanguagePicker.SelectedIndex = 0;
        await Layout(window, "retry");
        vm.RetryCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(!vm.CanRetry && vm.Report.Completed == 1 && vm.Report.Failed == 0 &&
            first.Output == output && File.Exists(second.Output) && Directory.GetFiles(vm.OutputDirectory, "*.png").Length == 2,
            "retry must skip successful and unchecked cards");
        vm.Filter = 4;
        Require(vm.Matches.Length == 2, "completed filter");
        vm.Filter = 0;
        vm.ClearCommand.Execute(null);
        await VerifyInterruptedBatch(window, vm, paths.Take(3).ToArray(), root);
        Console.WriteLine("Gallery, four languages, scoped selection, progress and retry passed");
    }

    static async Task VerifyInterruptedBatch(MainWindow window, WorkspaceViewModel vm, string[] paths, string root)
    {
        vm.OutputDirectory = Path.Combine(root, "interrupted");
        await vm.ImportAsync(paths);
        var cards = vm.Cards.ToArray();
        // Cancel as the second card starts. This is deterministic even on a fast machine.
        void Interrupt(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CardItem.State) && cards[1].State == CardState.Encoding)
                vm.CancelCommand.Execute(null);
        }
        cards[1].PropertyChanged += Interrupt;
        vm.CompressCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        cards[1].PropertyChanged -= Interrupt;
        Require(cards[0].State == CardState.DoneCard && cards[1].State == CardState.Cancelled &&
            cards[2].State == CardState.NotRun && vm.Report is { Completed: 1, Failed: 0 } &&
            vm.Report.RetryItems.SequenceEqual(cards.Skip(1)), "interrupted batch");
        window.LanguagePicker.SelectedIndex = 2;
        vm.Filter = 4;
        Require(vm.Matches.SequenceEqual([cards[0]]) && vm.CanRetry, "filter changed interrupted batch");
        vm.RetryCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(vm.Report is { Completed: 2, Failed: 0 } && !vm.CanRetry &&
            cards.All(c => File.Exists(c.Output)) && Directory.GetFiles(vm.OutputDirectory, "*.png").Length == 3,
            "retry duplicate or missing card");
        window.LanguagePicker.SelectedIndex = 0;
        vm.ClearCommand.Execute(null);
        Console.WriteLine("Cancel, change language and retry hidden cards passed");
    }

    static T VisualChild<T>(DependencyObject node) where T : DependencyObject
    {
        if (node is T match) return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (VisualChild<T>(VisualTreeHelper.GetChild(node, i)) is { } child) return child;
        return null;
    }

    static async Task VerifyRecovery(string root)
    {
        var file = Path.Combine(root, "session.json");
        var p = Path.Combine(root, "resume.png");
        var changed = Path.Combine(root, "changed.png");
        var done = Path.Combine(root, "done.png");
        var gone = Path.Combine(root, "gone.png");
        var skipped = Path.Combine(root, "unchecked.png");
        foreach (var path in new[] { p, changed, done, gone, skipped }) File.WriteAllBytes(path, SampleCard.Create());
        var first = new WorkspaceViewModel();
        var session = new WorkspaceSession(first, file);
        await first.ImportAsync([p, changed, done, gone, skipped]);
        first.Cards.Single(c => c.Path == skipped).Marked = false;
        first.Mode = 3;
        first.Limit = 1024;
        first.LimitEnabled = true;
        first.Quality = 86;
        first.Recursive = false;
        first.OutputDirectory = root;
        first.Selected = first.Cards.Single(c => c.Path == p);
        first.Selected.ReplaceRules(new System.Collections.Generic.Dictionary<long, TextureOverride> { [1] = new("keep", 0) }, false);
        first.Cards.Single(c => c.Path == done).Result(new RunResult(done, 1000, []));
        session.Save();
        Require(!File.ReadAllText(file).Contains("resume.png"), "queue persisted without opt-in");
        first.RememberQueue = true;
        session.Save();
        Require(!File.ReadAllText(file).Contains("unchecked.png"), "unchecked card in saved session");
        File.Delete(gone);
        File.AppendAllText(changed, "changed");
        var preview = new MainWindow([], file);
        await Layout(preview, "recovery");
        preview.LanguagePicker.SelectedIndex = 2;
        preview.Close();
        var reopened = new MainWindow([], file);
        Require(reopened.LanguagePicker.SelectedIndex == 2 && Texts.Live.Index == 2, "language preference");
        reopened.LanguagePicker.SelectedIndex = 0;
        reopened.Close();
        var next = new WorkspaceViewModel();
        var resumed = new WorkspaceSession(next, file);
        Require(!next.Recursive && next.OutputDirectory == root && next.Mode == 3 && next.AdaptiveLimit == 1024
            && next.Quality == 86 && next.PendingCount == 3 && next.Cards.Count == 0, "session defaults or prompt");
        await resumed.RestoreAsync();
        Require(next.Cards.Count == 1 && next.Selected.Path == p && next.Selected.Rules[1].Format == "keep" &&
            !next.HasResult && !next.HasPending && !next.IsBusy, "restored changed, missing or completed card");
        next.RememberSettings = false;
        next.RememberQueue = false;
        resumed.Save();
        Require(!File.ReadAllText(file).Contains("resume.png"), "opt-out retained paths");
        File.WriteAllText(file, "{broken");
        var clean = new WorkspaceViewModel();
        new WorkspaceSession(clean, file);
        Require(clean.Mode == 2 && clean.Cards.Count == 0 && clean.Status.Contains("默认"), "bad session");
        Console.WriteLine("Preferences and opt-in recovery passed");
    }

    static async Task VerifyDiagnostics(MainWindow window, WorkspaceViewModel vm, string root)
    {
        window.QueuePage.IsSelected = true;
        vm.ClearCommand.Execute(null);
        var bytes = SampleCard.Create();
        string good = Path.Combine(root, "coordinate.png");
        string png = Path.Combine(root, "cover.png");
        string broken = Path.Combine(root, "stale.png");
        string repaired = Path.Combine(root, "repaired.png");
        File.WriteAllBytes(good, bytes);
        File.WriteAllBytes(png, bytes[..Card.PngEnd(bytes)]);
        await vm.ImportAsync([png]);
        Require(!vm.CompressCommand.CanExecute(null), "proposed compressing an ordinary PNG");
        await vm.ImportAsync([good]);
        Require(vm.Selected.Kind == CardKind.Plain && vm.Selected.NeedsAttention, "ordinary PNG not flagged");
        vm.CompressCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(vm.Report is { Completed: 1, Failed: 1 } && vm.HasResult && vm.Selected.Path == good &&
            vm.Report.Volumes == $"{vm.Selected.Size}   →   {vm.Selected.After}", "partial batch accounting");
        vm.DismissReport();
        Require(!vm.ShowReport && vm.HasResult, "returning to options erased details");
        vm.ClearCommand.Execute(null);
        int field = bytes.AsSpan().IndexOf("KKEx"u8) + 8;
        BitConverter.GetBytes(bytes.Length - field - 4 + 15).CopyTo(bytes, field);
        File.WriteAllBytes(broken, bytes);
        await vm.ImportAsync([broken]);
        vm.CheckCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        window.LanguagePicker.SelectedIndex = 1;
        vm.Filter = 3;
        Require(vm.Matches.Length == 1 && vm.Selected.CanRepair && vm.Selected.State == CardState.Repairable,
            "localized repair filter");
        vm.Filter = 0;
        window.LanguagePicker.SelectedIndex = 0;
        await vm.RepairAsync(vm.Selected, good);
        Require(vm.Status.Contains("不能覆盖"), "repair accepted an existing file");
        await vm.RepairAsync(vm.Selected, repaired);
        Require(File.ReadAllBytes(broken).SequenceEqual(bytes) && File.ReadAllBytes(good).SequenceEqual(File.ReadAllBytes(repaired)),
            "length repair changed other data");
        Console.WriteLine("PNG detection, partial batch totals and length repair passed");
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
        panel.Table.SelectAll();
        Require(panel.Table.SelectedItems.Count == 4 && panel.ExtractButton.Content.ToString().Contains("4"),
            "multi-select and selected count");
        panel.Table.SelectedIndex = 0;
        var original = File.ReadAllBytes(multi);
        var sourceDoc = CardDocument.Open(original);
        await vm.ExtractAsync(card, [1, 2], root);
        await vm.ExtractAsync(card, [1, 2], root);
        foreach (string folder in new[] { "multi_textures", "multi_textures_2" })
        {
            string dir = Path.Combine(root, folder);
            Require(File.ReadAllBytes(Path.Combine(dir, "TexID_1.png")).SequenceEqual(sourceDoc.Texture(1L)) &&
                File.ReadAllBytes(Path.Combine(dir, "TexID_2.jpg")).SequenceEqual(sourceDoc.Texture(2L)), "batch extraction");
        }
        string reduced = Path.Combine(root, "reduced.png");
        await vm.RemoveFromCopyAsync(card, [1, 2], reduced);
        Require(File.Exists(reduced), vm.Status);
        var copy = File.ReadAllBytes(reduced);
        var reducedDoc = CardDocument.Open(copy);
        Require(reducedDoc.DictionaryMap.Keys.Count == 2 && reducedDoc.Texture(4L).SequenceEqual(sourceDoc.Texture(4L)) &&
            Card.SlotBindings(copy).All(b => b.TexId is not (1L or 2L)), "removed texture references");
        await vm.RemoveFromCopyAsync(card, [4], reduced);
        Require(File.ReadAllBytes(reduced).SequenceEqual(copy) && File.ReadAllBytes(multi).SequenceEqual(original),
            "removal overwrote a file");
        Console.WriteLine("Batch export and copy-only removal passed");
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
        await VerifyPresets(window, vm, root, multi, kept);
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
        Require(card.State == CardState.FailedCard && card.Message.Contains("原卡已变更"), "changed source was accepted");
        Console.WriteLine("WPF editor passed filters, isolation, overrides, undo, output checks and source-change guard");
    }

    static async Task VerifyPresets(MainWindow window, WorkspaceViewModel vm, string root, string multi, long kept)
    {
        var pixels = await TextureViewerModel.LoadAsync(multi, kept, default);
        var alpha = new byte[688 * 344];
        var bgra = new byte[alpha.Length * 4];
        pixels.Alpha.CopyPixels(alpha, 688, 0);
        pixels.Original.CopyPixels(bgra, 688 * 4, 0);
        Require(pixels.Original.IsFrozen && pixels.Alpha.IsFrozen && alpha.Contains((byte)0) && alpha.Contains((byte)255)
            && alpha.Select((a, i) => a == bgra[i * 4 + 3]).All(x => x), "full-size alpha mismatch");
        try
        {
            await TextureViewerModel.LoadAsync(multi, kept, new CancellationToken(true));
            throw new Exception("viewer ignored cancellation");
        }
        catch (OperationCanceledException) { }
        new TextureViewer(multi, kept).Close();
        window.SetTheme(true);
        await Layout(window, "rules-dark");
        window.PresetsPage.IsSelected = true;
        var editor = vm.Editor;
        var card = vm.Selected;
        var other = vm.Cards.Single(c => c != card);
        string file = Path.Combine(root, "rules.json");
        var presets = vm.Presets;
        presets.Save(file);
        Require(!File.ReadAllText(file).Contains("multi.png"), "preset leaked source file name");
        var saved = PresetStore.Read(file, vm.Edges);
        Require(saved.Rules.Length == 2 && saved.Settings == ProfileSettings.Capture(vm), "preset round trip");
        var moved = editor.Entries.Select(e => e with { Id = e.Id + 20 }).ToArray();
        Require(PresetStore.Match(saved, moved).All(m => m.Target == m.Source + 20), "renumbered textures");
        Require(PresetStore.Match(saved, editor.Entries.Select(e => e with { Signatures = ["other"] }).ToArray())
            .All(m => m.Target == null), "matching TexID must not suffice");
        Require(PresetStore.Match(saved, [.. editor.Entries, .. moved]).All(m => m.Target == null), "ambiguous mapping");
        Require(PresetStore.Match(saved with { Character = !saved.Character }, moved).All(m => m.Target == null),
            "matched different card types");
        PresetStore.Save(file, saved with { Settings = saved.Settings with { Quality = 101 } });
        try { presets.Open(file); throw new Exception("accepted invalid quality"); }
        catch (InvalidDataException) { }
        PresetStore.Save(file, saved);
        vm.Quality = 62;
        vm.Selected = other;
        await Until(() => editor.Entries.Count == 4);
        presets.Open(file);
        Require(vm.Quality == 62 && other.Rules.Count == 0 && presets.Matches.Count(m => m.Target != null) == 2,
            "opening must only preview");
        await Layout(window, "presets-dark");
        presets.UseSettings = false;
        presets.Apply();
        Require(vm.Quality == 62 && other.Rules.Count == 2 && other.Rules[kept].Format == "keep", "rules only");
        editor.Undo();
        presets.UseSettings = true;
        presets.UseRules = false;
        presets.Apply();
        Require(other.Rules.Count == 0 && ProfileSettings.Capture(vm) == saved.Settings, "settings only");
        presets.UseRules = true;
        window.SetTheme(false);
        await Layout(window, "presets");
        presets.Apply();
        Require(other.Rules.Count == 2 && ProfileSettings.Capture(vm) == saved.Settings, "combined preset");
        editor.Undo();
        var oldJson = Path.Combine(root, "v1.json");
        var oldPng = Path.Combine(root, "v2.png");
        var previous = new TexTool.Preset();
        previous.Textures.Add(new TexTool.PresetTex { Id = "1", Rule = new Rule("keep", 0) });
        TexTool.PresetSave(previous, oldJson);
        presets.Open(oldJson);
        Require(!presets.HasSettings && !presets.CanApply && presets.Matches.Single().Target == null,
            "an ID alone must not be migrated");
        var json = System.Text.Encoding.UTF8.GetBytes("""
            {"tool":"KoiCardTexTool","version":2,"presetKind":"batch","quality":82,
             "plan":{"maintex":{"format":"png","size":512},"normal":{"format":"jpeg","size":256}}}
            """);
        var raw = File.ReadAllBytes(multi);
        File.WriteAllBytes(oldPng, [.. raw[..Card.PngEnd(raw)], .. System.Text.Encoding.ASCII.GetBytes(PresetIo.Marker),
            .. BitConverter.GetBytes(json.Length), .. json]);
        presets.Open(oldPng);
        Require(vm.Quality == saved.Settings.Quality && presets.Matches.Count(m => m.Target != null) == 2 &&
            presets.Matches.Any(m => m.Status == "不支持该规则"), "import preview");
        await Layout(window, "migration");
        presets.Apply();
        Require(vm.Quality == 82 && vm.Mode == saved.Settings.Mode && other.Rules.Count == 2 &&
            other.Rules[1] == new TextureOverride("png", 512), "imported settings");
        editor.Undo();
        saved.Settings.Apply(vm);
        Console.WriteLine("Prior JSON and embedded PNG preset import passed");
        vm.Selected = card;
        window.EditorPage.IsSelected = true;
        await Until(() => editor.Rows.Length == 4);
        Require(card.Rules.Count == 2, "source rules changed");
        Console.WriteLine("Viewer alpha, cancellation, themes and cross-card preset checks passed");
    }

    static async Task VerifyRecovery(MainWindow window, WorkspaceViewModel vm, string root)
    {
        window.QueuePage.IsSelected = true;
        vm.ClearCommand.Execute(null);
        vm.Gallery = false;
        vm.Recursive = true;
        vm.Mode = 2;
        string input = Directory.CreateDirectory(Path.Combine(root, "recovery-mix")).FullName;
        var sample = SampleCard.Create();
        string CardIn(string sub)
        {
            string path = Path.Combine(Directory.CreateDirectory(Path.Combine(input, sub)).FullName, "same.png");
            File.WriteAllBytes(path, sample);
            return path;
        }
        string first = CardIn("a"), second = CardIn("b"), locked = CardIn("c");
        string generated = CardIn("previous");
        TexTool.MarkOut(Path.GetDirectoryName(generated));
        CardIn("batch[zip]");
        CardIn("KoiTexture-Output");
        string missing = Path.Combine(root, "gone-now.png");
        vm.OutputDirectory = root;
        await vm.ImportAsync([missing, input, first]);
        Require(vm.Cards.Count == 3 && vm.Status.Contains("gone-now.png"),
            "unreadable input or parent output swallowed valid siblings");
        await vm.ImportAsync([generated]);
        Require(vm.Cards.Count == 4, "explicitly selected generated card was ignored");
        vm.ClearCommand.Execute(null);
        vm.OutputDirectory = "";
        await vm.ImportAsync([input]);
        Require(vm.Cards.Count == 3, "generated subtrees were rescanned");
        vm.Search = "does-not-match";
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            vm.CompressCommand.Execute(null);
            await Until(() => !vm.IsBusy);
        }
        Require(vm.Report is { Completed: 2, Failed: 1 } && vm.CanRetry && File.Exists(vm.RevealPath) &&
            vm.Selected == null, "missing multi-folder fallback after hidden failure");
        var written = vm.Cards.Take(2).Select(c => c.Output).ToArray();
        vm.Gallery = true;
        window.FailureButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await Layout(window, "locked", 1050, 700);
        Require(vm.Selected?.Path == locked && vm.Tiles.Contains(vm.Selected) &&
            vm.Selected.NeedsAttention && File.Exists(vm.RevealPath), "failure not visible in gallery");
        Require(vm.Selected.Message == Texts.Get("FileBusy", 0), "file lock lost its diagnostic");
        await Layout(window, "locked-small", 934, 591);
        var checkBox = VisualChild<System.Windows.Controls.CheckBox>(window.GalleryView);
        Require(checkBox != null && checkBox.ActualHeight >= 16 && checkBox.ActualWidth >= 16,
            "small window clipped the gallery checkbox");
        await Layout(window, "locked-restored");
        for (int lang = 0; lang < 4; lang++)
        {
            window.LanguagePicker.SelectedIndex = lang;
            Require(Texts.T(vm.Selected.Message) == Texts.Get("FileBusy"), "file lock translation");
        }
        window.LanguagePicker.SelectedIndex = 0;
        vm.RetryCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(vm.Report is { Completed: 1, Failed: 0 } && vm.Cards.Take(2).Select(c => c.Output).SequenceEqual(written)
            && vm.Cards.All(c => File.Exists(c.Output)), "retry replaced valid siblings");

        vm.ClearCommand.Execute(null);
        vm.Gallery = false;
        vm.OutputDirectory = first; // Existing file cannot be used as a directory.
        await vm.ImportAsync([second]);
        vm.CompressCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(vm.Report is { Completed: 0, Failed: 1 } && vm.CanRetry && !vm.CanReveal &&
            File.ReadAllBytes(first).SequenceEqual(sample), "failed output overwrote an input");
        Require(vm.Selected.Message == Texts.Get("OutputIsFile"), "unclear output path error");
        vm.OutputDirectory = Path.Combine(root, "alternate");
        vm.RetryCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        Require(vm.Report is { Completed: 1, Failed: 0 } && File.Exists(vm.RevealPath) &&
            !Directory.EnumerateFiles(input, "*.tmp", SearchOption.AllDirectories).Any(), "alternate folder retry");
        Console.WriteLine("Mixed import, locked source, hidden failures, multiple outputs and destination retry passed");

        // No valid item means every failure completes synchronously. Cancellation must still be serviced.
        vm.ClearCommand.Execute(null);
        string broken = Directory.CreateDirectory(Path.Combine(root, "broken-queue")).FullName;
        for (int i = 0; i < 128; i++) File.WriteAllBytes(Path.Combine(broken, $"broken-{i}.png"), []);
        await vm.ImportAsync([broken]);
        Require(vm.Cards.Count == 128 && !vm.CompressCommand.CanExecute(null), "bad files enabled compression");
        vm.CheckCommand.Execute(null);
        Require(vm.IsBusy && vm.CancelCommand.CanExecute(null), "invalid queue blocked cancellation");
        vm.CancelCommand.Execute(null);
        await Until(() => !vm.IsBusy);
        int errors = vm.Cards.Count(c => c.State == CardState.CheckFailed);
        Require(errors > 0 && errors < vm.Cards.Count && vm.Progress < 100, "cancel did not stop invalid queue");
        vm.ClearCommand.Execute(null);
        Console.WriteLine("Cancellation while checking 128 malformed files passed");
    }

    static async Task Verify(string path, string root, string sample)
    {
        var window = new MainWindow([]);
        var vm = (WorkspaceViewModel)window.DataContext;
        window.SetTheme(false);
        await Layout(window, "empty");
        Require(window.QueuePage.IsSelected && window.Modes.ActualWidth > 150 && vm.Empty, "startup page missing");
        window.ToolsPage.IsSelected = true;
        await Layout(window, "tools");
        window.QueuePage.IsSelected = true;
        await Layout(window, "home");
        Require(window.Modes.SelectedIndex == 2 && (int)window.EdgeBox.SelectedItem == 512, "default controls");
        Require(vm.Edge == 512 && !vm.LimitEnabled && vm.Limit == 2048 && vm.AdaptiveLimit == 0,
            "automatic defaults");
        Require(!window.SettingsPage.IsSelected && window.LimitToggle.IsChecked == false
            && (int)window.LimitBox.SelectedItem == 2048, "advanced defaults");
        Require(!vm.CompressCommand.CanExecute(null), "empty queue");
        vm.OutputDirectory = Path.Combine(root, "ui");
        await vm.ImportAsync([path, path]);
        await Layout(window, "queue");
        Require(vm.Selected.Kind is CardKind.Outfit or CardKind.Character, "type detection");
        await Until(() => vm.Selected.Cover != null);
        Require(vm.Selected.Cover.IsFrozen && Math.Max(vm.Selected.Cover.PixelWidth, vm.Selected.Cover.PixelHeight) <= 112,
            "unbounded cover");
        if (Chara.IsCharaCard(File.ReadAllBytes(path)))
        {
            window.EditorPage.IsSelected = true;
            var editor = vm.Editor;
            await Until(() => editor.Entries.Count > 0);
            Require(editor.HasGroups && editor.Groups.Length >= 9, "missing outfit selector");
            var selected = editor.Entries.FirstOrDefault(e => e.Groups.Length == 1)?.Groups[0]
                ?? editor.Entries.SelectMany(e => e.Groups).FirstOrDefault();
            if (selected != null)
            {
                window.Browser.GroupFilter.SelectedItem = selected;
                Require(editor.Rows.Length > 0 && editor.Rows.All(row => row.Entry.Groups.Contains(selected)), "group filter");
                if (editor.CanIsolate)
                {
                    editor.IsolateGroup();
                    foreach (var e in editor.Entries)
                    {
                        bool exclusive = e.Groups.Length == 1 && e.Groups[0] == selected;
                        Require(exclusive ? !vm.Selected.Rules.ContainsKey(e.Id)
                            : vm.Selected.Rules.TryGetValue(e.Id, out var rule) && rule.Format == "keep", "outfit isolation");
                    }
                    Console.WriteLine($"Character groups: {editor.Groups.Length - 1}, protected: {vm.Selected.Rules.Count}");
                    editor.Undo();
                    Require(vm.Selected.Rules.Count == 0, "undo outfit isolation");
                }
            }
            editor.ClearFilters();
            window.QueuePage.IsSelected = true;
        }
        Require(vm.Cards.Count == 1 && window.Queue.SelectedItem == vm.Cards[0], "import and select");
        vm.PreviewCommand.Execute(null);
        Require(vm.IsBusy && !vm.CompressCommand.CanExecute(null), "prevent concurrent operations");
        await Until(() => !vm.IsBusy);
        Require(vm.PreviewBalanced != "—" && vm.BalancedBenefit.Length > 0, vm.Status);

        await Layout(window, "small", 932, 590);
        await Layout(window, "estimate");
        window.SetTheme(true);
        await Layout(window, "estimate-dark");
        window.SetTheme(false);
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
        Require(vm.Report is { Completed: 1, Failed: 0 } && vm.ShowReport, "missing batch report");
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
        Require(vm.Cards.Count == 2 && vm.Cards[1].State == CardState.PreviewFailed && vm.PreviewBalanced != "—"
            && vm.BalancedBenefit == benefit && vm.PreviewLabel.Contains("1 张"), "partial batch estimate");
        window.Pages.SelectedIndex = 0;
        window.SettingsPage.IsSelected = true;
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
        await VerifyGallery(window, vm, root);
        await VerifyRecovery(root);
        await VerifyDiagnostics(window, vm, root);
        await VerifyEditor(window, vm, root);
        await VerifyRecovery(window, vm, root);
        window.Close();
        Console.WriteLine("WPF queue, preview, compression, detail, comparison and cancellation passed");
    }
}

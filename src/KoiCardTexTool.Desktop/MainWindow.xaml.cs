using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace KoiCardTexTool.Desktop;

public partial class MainWindow : Window
{
    public static string DisplayVersion => typeof(MainWindow).Assembly.GetName().Version.ToString(3);

    readonly WorkspaceViewModel model = new();
    bool closeRequested;

    readonly WorkspaceSession session;

    public MainWindow(string[] paths, string sessionFile = null)
    {
        InitializeComponent();
        if (sessionFile != null)
            languageFile = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(sessionFile)), "language.txt");
        int language = 0;
        try
        {
            if (File.Exists(languageFile)) int.TryParse(File.ReadAllText(languageFile), out language);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        LanguagePicker.SelectedIndex = language is >= 0 and <= 3 ? language : 0;
        initialized = true;
        SetTheme(LoadTheme());
        if (sessionFile != null)
        {
            session = new WorkspaceSession(model, sessionFile);
            Closed += (_, _) => session.Save();
        }
        DataContext = model;
        Closed += (_, _) => model.Editor.Active = false;
        MinWidth = Math.Min(MinWidth, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(MinHeight, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        model.PropertyChanged += (_, e) =>
        {
            if (closeRequested && e.PropertyName == nameof(model.IsBusy) && !model.IsBusy)
                Dispatcher.InvokeAsync(Close);
        };
        if (paths.Length > 0) Loaded += async (_, _) => await model.ImportAsync(paths);
    }

    readonly string languageFile;
    bool initialized;
    void SwitchLanguage(object sender, SelectionChangedEventArgs e)
    {
        int index = ((ComboBox)sender).SelectedIndex;
        if (index is < 0 or > 3) return;
        Texts.Set(index);
        model.LanguageChanged();
        if (!initialized) return;
        ThemeSwitch.Content = Texts.Get(dark ? "Light" : "Dark");
        if (languageFile == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(languageFile));
            File.WriteAllText(languageFile, index.ToString());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            model.Inform(error.Message);
        }
    }

    bool dark;
    internal bool IsDark => dark;
    static readonly string ThemePreference = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "KoiCardTexTool", "desktop-theme.txt");

    static bool LoadTheme()
    {
        try { return File.Exists(ThemePreference) && File.ReadAllText(ThemePreference).Trim() == "dark"; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal void SetTheme(bool enabled)
    {
        dark = enabled;
        DesktopTheme.Apply(this, dark);
        ThemeSwitch.Content = Texts.Get(dark ? "Light" : "Dark");
        foreach (Window window in OwnedWindows)
            if (window is CompareWindow or TextureViewer or CoverWindow) DesktopTheme.Apply(window, dark);
    }

    void SwitchTheme(object sender, RoutedEventArgs e)
    {
        SetTheme(!dark);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ThemePreference));
            File.WriteAllText(ThemePreference, dark ? "dark" : "light");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "主题已切换，但没有保存偏好。\n" + error.Message, "主题设置");
        }
    }

    static OpenFileDialog Picker(string title) => new()
    {
        Title = title, Filter = Texts.Get("PngFiles") + "|*.png", CheckFileExists = true
    };

    async void AddFiles(object sender, RoutedEventArgs e)
    {
        var picker = Picker(Texts.Get("PickInputs"));
        picker.Multiselect = true;
        if (picker.ShowDialog(this) == true) await model.ImportAsync(picker.FileNames);
    }

    async void AddFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = Texts.Get("AddFolder"), Multiselect = true };
        if (picker.ShowDialog(this) == true) await model.ImportAsync(picker.FolderNames);
    }

    void DragFiles(object sender, DragEventArgs e)
    {
        e.Effects = !model.IsBusy && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    async void DropFiles(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (model.IsBusy || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        Pages.SelectedIndex = 0;
        await model.ImportAsync(files);
    }

    void ChooseOutput(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = Texts.Get("PickOutput") };
        if (picker.ShowDialog(this) == true) model.OutputDirectory = picker.FolderName;
    }

    async void Recover(object sender, RoutedEventArgs e)
    {
        if (session == null) return;
        QueuePage.IsSelected = true;
        await session.RestoreAsync();
    }

    void DiscardPending(object sender, RoutedEventArgs e) => session?.Discard();

    void Home(object sender, RoutedEventArgs e) => QueuePage.IsSelected = true;
    void Help(object sender, RoutedEventArgs e) => GuidePage.IsSelected = true;
    void Tools(object sender, RoutedEventArgs e) => ToolsPage.IsSelected = true;
    void Settings(object sender, RoutedEventArgs e) => SettingsPage.IsSelected = true;
    void Profiles(object sender, RoutedEventArgs e) => PresetsPage.IsSelected = true;
    void CheckAll(object sender, RoutedEventArgs e)
    {
        QueuePage.IsSelected = true;
        model.CheckCommand.Execute(null);
    }

    async void Repair(object sender, RoutedEventArgs e)
    {
        if (model.Selected is not { CanRepair: true } card || model.IsBusy) return;
        var dialog = new SaveFileDialog
        {
            Title = Texts.Get("RepairCopy"), Filter = Texts.Get("PngFiles") + "|*.png", DefaultExt = ".png",
            FileName = Path.GetFileNameWithoutExtension(card.Name) + "_repaired.png", OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) == true) await model.RepairAsync(card, dialog.FileName);
    }

    void ShowFailure(object sender, RoutedEventArgs e)
    {
        model.FocusFailure();
        if (model.Selected == null) return;
        if (model.ListMode) Queue.ScrollIntoView(model.Selected);
        else GalleryView.ScrollIntoView(model.Selected);
    }

    void Resume(object sender, RoutedEventArgs e) => model.DismissReport();
    void NextBatch(object sender, RoutedEventArgs e)
    {
        if (model.Cards.Count > 0 && MessageBox.Show(this, Texts.Get("ClearConfirm"),
            Texts.Get("NextBatch"), MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            model.ClearCommand.Execute(null);
    }

    void Defaults(object sender, RoutedEventArgs e)
    {
        new ProfileSettings(2, 512, 90, false, 2048, false).Apply(model);
        model.Recursive = true;
    }

    void ResetOutput(object sender, RoutedEventArgs e) => model.OutputDirectory = "";
    void Details(object sender, RoutedEventArgs e) => DetailsPage.IsSelected = true;
    void ChangePage(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Pages) return;
        BackHome.Visibility = Pages.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
        model.Editor.Active = EditorPage?.IsSelected == true || PresetsPage?.IsSelected == true;
    }

    void Manage(object sender, RoutedEventArgs e) => EditorPage.IsSelected = true;

    void FocusCard(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == sender && e.AddedItems.Count == 1 && e.AddedItems[0] is CardItem card)
            model.Selected = card;
    }
    void ToggleGallery(object sender, RoutedEventArgs e) => model.Gallery = !model.Gallery;
    void PrevTiles(object sender, RoutedEventArgs e) => model.MovePage(-1);
    void NextTiles(object sender, RoutedEventArgs e) => model.MovePage(1);
    void ClearSearch(object sender, RoutedEventArgs e) => model.Search = "";
    void ToggleAll(object sender, RoutedEventArgs e) => model.MarkCards(false);
    void OnlyMatches(object sender, RoutedEventArgs e) => model.MarkCards(true);
    void OpenCover(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Image { DataContext: CardItem card } || model.Matches.Length == 0) return;
        e.Handled = true;
        model.Selected = card;
        new CoverWindow(model.Matches, card, dark) { Owner = this }.ShowDialog();
    }

    void RowDetails(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Queue, e.OriginalSource as DependencyObject) is DataGridRow)
        {
            if (model.HasResult) DetailsPage.IsSelected = true;
            else EditorPage.IsSelected = true;
        }
    }

    void CompareFiles(object sender, RoutedEventArgs e)
    {
        var left = Picker(Texts.Get("PickOriginal"));
        if (left.ShowDialog(this) != true) return;
        var right = Picker(Texts.Get("PickResult"));
        if (right.ShowDialog(this) == true) Compare(left.FileName, right.FileName);
    }

    void CompareSelected(object sender, RoutedEventArgs e)
    {
        if (model.Selected is not { Output.Length: > 0 } card) return;
        long? id = long.TryParse((Textures.SelectedItem as DetailRow)?.Id, out long key) ? key : null;
        Compare(card.Path, card.Output, id);
    }

    void CompareRow(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Textures, e.OriginalSource as DependencyObject) is DataGridRow)
            CompareSelected(sender, e);
    }

    void Compare(string left, string right, long? id = null)
    {
        var window = new CompareWindow(left, right, id) { Owner = this };
        DesktopTheme.Apply(window, dark);
        window.Show();
    }

    void Reveal(object sender, RoutedEventArgs e)
    {
        string path = model.RevealPath;
        if (!File.Exists(path))
        {
            MessageBox.Show(this, Texts.Get("OutputGone"), Texts.Get("OpenOutput"));
            return;
        }
        Launch(new ProcessStartInfo(Path.GetDirectoryName(path)) { UseShellExecute = true });
    }

    void Launch(ProcessStartInfo start)
    {
        try { Process.Start(start)?.Dispose(); }
        catch (Exception error) { MessageBox.Show(this, error.Message, Texts.Get("OpenFailed")); }
    }

    void BeforeClose(object sender, CancelEventArgs e)
    {
        if (!model.IsBusy) return;
        e.Cancel = true;
        if (closeRequested || MessageBox.Show(this, Texts.Get("CancelConfirm"),
            Texts.Get("TaskRunning"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        closeRequested = true;
        if (!model.IsBusy) Dispatcher.InvokeAsync(Close);
        else model.CancelCommand.Execute(null);
    }
}

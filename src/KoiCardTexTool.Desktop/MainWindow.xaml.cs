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
    readonly WorkspaceViewModel model = new();
    bool closeRequested;

    public MainWindow(string[] paths)
    {
        InitializeComponent();
        DataContext = model;
        Closed += (_, _) => model.Editor.Active = false;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        model.PropertyChanged += (_, e) =>
        {
            if (closeRequested && e.PropertyName == nameof(model.IsBusy) && !model.IsBusy)
                Dispatcher.InvokeAsync(Close);
        };
        if (paths.Length > 0) Loaded += async (_, _) => await model.ImportAsync(paths);
    }

    static OpenFileDialog Picker(string title) => new()
    {
        Title = title, Filter = "PNG 卡片 (*.png)|*.png", CheckFileExists = true
    };

    async void AddFiles(object sender, RoutedEventArgs e)
    {
        var picker = Picker("添加服装卡或角色卡");
        picker.Multiselect = true;
        if (picker.ShowDialog(this) == true) await model.ImportAsync(picker.FileNames);
    }

    async void AddFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "添加文件夹", Multiselect = true };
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
        var picker = new OpenFolderDialog { Title = "选择输出目录" };
        if (picker.ShowDialog(this) == true) model.OutputDirectory = picker.FolderName;
    }

    void ResetOutput(object sender, RoutedEventArgs e) => model.OutputDirectory = "";
    void Details(object sender, RoutedEventArgs e) => DetailsPage.IsSelected = true;
    void ChangePage(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == Pages) model.Editor.Active = EditorPage?.IsSelected == true;
    }

    void Manage(object sender, RoutedEventArgs e) => EditorPage.IsSelected = true;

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
        var left = Picker("选择原卡");
        if (left.ShowDialog(this) != true) return;
        var right = Picker("选择压缩后的卡片");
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

    void Compare(string left, string right, long? id = null) => new CompareWindow(left, right, id) { Owner = this }.Show();

    void Reveal(object sender, RoutedEventArgs e)
    {
        if (model.Selected is not { } card) return;
        var path = File.Exists(card.Output) ? card.Output : card.Path;
        Launch(new ProcessStartInfo(Path.GetDirectoryName(path)) { UseShellExecute = true });
    }

    void OpenClassic(object sender, RoutedEventArgs e)
    {
        var app = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false };
        if (string.Equals(Path.GetFileNameWithoutExtension(app.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
            app.ArgumentList.Add(typeof(Entry).Assembly.Location);
        app.ArgumentList.Add("--classic");
        if (model.Selected is { } card) app.ArgumentList.Add(card.Path);
        Launch(app);
    }

    void Launch(ProcessStartInfo start)
    {
        try { Process.Start(start)?.Dispose(); }
        catch (Exception error) { MessageBox.Show(this, error.Message, "打开失败"); }
    }

    void BeforeClose(object sender, CancelEventArgs e)
    {
        if (!model.IsBusy) return;
        e.Cancel = true;
        if (closeRequested || MessageBox.Show(this, "取消当前任务并在清理完成后关闭？",
            "仍有任务运行", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        closeRequested = true;
        if (!model.IsBusy) Dispatcher.InvokeAsync(Close);
        else model.CancelCommand.Execute(null);
    }
}

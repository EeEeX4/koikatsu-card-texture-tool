using System.IO;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace KoiCardTexTool.Desktop;

public partial class TexturePanel : UserControl
{
    public TexturePanel() => InitializeComponent();
    TextureEditorViewModel Editor => (TextureEditorViewModel)DataContext;

    void ApplySingle(object sender, RoutedEventArgs e) => Editor.Apply(false);
    void Undo(object sender, RoutedEventArgs e) => Editor.Undo();
    void ClearFilters(object sender, RoutedEventArgs e) => Editor.ClearFilters();
    void GoBack(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow window) window.QueuePage.IsSelected = true;
    }

    void ViewRow(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Table, e.OriginalSource as DependencyObject) is DataGridRow)
            ViewImage(sender, e);
    }

    void ViewImage(object sender, MouseButtonEventArgs e)
    {
        if (Editor.Current is not { } row || Editor.Workspace.Selected is not { } card) return;
        try
        {
            card.CheckSource();
            new TextureViewer(card.Path, row.Entry.Id) { Owner = Window.GetWindow(this) }.Show();
        }
        catch (IOException error) { MessageBox.Show(Window.GetWindow(this), error.Message, "预览失败"); }
    }

    void Isolate(object sender, RoutedEventArgs e)
    {
        if (!Editor.CanIsolate || Editor.Workspace.IsBusy) return;
        string prompt = $"替换本卡全部单图规则，只压缩「{Editor.Group}」独有的贴图？\n本组独有的贴图将跟随全局设置，其他贴图和跨组共享贴图全部原样保留。可撤销这一步。";
        if (MessageBox.Show(Window.GetWindow(this), prompt, "仅压缩本组", MessageBoxButton.OKCancel,
            MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK) Editor.IsolateGroup();
    }

    async void Export(object sender, RoutedEventArgs e)
    {
        if (Editor.Current is not { } row || Editor.Workspace.Selected is not { } card) return;
        string ext = row.Entry.Format switch
        {
            "JPEG" => "jpg", "PNG" => "png", "HDR" => "hdr", "EXR" => "exr", _ => "bin"
        };
        var dialog = new SaveFileDialog
        {
            Title = "导出原图到新文件", DefaultExt = "." + ext,
            Filter = $"{row.Entry.Format} (*.{ext})|*.{ext}",
            FileName = $"{Path.GetFileNameWithoutExtension(card.Name)}_TexID{row.Entry.Id}.{ext}",
            OverwritePrompt = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            await Editor.Workspace.ExportAsync(card, row.Entry.Id, dialog.FileName);
    }

    void ApplyFiltered(object sender, RoutedEventArgs e)
    {
        int count = Editor.Rows.Length;
        if (count == 0) return;
        string prompt = $"将「{Editor.DraftLabel}」应用到本卡筛选出的 {count} 张贴图？\n已有规则将被替换，共享贴图的所有引用部位都会受到影响。";
        if (MessageBox.Show(Window.GetWindow(this), prompt, "批量设置贴图", MessageBoxButton.OKCancel,
            MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK) Editor.Apply(true);
    }

    void ClearCard(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this), "清除本卡所有贴图规则，包括被筛选隐藏的贴图？",
            "恢复全局设置", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel)
            == MessageBoxResult.OK) Editor.ClearCard();
    }
}

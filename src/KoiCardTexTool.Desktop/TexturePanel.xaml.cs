using System.IO;
using System.Linq;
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
    void SelectVisible(object sender, RoutedEventArgs e) => Table.SelectAll();
    void CountSelection(object sender, SelectionChangedEventArgs e) =>
        ExtractButton.Content = $"导出选中 ({Table.SelectedItems.Count})";

    long[] SelectedIds() => Table.SelectedItems.Cast<TextureRow>().Select(row => row.Entry.Id).ToArray();

    async void ExtractSelected(object sender, RoutedEventArgs e)
    {
        if (Editor.Workspace.Selected is not { } card || Editor.Workspace.IsBusy) return;
        var ids = SelectedIds();
        if (ids.Length == 0) return;
        var picker = new OpenFolderDialog { Title = Texts.Get("ExportFolder") };
        if (picker.ShowDialog(Window.GetWindow(this)) == true)
            await Editor.Workspace.ExtractAsync(card, ids, picker.FolderName);
    }

    async void RemoveSelected(object sender, RoutedEventArgs e)
    {
        if (Editor.Workspace.Selected is not { } card || Editor.Workspace.IsBusy) return;
        var ids = SelectedIds();
        if (ids.Length == 0) return;
        var owner = Window.GetWindow(this);
        var details = string.Join(", ", ids.Take(10)) + (ids.Length > 10 ? "…" : "");
        if (MessageBox.Show(owner, Texts.F("RemoveConfirm", card.Name, ids.Length, details),
            Texts.Get("SaveCopy"), MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        var dialog = new SaveFileDialog
        {
            Title = Texts.Get("SaveEdited"), Filter = Texts.Get("PngFiles") + "|*.png", DefaultExt = ".png",
            FileName = Path.GetFileNameWithoutExtension(card.Name) + "_edited.png", OverwritePrompt = false
        };
        if (dialog.ShowDialog(owner) == true)
            await Editor.Workspace.RemoveFromCopyAsync(card, ids, dialog.FileName);
    }

    void ViewRow(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Table, e.OriginalSource as DependencyObject)
            is DataGridRow { Item: TextureRow row }) ShowViewer(row);
    }

    void ViewImage(object sender, MouseButtonEventArgs e)
    {
        if (Editor.Current is { } row) ShowViewer(row);
    }

    void ShowViewer(TextureRow row)
    {
        if (Editor.Workspace.Selected is not { } card) return;
        try
        {
            card.CheckSource();
            var owner = Window.GetWindow(this);
            new TextureViewer(card.Path, row.Entry.Id, owner is MainWindow { IsDark: true }) { Owner = owner }.Show();
        }
        catch (IOException error) { MessageBox.Show(Window.GetWindow(this), error.Message, Texts.Get("PreviewError")); }
    }

    void Isolate(object sender, RoutedEventArgs e)
    {
        if (!Editor.CanIsolate || Editor.Workspace.IsBusy) return;
        string prompt = Texts.F("IsolateConfirm", Editor.Group);
        if (MessageBox.Show(Window.GetWindow(this), prompt, Texts.Get("OnlyGroup"), MessageBoxButton.OKCancel,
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
            Title = Texts.Get("ExportFile"), DefaultExt = "." + ext,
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
        string prompt = Texts.F("ReplaceRules", Editor.DraftLabel, count);
        if (MessageBox.Show(Window.GetWindow(this), prompt, Texts.Get("BatchTexture"), MessageBoxButton.OKCancel,
            MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK) Editor.Apply(true);
    }

    void ClearCard(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this), Texts.Get("ClearRulesConfirm"),
            Texts.Get("ResetRules"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel)
            == MessageBoxResult.OK) Editor.ClearCard();
    }
}

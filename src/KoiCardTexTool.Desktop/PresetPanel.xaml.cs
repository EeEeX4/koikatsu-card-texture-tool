using System;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace KoiCardTexTool.Desktop;

public partial class PresetPanel : UserControl
{
    public PresetPanel() => InitializeComponent();
    PresetViewModel Model => (PresetViewModel)DataContext;
    const string Filter = "WPF 压缩预设 (*.json)|*.json";

    void Save(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存压缩预设", Filter = Filter, DefaultExt = ".json",
            FileName = "贴图压缩预设.json", OverwritePrompt = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            Run(() => Model.Save(dialog.FileName));
    }

    void LoadFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "选择压缩预设", Filter = "压缩预设 (*.json;*.png)|*.json;*.png", CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            Run(() => Model.Open(dialog.FileName));
    }

    void ApplyPreset(object sender, RoutedEventArgs e) => Run(Model.Apply);

    void Run(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            MessageBox.Show(Window.GetWindow(this), error.Message, "预设操作失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}

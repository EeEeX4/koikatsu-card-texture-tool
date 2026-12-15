using System;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace KoiCardTexTool.Desktop;

public partial class PresetPanel : UserControl
{
    public PresetPanel() => InitializeComponent();
    PresetViewModel Model => (PresetViewModel)DataContext;
    static string Filter => "WPF " + Texts.Get("PresetType") + " (*.json)|*.json";

    void Save(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = Texts.Get("SaveProfileTitle"), Filter = Filter, DefaultExt = ".json",
            FileName = Texts.Get("PresetType") + ".json", OverwritePrompt = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            Run(() => Model.Save(dialog.FileName));
    }

    void LoadFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Texts.Get("OpenProfileTitle"), Filter = Texts.Get("PresetType") + " (*.json;*.png)|*.json;*.png", CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            Run(() => Model.Open(dialog.FileName));
    }

    void ApplyPreset(object sender, RoutedEventArgs e) => Run(Model.Apply);

    void Run(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            MessageBox.Show(Window.GetWindow(this), error.Message, Texts.Get("ProfileError"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}

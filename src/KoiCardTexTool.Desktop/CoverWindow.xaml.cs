using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace KoiCardTexTool.Desktop;

internal partial class CoverWindow : Window
{
    readonly CardItem[] cards;
    int index, request;
    internal CoverWindow(CardItem[] items, CardItem current, bool dark = false)
    {
        cards = items;
        index = Math.Max(0, Array.IndexOf(items, current));
        InitializeComponent();
        DesktopTheme.Apply(this, dark);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
    }

    void OnClosed(object sender, EventArgs e) { request++; Picture.Source = null; }
    async void Opened(object sender, RoutedEventArgs e) => await MoveAsync(0);
    async void Back(object sender, RoutedEventArgs e) => await MoveAsync(-1);
    async void Next(object sender, RoutedEventArgs e) => await MoveAsync(1);
    async void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        if (e.Key is Key.Left or Key.Right)
        {
            e.Handled = true;
            await MoveAsync(e.Key == Key.Left ? -1 : 1);
        }
    }

    internal async Task MoveAsync(int step)
    {
        if (index + step < 0 || index + step >= cards.Length) return;
        index += step;
        int version = ++request;
        var item = cards[index];
        Position.Text = $"{index + 1} / {cards.Length}   ·   {item.Size}";
        FileName.Text = item.Name;
        FileName.ToolTip = item.Path;
        Earlier.IsEnabled = index > 0;
        Later.IsEnabled = index + 1 < cards.Length;
        Picture.Source = null;
        Loading.Text = Texts.Get("Reading");
        var cover = await item.LargeCoverAsync();
        if (request != version) return;
        Picture.Source = cover;
        Loading.Text = cover == null ? Texts.Get("NoCover") : "";
    }
}

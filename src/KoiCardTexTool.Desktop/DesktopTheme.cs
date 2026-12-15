using System.Windows;
using System.Windows.Media;

namespace KoiCardTexTool.Desktop;

internal static class DesktopTheme
{
    // Frozen brushes can be shared even when preview windows run on separate STA threads.
    static readonly (string Key, SolidColorBrush Light, SolidColorBrush Dark)[] Colors =
    {
        ("CanvasBrush", Brush(0xF3F6F5), Brush(0x101918)),
        ("PanelBrush", Brush(0xFFFFFF), Brush(0x192624)),
        ("TextBrush", Brush(0x193E3B), Brush(0xEDF6F4)),
        ("Muted", Brush(0x596F6C), Brush(0xB1C7C2)),
        ("OutlineBrush", Brush(0xCCDCD8), Brush(0x465F5A)),
        ("SubtleBrush", Brush(0xF4F7F6), Brush(0x243532)),
        ("Accent", Brush(0x087665), Brush(0x6CE0C5)),
        ("OnAccentBrush", Brush(0xFFFFFF), Brush(0x092E28)),
        ("TintBrush", Brush(0xE2F6F0), Brush(0x174A40)),
        ("OnTintBrush", Brush(0x006356), Brush(0xAFF4DF)),
        ("WarningBrush", Brush(0x995109), Brush(0xFFC580))
    };

    internal static void Apply(Window window, bool dark)
    {
        window.UseLayoutRounding = true;
        foreach (var color in Colors)
            window.Resources[color.Key] = dark ? color.Dark : color.Light;
    }

    static SolidColorBrush Brush(uint rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb(
            (byte)(rgb >> 16), (byte)((rgb >> 8) & 255), (byte)(rgb & 255)));
        brush.Freeze();
        return brush;
    }
}

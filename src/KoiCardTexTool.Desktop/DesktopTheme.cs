using System.Windows;
using System.Windows.Media;

namespace KoiCardTexTool.Desktop;

internal static class DesktopTheme
{
    // Frozen brushes can be shared even when preview windows run on separate STA threads.
    static readonly (string Key, SolidColorBrush Light, SolidColorBrush Dark)[] Colors =
    {
        ("CanvasBrush", Brush(0xF7F6FC), Brush(0x101918)),
        ("PanelBrush", Brush(0xFFFFFF), Brush(0x192624)),
        ("TextBrush", Brush(0x251F3D), Brush(0xEDF6F4)),
        ("Muted", Brush(0x645E78), Brush(0xB1C7C2)),
        ("OutlineBrush", Brush(0xDCD7EA), Brush(0x465F5A)),
        ("SubtleBrush", Brush(0xF6F4FB), Brush(0x243532)),
        ("Accent", Brush(0x6B39CC), Brush(0x6CE0C5)),
        ("OnAccentBrush", Brush(0xFFFFFF), Brush(0x092E28)),
        ("TintBrush", Brush(0xF0EAFF), Brush(0x174A40)),
        ("OnTintBrush", Brush(0x52269F), Brush(0xAFF4DF)),
        ("WarningBrush", Brush(0x994407), Brush(0xFFC580)),
        ("HeaderBrush", Brush(0xFFFFFF), Brush(0x103E3B)),
        ("HeaderText", Brush(0x281F45), Brush(0xFFFFFF)),
        ("HeaderLine", Brush(0xE6E0F3), Brush(0x103E3B)),
        ("HeaderAction", Brush(0xEFE9FC), Brush(0x24544F)),
        ("HeaderBadge", Brush(0xF0E9FF), Brush(0x2A5753)),
        ("HeaderInk", Brush(0x5D2AB3), Brush(0xB5F6E4)),
        ("HeaderLogo", Brush(0x733CD3), Brush(0x80E6C8)),
        ("CardBack", Brush(0xB89CF5), Brush(0x68B7A9)),
        ("CardStroke", Brush(0x713AD0), Brush(0x177C70)),
        ("CardSky", Brush(0xEDE5FF), Brush(0xD6F2EB)),
        ("CardLandscape", Brush(0x9166E3), Brush(0x40A393)),
        ("CardCaption", Brush(0xB9A3EA), Brush(0x86BDB4)),
        ("CardPlus", Brush(0x6B39CC), Brush(0x087665)),
        ("CompareBefore", Brush(0x392A5D), Brush(0x103E3B)),
        ("CompareAfter", Brush(0x6B39CC), Brush(0x14796B)),
        ("CheckLight", Brush(0xFAFAFA), Brush(0xF4F6F5)),
        ("CheckDark", Brush(0xE6E6E6), Brush(0xE0E6E4)),
        ("CompareCheck", Brush(0xE6E6E6), Brush(0xDEE7E3)),
        ("CoverSurface", Brush(0xFAF9FF), Brush(0x122421)),
        ("CoverHint", Brush(0x645E78), Brush(0xB7D5CF)),
        ("ViewerSurface", Brush(0xFFFFFF), Brush(0x192A2B)),
        ("ViewerText", Brush(0x251F3D), Brush(0xEDF8F5)),
        ("ViewerButton", Brush(0xF0EAFF), Brush(0x304647)),
        ("ViewerHover", Brush(0x5623AD), Brush(0x15786F)),
        ("ViewerActive", Brush(0x6B39CC), Brush(0x08786C)),
        ("ViewerZoom", Brush(0x6B39CC), Brush(0x70DECD)),
        ("ViewerHint", Brush(0x645E78), Brush(0xADC3C1)),
        ("ViewerCanvas", Brush(0xF3F3F3), Brush(0x10191B)),
        ("ViewerCheck1", Brush(0xFAFAFA), Brush(0x415051)),
        ("ViewerCheck2", Brush(0xDFDFDF), Brush(0x536364))
    };

    internal static void Apply(Window window, bool dark)
    {
        window.UseLayoutRounding = true;
        foreach (var color in Colors)
            window.Resources[color.Key] = dark ? color.Dark : color.Light;
        if (window is MainWindow)
            window.Resources["QueueCheck"] = dark
                ? window.FindResource(typeof(System.Windows.Controls.CheckBox))
                : window.FindResource("LightQueueCheck");
    }

    static SolidColorBrush Brush(uint rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb(
            (byte)(rgb >> 16), (byte)((rgb >> 8) & 255), (byte)(rgb & 255)));
        brush.Freeze();
        return brush;
    }
}

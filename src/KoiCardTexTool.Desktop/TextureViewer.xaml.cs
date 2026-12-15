using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KoiCardTexTool.Desktop;

internal partial class TextureViewer : Window
{
    readonly string path;
    readonly long id;
    readonly CancellationTokenSource lifetime = new();
    TextureViewerModel model;
    Point offset, last;
    double scale = 1;
    bool fitting = true;

    internal TextureViewer(string path, long id, bool dark = false)
    {
        this.path = path;
        this.id = id;
        InitializeComponent();
        DesktopTheme.Apply(this, dark);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Title = $"{Texts.Get("SourceTextures")} · TexID {id}";
        Info.Text = $"TexID {id}";
    }

    async void LoadTexture(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadTexture;
        var token = lifetime.Token;
        try
        {
            var result = await TextureViewerModel.LoadAsync(path, id, token);
            if (token.IsCancellationRequested) return;
            model = result;
            Picture.Source = result.Original;
            Info.Text += $"    {result.Original.PixelWidth} × {result.Original.PixelHeight}";
            Status.Visibility = Visibility.Collapsed;
            Actions.IsEnabled = true;
            CenterImage();
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                Status.Text = $"预览失败  ·  {error.Message}";
        }
    }

    void CloseViewer(object sender, EventArgs e)
    {
        lifetime.Cancel();
        lifetime.Dispose();
        Picture.Source = null;
        model = null;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }

    void Channel(object sender, RoutedEventArgs e)
    {
        bool alpha = sender == AlphaButton;
        Picture.Source = alpha ? model.Alpha : model.Original;
        AlphaButton.Tag = alpha ? "active" : null;
        ColorButton.Tag = alpha ? null : "active";
    }

    double FitScale => Math.Min(Surface.ActualWidth / model.Original.PixelWidth,
                                Surface.ActualHeight / model.Original.PixelHeight);
    double PixelScale => 1 / VisualTreeHelper.GetDpi(Surface).DpiScaleX;

    void Fit(object sender, RoutedEventArgs e) { fitting = true; CenterImage(); }
    void Actual(object sender, RoutedEventArgs e) { fitting = false; CenterImage(); }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (model == null) return;
        if (fitting) CenterImage();
        else
        {
            double ratio = oldDpi.DpiScaleX / newDpi.DpiScaleX;
            var center = new Point(Surface.ActualWidth / 2, Surface.ActualHeight / 2);
            offset = center + (offset - center) * ratio;
            scale *= ratio;
            PositionImage();
        }
    }

    void ResizeView(object sender, SizeChangedEventArgs e)
    {
        if (model == null) return;
        if (fitting) CenterImage();
        else PositionImage();
    }

    void CenterImage()
    {
        scale = fitting ? FitScale : PixelScale;
        offset = new Point((Surface.ActualWidth - model.Original.PixelWidth * scale) / 2,
                           (Surface.ActualHeight - model.Original.PixelHeight * scale) / 2);
        PositionImage();
    }

    void PositionImage()
    {
        Sheet.Width = model.Original.PixelWidth * scale;
        Sheet.Height = model.Original.PixelHeight * scale;
        offset.X = Math.Clamp(offset.X, Math.Min(0, Surface.ActualWidth - Sheet.Width),
                                        Math.Max(0, Surface.ActualWidth - Sheet.Width));
        offset.Y = Math.Clamp(offset.Y, Math.Min(0, Surface.ActualHeight - Sheet.Height),
                                        Math.Max(0, Surface.ActualHeight - Sheet.Height));
        Canvas.SetLeft(Sheet, offset.X);
        Canvas.SetTop(Sheet, offset.Y);
        RenderOptions.SetBitmapScalingMode(Picture, scale >= PixelScale
            ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.Linear);
        Zoom.Text = $"{scale / PixelScale * 100:0.##}%";
    }

    void Wheel(object sender, MouseWheelEventArgs e)
    {
        if (model == null || scale <= 0) return;
        fitting = false;
        var anchor = e.GetPosition(Surface);
        double next = Math.Clamp(scale * Math.Pow(1.2, e.Delta / 120.0),
            Math.Min(FitScale, PixelScale * .01), Math.Max(FitScale, PixelScale * 64));
        offset = anchor + (offset - anchor) * (next / scale);
        scale = next;
        PositionImage();
    }

    void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        if (model == null) return;
        last = e.GetPosition(Surface);
        Surface.CaptureMouse();
    }

    void Pan(object sender, MouseEventArgs e)
    {
        if (!Surface.IsMouseCaptured || model == null) return;
        var current = e.GetPosition(Surface);
        offset += current - last;
        last = current;
        PositionImage();
    }

    void EndDrag(object sender, MouseButtonEventArgs e) => Surface.ReleaseMouseCapture();
}

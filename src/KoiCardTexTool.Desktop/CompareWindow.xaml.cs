using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace KoiCardTexTool.Desktop;

public partial class CompareWindow : Window
{
    readonly CompareViewModel model = new();
    double ratio = .5, scale = 1;
    bool fit = true;

    public CompareWindow(string original, string compressed, long? id = null)
    {
        InitializeComponent();
        DesktopTheme.Apply(this, false);
        DataContext = model;
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.Selected)) fit = true;
            if (e.PropertyName == nameof(model.Right)) ResizePreview();
        };
        Closed += (_, _) => model.Close();
        Loaded += async (_, _) => await model.LoadAsync(original, compressed, id);
    }

    void ResizePreview()
    {
        Original.Visibility = Overlay.Visibility = model.Left == null ? Visibility.Collapsed : Visibility.Visible;
        var image = model.Left ?? model.Right;
        if (image == null)
        {
            Sheet.Width = Sheet.Height = 0;
            ScaleLabel.Text = "";
            return;
        }
        if (fit) scale = Math.Min(Math.Max(1, Scroller.ActualWidth - 20) / image.PixelWidth,
                                  Math.Max(1, Scroller.ActualHeight - 20) / image.PixelHeight);
        Sheet.Width = image.PixelWidth * scale;
        Sheet.Height = image.PixelHeight * scale;
        ScaleLabel.Text = scale.ToString("0.#%");
        Sheet.UpdateLayout();
        Split();
    }

    void Split()
    {
        if (Overlay.Visibility != Visibility.Visible || !IsLoaded) return;
        double x = Scroller.ViewportWidth * ratio;
        Divider.Margin = new Thickness(x - 14, 0, 0, 0);
        double local = Scroller.TranslatePoint(new Point(x, 0), Sheet).X;
        MaskArea.Rect = new Rect(0, 0, Math.Clamp(local, 0, Sheet.Width), Sheet.Height);
    }

    void Drag(object sender, DragDeltaEventArgs e)
    {
        ratio = Math.Clamp(Mouse.GetPosition(Scroller).X / Math.Max(1, Scroller.ViewportWidth), .01, .99);
        Split();
    }

    void Zoom(double next)
    {
        if (model.Right == null) return;
        var center = new Point(Scroller.ViewportWidth / 2, Scroller.ViewportHeight / 2);
        var pos = Scroller.TranslatePoint(center, Sheet);
        double old = scale;
        fit = false;
        scale = Math.Clamp(next, .001, 64);
        ResizePreview();
        Scroller.ScrollToHorizontalOffset(pos.X * scale / old - Scroller.ViewportWidth / 2);
        Scroller.ScrollToVerticalOffset(pos.Y * scale / old - Scroller.ViewportHeight / 2);
    }

    void Wheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        Zoom(scale * (e.Delta > 0 ? 1.25 : .8));
    }
    void Smaller(object sender, RoutedEventArgs e) => Zoom(scale * .8);
    void Larger(object sender, RoutedEventArgs e) => Zoom(scale * 1.25);
    void Actual(object sender, RoutedEventArgs e) => Zoom(1);
    void Fit(object sender, RoutedEventArgs e) { fit = true; ResizePreview(); }
    void ViewportChanged(object sender, SizeChangedEventArgs e) => ResizePreview();
    void Scrolled(object sender, ScrollChangedEventArgs e) => Split();
}

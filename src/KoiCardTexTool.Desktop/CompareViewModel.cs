using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KoiCardTexTool.Desktop;

internal sealed class CompareViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;
    void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    CardDocument before, after;
    int selected = -1, mode, revision;
    bool working, closed;
    public long[] Ids { get; private set; } = Array.Empty<long>();
    public string Summary { get; private set; }
    public string Status { get; private set; } = "正在读取两张卡片…";
    public BitmapSource Left { get; private set; }
    public BitmapSource Right { get; private set; }
    public int Selected
    {
        get => selected;
        set { if (selected != value) { selected = value; Notify(nameof(Selected)); Refresh(); } }
    }
    public int Mode
    {
        get => mode;
        set { if (mode != value) { mode = value; Notify(nameof(Mode)); Refresh(); } }
    }

    static CardDocument Read(string path, string side)
    {
        try { return CardDocument.Open(File.ReadAllBytes(path)); }
        catch (Exception ex) { throw new InvalidDataException($"{side}卡片读取失败 · {ex.Message}", ex); }
    }

    public async Task LoadAsync(string original, string compressed, long? id = null)
    {
        try
        {
            var data = await Task.Run(() =>
            {
                var a = Read(original, "压缩前");
                var b = Read(compressed, "压缩后");
                var x = a.DictionaryMap?.Keys.Cast<long>().ToArray() ?? Array.Empty<long>();
                var y = b.DictionaryMap?.Keys.Cast<long>().ToArray() ?? Array.Empty<long>();
                var common = x.Intersect(y).OrderBy(id => id).ToArray();
                return (a, b, common, missing: x.Length + y.Length - 2 * common.Length);
            });
            if (closed) return;
            (before, after, Ids) = (data.a, data.b, data.common);
            Summary = $"配对 {Ids.Length} 张 · 未配对 {data.missing} 张";
            Notify(nameof(Summary));
            Notify(nameof(Ids));
            if (Ids.Length > 0)
            {
                Selected = id.HasValue ? Math.Max(0, Array.IndexOf(Ids, id.Value)) : 0;
                return;
            }
            Status = "两张卡片没有相同 TexID 的贴图";
        }
        catch (Exception ex) { Status = ex.Message; }
        Notify(nameof(Status));
    }

    public void Close() { closed = true; revision++; Left = Right = null; before = after = null; }

    // Coalesce fast selection changes and keep only one decoder running.
    async void Refresh()
    {
        revision++;
        if (working || closed) return;
        working = true;
        try
        {
            while (!closed && selected >= 0 && selected < Ids.Length)
            {
                int current = revision, view = mode;
                long id = Ids[selected];
                var a = before;
                var b = after;
                Left = Right = null;
                Status = "正在生成预览…";
                Publish();
                try
                {
                    var pair = await Task.Run(() => Render(a.Texture(id), b.Texture(id), view));
                    if (current != revision) continue;
                    (Left, Right, Status) = pair;
                }
                catch (Exception ex)
                {
                    if (current != revision) continue;
                    Status = $"TexID {id} 无法预览 · {ex.Message}";
                }
                Publish();
                break;
            }
        }
        finally { working = false; }
    }

    void Publish()
    {
        Notify(nameof(Left));
        Notify(nameof(Right));
        Notify(nameof(Status));
    }

    static BitmapSource Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, false);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
        var image = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        image.Freeze();
        return image;
    }

    static BitmapSource Gray(BitmapSource a, BitmapSource b = null)
    {
        int w = a.PixelWidth, h = a.PixelHeight;
        var pixels = new byte[checked(w * h)];
        var row = new byte[checked(w * 4)];
        var other = new byte[row.Length];
        for (int y = 0; y < h; y++)
        {
            var rect = new System.Windows.Int32Rect(0, y, w, 1);
            a.CopyPixels(rect, row, row.Length, 0);
            b?.CopyPixels(rect, other, row.Length, 0);
            for (int x = 0; x < w; x++)
            {
                int i = x * 4, value = row[i + 3];
                if (b != null)
                {
                    value = 0;
                    for (int c = i; c < i + 4; c++)
                        value = Math.Max(value, Math.Abs(row[c] - other[c]));
                    value = Math.Min(255, value * 4);
                }
                pixels[y * w + x] = (byte)value;
            }
        }
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, pixels, w);
        result.Freeze();
        return result;
    }

    static (BitmapSource, BitmapSource, string) Render(byte[] first, byte[] second, int view)
    {
        var a = Decode(first);
        var b = Decode(second);
        string Info(BitmapSource image, byte[] data) =>
            $"{image.PixelWidth} × {image.PixelHeight}  ·  {data.Length / 1024d:N1} KiB";
        string status = $"压缩前   {Info(a, first)}      →      压缩后   {Info(b, second)}";
        if (view == 1) return (Gray(a), Gray(b), status + "     白色为不透明");
        if (view == 2)
        {
            BitmapSource aligned = b;
            if (a.PixelWidth != b.PixelWidth || a.PixelHeight != b.PixelHeight)
            {
                aligned = new TransformedBitmap(b, new ScaleTransform(
                    (double)a.PixelWidth / b.PixelWidth, (double)a.PixelHeight / b.PixelHeight));
                status += "     已对齐原尺寸";
            }
            return (null, Gray(a, aligned), status + "     RGBA 最大差值 ×4");
        }
        return (a, b, status);
    }
}

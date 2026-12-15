using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KoiCardTexTool.Desktop;

internal sealed record TextureViewerModel(BitmapSource Original, BitmapSource Alpha)
{
    internal static Task<TextureViewerModel> LoadAsync(string path, long id, CancellationToken token) =>
        Task.Run(async () =>
        {
            var bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var map = CardDocument.Open(bytes).DictionaryMap;
            int index = map?.Keys.IndexOf(id) ?? -1;
            if (index < 0 || map.Vals[index] is not BinRef item)
                throw new InvalidDataException($"原卡中找不到 TexID {id}。");
            token.ThrowIfCancellationRequested();
            return Decode(item, token);
        }, token);

    static byte[] Allocate(int width, int height)
    {
        if (width <= 0 || height <= 0 || Math.Max(width, height) > 16384 ||
            (long)width * height > 64L * 1024 * 1024)
            throw new InvalidDataException("贴图尺寸超出预览范围。");
        return new byte[width * height * 4];
    }

    static TextureViewerModel Decode(BinRef item, CancellationToken token)
    {
        int w, h;
        byte[] pixels;
        var format = TexTool.Sniff(item);
        if (format == TexTool.TexFmt.Hdr)
        {
            var raw = item.B.AsSpan(item.Off, item.Len).ToArray();
            if (!Hdr.PeekSize(raw, out w, out h)) throw new InvalidDataException("HDR 头无效。");
            pixels = Allocate(w, h);
            var image = Hdr.Decode(raw);
            // Same tone mapping as TexTool.HdrToBitmap, without an intermediate GDI bitmap.
            for (int i = 0; i < w * h; i++)
            {
                if (i % w == 0) token.ThrowIfCancellationRequested();
                for (int c = 0; c < 3; c++)
                {
                    float v = Math.Max(0f, image.Rgb[i * 3 + c]);
                    pixels[i * 4 + 2 - c] = (byte)(Math.Pow(v / (1f + v), 1 / 2.2) * 255 + .5);
                }
                pixels[i * 4 + 3] = 255;
            }
        }
        else
        {
            if (format is not (TexTool.TexFmt.Png or TexTool.TexFmt.Jpeg))
                throw new InvalidDataException("仅支持预览 PNG、JPEG 和 HDR。");
            using var stream = new MemoryStream(item.B, item.Off, item.Len, false);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None).Frames[0];
            w = frame.PixelWidth;
            h = frame.PixelHeight;
            pixels = Allocate(w, h);
            token.ThrowIfCancellationRequested();
            new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, w * 4, 0);
        }
        token.ThrowIfCancellationRequested();
        var alpha = new byte[w * h];
        for (int i = 0; i < alpha.Length; i++) alpha[i] = pixels[4 * i + 3];
        var original = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        original.Freeze();
        token.ThrowIfCancellationRequested();
        var mask = BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, alpha, w);
        mask.Freeze();
        token.ThrowIfCancellationRequested();
        return new(original, mask);
    }
}

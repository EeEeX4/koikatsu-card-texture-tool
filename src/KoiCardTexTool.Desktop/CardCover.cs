#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace KoiCardTexTool.Desktop;

internal sealed record CardCover(CardKind Kind, int Length, string Problem = "")
{
    private static readonly SemaphoreSlim Workers = new(2);
    internal static CardCover Inspect(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > Array.MaxLength) return new(CardKind.TooBig, 0, "这张卡超过了工具可读取的大小。");
        var data = new CardBuffer(file);
        int end = Card.PngEnd(data);
        if (end < 0) return new(CardKind.Unknown, 0, "图片不完整或格式有误，请重新获取原始 PNG 卡片。");
        if (data.Length == end) return new(CardKind.Plain, end, "图片中没有卡片数据。请使用原始 PNG 卡片，避免聊天软件转码。");
        if (data.Length - end > 5)
        {
            int count = data[end + 4];
            if (count <= data.Length - end - 5)
            {
                string tag = Encoding.UTF8.GetString(data.Slice(end + 5, count));
                if (tag.Contains("KoiKatu", StringComparison.OrdinalIgnoreCase))
                {
                    if (tag.Contains("Chara", StringComparison.OrdinalIgnoreCase)) return new(CardKind.Character, end);
                    if (tag.Contains("Clothes", StringComparison.OrdinalIgnoreCase)) return new(CardKind.Outfit, end);
                }
            }
        }
        // Let the full parser decide for unknown variants with appended data.
        return new(CardKind.Unverified, end);
    }

    internal async Task<BitmapSource?> DecodeAsync(string path, int maxSide = 112)
    {
        if (Length is < 33 or > 16 * 1024 * 1024) return null;
        await Workers.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                using var file = File.OpenRead(path);
                var bytes = new byte[Length];
                file.ReadExactly(bytes);
                int w = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16));
                int h = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20));
                if (w <= 0 || h <= 0 || (long)w * h > 16777216) return null;
                using var stream = new MemoryStream(bytes, false);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.StreamSource = stream;
                if (w > h) image.DecodePixelWidth = Math.Min(w, maxSide);
                else image.DecodePixelHeight = Math.Min(h, maxSide);
                image.EndInit();
                image.Freeze();
                return image;
            });
        }
        catch (Exception) { return null; } // A broken cover must not block processing of the card.
        finally { Workers.Release(); }
    }
}

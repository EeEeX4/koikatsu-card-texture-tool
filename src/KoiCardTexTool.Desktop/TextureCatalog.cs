using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KoiCardTexTool.Desktop;

internal sealed record TextureEntry(long Id, string Kind, string Format, string Dimensions,
    int Bytes, string[] Parts, string Properties, BitmapSource Thumbnail,
    string[] Groups, string[] Signatures, bool IsCharacter, string ContentHash, int[] SlotKeys, string ClassKey, string[] ImportSignatures);

internal static class TextureCatalog
{
    internal static void Export(string path, long id, string destination, CancellationToken token)
    {
        string target = Path.GetFullPath(destination);
        if (Path.Exists(target)) throw new IOException("目标文件已存在，请换一个文件名。");
        byte[] data = Read(path, token);
        var map = CardDocument.Open(data).DictionaryMap;
        int index = map?.Keys.IndexOf(id) ?? -1;
        if (index < 0 || map.Vals[index] is not BinRef item)
            throw new InvalidDataException($"原卡中找不到 TexID {id}。");
        token.ThrowIfCancellationRequested();
        string staged = Path.Combine(Path.GetDirectoryName(target), $".kk-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                output.Write(data, item.Off, item.Len);
            token.ThrowIfCancellationRequested();
            File.Move(staged, target, overwrite: false);
        }
        finally { File.Delete(staged); }
    }

    static byte[] Read(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[] bytes;
        using (var file = File.OpenRead(path))
        {
            if (file.Length > Array.MaxLength)
                throw new InvalidDataException("卡片过大，无法读入内存。");
            bytes = new byte[(int)file.Length];
            for (int offset = 0; offset < bytes.Length;)
            {
                token.ThrowIfCancellationRequested();
                int count = Math.Min(1024 * 1024, bytes.Length - offset);
                file.ReadExactly(bytes, offset, count);
                offset += count;
            }
        }

        token.ThrowIfCancellationRequested();
        return bytes;
    }

    internal static IReadOnlyList<TextureEntry> Load(string path, CancellationToken token)
    {
        var bytes = Read(path, token);
        var map = CardDocument.Open(bytes).DictionaryMap;
        if (map == null || map.Keys.Count == 0) return Array.Empty<TextureEntry>();
        token.ThrowIfCancellationRequested();
        bool character = Chara.IsCharaCard(bytes);
        var bindings = (character
            ? Chara.Bindings(bytes).Select(b => (b.TexId, Key: b.Key, b.Material, b.Property))
            : Card.SlotBindings(bytes).Select(b => (b.TexId, Key: b.SlotKey, b.Material, b.Property)))
            .ToLookup(b => b.TexId);
        token.ThrowIfCancellationRequested();
        var properties = Card.TextureProperties(bytes);
        var entries = new List<TextureEntry>(map.Keys.Count);
        long remaining = 64L * 1024 * 1024;
        for (int i = 0; i < map.Keys.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            long id = (long)map.Keys[i];
            var item = (BinRef)map.Vals[i];
            var format = TexTool.Sniff(item);
            var owners = bindings[id];
            var keys = owners.Select(b => b.Key).Distinct().Order().ToArray();
            var parts = keys.Length > 0
                ? keys.Select(TexTool.KName).Distinct().ToArray()
                : new[] { "未引用" };
            var groups = character
                ? keys.Select(Chara.KeyGroup).Distinct().Select(Chara.GroupName).ToArray()
                : Array.Empty<string>();
            // Packed keys include the outfit. Length-prefix material names to avoid delimiter collisions.
            var signatures = owners.Select(b =>
            {
                string material = TexTool.NormMaterial(b.Material);
                return FormattableString.Invariant($"{b.Key}|{material.Length}:{material}|{b.Property}");
            }).Distinct().Order(StringComparer.Ordinal).ToArray();
            if (!properties.TryGetValue(id, out var props)) props = new List<string>();
            var importSignatures = owners.SelectMany(b =>
            {
                if (!character) return new[] { TexTool.BindingSig(b.Key, b.Material, b.Property) };
                string full = $"{Chara.KeyName(b.Key)}|{TexTool.NormMaterial(b.Material)}|{b.Property}";
                return Card.SlotObjType(Chara.KeySlot(b.Key)) >= 3
                    ? new[] { full, TexTool.BindingSig(Chara.KeySlot(b.Key), b.Material, b.Property) }
                    : new[] { full };
            }).Distinct().ToArray();
            var thumbnail = Preview(item, format, remaining, token, out string dimensions);
            if (thumbnail != null) remaining -= thumbnail.PixelWidth * thumbnail.PixelHeight * 4;
            entries.Add(new TextureEntry(id, Classes.Short(Classes.Classify(props)),
                TexTool.FmtName(format), dimensions, item.Len, parts, Card.PropsToString(props), thumbnail,
                groups, signatures, character, Convert.ToHexString(SHA256.HashData(item.B.AsSpan(item.Off, item.Len))),
                keys, Classes.Classify(props), importSignatures));
        }
        token.ThrowIfCancellationRequested();
        return entries;
    }

    static BitmapSource Preview(BinRef item, TexTool.TexFmt format, long remaining,
        CancellationToken token, out string dimensions)
    {
        dimensions = "—";
        try
        {
            if (format == TexTool.TexFmt.Hdr)
            {
                var header = item.B.AsSpan(item.Off, Math.Min(item.Len, 8192)).ToArray();
                if (Hdr.PeekSize(header, out int w, out int h)) dimensions = $"{w} × {h}";
                return null;
            }
            if (format is not (TexTool.TexFmt.Png or TexTool.TexFmt.Jpeg)) return null;
            using var stream = new MemoryStream(item.B, item.Off, item.Len, false);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None).Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            dimensions = $"{width} × {height}";
            if (width <= 0 || height <= 0 || Math.Max(width, height) > 16384 ||
                (long)width * height > 64L * 1024 * 1024 || remaining < 128 * 128 * 4) return null;

            token.ThrowIfCancellationRequested();
            BitmapSource source = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            double scale = 128d / Math.Max(width, height);
            if (scale < 1)
                source = new TransformedBitmap(source, new ScaleTransform(scale, scale));

            // Detach the result from the WIC decoder and its card-backed stream.
            int stride = source.PixelWidth * 4;
            var pixels = new byte[stride * source.PixelHeight];
            source.CopyPixels(pixels, stride, 0);
            token.ThrowIfCancellationRequested();
            var result = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96,
                PixelFormats.Pbgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }
        catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
        {
            return null;
        }
    }
}

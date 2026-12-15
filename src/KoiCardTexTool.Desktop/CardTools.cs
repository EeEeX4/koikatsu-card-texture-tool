using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace KoiCardTexTool.Desktop;

// All mutations publish a verified new file. The queue continues to reference the original.
internal static class CardTools
{
    internal static CardDiagnostics.Result Inspect(CardItem card, string destination, CancellationToken token)
    {
        card.CheckSource();
        var result = CardDiagnostics.Inspect(card.Path, destination, _ => { }, () => token.IsCancellationRequested);
        if (result.Code == 5) throw new OperationCanceledException(token);
        if (result.FileErrorCode is int code) throw new IOException(result.Error, code);
        if (result.Code is not (0 or 3)) throw new InvalidDataException(result.Error ?? "检查未通过，请核对原始卡片。");
        return result;
    }

    internal static void RemoveFromCopy(CardItem card, long[] ids, string destination, CancellationToken token)
    {
        card.CheckSource();
        if (Path.Exists(destination) || !Path.GetExtension(destination).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请另选一个不存在的 PNG 文件，原卡和已有文件均不能覆盖。");
        token.ThrowIfCancellationRequested();
        var bytes = File.ReadAllBytes(card.Path);
        token.ThrowIfCancellationRequested();
        var selected = ids.Distinct().Select(id => id.ToString()).ToArray();
        var result = TexTool.RemoveTextures(bytes, selected);
        if (!result.Ok) throw new InvalidDataException(result.Error);
        if (result.Removed != selected.Length || result.Missing.Count > 0)
            throw new InvalidDataException("部分贴图已不存在，请重新载入卡片。");
        token.ThrowIfCancellationRequested();
        var staged = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination)), $".kk-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(result.Bytes);
            EngineService.Check(staged, token);
            token.ThrowIfCancellationRequested();
            File.Move(staged, destination, overwrite: false);
        }
        finally { File.Delete(staged); }
    }

    internal static string Extract(CardItem card, long[] ids, string parent, CancellationToken token)
    {
        if (ids.Length == 0) throw new InvalidOperationException("请选中要导出的贴图。");
        card.CheckSource();
        token.ThrowIfCancellationRequested();
        var map = CardDocument.Open(File.ReadAllBytes(card.Path)).DictionaryMap;
        if (map == null) throw new InvalidDataException("没有可导出的贴图。");
        var textures = map.Keys.Select((key, i) => (Id: (long)key, Bin: (BinRef)map.Vals[i]))
            .ToDictionary(pair => pair.Id, pair => pair.Bin);
        var folder = Path.Combine(parent, Path.GetFileNameWithoutExtension(card.Name) + "_textures");
        var staging = Path.Combine(parent, $".kk-{Guid.NewGuid():N}");
        var written = new List<string>();
        Directory.CreateDirectory(staging);
        try
        {
            foreach (long id in ids.Distinct())
            {
                token.ThrowIfCancellationRequested();
                if (!textures.TryGetValue(id, out var item)) throw new InvalidDataException($"找不到 TexID {id}。");
                string extension = TexTool.FmtName(TexTool.Sniff(item)) switch
                {
                    "JPEG" => "jpg", "PNG" => "png", "HDR" => "hdr", "EXR" => "exr", _ => "bin"
                };
                var name = Path.Combine(staging, $"TexID_{id}.{extension}");
                using var file = new FileStream(name, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                written.Add(name);
                file.Write(item.B, item.Off, item.Len);
            }
            for (int n = 1; ; n++)
            {
                token.ThrowIfCancellationRequested();
                string destination = n == 1 ? folder : $"{folder}_{n}";
                if (Path.Exists(destination)) continue;
                try { Directory.Move(staging, destination); }
                catch (IOException) when (Path.Exists(destination)) { continue; }
                return destination;
            }
        }
        catch
        {
            foreach (var file in written) File.Delete(file);
            Directory.Delete(staging, recursive: false);
            throw;
        }
    }
}

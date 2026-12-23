using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using KoiCardTexTool;

namespace KKCardWorker;

// A marker represents a texture emitted by a successfully validated worker job.
// Hashes are independent of card path and TexID so copied textures also remain protected.
internal sealed class TextureFingerprintCache
{
    readonly string directory;

    internal TextureFingerprintCache()
    {
        string configured = Environment.GetEnvironmentVariable("KKCARD_WORKER_CACHE");
        directory = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KKCardWorker", "texture-sha256-v1")
            : Path.IsPathFullyQualified(configured) ? configured
                : throw new InvalidDataException("贴图缓存目录必须是绝对路径");
        Directory.CreateDirectory(directory);
    }

    static string Hash(BinRef texture) => Convert.ToHexString(
        SHA256.HashData(texture.B.AsSpan(texture.Off, texture.Len)));

    string Marker(string hash) => Path.Combine(directory, hash + ".sha256");

    internal Dictionary<long, string> ReadHashes(CardDocument document)
    {
        var hashes = new Dictionary<long, string>();
        if (document.DictionaryMap == null) return hashes;
        var map = document.DictionaryMap;
        for (int i = 0; i < map.Keys.Count; i++)
            hashes.Add((long)map.Keys[i], Hash((BinRef)map.Vals[i]));
        return hashes;
    }

    internal Dictionary<long, TextureOverride> FindProtected(Dictionary<long, string> hashes)
    {
        var rules = new Dictionary<long, TextureOverride>();
        foreach (var pair in hashes)
            if (File.Exists(Marker(pair.Value))) rules.Add(pair.Key, new TextureOverride("keep", 0));
        return rules;
    }

    internal void RememberChanged(Dictionary<long, string> before, CardDocument after)
    {
        foreach (var pair in ReadHashes(after))
        {
            if (before.TryGetValue(pair.Key, out var previous) && previous == pair.Value) continue;
            string marker = Marker(pair.Value);
            try { using var file = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
            catch (IOException) when (File.Exists(marker)) { }
        }
    }
}

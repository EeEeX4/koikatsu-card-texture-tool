using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using KoiCardTexTool;
using KoiCardTexTool.Desktop;

if (args.Length > 2)
{
    Console.Error.WriteLine("Usage: KoiCardTexTool.Desktop.Tests [coordinate.png] [character.png]");
    return 2;
}

const int edge = 0, quality = 90;
var root = Directory.CreateTempSubdirectory("KoiDesktopTests-");
var originalProtection = TexTool.ProtectOwn;
try
{
    var folder = root.CreateSubdirectory("inputs").FullName;
    var invalid = Path.Combine(root.FullName, "invalid.PNG");
    byte[] broken = [137, 80, 78, 71, 13, 10, 26, 10];
    File.WriteAllBytes(invalid, broken);
    File.WriteAllText(Path.Combine(folder, "ignore.txt"), "ignored");
    if (args.Length == 0)
    {
        var generated = Path.Combine(root.FullName, "fixture.bin");
        File.WriteAllBytes(generated, SampleCard.Create());
        args = [generated];
    }
    var sources = args.Select((arg, i) =>
    {
        var copy = Path.Combine(folder, $"card{i}.png");
        using var source = File.OpenRead(arg);
        using var target = File.Create(copy);
        source.CopyTo(target);
        return copy;
    }).ToArray();
    var expected = sources.Append(invalid).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    Assert(EngineService.Discover([root.FullName], false).SequenceEqual([invalid]), "flat discovery");
    Assert(EngineService.Discover([invalid, root.FullName, folder, sources[0]], true).SequenceEqual(expected),
        "recursive discovery, sorting and duplicate removal");

    var output = Path.Combine(root.FullName, "out");
    var cancelled = new CancellationToken(true);
    Expect<OperationCanceledException>(() => EngineService.Preview(sources[0], edge, quality, true, cancelled));
    Expect<OperationCanceledException>(() => EngineService.Compress(sources[0], output, 1, edge, quality, true, cancelled));
    Assert(!Directory.Exists(output), "cancelled operation created output");
    Expect<InvalidDataException>(() => EngineService.Check(invalid));
    Expect<IOException>(() => EngineService.Check(Path.Combine(folder, "missing.png")));
    Expect<InvalidDataException>(() => EngineService.Preview(invalid, edge, quality, !originalProtection, default));
    Expect<InvalidDataException>(() => EngineService.Compress(invalid, output, 1, edge, quality, !originalProtection, default));
    Expect<ArgumentOutOfRangeException>(() => EngineService.Compress(sources[0], output, 4, edge, quality, true, default));
    Expect<ArgumentOutOfRangeException>(() => EngineService.Compress(sources[0], output, 0, 0, quality, true, default));
    Expect<ArgumentOutOfRangeException>(() => EngineService.Preview(sources[0], -1, quality, true, default));
    Assert(File.ReadAllBytes(invalid).SequenceEqual(broken), "invalid input changed");
    Assert(TexTool.ProtectOwn == originalProtection, "settings leaked after failure");
    Directory.CreateDirectory(output);
    Assert(!Directory.EnumerateFileSystemEntries(output).Any(), "failed operation left files");

    var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var path in sources)
    {
        const bool own = false;
        var before = Digest(path);
        var timestamp = File.GetLastWriteTimeUtc(path);
        var occupied = Path.Combine(output, Path.GetFileNameWithoutExtension(path) + "_compressed.png");
        File.WriteAllBytes(occupied, broken);
        hashes.Add(occupied, Digest(occupied));
        Console.WriteLine($"{Path.GetFileName(path)}  {EngineService.Check(path)}");
        var entries = TextureCatalog.Load(path, default);
        Assert(entries.Count > 0 && entries.Any(t => t.Thumbnail != null), "empty source catalog");
        Console.WriteLine($"Catalog: {entries.Count} entries, {entries.Count(t => t.Thumbnail != null)} thumbnails, " +
            $"{entries.Count(t => t.Parts.Length > 1)} shared");
        var preview = EngineService.Preview(path, edge, quality, own, default);
        Assert(preview.Length == 3 && preview.All(n => n > 0), "invalid preview");
        Assert(Directory.GetFiles(output).Length == hashes.Count, "preview or check wrote output");
        for (int mode = 1; mode <= 3; mode++)
        {
            var result = EngineService.Compress(path, output, mode, edge, quality, own, default);
            Assert(Path.GetDirectoryName(result.Output) == output && hashes.TryAdd(result.Output, Digest(result.Output)),
                "unexpected output path or collision");
            Assert(result.Bytes == preview[mode - 1] && result.Bytes == new FileInfo(result.Output).Length,
                $"mode {mode} expected {preview[mode - 1]}, reported {result.Bytes}");
            Assert(!string.IsNullOrWhiteSpace(EngineService.Check(result.Output)), "empty verification");
            Assert(result.Rows.Count > 0 && result.Rows.All(row =>
                row.Saved == row.InputBytes - row.OutputBytes && !string.IsNullOrWhiteSpace(row.Decision)
                && (row.Mae is not double mae || (double.IsFinite(mae) && mae >= 0))), "invalid texture details");
            Assert(TexTool.ProtectOwn == originalProtection, "settings leaked after compression");
            Console.WriteLine($"mode {mode}  {result.Bytes} bytes  {result.Rows.Count} textures");
        }
        Assert(before == Digest(path) && timestamp == File.GetLastWriteTimeUtc(path), "source modified");
    }
    Assert(hashes.All(pair => pair.Value == Digest(pair.Key)), "existing file overwritten");
    Assert(Directory.GetFiles(output).Length == hashes.Count, "unexpected temporary files");
    Assert(EngineService.Discover([root.FullName], true).Count == expected.Length + hashes.Count, "extra PNGs");
    // Real fixtures also exercise the edit path when two raster textures are available.
    var editable = TextureCatalog.Load(sources[0], default)
        .Where(t => t.Format is "PNG" or "JPEG").OrderByDescending(t => t.Bytes).Take(2).ToArray();
    if (editable.Length == 2)
    {
        var choices = new Dictionary<long, TextureOverride>
        {
            [editable[0].Id] = new("keep", 0),
            [editable[1].Id] = new("png", 256)
        };
        var estimate = EngineService.Preview(sources[0], 0, quality, false, default, choices);
        var edited = EngineService.Compress(sources[0], output, 2, 0, quality, false, default, choices);
        Assert(estimate[1] == edited.Bytes, "edited card preview differs from balanced output");
        var original = CardDocument.Open(File.ReadAllBytes(sources[0]));
        var changed = CardDocument.Open(File.ReadAllBytes(edited.Output));
        Assert(original.Texture(editable[0].Id).SequenceEqual(changed.Texture(editable[0].Id)),
            "real texture changed despite keep");
        using var encodedTexture = new MemoryStream(changed.Texture(editable[1].Id));
        using var bitmap = new System.Drawing.Bitmap(encodedTexture);
        Assert(bitmap.RawFormat.Guid == System.Drawing.Imaging.ImageFormat.Png.Guid &&
            Math.Max(bitmap.Width, bitmap.Height) <= 256, "real PNG limit failed");
        Console.WriteLine($"Edited fixture passed: kept {editable[0].Id}, PNG {editable[1].Id} at {bitmap.Width}x{bitmap.Height}");
    }

    // A single slot owns this texture. Its protection must respect an explicit adaptive ceiling.
    var sample = Path.Combine(root.FullName, "exclusive.png");
    File.WriteAllBytes(sample, SampleCard.Create(768, 384));
    const int limit = 256;
    var automatic = EngineService.Compress(sample, output, 3, 0, quality, true, default);
    Assert(LongEdge(automatic) > limit, "automatic texture unexpectedly small");
    var capped = EngineService.Preview(sample, limit, quality, true, default);
    for (int mode = 1; mode <= 3; mode++)
    {
        var result = EngineService.Compress(sample, output, mode, limit, quality, true, default);
        Assert(LongEdge(result) is > 0 and <= limit, $"mode {mode} exceeded hard limit");
        Assert(capped[mode - 1] == new FileInfo(result.Output).Length, $"mode {mode} capped preview mismatch");
    }
    var fixedSize = EngineService.Compress(sample, output, 0, 512, quality, false, default);
    Assert(LongEdge(fixedSize) == 512, "fixed mode ignored edge");
    // Sparse alpha and HDR each have a separate original-byte fallback. Read the
    // actual payload to ensure that both paths respect the ceiling in the saved file.
    using var sparse = new System.Drawing.Bitmap(1024, 512);
    using var encoded = new MemoryStream();
    for (int x = 0; x < sparse.Width; x += 59)
        for (int y = 0; y < sparse.Height; y++) sparse.SetPixel(x, y, System.Drawing.Color.White);
    sparse.Save(encoded, System.Drawing.Imaging.ImageFormat.Png);
    var hdr = Hdr.Encode(1024, 512, new float[1024 * 512 * 3], []);
    foreach (var source in new[] { encoded.ToArray(), hdr })
    {
        var fixture = Path.Combine(root.FullName, "special.png");
        File.WriteAllBytes(fixture, SampleCard.Create(texture: source));
        var estimates = EngineService.Preview(fixture, limit, quality, false, default);
        for (int mode = 0; mode <= 3; mode++)
        {
            var result = EngineService.Compress(fixture, output, mode, limit, quality, false, default);
            if (mode != 0) Assert(result.Bytes == estimates[mode - 1], "special format preview mismatch");
            var texture = CardDocument.Open(File.ReadAllBytes(result.Output)).Texture(1L);
            if (source == hdr)
                Assert(Hdr.PeekSize(texture, out int w, out int h) && w == limit && h == limit / 2, "HDR ceiling");
            else
            {
                using var stream = new MemoryStream(texture);
                using var actual = new System.Drawing.Bitmap(stream);
                Assert(actual.Width == limit && actual.Height == limit / 2, "PNG ceiling");
            }
        }
    }
    Console.WriteLine("Checked embedded PNG and HDR dimensions in all four modes");
    CheckOverrides(root.CreateSubdirectory("overrides").FullName);
    CliIsolation.Run(root.CreateSubdirectory("cli").FullName, sample);
    UiSmoke.Run(sources[^1], root.FullName, sample);
    Console.WriteLine("PASS");
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}
finally
{
    root.Delete(recursive: true);
}

static int LongEdge(RunResult result) => result.Rows.Single().After.Split('x').Select(int.Parse).Max();

static string Digest(string path)
{
    using var file = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(file));
}

static void Assert(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static void Expect<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}

static void CheckOverrides(string folder)
{
    const int cap = 384;
    var input = Path.Combine(folder, "multi.png");
    var output = Path.Combine(folder, "results");
    var cover = CardDocument.Open(SampleCard.Create(96, 64)).Texture(1L);
    var textures = Enumerable.Range(0, 4).Select(SampleCard.Swatch).ToArray();
    var source = SampleCard.Pack(cover, textures);
    File.WriteAllBytes(input, source);
    Expect<OperationCanceledException>(() => TextureCatalog.Load(input, new CancellationToken(true)));
    var catalog = TextureCatalog.Load(input, default).OrderBy(row => row.Id).ToArray();
    Assert(catalog.Length == textures.Length, "missing catalog entries");
    for (int i = 0; i < catalog.Length; i++)
    {
        var row = catalog[i];
        Assert(row.Id == i + 1 && row.Bytes == textures[i].Length, "catalog ID or byte count");
        Assert(row.Parts.Length > 0 && !string.IsNullOrWhiteSpace(row.Properties),
            $"missing binding for texture {row.Id}");
        Assert(row.Thumbnail is { PixelWidth: > 0 and <= 128, PixelHeight: > 0 and <= 128, IsFrozen: true }, "missing thumbnail");
        Assert(row.Dimensions.Contains((640 + i * 16).ToString()) &&
            row.Dimensions.Contains((320 + i * 8).ToString()), "incorrect catalog dimensions");
    }
    Assert(catalog[0].Parts.Length == 2 && catalog.Select(t => t.Kind).Distinct().Count() == 3,
        "shared textures or different types lost");
    Assert(!catalog[0].Parts.Intersect(catalog[1].Parts).Any(), "distinct clothing slots merged");
    var rules = new Dictionary<long, TextureOverride>
    {
        [1] = new("keep", 128),
        [2] = new("png", 256),
        [3] = new("auto", 512),
        [4] = new("auto", 0)
    };
    var estimates = EngineService.Preview(input, cap, 90, false, default, rules);
    for (int mode = 0; mode <= 3; mode++)
    {
        var result = EngineService.Compress(input, output, mode, cap, 90, false, default, rules);
        var file = File.ReadAllBytes(result.Output);
        if (mode != 0) Assert(estimates[mode - 1] == file.Length, $"mode {mode} override preview mismatch");
        var document = CardDocument.Open(file);
        Assert(document.Texture(1L).SequenceEqual(textures[0]), $"mode {mode} changed kept bytes");
        for (int id = 2; id <= 4; id++)
        {
            using var stream = new MemoryStream(document.Texture(id));
            using var image = new System.Drawing.Bitmap(stream);
            if (id == 2) Assert(image.RawFormat.Guid == System.Drawing.Imaging.ImageFormat.Png.Guid,
                $"mode {mode} failed to convert JPEG to PNG");
            int expected = id == 2 ? 256 : cap;
            int actual = Math.Max(image.Width, image.Height);
            Assert(actual <= expected && (mode != 0 || actual == expected),
                $"mode {mode} texture {id} has unexpected edge {actual}");
        }
    }
    Assert(File.ReadAllBytes(input).SequenceEqual(source), "overrides changed the source");
    Console.WriteLine("Checked texture catalog and per-texture settings in all four modes");
}

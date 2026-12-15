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

const int edge = 1024, quality = 90;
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
    Assert(File.ReadAllBytes(invalid).SequenceEqual(broken), "invalid input changed");
    Assert(TexTool.ProtectOwn == originalProtection, "settings leaked after failure");
    Directory.CreateDirectory(output);
    Assert(!Directory.EnumerateFileSystemEntries(output).Any(), "failed operation left files");

    var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var path in sources)
    {
        var own = path == sources[0] ? !originalProtection : originalProtection;
        var before = Digest(path);
        var timestamp = File.GetLastWriteTimeUtc(path);
        var occupied = Path.Combine(output, Path.GetFileNameWithoutExtension(path) + "_compressed.png");
        File.WriteAllBytes(occupied, broken);
        hashes.Add(occupied, Digest(occupied));
        Console.WriteLine($"{Path.GetFileName(path)}  {EngineService.Check(path)}");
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
    UiSmoke.Run(sources[^1], root.FullName);
    UiSmoke.VerifyClassic();
    Console.WriteLine("PASS");
    return 0;
}
finally
{
    root.Delete(recursive: true);
}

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

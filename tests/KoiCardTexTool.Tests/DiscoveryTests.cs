using System;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

namespace KoiCardTexTool.Tests;

public sealed class DiscoveryTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("kk-discovery-");

    public void Dispose() => root.Delete(true);

    [Fact]
    public void NestedOutputsAreSkippedButExplicitInputIsStillScanned()
    {
        string source = root.CreateSubdirectory("source").FullName;
        foreach (string name in new[] { "B", "a", "KoiTexture-Output", "previous[zip]", "marked", "output" })
        {
            string folder = Directory.CreateDirectory(Path.Combine(source, name)).FullName;
            File.WriteAllBytes(Path.Combine(folder, "card.PNG"), []);
        }
        TexTool.MarkOut(Path.Combine(source, "marked"));
        string output = Path.Combine(source, "output");
        var files = TexTool.Enumerate(source, output, true);
        Assert.Equal(new[] { "a", "B" }, files.Select(f => f.Rel));
        Assert.Empty(TexTool.Enumerate(source, output, false));
        Assert.Equal(3, TexTool.Enumerate(source, root.FullName, true).Count);
        Assert.Equal(3, TexTool.Enumerate(source, source, true).Count);
        Assert.Single(TexTool.Enumerate(Path.Combine(source, "marked"), null, true));
    }

    [Fact]
    public void CancellationAndMissingDirectoriesAreReported()
    {
        string missing = Path.Combine(root.FullName, "missing");
        int errors = 0;
        Assert.Empty(TexTool.DiscoverCards(missing, null, true, default, (dir, ex) =>
        {
            Assert.Equal(missing, dir);
            Assert.IsAssignableFrom<IOException>(ex);
            errors++;
        }));
        Assert.Equal(1, errors);
        Assert.Throws<OperationCanceledException>(() =>
            TexTool.DiscoverCards(root.FullName, null, true, new CancellationToken(true), null));
    }
}

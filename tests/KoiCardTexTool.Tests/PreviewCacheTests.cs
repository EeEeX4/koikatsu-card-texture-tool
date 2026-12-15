using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

namespace KoiCardTexTool.Tests
{
    public sealed class PreviewCacheTests : IDisposable
    {
        readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kkcompare-");
        string Source => Path.Combine(folder.FullName, "test.png");
        public void Dispose() => folder.Delete(true);

        [Theory]
        [InlineData(true, "jpeg", 32)]
        [InlineData(false, "jpeg", 32)]
        [InlineData(true, "png", 32)]
        [InlineData(false, "png", 32)]
        [InlineData(true, "auto", 8)]
        [InlineData(false, "auto", 8)]
        public void ComparisonMatchesAllThreeWrites(bool outfit, string format, int edge)
        {
            var bytes = CardIntegrationTests.MakeCard(outfit, out _);
            File.WriteAllBytes(Source, bytes);
            var settings = new ProcessingOptions(textures: 2);
            var plan = new Dictionary<string, Rule> { ["maintex"] = new Rule(format, edge) };
            var results = TexTool.CompareSizes(Source, plan, 90, 0, settings, null, default, out int hits);
            Assert.Equal(AdaptiveMode.Off, settings.Adaptive);
            Assert.Single(folder.GetFiles());
            if (edge == 32) Assert.True(hits >= 2);
            for (int i = 0; i < 3; i++)
            {
                string dest = Path.Combine(folder.FullName, i + ".png");
                var actual = TexTool.Repack(settings.WithMode((AdaptiveMode)(i + 1)), Source, dest, plan,
                    1024, "auto", 90, 1024, null, true, null, null, 0, null, null, null);
                Assert.Equal(0, actual.Rc);
                Assert.Equal(new FileInfo(dest).Length, results[i].CardAfter);
                Assert.Equal(actual.Stats.Select(t => (t.Fmt, t.After, t.OutBytes)),
                    results[i].Stats.Select(t => (t.Fmt, t.After, t.OutBytes)));
                if (format == "jpeg") Assert.Equal("JPEG", results[i].Stats.First().Fmt);
            }
            Assert.Equal(bytes, File.ReadAllBytes(Source));
        }

        [Fact]
        public void OneSnapshotPerCardAndNoStaleReuse()
        {
            File.WriteAllBytes(Source, CardIntegrationTests.MakeCard(true, out _));
            var result = TexTool.CompareSizes(Source, null, 85, 0, new ProcessingOptions(),
                i => { if (i == 1) File.Delete(Source); }, default, out _);
            Assert.Equal(3, result.Length);
            Assert.Throws<FileNotFoundException>(() =>
                TexTool.CompareSizes(Source, null, 85, 0, new ProcessingOptions(), null, default, out _));
        }

        [Fact]
        public void CancellationBetweenModesDoesNotWrite()
        {
            File.WriteAllBytes(Source, CardIntegrationTests.MakeCard(true, out _));
            using var cancel = new CancellationTokenSource();
            Assert.ThrowsAny<OperationCanceledException>(() =>
                TexTool.CompareSizes(Source, null, 90, 0, new ProcessingOptions(),
                    i => { if (i == 1) cancel.Cancel(); }, cancel.Token, out _));
            Assert.Single(folder.GetFiles());
        }

        [Fact]
        public void BoundedCacheKeepsSeparatePixelPaths()
        {
            var cache = new PreviewCache(4);
            var key = new PreviewCache.Key(100, 20, 32, 32, false);
            var job = new TexJob { St = new TexStat(), Out = new byte[4] };
            cache.Store(key, job);
            cache.Store(key with { Width = 8 }, job);
            Assert.Equal(4, cache.Retained);
            Assert.False(cache.TryUse(key with { Width = 8 }, job));
            Assert.False(cache.TryUse(key with { OriginalPng = true }, job));
            Assert.False(cache.TryUse(key with { Offset = 101 }, job));
            Assert.True(cache.TryUse(key, job));
        }
    }
}

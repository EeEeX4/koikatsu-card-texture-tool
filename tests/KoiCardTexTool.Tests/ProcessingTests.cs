using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace KoiCardTexTool.Tests
{
    [CollectionDefinition("Processing defaults", DisableParallelization = true)]
    public sealed class ProcessingCollection { }

    [Collection("Processing defaults")]
    public sealed class ProcessingTests : IDisposable
    {
        readonly DirectoryInfo root = Directory.CreateTempSubdirectory("koitex-jobs-");
        string Input => Path.Combine(root.FullName, "input.png");
        string Output => Path.Combine(root.FullName, "result.png");
        public void Dispose() => root.Delete(true);

        [Theory]
        [InlineData(1, 1, 100, 100, 1)]
        [InlineData(32, 32, 4, 8, 100)]
        [InlineData(6, 4, 3, 8, 2)]
        [InlineData(8, 16, 1, 1, 1)]
        public void NestedLoopsShareOneBudget(int processors, int gib, int cards, int textures, int count)
        {
            var budget = new WorkerBudget(processors, (long)gib << 30, cards, textures, int.MaxValue);
            var (workers, rows) = budget.ForCard(count, 0);
            Assert.InRange(budget.Cards, 1, cards);
            Assert.InRange(workers, 1, Math.Min(count, textures));
            Assert.InRange(budget.Cards * workers * rows, 1, processors);
            if (processors == 8) Assert.Equal(8, rows);
        }

        [Fact]
        public void LargeCardsReduceTextureConcurrency()
        {
            var budget = new WorkerBudget(32, 12L << 30, 2, 8, 32);
            Assert.True(budget.ForCard(100, 1024).Textures > 1);
            Assert.Equal(1, budget.ForCard(100, 700 << 20).Textures);
            Assert.Equal(1, budget.ForCard(100, int.MaxValue).Textures);
        }

        void WriteCard()
        {
            var image = MP.Bin32(CardIntegrationTests.ImageBytes());
            var dict = new List<byte> { 0x88 };
            for (byte i = 1; i <= 8; i++) { dict.Add(i); dict.AddRange(image); }
            var editor = Encoding.UTF8.GetBytes("com.deathweasel.bepinex.materialeditor");
            var data = new List<byte> { 0x81, 0xd9, (byte)editor.Length };
            data.AddRange(editor);
            data.AddRange(new byte[] { 0x92, 0, 0x81 });
            data.AddRange(TestCards.Str("TextureDictionary"));
            data.AddRange(MP.Bin32(dict.ToArray()));
            File.WriteAllBytes(Input, TestCards.Build(TestCards.Block("KKEx", data.ToArray())));
        }

        RepackResult Run(ProcessingOptions options, Action<int, int> progress = null, Func<bool> cancel = null)
            => TexTool.Repack(options, Input, Output, null, 16, "png", 90, 16, null, true,
                              null, null, 0, null, progress, cancel);

        [Fact]
        public void SerialAndParallelWorkersHaveSameBytesAndPerCardCounters()
        {
            WriteCard();
            var single = Run(new ProcessingOptions(1, 1));
            Assert.True(single.Rc == 0, single.Reason);
            byte[] baseline = File.ReadAllBytes(Output);
            var progress = new List<int>();
            var parallel = Run(new ProcessingOptions(1, 8), (done, _) => progress.Add(done));
            Assert.True(parallel.Rc == 0, parallel.Reason);
            Assert.Equal(baseline, File.ReadAllBytes(Output));
            Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, progress);
            Assert.Equal(8, single.Metrics.AreaUsed);
            Assert.Equal(single.Metrics.AreaUsed, parallel.Metrics.AreaUsed);
            Assert.True(single.Metrics.NPack > 0);
            Assert.Equal(single.Metrics.NPack, parallel.Metrics.NPack);
            Assert.Equal(single.Metrics.TDeflateBytes, parallel.Metrics.TDeflateBytes);
        }

        [Fact]
        public void ChangedUiDefaultsOnlyApplyToNextRun()
        {
            WriteCard();
            int old = Resample.UpGlobal;
            try
            {
                Resample.UpGlobal = 0;
                var options = new ProcessingOptions(1, 1);
                RepackResult Compress(ProcessingOptions settings) =>
                    TexTool.Repack(settings, Input, Output, null, 512, "png", 90, 512, null, true,
                                   null, null, 0, null, (done, _) => Resample.UpGlobal = 2, null);
                Assert.Equal(0, Compress(options).NUp);
                Assert.Equal(0, Compress(options).NUp);
                Assert.Equal(8, Compress(new ProcessingOptions()).NUp);
            }
            finally { Resample.UpGlobal = old; }
        }

        [Fact]
        public void RuleSnapshotDoesNotShareMutablePresetObjects()
        {
            var rule = new Rule("png", 512) { Up = 2 };
            var original = new TexTool.Preset { Uniform = rule };
            original.Parts[1] = rule;
            original.Textures.Add(new TexTool.PresetTex { Rule = rule, Sigs = new List<string> { "a" } });
            var snapshot = ProcessingOptions.CopyPreset(original);
            original.Textures[0].Sigs.Clear();
            rule.Up = 4;
            Assert.Equal(2, snapshot.Parts[1].Up);
            Assert.Equal(2, snapshot.Uniform.Up);
            Assert.Equal(2, snapshot.Textures[0].Rule.Up);
            Assert.Single(snapshot.Textures[0].Sigs);
        }

        [Fact]
        public void ParallelCancellationKeepsExistingFileAndStopsProgress()
        {
            WriteCard();
            File.WriteAllText(Output, "existing");
            int calls = 0;
            var result = Run(new ProcessingOptions(1, 8),
                (_, _) => System.Threading.Interlocked.Increment(ref calls),
                () => System.Threading.Volatile.Read(ref calls) > 0);
            Assert.Equal(5, result.Rc);
            Assert.Equal(1, calls);
            Assert.Equal("existing", File.ReadAllText(Output));
        }
    }
}

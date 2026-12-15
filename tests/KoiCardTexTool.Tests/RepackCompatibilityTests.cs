using System;
using System.IO;
using System.Text;
using Xunit;

namespace KoiCardTexTool.Tests
{
    // Verify the shared CLI/desktop entry points with generated cards only.
    public sealed class RepackCompatibilityTests : IDisposable
    {
        readonly DirectoryInfo root = Directory.CreateTempSubdirectory("kk-repack-");
        string Source => Path.Combine(root.FullName, "input.png");
        string Target => Path.Combine(root.FullName, "output.png");
        public void Dispose() => root.Delete(true);

        RepackResult Run(TexTool.Preset preset, bool preview = false, int workers = 1, ProcessingOptions options = null) =>
            TexTool.Repack(options ?? new ProcessingOptions(textures: workers), Source, Target, null,
                0, "auto", 90, 0, null, true, null, preset, 0, null, null, null, preview);

        [Fact]
        public void ScanCacheEvictionDoesNotInvalidateACallersRawCard()
        {
            var bytes = CardIntegrationTests.MakeCard(true, out _);
            File.WriteAllBytes(Source, bytes);
            var first = TexTool.ScanParts(Source);
            Assert.Equal(bytes, first.Raw);
            for (int index = 0; index < 3; index++)
            {
                string path = Path.Combine(root.FullName, $"next{index}.png");
                File.WriteAllBytes(path, bytes);
                TexTool.ScanParts(path);
            }
            Assert.Equal(bytes, first.Raw);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void HeaderAndCacheFollowFileChanges(bool coordinate)
        {
            var bytes = CardIntegrationTests.MakeCard(coordinate, out _);
            File.WriteAllBytes(Source, bytes);
            Assert.Equal(bytes[..16], TexTool.ReadHead(Source, 16));
            Assert.Equal(!coordinate, TexTool.IsCharaCardFast(Source));
            Assert.Equal(bytes, TexTool.Peek(Source));
            Assert.Equal(bytes, TexTool.ReadAllCached(Source));
            using (var file = File.OpenWrite(Source)) file.SetLength(5);
            Assert.Equal(bytes[..5], TexTool.ReadAllCached(Source));
            Assert.Null(TexTool.PeekHead(Source));
            Assert.False(TexTool.QuickVerify(Source, out _));
        }

        [Fact]
        public void StandaloneAndEmbeddedPresetsPreserveAllRuleFields()
        {
            var rule = new Rule("png", 1024) { SharpenPct = 62, SharpenMode = "edge", GrayA = 0, Up = 2 };
            var preset = new TexTool.Preset
            {
                Source = "衣装\\demo \"A\"",
                SigSet = { "0|cloth|MainTex" },
                MinMatch = .75,
                Parts = { [0] = rule },
                Uniform = new Rule("auto", 512),
                Textures = { new TexTool.PresetTex { Id = "1", Rule = rule, Sigs = { "0|cloth|MainTex" } } }
            };
            var json = TexTool.PresetJson(preset);
            var path = Path.Combine(root.FullName, "test.json");
            TexTool.PresetSave(preset, path);
            var utf8 = Encoding.UTF8.GetBytes(json);
            Assert.Equal(utf8, File.ReadAllBytes(path));
            File.WriteAllBytes(Source, [.. TestCards.Png(), .. Encoding.ASCII.GetBytes(PresetIo.Marker),
                .. BitConverter.GetBytes(utf8.Length), .. utf8]);
            foreach (var parsed in new[] { TexTool.PresetLoad(path), TexTool.PresetLoad(Source), TexTool.PresetLoadText(json) })
            {
                Assert.Equal(json, TexTool.PresetJson(parsed));
                Assert.Equal(rule.SharpenMode, parsed.Parts[0].SharpenMode);
                Assert.Equal(rule.Up, Assert.Single(parsed.Textures).Rule.Up);
            }
        }

        [Fact]
        public void DifferentCardTypeCannotUseUniformFallbackOrReplaceExistingOutput()
        {
            File.WriteAllBytes(Source, CardIntegrationTests.MakeCard(true, out _));
            File.WriteAllText(Target, "existing");
            var preset = new TexTool.Preset { IsChara = true, ForceUniform = true, Uniform = new Rule("png", 8) };
            Assert.Equal(6, Run(preset, true).Rc);
            Assert.Equal(6, Run(preset).Rc);
            Assert.Equal("existing", File.ReadAllText(Target));
        }

        [Fact]
        public void OnlyOutfitMismatchEnablesGlobalRule()
        {
            File.WriteAllBytes(Source, CardIntegrationTests.MakeCard(true, out _));
            var preset = new TexTool.Preset { SigSet = { "missing-binding" }, Uniform = new Rule("png", 16) };
            var rejected = Run(preset);
            Assert.Equal(6, rejected.Rc);
            Assert.Equal(0d, rejected.OutfitScore);
            Assert.False(File.Exists(Target));
            preset.ForceUniform = true;
            // This fixture has one owner. The default protection relaxes the preset
            // size, so test both the protected and the unprotected path explicitly.
            var protectedCard = Run(preset, options: new ProcessingOptions(AdaptiveMode.Off, true, 0));
            Assert.Equal(1, protectedCard.NOwnProtected);
            Assert.Equal("32x32", protectedCard.Stats[0].After);
            var accepted = Run(preset, options: new ProcessingOptions(AdaptiveMode.Off, false, 0));
            Assert.True(accepted.Rc == 0, accepted.Reason);
            Assert.Equal("16x16", accepted.Stats[0].After);
            Assert.True(TexTool.QuickVerify(Target, out var detail), detail);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void PreviewAndVaryingWorkerCountsPreserveOutputAndStatsOrder(bool coordinate)
        {
            var bytes = CardIntegrationTests.MakeCard(coordinate, out _);
            File.WriteAllBytes(Source, bytes);
            var preset = new TexTool.Preset { IsChara = !coordinate };
            preset.Textures.Add(new TexTool.PresetTex { Id = "1", Rule = new Rule("png", 512) { Up = 2 } });
            var preview = Run(preset, preview: true);
            Assert.True(preview.Rc == 0, preview.Reason);
            Assert.False(File.Exists(Target));
            var first = Run(preset);
            Assert.True(first.Rc == 0, first.Reason);
            var expected = File.ReadAllBytes(Target);
            var second = Run(preset, workers: 2);
            Assert.True(second.Rc == 0, second.Reason);
            Assert.Equal(expected, File.ReadAllBytes(Target));
            Assert.Equal(bytes, File.ReadAllBytes(Source));
            foreach (var result in new[] { preview, first, second })
            {
                Assert.Equal(expected.LongLength, result.CardAfter);
                Assert.Equal(first.PayloadAfter, result.PayloadAfter);
                Assert.Equal(1, result.PresetMatched);
                Assert.Empty(result.PresetMissed);
                Assert.Equal(2, result.Stats.Count);
                Assert.Equal(1L, result.Stats[0].Id);
                Assert.Equal(2L, result.Stats[1].Id);
            }
        }
    }
}

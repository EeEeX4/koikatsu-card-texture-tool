using System;
using System.IO;
using Xunit;

namespace KoiCardTexTool.Tests
{
    public sealed class StreamTests : IDisposable
    {
        readonly DirectoryInfo root = Directory.CreateTempSubdirectory("koitex-write-");
        string Input => Path.Combine(root.FullName, "source.png");
        string Output => Path.Combine(root.FullName, "out.png");
        public void Dispose() => root.Delete(true);

        static byte[] Stale(out int field)
        {
            byte[] input = CardIntegrationTests.MakeCard(true, out field);
            BitConverter.GetBytes(input.Length + 1024).CopyTo(input, field);
            return input;
        }

        [Fact]
        public void OnlyLengthChangesAndOnlyInANewFile()
        {
            var bytes = Stale(out int field);
            File.WriteAllBytes(Input, bytes);
            Assert.Throws<InvalidDataException>(() => CardDocument.Open(bytes));
            Assert.Equal(3, CardDiagnostics.Run(Input, null, _ => { }));
            Assert.False(File.Exists(Output));
            Assert.Equal(7, CardDiagnostics.Run(Input, Input, _ => { }));
            Assert.Equal(0, CardDiagnostics.Run(Input, Output, _ => { }));
            Assert.Equal(bytes, File.ReadAllBytes(Input));
            BitConverter.GetBytes(bytes.Length - field - 4).CopyTo(bytes, field);
            Assert.Equal(bytes, File.ReadAllBytes(Output));
            Assert.Equal(0, CardDiagnostics.Run(Output, null, _ => { }));
            Assert.Equal(7, CardDiagnostics.Run(Input, Output, _ => { }));
            Assert.Equal(bytes, File.ReadAllBytes(Output));
        }

        [Theory]
        [InlineData("truncated")]
        [InlineData("trailing")]
        [InlineData("version")]
        [InlineData("smaller")]
        [InlineData("dangling")]
        [InlineData("healthy")]
        [InlineData("character")]
        public void AmbiguousOrUnnecessaryRepairWritesNothing(string reason)
        {
            var bytes = Stale(out int field);
            switch (reason)
            {
                case "truncated": Array.Resize(ref bytes, bytes.Length - 1); break;
                case "trailing": Array.Resize(ref bytes, bytes.Length + 1); break;
                case "version": bytes[field - 4] = 4; break;
                case "smaller": BitConverter.GetBytes(5).CopyTo(bytes, field); break;
                case "dangling":
                    var key = TestCards.Str("TexID");
                    int pos = bytes.AsSpan().LastIndexOf(key);
                    Assert.True(pos >= 0);
                    bytes[pos + key.Length] = 9;
                    break;
                case "healthy": bytes = CardIntegrationTests.MakeCard(true, out _); break;
                case "character": bytes = CardIntegrationTests.MakeCard(false, out _); break;
            }
            File.WriteAllBytes(Input, bytes);
            Assert.Equal(4, CardDiagnostics.Run(Input, Output, _ => { }));
            Assert.False(File.Exists(Output));
            Assert.Equal(bytes, File.ReadAllBytes(Input));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void StreamedGrowthUpdatesAllFollowingOffsets(bool coordinate)
        {
            var bytes = CardIntegrationTests.MakeCard(coordinate, out _);
            var doc = CardDocument.Open(bytes);
            var data = TestCards.Fill(160000, 42);
            var jobs = new[] { new TexJob { Key = 1L, Out = data }, new TexJob { Key = 2L } };
            var plan = doc.Plan(jobs, out int size);
            CardOutput.Write(Output, plan, null, stream => doc.CheckOutput(stream, jobs, size));
            var output = File.ReadAllBytes(Output);
            Assert.Equal(plan.Length, output.Length);
            Assert.Equal(data, CardDocument.Open(output).Texture(1L));
            Assert.Equal(doc.Texture(2L), CardDocument.Open(output).Texture(2L));
            if (!coordinate)
            {
                var table = TestCards.ReadTable(output);
                Assert.True(table.HeaderLength > TestCards.ReadTable(bytes).HeaderLength);
                Assert.Equal(new byte[] { 6, 7, 8 }, TestCards.BlockBytes(output, table, "Tail"));
            }
        }

        [Theory]
        [InlineData(2)]
        [InlineData(5)]
        [InlineData(7)]
        public void CancelInWriteReadbackOrBeforeMoveLeavesOriginal(int cancelAt)
        {
            var plan = new CardWritePlan(new byte[300000]);
            File.WriteAllText(Output, "existing");
            int calls = 0;
            Assert.Throws<OperationCanceledException>(() =>
                CardOutput.Write(Output, plan, () => ++calls == cancelAt, null));
            Assert.Equal("existing", File.ReadAllText(Output));
            Assert.Single(root.GetFiles());
        }

        [Fact]
        public void InvalidTempFileNeverReplacesExistingDestination()
        {
            var bytes = CardIntegrationTests.MakeCard(true, out int field);
            var doc = CardDocument.Open(bytes);
            var jobs = new[] { new TexJob { Key = 1L }, new TexJob { Key = 2L } };
            var plan = new CardWritePlan(bytes);
            plan.Replace(field, field + 4, BitConverter.GetBytes(1));
            File.WriteAllText(Output, "existing");
            Assert.Throws<InvalidDataException>(() =>
                CardOutput.Write(Output, plan, null, stream => doc.CheckOutput(stream, jobs, doc.DictionaryBin.Len)));
            Assert.Equal("existing", File.ReadAllText(Output));
            Assert.Single(root.GetFiles());
        }

        [Fact]
        public void PlanRejectsOverlapAndMismatchedReadBack()
        {
            var plan = new CardWritePlan(new byte[512]);
            plan.Replace(10, 30, new byte[] { 1, 2 });
            Assert.Throws<InvalidDataException>(() => plan.Replace(29, 31, new byte[2]));
            using var wrong = new MemoryStream(new byte[plan.Length]);
            Assert.Throws<IOException>(() => plan.Compare(wrong, null));
        }

        [Fact]
        public void FilteredGroupWinsOverExplicitTextureOverride()
        {
            var doc = CardDocument.Open(CardIntegrationTests.MakeCard(false, out _));
            var preset = new TexTool.Preset { IsChara = true };
            preset.Textures.Add(new TexTool.PresetTex { Id = "1", Rule = new Rule("jpeg", 256) });
            var rules = new TextureRules(doc.DictionaryMap, new(), null, null, true, -1, null, null, preset, null, false);
            Assert.True(rules.Resolve(0).Keep);
        }
    }
}

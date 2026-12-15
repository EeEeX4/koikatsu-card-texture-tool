using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using Xunit;

namespace KoiCardTexTool.Tests
{
    // Production entry points, synthetic containers, no game assets.
    public sealed class CardIntegrationTests : IDisposable
    {
        const string Editor = "com.deathweasel.bepinex.materialeditor";
        readonly DirectoryInfo root = Directory.CreateTempSubdirectory("kktest-");
        string Input => Path.Combine(root.FullName, "src.png");
        string Destination => Path.Combine(root.FullName, "dst.png");
        public void Dispose() => root.Delete(true);

        internal static byte[] ImageBytes()
        {
            using var image = new Bitmap(32, 32);
            var rng = new Random(7);
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 32; x++)
                    image.SetPixel(x, y, Color.FromArgb(rng.Next(256), rng.Next(256), rng.Next(256)));
            using var ms = new MemoryStream();
            image.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }

        static byte[] PluginData(string name, byte[] texture, bool malformed)
        {
            var raw = Encoding.UTF8.GetBytes(name);
            var data = new List<byte> { 0xd9, (byte)raw.Length };
            data.AddRange(raw);
            data.AddRange(new byte[] { 0x92, 0, 0x82 });
            data.AddRange(TestCards.Str("TextureDictionary"));
            var dict = new List<byte> { 0x82, 1 };
            dict.AddRange(MP.Bin32(texture));
            dict.Add(2);
            if (malformed) dict.Add(0xc0);
            else dict.AddRange(new byte[] { 0xc4, 4, 1, 2, 3, 4 });
            data.AddRange(MP.Bin32(dict.ToArray()));
            data.AddRange(TestCards.Str("MaterialTexturePropertyList"));
            var binding = new List<byte> { 0x91, 0x82 };
            binding.AddRange(TestCards.Str("TexID"));
            binding.Add(1);
            binding.AddRange(TestCards.Str("Property"));
            binding.AddRange(TestCards.Str("MainTex"));
            data.AddRange(MP.Bin32(binding.ToArray()));
            return data.ToArray();
        }

        internal static byte[] MakeCard(bool coordinate, out int lengthField, bool malformed = false)
        {
            var blob = new List<byte> { 0x82 };
            blob.AddRange(PluginData("unrelated", new byte[] { 4, 3, 2, 1 }, false));
            blob.AddRange(PluginData(Editor, ImageBytes(), malformed));
            using var ms = new MemoryStream();
            using var writer = new BinaryWriter(ms, Encoding.UTF8, true);
            writer.Write(TestCards.Png());
            writer.Write(100);
            writer.Write(coordinate ? "【KoiKatuClothes】" : "【KoiKatuChara】");
            writer.Write("0.0.0");
            if (coordinate)
            {
                writer.Write(new string('衣', 50)); // multi-byte 7-bit length
                writer.Write(1);
                writer.Write((byte)0x80);
                writer.Write("KKEx");
                writer.Write(3);
                lengthField = (int)ms.Position;
                writer.Write(blob.Count);
                writer.Write(blob.ToArray());
            }
            else
            {
                writer.Write(0);
                byte[] template = TestCards.Build(TestCards.Block("KKEx", blob.ToArray()),
                                                  TestCards.Block("Tail", new byte[] { 6, 7, 8 }));
                int header = TestCards.ReadTable(template).HeaderStart - 4;
                writer.Write(template, header, template.Length - header);
                lengthField = -1;
            }
            return ms.ToArray();
        }

        static void Verify(byte[] b, int lengthField, int ids)
        {
            int start, end;
            if (lengthField >= 0)
            {
                start = lengthField + 4;
                end = b.Length;
                Assert.Equal(end - start, BitConverter.ToInt32(b, lengthField));
            }
            else
            {
                var table = TestCards.ReadTable(b);
                Assert.Equal(b.Length - table.DataStart, table.DeclaredDataLength);
                Assert.Equal(new byte[] { 6, 7, 8 }, TestCards.BlockBytes(b, table, "Tail"));
                start = table.DataStart;
                end = start + (int)TestCards.Find(table, "KKEx").Size;
            }
            int pos = start;
            var plugins = Assert.IsType<MMap>(MP.Read(b, ref pos));
            Assert.Equal(end, pos);
            var other = PluginData("unrelated", new byte[] { 4, 3, 2, 1 }, false);
            Assert.True(b.AsSpan(start + 1, other.Length).SequenceEqual(other));
            var fields = (MMap)((MArr)plugins.Get(Editor)).Items[1];
            var textures = ((BinRef)fields.Get("TextureDictionary")).Bytes();
            int q = 0;
            Assert.Equal(ids, ((MMap)MP.Read(textures, ref q)).Keys.Count);
            Assert.Equal(textures.Length, q);
            var refs = ((BinRef)fields.Get("MaterialTexturePropertyList")).Bytes();
            q = 0;
            Assert.Equal(ids - 1, ((MArr)MP.Read(refs, ref q)).Items.Count);
            Assert.Equal(refs.Length, q);
        }

        RepackResult Run(Func<bool> cancel = null, Action<int, int> progress = null) =>
            TexTool.Repack(Input, Destination, null, 0, "auto", 90, 0, null, true, null, progress, cancel);

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void CompressionAndDeletion_AffectOnlyEditor(bool coordinate)
        {
            var input = MakeCard(coordinate, out int field);
            File.WriteAllBytes(Input, input);
            var result = Run();
            Assert.True(result.Rc == 0, result.Reason);
            var output = File.ReadAllBytes(Destination);
            Assert.True(output.Length < input.Length);
            Verify(output, field, 2);
            var deleted = TexTool.RemoveTextures(input, new[] { "1" });
            Assert.True(deleted.Ok, deleted.Error);
            Assert.Equal(1, deleted.Removed);
            Assert.Equal(1, deleted.RemovedRefs);
            Verify(deleted.Bytes, field, 1);
            Assert.Equal(input, File.ReadAllBytes(Input));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void PresetKeepsUpscaleAndUpdatesLengthsOnGrowth(bool coordinate)
        {
            byte[] input = MakeCard(coordinate, out int field);
            File.WriteAllBytes(Input, input);
            var preset = new TexTool.Preset { IsChara = !coordinate };
            preset.Textures.Add(new TexTool.PresetTex { Id = "1", Rule = new Rule("png", 512) { Up = 2 } });
            var result = TexTool.Repack(Input, Destination, null, 0, "auto", 90, 0, null, true,
                                        null, preset, 0, null, null, null);
            Assert.True(result.Rc == 0, result.Reason);
            var output = File.ReadAllBytes(Destination);
            Assert.True(output.Length > input.Length);
            Verify(output, field, 2);
            using var stream = new MemoryStream(TexTool.TextureBytes(output, 1L));
            using var image = Image.FromStream(stream);
            Assert.Equal(64, image.Width);
        }

        void AssertUnsafeCardRejected(byte[] input)
        {
            File.WriteAllBytes(Input, input);
            File.WriteAllText(Destination, "existing");
            Assert.NotEqual(0, Run().Rc);
            Assert.False(TexTool.RemoveTextures(input, new[] { "1" }).Ok);
            Assert.Equal("existing", File.ReadAllText(Destination));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void UnsupportedKkexVersionIsRejected(bool coordinate)
        {
            byte[] input = MakeCard(coordinate, out int field);
            if (coordinate)
                BitConverter.GetBytes(4).CopyTo(input, field - 4);
            else
            {
                var table = TestCards.ReadTable(input);
                var header = input.AsSpan(table.HeaderStart, table.HeaderLength);
                int version = header.IndexOf(TestCards.Str("3"));
                Assert.True(version >= 0);
                header[version + 1] = (byte)'4';
            }
            AssertUnsafeCardRejected(input);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void UnclaimedCharacterDataIsRejected(bool beforeTail)
        {
            var input = new List<byte>(MakeCard(false, out _));
            var table = TestCards.ReadTable(input.ToArray());
            int tail = (int)TestCards.Find(table, "Tail").Pos;
            input.Insert(beforeTail ? table.DataStart + tail : input.Count, 42);
            byte[] card = input.ToArray();
            BitConverter.GetBytes(table.DeclaredDataLength + 1).CopyTo(card, table.DataStart - 8);
            if (beforeTail)
            {
                var header = card.AsSpan(table.HeaderStart, table.HeaderLength);
                int pos = header.LastIndexOf(TestCards.UInt(tail));
                Assert.True(pos >= 0);
                TestCards.UInt(tail + 1).AsSpan().CopyTo(header.Slice(pos));
            }
            AssertUnsafeCardRejected(card);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void InvalidCardNeverReplacesDestination(bool badLength)
        {
            var input = MakeCard(true, out int field, !badLength);
            if (badLength) input[field]++;
            AssertUnsafeCardRejected(input);
        }

        [Fact]
        public void CancelBeforeAndAfterProcessingNeverCommits()
        {
            File.WriteAllBytes(Input, MakeCard(true, out _));
            Assert.Equal(5, Run(() => true).Rc);
            bool stop = false;
            Assert.Equal(5, Run(() => stop, (done, total) => stop = done == total).Rc);
            Assert.False(File.Exists(Destination));
        }

        [Fact]
        public void SharedRulesRetainExtraFields()
        {
            var r = new Rule("png", 1024) { Up = 2, GrayA = 0, SharpenMode = "edge", SharpenPct = 0 };
            Assert.True(TexTool.MergeSlotRules(new List<int>{1, 2},
                new Dictionary<int, Rule>{{1, r}, {2, r.Clone()}}, out Rule merged, out _));
            Assert.Equal(2, merged.Up);
            Assert.Equal(0, merged.GrayA);
            Assert.Equal(0, merged.SharpenPct);
            Assert.Equal("edge", merged.SharpenMode);
        }
    }
}

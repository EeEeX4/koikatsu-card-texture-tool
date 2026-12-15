using System;
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Xunit;

namespace KoiCardTexTool.Tests
{
    public sealed class ImageProcessingTests
    {
        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void BoundedPngRoundTripPreservesPixelsAndChunkChecksums(bool gray, bool alpha)
        {
            using var original = new Bitmap(151, 109);
            var rng = new Random(77);
            for (int y = 0; y < original.Height; y++)
                for (int x = 0; x < original.Width; x++)
                {
                    int r = rng.Next(256);
                    original.SetPixel(x, y, Color.FromArgb(alpha ? rng.Next(1, 256) : 255,
                        r, gray ? r : rng.Next(256), gray ? r : rng.Next(256)));
                }

            using var encoded = new MemoryStream();
            original.Save(encoded, ImageFormat.Png);
            var png = encoded.ToArray();
            byte[] buffer = new byte[png.Length + 37];
            png.CopyTo(buffer, 19);
            var result = PngEnc.Recompress(buffer.AsSpan(19, png.Length), gray, out _, 1);
            Assert.NotNull(result);
            Assert.Equal(PngEnc.Recompress(png, gray, out _, 2), result);
            Assert.Equal(png, buffer.AsSpan(19, png.Length).ToArray());
            if (gray) Assert.Equal(4, result[25]); // Grayscale with alpha.
            int p = 8;
            while (p < result.Length)
            {
                int len = BinaryPrimitives.ReadInt32BigEndian(result.AsSpan(p));
                Assert.InRange(len, 0, result.Length - p - 12);
                uint crc = uint.MaxValue;
                foreach (byte b in result.AsSpan(p + 4, len + 4))
                {
                    crc ^= b;
                    for (int bit = 0; bit < 8; bit++)
                        crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
                }
                Assert.Equal(~crc, BinaryPrimitives.ReadUInt32BigEndian(result.AsSpan(p + 8 + len)));
                p += 12 + len;
            }
            Assert.Equal(result.Length, p);
            using var stream = new MemoryStream(result);
            using var decoded = new Bitmap(stream);
            Assert.Equal(original.Size, decoded.Size);
            for (int y = 0; y < original.Height; y++)
                for (int x = 0; x < original.Width; x++)
                    Assert.Equal(original.GetPixel(x, y).ToArgb(), decoded.GetPixel(x, y).ToArgb());
        }

        [Fact]
        public void RecompressCannotReadPastTheTextureBoundary()
        {
            var png = CardIntegrationTests.ImageBytes();
            foreach (int missing in new[] { 1, 12, 30 })
                Assert.Null(PngEnc.Recompress(png.AsSpan(0, png.Length - missing), false, out _));
            BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(8), int.MaxValue);
            Assert.Null(PngEnc.Recompress(png, false, out _));
        }

        [Fact]
        public void RepairChecksAgainAfterPreviewOrCancellation()
        {
            var root = Directory.CreateTempSubdirectory("kkinspect-");
            try
            {
                string input = Path.Combine(root.FullName, "src.png");
                string output = Path.Combine(root.FullName, "dst.png");
                var bytes = CardIntegrationTests.MakeCard(true, out int field);
                int actual = bytes.Length - field - 4;
                BitConverter.GetBytes(actual + 15).CopyTo(bytes, field);
                File.WriteAllBytes(input, bytes);
                var preview = CardDiagnostics.Inspect(input, null, _ => { });
                Assert.Equal(3, preview.Code);
                Assert.Equal(2, preview.Textures);
                Assert.Equal(actual + 15, preview.Declared);
                Assert.Equal(actual, preview.Actual);
                int calls = 0;
                Assert.Equal(5, CardDiagnostics.Inspect(input, output, _ => { }, () => ++calls >= 2).Code);
                Assert.False(File.Exists(output));
                Assert.Equal(bytes, File.ReadAllBytes(input));
                BitConverter.GetBytes(actual).CopyTo(bytes, field);
                File.WriteAllBytes(input, bytes);
                Assert.Equal(4, CardDiagnostics.Inspect(input, output, _ => { }).Code);
                Assert.False(File.Exists(output));
            }
            finally { root.Delete(true); }
        }
    }
}

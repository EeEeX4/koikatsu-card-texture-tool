using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Xunit;

namespace KoiCardTexTool.Tests
{
    public sealed class EncodedErrorTests
    {
        static Bitmap Pattern(PixelFormat format)
        {
            var image = new Bitmap(37, 19, format);
            for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                image.SetPixel(x, y, Color.FromArgb(format == PixelFormat.Format24bppRgb ? 255 : x * 7,
                    x % 2 == 0 ? 255 : 0, y * 11, x * 5));
            return image;
        }

        [Theory]
        [InlineData(PixelFormat.Format24bppRgb)]
        [InlineData(PixelFormat.Format32bppArgb)]
        public void DirectPngRoundTripsPaddedRowsAndAlpha(PixelFormat format)
        {
            using var image = Pattern(format);
            var payload = PngEnc.PackCandidate(image, 1, new TextureMetrics());
            using var stream = new MemoryStream(payload);
            using var decoded = new Bitmap(stream);
            for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                Assert.Equal(image.GetPixel(x, y).ToArgb(), decoded.GetPixel(x, y).ToArgb());
            var job = new TexJob { Out = payload, St = new TexStat { Fmt = "PNG" } };
            Assert.Equal(0, AdaptiveResolution.EncodedError(image, job), 6);
        }

        [Fact]
        public void QuantizationCanReverseTheResizeDecision()
        {
            using var image = Pattern(PixelFormat.Format24bppRgb);
            using var stream = new MemoryStream();
            image.Save(stream, ImageFormat.Jpeg);
            var job = new TexJob { Out = stream.ToArray(), St = new TexStat { Fmt = "JPEG" } };
            using var resized = (Bitmap)image.Clone();
            Assert.True(AdaptiveResolution.Improves(3, AdaptiveResolution.ColourError(image, resized)));
            double error = AdaptiveResolution.EncodedError(image, job);
            Assert.False(AdaptiveResolution.Improves(3, error));
            job.St.Fmt = "JPEG*";
            Assert.Equal(0, AdaptiveResolution.EncodedError(image, job));
        }

        [Fact]
        public void RetryTransfersOwnershipOnlyWithinLimit()
        {
            using var pool = new RetrySources(64);
            using var first = new RetrySources.Owner(new Bitmap(4, 4));
            using var second = new RetrySources.Owner(new Bitmap(4, 4));
            pool.Offer(1, first);
            pool.Offer(2, second);
            Assert.Null(first.Image);
            Assert.NotNull(second.Image);
            Assert.Null(pool.Take(2));
            using var image = pool.Take(1);
            Assert.Equal(4, image.Width);
            Assert.Null(pool.Take(1));
            Assert.Equal(1, pool.Hits);
            pool.Offer(2, second);
            Assert.Null(second.Image);
            pool.Dispose();
            Assert.Null(pool.Take(2));
        }

        [Fact]
        public void PreviewSeparatesDirectEncodingAndPreservesFilterHint()
        {
            var cache = new PreviewCache();
            var key = new PreviewCache.Key(12, 100, 3, 4, false);
            cache.Store(key, new TexJob { St = new TexStat { Fmt = "PNG", PreferPacked = true } });
            var job = new TexJob { St = new TexStat() };
            Assert.False(cache.TryUse(key with { Direct = true }, job));
            Assert.True(cache.TryUse(key, job));
            Assert.True(job.St.PreferPacked);
        }
    }
}

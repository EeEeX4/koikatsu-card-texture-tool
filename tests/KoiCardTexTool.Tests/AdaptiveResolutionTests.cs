using System.Drawing;
using Xunit;

namespace KoiCardTexTool.Tests
{
    public sealed class AdaptiveResolutionTests
    {
        [Fact]
        public void OffByDefaultAndCapturedPerOperation()
        {
            var a = new ProcessingOptions(adaptive: AdaptiveMode.Balanced);
            Assert.Equal(AdaptiveMode.Off, new ProcessingOptions().Adaptive);
            Assert.Equal(AdaptiveMode.Balanced, a.Adaptive);
        }

        [Theory]
        [InlineData("maintex", 16)]
        [InlineData("normal", 32)]
        [InlineData("mask", 32)]
        [InlineData("height", 32)]
        public void FlatSurfacesUseBaselineExceptDataMaps(string cls, int expected)
        {
            using var bitmap = new Bitmap(128, 64);
            Assert.Equal(expected, AdaptiveResolution.Choose(bitmap, cls, 16, true, 0));
        }

        [Fact]
        public void ProtectsSharpAndAlphaEdgesWithoutUpscaling()
        {
            using var bitmap = new Bitmap(55, 39);
            for (int y = 0; y < bitmap.Height; y++)
                for (int x = 0; x < bitmap.Width; x++)
                    bitmap.SetPixel(x, y, x % 6 < 3 ? Color.White : Color.FromArgb(64, 0, 0, 0));
            Assert.Equal(32, AdaptiveResolution.Choose(bitmap, "maintex", 16, true, 0));
            Assert.Equal(55, AdaptiveResolution.Choose(bitmap, "maintex", 16, false, 0));
            Assert.Equal(55, AdaptiveResolution.Choose(bitmap, "normal", 16, true, 0));
            Assert.Equal(0, AdaptiveResolution.Choose(bitmap, "normal", 0, false, 0));
        }

        [Fact]
        public void ProtectsHighlyCompressiblePngAndHandlesNarrowStrips()
        {
            using var blank = new Bitmap(256, 128);
            Assert.Equal(256, AdaptiveResolution.Choose(blank, "maintex", 16, true, 512));
            using var strip = new Bitmap(1, 1024);
            Assert.Equal(1024, AdaptiveResolution.Choose(strip, "mask", 512, true, 0));
        }

        [Fact]
        public void ParsesLegacyAndNamedModes()
        {
            Assert.Equal(AdaptiveMode.Off, AdaptiveResolution.Parse("0"));
            Assert.Equal(AdaptiveMode.Off, AdaptiveResolution.Parse("off"));
            Assert.Equal(AdaptiveMode.Compact, AdaptiveResolution.Parse("COMPACT"));
            Assert.Equal(AdaptiveMode.Balanced, AdaptiveResolution.Parse("balanced"));
            Assert.Equal(AdaptiveMode.Quality, AdaptiveResolution.Parse("1"));
            Assert.Equal(AdaptiveMode.Quality, AdaptiveResolution.Parse("quality"));
            Assert.Throws<System.ArgumentException>(() => AdaptiveResolution.Parse("2"));
        }

        [Fact]
        public void ModesProtectAlphaAtDifferentBudgets()
        {
            using var b = new Bitmap(256, 256);
            for (int y = 0; y < b.Height; y++)
                for (int x = 0; x < b.Width; x++)
                    b.SetPixel(x, y, x % 8 < 4 ? Color.White : Color.Transparent);
            int Pick(AdaptiveMode mode) => AdaptiveResolution.Choose(b, "maintex", 64, false, 0, mode);
            Assert.Equal(64, Pick(AdaptiveMode.Off));
            Assert.Equal(96, Pick(AdaptiveMode.Compact));
            Assert.Equal(128, Pick(AdaptiveMode.Balanced));
            Assert.Equal(256, Pick(AdaptiveMode.Quality));
        }

        [Fact]
        public void SparseAndDataMapProtectionDependsOnMode()
        {
            using var b = new Bitmap(256, 128);
            Assert.Equal(64, AdaptiveResolution.Choose(b, "mask", 64, true, 512, AdaptiveMode.Compact));
            Assert.Equal(256, AdaptiveResolution.Choose(b, "mask", 64, true, 512, AdaptiveMode.Balanced));
            Assert.Equal(64, AdaptiveResolution.Choose(b, "mask", 64, true, 0, AdaptiveMode.Balanced));
            Assert.Equal(128, AdaptiveResolution.Choose(b, "mask", 64, true, 0, AdaptiveMode.Quality));
        }

        [Fact]
        public void TransparentRgbIsIgnoredOnlyForColour()
        {
            using var source = new Bitmap(13, 7);
            using var candidate = new Bitmap(1, 1);
            candidate.SetPixel(0, 0, Color.FromArgb(0, 255, 255, 255));
            Assert.Equal(0, AdaptiveResolution.ColourError(source, candidate));
            Assert.Equal(512, AdaptiveResolution.TrialEdge(AdaptiveMode.Balanced, "normal", 512, 2048));
        }

        [Fact]
        public void TrialOnlyRaisesBalancedColourWithinBounds()
        {
            foreach (var mode in new[] { AdaptiveMode.Off, AdaptiveMode.Quality, AdaptiveMode.Compact })
                Assert.Equal(512, AdaptiveResolution.TrialEdge(mode, "maintex", 512, 4096));
            int Trial(int cap, int edge) => AdaptiveResolution.TrialEdge(AdaptiveMode.Balanced, "maintex", cap, edge);
            Assert.Equal(0, Trial(0, 2048));
            Assert.Equal(1024, Trial(512, 4096));
            Assert.Equal(700, Trial(512, 700));
            Assert.Equal(2048, Trial(1536, 4096));
            Assert.Equal(3072, Trial(3072, 4096));
        }

        [Fact]
        public void AlphaLossIsMeasuredAndLocksAreReleased()
        {
            using var source = new Bitmap(1, 4096);
            using var candidate = new Bitmap(1, 1);
            candidate.SetPixel(0, 0, Color.Black);
            Assert.Equal(63.75, AdaptiveResolution.ColourError(source, candidate));
            Assert.Equal(63.75, AdaptiveResolution.ColourError(source, candidate));
            candidate.SetPixel(0, 0, Color.FromArgb(0, 0, 0, 0));
            Assert.Equal(0, AdaptiveResolution.ColourError(source, candidate));
        }

        [Fact]
        public void SamplingIsRepeatableAcrossDifferentPixelFormats()
        {
            using var source = new Bitmap(517, 333);
            using var candidate = new Bitmap(31, 17, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(source)) g.Clear(Color.White);
            using (var g = Graphics.FromImage(candidate)) g.Clear(Color.White);
            Assert.Equal(0, AdaptiveResolution.ColourError(source, candidate), 8);
            candidate.SetPixel(15, 8, Color.Black);
            double error = AdaptiveResolution.ColourError(source, candidate);
            Assert.True(error > 0);
            Assert.Equal(error, AdaptiveResolution.ColourError(source, candidate));
        }

        [Theory]
        [InlineData(1.99, 0, false)]
        [InlineData(2, 1.51, false)]
        [InlineData(2, 1.5, true)]
        [InlineData(10, 9, false)]
        [InlineData(10, 8, true)]
        [InlineData(10, 11, false)]
        public void RequiresBothRelativeAndAbsoluteGain(double original, double trial, bool expected)
        {
            Assert.Equal(expected, AdaptiveResolution.Improves(original, trial));
        }
    }
}

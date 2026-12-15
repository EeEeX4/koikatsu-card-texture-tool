using System;
using System.Drawing;
using Xunit;

namespace KoiCardTexTool.Tests
{
    public sealed class FineDetailTests
    {
        static Bitmap Pattern(Func<int, int, Color> pixel)
        {
            var image = new Bitmap(512, 512);
            for (int y = 0; y < 512; y++)
            for (int x = 0; x < 512; x++)
                image.SetPixel(x, y, pixel(x, y));
            return image;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SparseThreadsInBothDirections(bool vertical)
        {
            using var b = Pattern((x, y) => (vertical ? x : y) % 113 == 0 ? Color.White : Color.Transparent);
            int size = AdaptiveResolution.Choose(b, "maintex", 128, false, 0, AdaptiveMode.Balanced, out string kind);
            Assert.Equal("alpha", kind);
            Assert.Equal(384, size);
        }

        [Fact]
        public void DenseTransparentMeshIsProtectedOnlyInBalancedMainTextures()
        {
            using var b = Pattern((x, y) => (x+y)%9==0 ? Color.White : Color.Transparent);
            int size = AdaptiveResolution.Choose(b, "maintex", 128, false, 0, AdaptiveMode.Balanced, out string kind);
            Assert.Equal("mesh", kind);
            Assert.Equal(512, size);
            foreach (var cls in new[] { "mask", "normal", "height", "matcap" })
            {
                Assert.InRange(AdaptiveResolution.Choose(b, cls, 128, false, 0, AdaptiveMode.Balanced, out kind),128,256);
                Assert.Null(kind);
            }
            foreach (var mode in new[] { AdaptiveMode.Compact, AdaptiveMode.Off, AdaptiveMode.Quality })
            {
                AdaptiveResolution.Choose(b, "maintex", 128, false, 0, mode, out kind);
                Assert.Null(kind);
            }
        }

        [Fact]
        public void OpaqueLineAndHiddenRgbAreDifferent()
        {
            using var b = Pattern((x,y) => x%83==0 ? Color.White : Color.Black);
            Assert.Equal(256, AdaptiveResolution.Choose(b,"maintex",128,true,0,AdaptiveMode.Balanced,out string kind));
            Assert.Equal("ink", kind);
            using var hidden = Pattern((x,y) => Color.FromArgb(0,x%83==0 ? Color.White : Color.Black));
            AdaptiveResolution.Choose(hidden,"maintex",128,false,0,AdaptiveMode.Balanced,out kind);
            Assert.Null(kind);
        }

        [Fact]
        public void RandomAlphaNoiseIsNotLace()
        {
            var random = new Random(17);
            using var b = Pattern((x, y) => Color.FromArgb(random.Next(256), Color.White));
            AdaptiveResolution.Choose(b, "maintex", 128, false, 0, AdaptiveMode.Balanced, out string kind);
            Assert.Null(kind);
        }

        [Fact]
        public void SingleSilhouetteDoesNotTriggerThreadRule()
        {
            using var b = Pattern((x,y) => x<257 ? Color.White : Color.Transparent);
            AdaptiveResolution.Choose(b,"maintex",128,false,0,AdaptiveMode.Balanced,out string kind);
            Assert.Null(kind);
        }
    }
}

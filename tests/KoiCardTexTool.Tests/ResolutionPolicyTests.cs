using System.Drawing;
using Xunit;

namespace KoiCardTexTool.Tests
{
    public sealed class ResolutionPolicyTests
    {
        [Theory]
        [InlineData(1024, 256, 384, 512)]
        [InlineData(2048, 384, 512, 704)]
        [InlineData(4096, 512, 704, 1024)]
        [InlineData(8192, 704, 1024, 1472)]
        public void AutomaticStartsFromSourceAndProfile(int source, int compact, int balanced, int quality)
        {
            var policy = new ResolutionPolicy(0);
            Assert.Equal(compact, policy.Initial(AdaptiveMode.Compact, source, 0));
            Assert.Equal(balanced, policy.Initial(AdaptiveMode.Balanced, source, 0));
            Assert.Equal(quality, policy.Initial(AdaptiveMode.Quality, source, 0));
            Assert.Equal(balanced, policy.Initial(AdaptiveMode.Balanced, source, 4096));
            Assert.Equal(180, policy.Initial(AdaptiveMode.Quality, 180, 0));
        }

        [Fact]
        public void LegacyPlanAndFixedModeRetainTheirRules()
        {
            var legacy = default(ResolutionPolicy);
            Assert.Equal(777, legacy.Initial(AdaptiveMode.Balanced, 4096, 777));
            Assert.Equal(512, new ResolutionPolicy(512).Initial(AdaptiveMode.Off, 4096, 512));
            Assert.Equal(4096, legacy.Initial(AdaptiveMode.Off, 4096, 512, 4096));
        }

        [Fact]
        public void CeilingSurvivesSparseProtectionAndBudgetTrials()
        {
            using var blank = new Bitmap(2048, 128);
            var unlimited = new ResolutionPolicy(0);
            var limited = new ResolutionPolicy(768);
            Assert.Equal(2048, unlimited.Target(AdaptiveMode.Balanced, blank, "maintex", 0, 0, false, 2000, out _));
            Assert.Equal(768, limited.Target(AdaptiveMode.Balanced, blank, "maintex", 0, 0, false, 2000, out _));
            Assert.Equal(768, limited.Target(AdaptiveMode.Quality, blank, "maintex", 0, 4096, false, 0, out _));
            Assert.Equal(768, limited.Trial(AdaptiveMode.Balanced, "maintex", 512, 2048));
            Assert.Equal(512, limited.Trial(AdaptiveMode.Balanced, "normal", 512, 2048));
        }

        [Fact]
        public void QualityRetainsTheBalancedFineDetailFloor()
        {
            using var image = new Bitmap(2048, 256);
            for (int x = 0; x < image.Width; x += 113)
                for (int y = 0; y < image.Height; y++) image.SetPixel(x, y, Color.White);
            var policy = new ResolutionPolicy(0);
            int balanced = policy.Target(AdaptiveMode.Balanced, image, "maintex", 0, 0, false, 0, out string reason);
            Assert.Equal("alpha", reason);
            Assert.True(balanced > policy.Initial(AdaptiveMode.Balanced, image.Width, 0));
            Assert.True(policy.Target(AdaptiveMode.Quality, image, "maintex", 0, 0, false, 0, out _) >= balanced);
        }
    }
}

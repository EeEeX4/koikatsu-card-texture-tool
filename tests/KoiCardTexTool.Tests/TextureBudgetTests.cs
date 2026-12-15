using System;
using Xunit;

namespace KoiCardTexTool.Tests
{
    public sealed class TextureBudgetTests
    {
        static TexJob Job(long bytes, double gain = 0) => new TexJob
        {
            St = new TexStat { Fmt = "PNG", OutBytes = bytes },
            ErrorGain = gain
        };

        [Theory]
        [InlineData("orig", true)]
        [InlineData("PNG*", true)]
        [InlineData("JPEG*", true)]
        [InlineData("PNG", false)]
        [InlineData("JPEG", false)]
        public void RecognizesSourcePixelFallback(string format, bool expected)
        {
            var job = Job(100);
            job.St.Fmt = format;
            Assert.Equal(expected, TextureBudget.SourcePixels(job));
        }

        [Fact]
        public void RetryGrowsWithBudgetAndStaysBelowFullSize()
        {
            int last = 1024;
            for (int bytes = 0; bytes < 500; bytes++)
            {
                int size = TextureBudget.RetrySize(1024, 2048, 500, bytes);
                Assert.InRange(size, last, 2047);
                Assert.Equal(0, size % 32);
                last = size;
            }
            Assert.True(last > 1536);
            Assert.Equal(33, TextureBudget.RetrySize(32, 34, 3, 1));
        }

        [Fact]
        public void NoExtraEncodeIfRoundedTargetIsBaseline()
        {
            var original = Job(100);
            var jobs = new[] { original };
            var full = Job(100000, 3);
            full.Sample = new(1024, 2048, true, false, false, false);
            TextureBudget.Apply(jobs, new[] { full }, _ => throw new Exception(), _ => { }, null);
            Assert.Same(original, jobs[0]);
        }

        [Theory]
        [InlineData(2.5, 1056)]
        [InlineData(1.1, 1536)]
        public void UsesRemainingBudgetButChargesActualBytes(double gain, int expected)
        {
            var original = Job(100);
            var jobs = new[] { Job(100), original };
            var full = Job(200, gain);
            full.Sample = new(1024, 2048, true, false, false, false);
            TextureBudget.Apply(jobs, new[] { Job(145, 5), full }, i =>
            {
                Assert.Equal(1, i);
                Assert.Equal(expected, full.RetryEdge);
                return Job(106, 1);
            }, _ => { }, null);
            Assert.Same(original, jobs[1]);
            Assert.Contains("choice=base", original.Lines[0]);
        }

        [Fact]
        public void ExcludesKeptTexturesAndUsesLongTotals()
        {
            var keep = Job(4000);
            keep.St.Fmt = "keep";
            Assert.Equal(1_500_000_000L, TextureBudget.Allowance(new[] { keep, Job(3_000_000_001), Job(3_000_000_002) }));
        }

        [Fact]
        public void HigherGainPerByteWinsBeforeSmallerRetry()
        {
            var jobs = new[] { Job(100), Job(100) };
            var costly = Job(150, 5);
            var efficient = Job(120, 3);
            var mid = Job(130, 2);
            int calls = 0;
            TextureBudget.Apply(jobs, new[] { costly, efficient }, i =>
            {
                Assert.Equal(0, i);
                calls++;
                return mid;
            }, _ => { }, null);
            Assert.Equal(1, calls);
            Assert.Same(mid, jobs[0]);
            Assert.Same(efficient, jobs[1]);
        }

        [Fact]
        public void EqualScoresUseOriginalOrder()
        {
            var jobs = new[] { Job(100), Job(100) };
            var first = Job(150, 5);
            var second = Job(150, 5);
            TextureBudget.Apply(jobs, new[] { first, second }, _ => throw new Exception(), _ => { }, null);
            Assert.Same(first, jobs[0]);
            Assert.NotSame(second, jobs[1]);
        }

        [Fact]
        public void SavingsCanPayForAnotherTexture()
        {
            var jobs = new[] { Job(100), Job(100) };
            var paid = Job(165, 2);
            var cheap = Job(85, 1);
            TextureBudget.Apply(jobs, new[] { paid, cheap }, _ => throw new Exception(), _ => { }, null);
            Assert.Same(paid, jobs[0]);
            Assert.Same(cheap, jobs[1]);
        }

        [Theory]
        [InlineData(126, 1)]
        [InlineData(125, 0)]
        public void RejectsExpensiveOrUnhelpfulRetry(long bytes, double gain)
        {
            var original = Job(100);
            var jobs = new[] { original };
            TextureBudget.Apply(jobs, new[] { Job(200, 2) }, _ => Job(bytes, gain), _ => { }, null);
            Assert.Same(original, jobs[0]);
        }

        [Fact]
        public void CancellationStopsBeforeRetry()
        {
            Assert.Throws<OperationCanceledException>(() =>
                TextureBudget.Apply(new[] { Job(100) }, new[] { Job(180, 3) },
                    _ => throw new Exception(), _ => { }, () => true));
        }

        [Fact]
        public void RetriesCompeteWithinSameRemainingBudget()
        {
            var a = Job(100);
            var jobs = new[] { a, Job(100) };
            var b = Job(140, 3);
            TextureBudget.Apply(jobs, new[] { Job(180, 4), Job(180, 5) },
                i => i == 0 ? Job(140, 1) : b, _ => { }, null);
            Assert.Same(a, jobs[0]);
            Assert.Same(b, jobs[1]);
        }
    }
}

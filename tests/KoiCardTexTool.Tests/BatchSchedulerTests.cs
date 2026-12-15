using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Xunit;

namespace KoiCardTexTool.Tests
{
    public sealed class BatchSchedulerTests
    {
        static readonly WorkerBudget Budget = new(16, 24L << 30, 4, 4, 4);

        [Fact]
        public void PressureReducesTextureParallelismAndNeverStopsOneCard()
        {
            Assert.Equal(4, Budget.ForCard(30, 1024, 20L << 30).Textures);
            Assert.Equal(1, Budget.ForCard(30, 1024, 1L << 30).Textures);
            Assert.Equal(1, Budget.ForCard(30, int.MaxValue, 0).Textures);
            Assert.True(Budget.Estimate(int.MaxValue) > Budget.Limit(8L << 30));
            Assert.Equal(0, Budget.Limit(0));
        }

        [Fact]
        public void ExplicitBudgetConstrainsBothSchedulingLevels()
        {
            var small = new WorkerBudget(16, 24L << 30, 4, 4, 4, 128);
            Assert.Equal(128L << 20, small.Limit(long.MaxValue));
            Assert.Equal(1, small.ForCard(100, 0).Textures);
            int completed = 0;
            BatchScheduler.Run(128, small, _ => typeof(BatchSchedulerTests).Assembly.Location,
                i => Assert.Equal(i, Interlocked.Increment(ref completed) - 1), () => long.MaxValue);
            Assert.Equal(128, completed);
            Assert.Throws<ArgumentOutOfRangeException>(() => new ProcessingOptions(memoryMiB: 127));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ProcessingOptions(memoryMiB: 8193));
        }

        [Fact]
        public void LargeCardsShareTheDefaultBudgetWithoutAdmittingFourAtOnce()
        {
            long cost = Budget.Estimate(205 << 20);
            Assert.InRange(Budget.Limit(long.MaxValue), 2 * cost, 4 * cost - 1);
            Assert.True(Budget.Limit(2L << 30) < cost);
        }

        [Fact]
        public void LowMemoryDrainsRunningWorkBeforeStartingNextCard()
        {
            int done = 0;
            string file = typeof(BatchSchedulerTests).Assembly.Location;
            BatchScheduler.Run(9, Budget, _ => file, index =>
            {
                Assert.Equal(index, Volatile.Read(ref done));
                Interlocked.Increment(ref done);
            }, () => 0);
            Assert.Equal(9, done);
        }

        [Fact]
        public void CanResumeParallelWorkWhenMemoryRecovers()
        {
            int reads = 0;
            int completed = 0;
            using var pair = new CountdownEvent(2);
            string file = typeof(BatchSchedulerTests).Assembly.Location;
            BatchScheduler.Run(3, Budget, _ => file, index =>
            {
                if (index == 0) { Volatile.Write(ref completed, 1); return; }
                Assert.Equal(1, Volatile.Read(ref completed));
                pair.Signal();
                Assert.True(pair.Wait(TimeSpan.FromSeconds(10)));
            }, () => ++reads == 1 ? 0 : long.MaxValue);
            Assert.True(reads >= 2);
        }

        [Fact]
        public void MissingInputStillReachesPerCardErrorHandling()
        {
            int[] hits = new int[12];
            string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
            BatchScheduler.Run(hits.Length, Budget, _ => missing,
                index => Interlocked.Increment(ref hits[index]), () => long.MaxValue);
            Assert.All(hits, value => Assert.Equal(1, value));
        }

        [Fact]
        public void GuidedMatchesPreviousBgraBytesIncludingAlpha()
        {
            const int w = 17, h = 13;
            using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var rectangle = new Rectangle(0, 0, w, h);
            byte[] bytes = new byte[w * h * 4];
            new Random(123).NextBytes(bytes);
            var data = bitmap.LockBits(rectangle, ImageLockMode.WriteOnly, bitmap.PixelFormat);
            try { Marshal.Copy(bytes, 0, data.Scan0, bytes.Length); }
            finally { bitmap.UnlockBits(data); }

            Resample.Guided(bitmap, 3, 0.01);
            data = bitmap.LockBits(rectangle, ImageLockMode.ReadOnly, bitmap.PixelFormat);
            try { Marshal.Copy(data.Scan0, bytes, 0, bytes.Length); }
            finally { bitmap.UnlockBits(data); }
            Assert.Equal("1A9018637E970CAEE1A3C573BCB2DD6492AD750403D11EAA15340040D4AA8188",
                Convert.ToHexString(SHA256.HashData(bytes)));
        }
    }
}

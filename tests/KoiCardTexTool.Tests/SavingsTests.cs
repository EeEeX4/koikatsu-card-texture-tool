using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace KoiCardTexTool.Tests
{
    public sealed class SavingsTests
    {
        [Theory]
        [InlineData(true, 1)]
        [InlineData(true, 2)]
        [InlineData(true, 3)]
        [InlineData(false, 1)]
        [InlineData(false, 2)]
        [InlineData(false, 3)]
        public void PreviewMatchesWriteWithoutCreatingOutput(bool outfit, int mode)
        {
            var folder = Directory.CreateTempSubdirectory("kksavings-");
            try
            {
                var source = Path.Combine(folder.FullName, "input.png");
                var dest = Path.Combine(folder.FullName, "output.png");
                var original = CardIntegrationTests.MakeCard(outfit, out _);
                File.WriteAllBytes(source, original);
                RepackResult Run(bool preview, Func<bool> cancel = null) =>
                    TexTool.Repack(new ProcessingOptions(adaptive: (AdaptiveMode)mode), source, dest, null,
                        8, "auto", 90, 8, null, true, null, null, 0, null, null, cancel, preview);
                Assert.Equal(5, Run(true, () => true).Rc);
                var result = Run(true);
                Assert.Equal(0, result.Rc);
                Assert.Single(folder.GetFiles());
                Assert.Equal(0, Run(false).Rc);
                Assert.Equal(new FileInfo(dest).Length, result.CardAfter);
                Assert.Equal(original, File.ReadAllBytes(source));
            }
            finally { folder.Delete(true); }
        }

        [Fact]
        public void JointAllocationMatchesExhaustiveSearch()
        {
            var rng = new Random(42);
            for (int pass = 0; pass < 100; pass++)
            {
                var jobs = new TexJob[5];
                var baseJobs = new TexJob[5];
                var full = new List<TextureBudget.Offer>();
                var mids = new List<TextureBudget.Offer>();
                for (int i = 0; i < jobs.Length; i++)
                {
                    jobs[i] = baseJobs[i] = Job(100, 0);
                    void Add(List<TextureBudget.Offer> list, int cost, double gain) =>
                        list.Add(new TextureBudget.Offer(i, Job(100 + cost, gain), cost, gain));
                    Add(full, rng.Next(-5, 90), rng.Next(1, 20));
                    Add(mids, rng.Next(-5, 55), rng.Next(1, 15));
                }
                long left = TextureBudget.Improve(jobs, baseJobs, full, mids, 100, 100, null);
                double best = 0;
                void Search(int i, long cost, double gain)
                {
                    if (i == jobs.Length) { if (cost <= 100) best = Math.Max(gain, best); return; }
                    Search(i+1, cost, gain);
                    Search(i+1, cost + full[i].Cost, gain + full[i].Gain);
                    Search(i+1, cost + mids[i].Cost, gain + mids[i].Gain);
                }
                Search(0, 0, 0);
                double actual = 0;
                long spent = 0;
                foreach (var job in jobs) { actual += job.ErrorGain; spent += job.St.OutBytes - 100; }
                Assert.Equal(best, actual);
                Assert.Equal(100 - spent, left);
                Assert.True(left >= 0);
            }
        }

        static TexJob Job(long bytes, double gain) => new TexJob
            { St = new TexStat { Fmt = "PNG", OutBytes = bytes }, ErrorGain = gain };
    }
}

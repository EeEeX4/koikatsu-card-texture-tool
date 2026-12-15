using System;

namespace KoiCardTexTool
{
    internal static class TextureScheduler
    {
        internal static TexJob[] Run(int total, int texN, Func<int, Func<bool>, TexJob> process,
                                     Action<int, int> progress, Func<bool> cancel)
        {
            var jobs = new TexJob[total];
            int done = 0;
            int stopped = 0;
            bool Cancelled()
            {
                if (System.Threading.Volatile.Read(ref stopped) != 0) return true;
                if (cancel?.Invoke() != true) return false;
                System.Threading.Interlocked.Exchange(ref stopped, 1);
                return true;
            }

            void RunJob(int index)
            {
                if (Cancelled()) return;
                var job = process(index, Cancelled);
                if (job == null) return;
                jobs[index] = job;
                if (progress != null)
                    lock (jobs)
                        if (!Cancelled()) progress(++done, total);
            }
            if (texN > 1)
                System.Threading.Tasks.Parallel.For(0, total,
                    new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = texN },
                    (index, loop) => { RunJob(index); if (Cancelled()) loop.Stop(); });
            else
                for (int i = 0; i < total && !Cancelled(); i++) RunJob(i);

            if (Cancelled() || Array.IndexOf(jobs, null) >= 0)
                throw new OperationCanceledException();

            return jobs;
        }
    }
}

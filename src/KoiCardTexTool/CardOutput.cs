using System;
using System.Collections.Generic;
using System.IO;

namespace KoiCardTexTool
{
    internal static class CardOutput
    {
        internal static bool Same(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        internal static void CheckBatch(IEnumerable<string> inputs, IEnumerable<string> outputs)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var input in inputs) paths.Add(Path.GetFullPath(input));
            foreach (var output in outputs)
                if (!paths.Add(Path.GetFullPath(output)))
                    throw new IOException("输出路径与输入卡或其他输出冲突：" + output);
        }

        internal static void Write(string path, byte[] data, Func<bool> cancel = null) =>
            Write(path, new CardWritePlan(data), cancel, null);

        internal static void Write(string path, CardWritePlan plan, Func<bool> cancel,
                                   Action<Stream> verify, bool overwrite = true)
        {
            string target = Path.GetFullPath(path);
            string dir = Path.GetDirectoryName(target);
            Directory.CreateDirectory(dir);
            string tmp = Path.Combine(dir, ".kk-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool created = false;
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    created = true;
                    plan.Transfer(fs, cancel);
                    fs.Flush(true);
                    fs.Position = 0;
                    plan.Compare(fs, cancel);
                    fs.Position = 0;
                    verify?.Invoke(fs);
                }
                if (cancel?.Invoke() == true) throw new OperationCanceledException();
                File.Move(tmp, target, overwrite);
                created = false;
            }
            finally
            {
                if (created) File.Delete(tmp);
            }
        }
    }
}

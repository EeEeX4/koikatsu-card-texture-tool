using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KKCardWorker;

internal static class Program
{
    static readonly UTF8Encoding Utf8 = new(false, true);
    const int IdleMilliseconds = 120_000;

    internal static async Task<int> Main(string[] args)
    {
        if (args.Length != 2 || args[0] != "--pipe" || !ValidName(args[1]))
        {
            Console.Error.WriteLine("Usage: KKCardWorker.exe --pipe NAME");
            return 2;
        }
        try
        {
            while (true)
            {
                using var pipe = new NamedPipeServerStream(args[1], PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly |
                    PipeOptions.FirstPipeInstance);
                using var idle = new CancellationTokenSource(IdleMilliseconds);
                try { await pipe.WaitForConnectionAsync(idle.Token); }
                catch (OperationCanceledException) { return 0; }
                // A client may close its end while the writer is being disposed.
                // Keep listening for the next independent request.
                try { await Serve(pipe); }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    static bool ValidName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128) return false;
        foreach (char c in name)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) return false;
        return true;
    }

    static string Encode(string text) => Convert.ToBase64String(Utf8.GetBytes(text ?? ""));
    static string Decode(string text) => Utf8.GetString(Convert.FromBase64String(text));

    static async Task Serve(NamedPipeServerStream pipe)
    {
        using var reader = new StreamReader(pipe, Utf8, false, 4096, leaveOpen: true);
        using var writer = new StreamWriter(pipe, Utf8, 4096, leaveOpen: true) { AutoFlush = true };
        using var readTimeout = new CancellationTokenSource(15_000);
        bool disconnected = false;
        int last = -1;
        void Send(string line)
        {
            if (disconnected) return;
            try { writer.WriteLine(line); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            { disconnected = true; }
        }
        void Progress(int percent, string message)
        {
            if (percent <= last) return;
            last = percent;
            Send($"P\t{percent}\t{Encode(message)}");
        }
        try
        {
            var line = await reader.ReadLineAsync(readTimeout.Token);
            if (line == null) return;
            if (line.Length > 65536) throw new InvalidDataException("请求过长");
            var parts = line.Split('\t');
            bool custom = parts.Length == 5 && parts[0] == "C2" && parts[1] == "custom";
            if (!custom && (parts.Length != 4 || parts[0] != "C1")) throw new InvalidDataException("请求格式错误");
            var mode = parts[1] switch
            {
                "custom" when custom => KoiCardTexTool.AdaptiveMode.Off,
                "compact" => KoiCardTexTool.AdaptiveMode.Compact,
                "balanced" => KoiCardTexTool.AdaptiveMode.Balanced,
                "quality" => KoiCardTexTool.AdaptiveMode.Quality,
                _ => throw new InvalidDataException("未知压缩档位")
            };
            string input = Decode(parts[2]), output = Decode(parts[3]);
            string result = CardJob.Run(input, output, mode, Progress, () => disconnected, custom ? Decode(parts[4]) : null);
            Send("OK\t" + Encode(result));
        }
        catch (Exception ex)
        {
            Send("ERR\t" + Encode(ex is OperationCanceledException ? "请求已取消或超时" : ex.Message));
        }
    }
}

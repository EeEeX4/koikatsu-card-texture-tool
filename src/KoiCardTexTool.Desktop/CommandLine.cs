using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace KoiCardTexTool
{
    static class CommandLine
    {
        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(int pid);
        const int ATTACH_PARENT_PROCESS = -1;
        internal static int Run(string[] args)
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            HookConsole();
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            return Execute(args, Console.Out);
        }

        /// <summary>WinExe 没有自己的控制台：AttachConsole 之后 stdout 句柄可能仍是无效的，
        /// 这时 Console.WriteLine 会静默丢弃（这就是"CLI 什么都不打印"的原因）。
        /// 重新用 Console.OpenStandardOutput() 包一个 stream 就能写出来了。</summary>
        static void HookConsole()
        {
            try
            {
                var so = Console.OpenStandardOutput();
                // 句柄无效时 OpenStandardOutput 返回 Stream.Null —— 千万别拿它去 SetOut，
                // 否则后面所有 Console.WriteLine 都会被静默吞掉。
                if (so != null && so != Stream.Null)
                    Console.SetOut(new StreamWriter(so, new UTF8Encoding(false)) { AutoFlush = true });
            }
            catch { }
            try
            {
                var se = Console.OpenStandardError();
                if (se != null && se != Stream.Null)
                    Console.SetError(new StreamWriter(se, new UTF8Encoding(false)) { AutoFlush = true });
            }
            catch { }
        }

        delegate int Handler(List<string> args, CliOutput cli);

        static Handler Resolve(string command) => command?.ToLowerInvariant() switch
        {
            "check" or "repair-length" => CardCommands.Check,
            "scan" => CardCommands.Scan,
            "extract" => FileCommands.Extract,
            "delete" => FileCommands.Delete,
            "blk" => CardCommands.Blk,
            "jpegopt" => ImageCommands.OptimizeJpeg,
            "pngre" => ImageCommands.PngRe,
            "pngtest" => ImageCommands.PngTest,
            "chara" => CardCommands.InspectCharacter,
            "parts" => PresetCommands.Parts,
            "preset" => PresetCommands.Preset,
            "compress" => CompressionCommands.Compress,
            "batch" => BatchCommand.Run,
            "info" => CardCommands.Info,
            "hdrtest" => ImageCommands.HdrTest,
            "help" or "-h" or "--help" => (_, cli) => cli.Usage(),
            _ => null
        };

        internal static bool IsCommand(string command) => Resolve(command) != null;

        static bool IsPngPath(string path) =>
            Path.GetExtension(Path.GetFullPath(path).TrimEnd(' ', '.')).Equals(".png", StringComparison.OrdinalIgnoreCase);

        internal static IEnumerable<string> NamedInputs(List<string> args)
        {
            foreach (string arg in args)
                if (arg.StartsWith("plan=", StringComparison.OrdinalIgnoreCase) ||
                    arg.StartsWith("preset=", StringComparison.OrdinalIgnoreCase))
                {
                    string path = arg[(arg.IndexOf('=') + 1)..];
                    if (path.Length != 0) yield return path;
                }
        }

        // OpenLog truncates an existing file. Check named inputs before parsing them.
        static bool LogConflicts(List<string> args, string log)
        {
            if (IsPngPath(log)) return true;
            foreach (string arg in args)
                if (File.Exists(arg) && CardOutput.Same(arg, log)) return true;
            foreach (string path in NamedInputs(args))
                if (CardOutput.Same(path, log)) return true;
            return args.Count >= 3 && args[0].ToLowerInvariant() is
                ("compress" or "batch" or "repair-length" or "preset" or "delete" or "extract" or "pngre" or "jpegopt" or "hdrtest")
                && CardOutput.Same(args[2], log);
        }

        internal static int Execute(string[] argv, TextWriter output)
        {
            using var cli = new CliOutput(output);
            var a = new List<string>(argv);
            try
            {
                string logFile = null;
                for (int i = a.Count - 1; i >= 0; i--)
                    if (a[i].StartsWith("log=", StringComparison.OrdinalIgnoreCase))
                    {
                        logFile = a[i].Substring(4);
                        a.RemoveAt(i);
                    }
                if (a.Count >= 3)
                {
                    string command = a[0].ToLowerInvariant();
                    if (command == "preset" && IsPngPath(a[2]))
                    { cli.W("预设导出为 JSON，请另选 .json 文件，不能写入 PNG 卡片。"); return 1; }
                    if (command is "preset" or "pngre" or "jpegopt" or "hdrtest" && CardOutput.Same(a[1], a[2]))
                    { cli.W("输出不能覆盖输入文件。"); return 1; }
                    if (command is "compress" or "pngre")
                        foreach (string path in NamedInputs(a))
                            if (CardOutput.Same(path, a[2]))
                            { cli.W("输出不能覆盖方案或预设文件。"); return 1; }
                }
                if (logFile != null)
                {
                    if (LogConflicts(a, logFile))
                    { cli.W("日志路径不能与卡片、预设、输入或输出文件相同"); return 1; }
                    cli.OpenLog(logFile);
                }
                if (a.Count == 0) return cli.Usage();
                return Resolve(a[0])?.Invoke(a, cli) ?? cli.Usage();
            }
            catch (Exception ex)
            {
                cli.W("[X] " + ex.Message);
                return 2;
            }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Windows;

namespace KoiCardTexTool.Desktop;

internal static class Entry
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--pipe")
            return KKCardWorker.Program.Main(args).GetAwaiter().GetResult();
        if (args.Length > 0 && CommandLine.IsCommand(args[0])) return CommandLine.Run(args);
        if (args.Length > 0 && (args[0].StartsWith("-", StringComparison.Ordinal) ||
            !args.Any(path => File.Exists(path) || Directory.Exists(path))))
        {
            CommandLine.Run(["help"]);
            return 1;
        }
        return new Application().Run(new MainWindow(args, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KoiCardTexTool", "workspace.json")));
    }
}

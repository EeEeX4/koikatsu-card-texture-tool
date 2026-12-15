using System;
using System.Windows;

namespace KoiCardTexTool.Desktop;

internal static class Entry
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            if (args[0].Equals("--classic", StringComparison.OrdinalIgnoreCase))
                return Program.Main(args[1..]);
            if (Program.IsCommand(args[0])) return Program.Main(args);
        }
        return new Application().Run(new MainWindow(args));
    }
}

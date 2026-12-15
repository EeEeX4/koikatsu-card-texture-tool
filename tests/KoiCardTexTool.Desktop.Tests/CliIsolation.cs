using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using KoiCardTexTool;

internal static class CliIsolation
{
    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Run(string root, string sample)
    {
        using var sink = new CliOutput(TextWriter.Null);
        var defaults = new ProcessingOptions();
        var custom = CliProcessingOptions.Parse(["own=0", "ownmax=2048", "pnga=0", "jpegopt=0",
            "sharpenpct=80", "sharpcas=0", "alphasharp=0", "copyskips=1", "forcejpg=MainTex, mask",
            "up=2", "upkernel=nearest", "premul=0"], defaults, sink);
        Require(!custom.ProtectOwn && custom.ProtectOwnMax == 2048 && !custom.UseGrayAlpha &&
            !custom.OptimizeJpeg && custom.SharpenPct == 80 && custom.SharpMode == "edge" &&
            !custom.SharpenAlpha && custom.CopySkipped && !custom.Premul && custom.UpGlobal == 2 &&
            custom.UpKernel == "nearest" && custom.ForceJpgClasses.SetEquals(["maintex", "mask"]),
            "CLI switches");
        Require(defaults == new ProcessingOptions() && defaults.ForceJpgClasses.Count == 0,
            "CLI modified defaults");

        void Compress(string id, bool protect)
        {
            var path = Path.Combine(root, id + ".png");
            var log = Path.Combine(root, id + ".txt");
            using var writer = new StringWriter();
            int rc = CommandLine.Execute(["compress", sample, path, "256", "png", "90", "256",
                protect ? "own=1" : "own=0", "log=" + log], writer);
            Require(rc == 0 && writer.ToString().Length > 0 && File.ReadAllText(log) == writer.ToString(),
                "CLI log isolation " + writer);
            var bytes = CardDocument.Open(File.ReadAllBytes(path)).Texture(1L);
            using var stream = new MemoryStream(bytes);
            using var image = Image.FromStream(stream);
            Require(image.Width == (protect ? 768 : 256), "CLI own= isolation " + image.Width);
        }
        Parallel.Invoke(() => Compress("protected", true), () => Compress("resized", false));
        Require(new ProcessingOptions() == defaults, "Compression leaked options");

        foreach (string value in new[] { "0", "127", "8193", "bad", "128" })
        {
            using var writer = new StringWriter();
            string[] args = value == "128" ? ["batch", root, "memorymb=128", "memorymb=256"]
                : ["batch", root, "memorymb=" + value];
            Require(CommandLine.Execute(args, writer) == 2 && writer.ToString().Contains("memorymb"),
                "Invalid or duplicate memory budget");
        }
        var batch = Path.Combine(root, "results");
        using var report = new StringWriter();
        Require(CommandLine.Execute(["batch", root, batch, "jobs=4", "memorymb=128", "own=0",
            "adaptive=balanced", "texjobs=2"], report) == 0 && Directory.GetFiles(batch, "*.png").Length == 2,
            "Low memory batch " + report);
        Require(CommandLine.Execute(["compress", sample, Path.Combine(root, "default.png"), "own=0",
            "adaptive=compact"], TextWriter.Null) == 0, "Named flags without positional limits");
        Console.WriteLine("Checked concurrent CLI settings, log isolation and batch memory limits");
    }
}

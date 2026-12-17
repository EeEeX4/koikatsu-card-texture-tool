using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KoiCardTexTool;

internal static class CliIsolation
{
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool CreateHardLink(string link, string existing, IntPtr securityAttributes);

    static void CheckOutputSafety(string root, string sample, string plan)
    {
        string original = Path.Combine(root, "safety.png");
        File.Copy(sample, original);
        string alias = Path.Combine(root, "alias.txt");
        Require(CreateHardLink(alias, plan, IntPtr.Zero), "unable to prepare hard link fixture");
        var before = File.ReadAllBytes(original);
        var config = File.ReadAllBytes(plan);
        string bad = Path.Combine(root, "not-a-card.bin");
        File.WriteAllText(bad, "invalid");
        string target = Path.Combine(root, "should-not-exist.png");
        string[][] conflicts =
        [
            ["preset", original, original],
            ["preset", sample, original],
            ["check", sample, "log=" + original + "."],
            ["check", sample, "log=" + alias],
            ["pngre", original, original],
            ["compress", sample, plan, "plan=" + plan],
            ["compress", bad, plan, "copyskips=1", "preset=" + plan],
            ["compress", bad, target, "copyskips=1", "preset=" + plan, "log=" + alias]
        ];
        foreach (var args in conflicts)
        {
            Require(CommandLine.Execute(args, TextWriter.Null) != 0, "Accepted conflicting " + args[0]);
            Require(File.ReadAllBytes(original).AsSpan().SequenceEqual(before) &&
                File.ReadAllBytes(plan).AsSpan().SequenceEqual(config) && !File.Exists(target),
                "Modified a protected path " + args[0]);
        }
        File.Delete(alias);
        using var scan = new StringWriter();
        Require(CommandLine.Execute(["scan", bad, original], scan) != 0 &&
            scan.ToString().Contains("safety.png") && scan.ToString().Contains("扫描失败 1 项"),
            "Scan must report errors and continue with valid siblings");
        Require(CommandLine.Execute(["scan", original], TextWriter.Null) == 0, "Valid scan failed");
        Console.WriteLine("Checked CLI path conflicts, hard-linked logs and scan exit codes");
    }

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
        var plan = Path.Combine(root, "options.json");
        const string original = "{\"maintex\":{\"format\":\"png\",\"size\":256}}";
        File.WriteAllText(plan, original);
        foreach (string flag in new[] { "plan=", "PRESET=" })
        {
            int rc = CommandLine.Execute(["compress", sample, Path.Combine(root, "unused.png"),
                flag + plan, "log=" + Path.Combine(root, ".", "options.json")], TextWriter.Null);
            Require(rc == 1 && File.ReadAllText(plan) == original, "Log overwrote processing config");
        }
        CheckOutputSafety(root, sample, plan);
        var newPlan = Path.Combine(root, "new.json");
        Require(CommandLine.Execute(["preset", sample, newPlan, "log=" + newPlan], TextWriter.Null) == 1 &&
            !File.Exists(newPlan), "log created in place of output");
        var input = Directory.CreateDirectory(Path.Combine(root, "mixed"));
        string Add(string folder, byte[] bytes)
        {
            string file = Path.Combine(input.CreateSubdirectory(folder).FullName, "item.png");
            File.WriteAllBytes(file, bytes);
            return file;
        }
        var fixture = SampleCard.Create();
        Add("a", fixture);
        Add("b", []);
        Add("c", fixture[..31]);
        Add("d", fixture);
        string ignored = Add("generated", fixture);
        TexTool.MarkOut(Path.GetDirectoryName(ignored));
        var blocked = Path.Combine(root, "mixed-out");
        Directory.CreateDirectory(Path.Combine(blocked, "a", "item[zip].png"));
        using var mixed = new StringWriter();
        int exit = CommandLine.Execute(["batch", input.FullName, blocked, "jobs=3"], mixed);
        string log = mixed.ToString();
        Require(exit == 1 && log.Contains("[进度] 1/4") && log.Contains("[进度] 4/4") &&
            log.Contains("成功 1 张，跳过 0 张，失败 3 张") && log.Contains(Path.Combine("b", "item.png")) &&
            log.Contains(Path.Combine("c", "item.png")) && File.Exists(Path.Combine(blocked, "d", "item[zip].png")) &&
            Directory.GetFiles(blocked, "*.tmp", SearchOption.AllDirectories).Length == 0, "mixed batch " + log);
        var source = Directory.CreateDirectory(Path.Combine(root, "copy-invalid"));
        var copyDir = Path.Combine(root, "copied-inputs");
        byte[] plain = fixture[..Card.PngEnd(fixture)];
        string png = Path.Combine(source.FullName, "plain.png");
        File.WriteAllBytes(png, plain);
        string shortCard = Path.Combine(source.FullName, "short.png");
        File.WriteAllBytes(shortCard, fixture[..^8]);
        using var copyLog = new StringWriter();
        string single = Path.Combine(root, "single-copy.png");
        Require(CommandLine.Execute(["compress", png, single], TextWriter.Null) != 0 &&
            !File.Exists(single), "default accepted a plain PNG");
        Require(CommandLine.Execute(["compress", png, single, "copyskips=1"], copyLog) == 0 &&
            File.ReadAllBytes(single).AsSpan().SequenceEqual(plain) && !copyLog.ToString().Contains("校验通过"),
            "copy reported as validated compression");
        using var copyReport = new StringWriter();
        Require(CommandLine.Execute(["batch", source.FullName, copyDir, "copyskips=1"], copyReport) == 0 &&
            copyReport.ToString().Contains("成功 0 张") && copyReport.ToString().Contains("原样复制 2 张") &&
            File.ReadAllBytes(Path.Combine(copyDir, "short[zip].png")).AsSpan().SequenceEqual(fixture.AsSpan()[..^8]),
            "copy-only batch altered input or counted savings");
        Require(CommandLine.Execute(["compress", png, single, "copyskips=1"], TextWriter.Null) == 0,
            "repeat unchanged copy failed");
        Require(CommandLine.Execute(["compress", shortCard, single, "copyskips=1"], TextWriter.Null) != 0 &&
            File.ReadAllBytes(single).AsSpan().SequenceEqual(plain), "copy replaced different output");
        Require(CommandLine.Execute(["compress", shortCard, copyDir, "copyskips=1"], TextWriter.Null) != 0,
            "copy ignored write failure");

        string changed = Path.Combine(root, "edited-during-compress.png");
        string empty = Path.Combine(root, "must-remain-empty");
        File.WriteAllBytes(changed, fixture);
        var info = new FileInfo(changed);
        var item = new KoiCardTexTool.Desktop.CardItem(changed, info.Length, info.LastWriteTimeUtc,
            KoiCardTexTool.Desktop.CardCover.Inspect(changed));
        bool edited = false;
        try
        {
            KoiCardTexTool.Desktop.EngineService.Compress(changed, empty, 2, 0, 90, false, default,
                progress: (_, _, _) =>
                {
                    if (edited) return;
                    File.AppendAllText(changed, "edited");
                    edited = true;
                }, verifySource: item.CheckSource);
            throw new InvalidOperationException("Published a stale card");
        }
        catch (IOException) when (edited) { }
        Require(Directory.GetFiles(empty).Length == 0, "changed source left staged files");
        Console.WriteLine("Checked log path conflicts, mixed batch progress, relative paths and write failure");
        Console.WriteLine("Checked concurrent CLI settings, log isolation and batch memory limits");
    }
}

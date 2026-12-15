using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace KoiCardTexTool.Desktop;

internal sealed record RunResult(string Output, long Bytes, IReadOnlyList<DetailRow> Rows);
internal sealed record DetailRow(string Id, string Kind, string Before, string After, string Format,
    long InputBytes, long OutputBytes, long Saved, string Protection, string Decision, double? Mae);

internal sealed class EngineService
{
    internal static IReadOnlyList<string> Discover(IEnumerable<string> paths, bool recursive, CancellationToken token = default)
    {
        var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        foreach (var item in paths)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            var path = Path.GetFullPath(item);
            if (Directory.Exists(path))
                foreach (var file in Directory.EnumerateFiles(path, "*.png", options))
                {
                    token.ThrowIfCancellationRequested();
                    files.Add(file);
                }
            else if (File.Exists(path) && Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
                files.Add(path);
        }
        return files.ToArray();
    }

    private static ProcessingOptions Settings(int mode, bool own, int edge, IReadOnlyDictionary<long, TextureOverride> overrides)
    {
        if (mode is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(mode));
        if (mode == 0 && edge <= 0) throw new ArgumentOutOfRangeException(nameof(edge));
        return new ProcessingOptions((AdaptiveMode)mode, mode != 0 && own, edge, overrides);
    }

    private static Dictionary<string, Rule> Plan(int edge, int quality)
    {
        if (edge < 0) throw new ArgumentOutOfRangeException(nameof(edge));
        if (quality is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(quality));
        return Classes.Order.ToDictionary(key => key, _ => new Rule("auto", edge) { Up = 0 });
    }

    internal static long[] Preview(string path, int edge, int quality, bool own, CancellationToken token,
        IReadOnlyDictionary<long, TextureOverride> overrides = null, Action<int, int, int> progress = null)
    {
        token.ThrowIfCancellationRequested();
        return TexTool.CompareSizes(path, Plan(edge, quality), quality, 0, Settings((int)AdaptiveMode.Compact, own, edge, overrides), null, token, out _, progress)
            .Select(result => result.CardAfter).ToArray();
    }

    internal static RunResult Compress(string path, string outputDirectory, int mode, int edge,
        int quality, bool own, CancellationToken token,
        IReadOnlyDictionary<long, TextureOverride> overrides = null, Action<int, int, int> progress = null)
    {
        token.ThrowIfCancellationRequested();
        var settings = Settings(mode, own, edge, overrides);
        var plan = Plan(edge, quality);
        var directory = Directory.CreateDirectory(outputDirectory).FullName;
        var stem = Path.GetFileNameWithoutExtension(path) + "_compressed";
        var staged = Path.Combine(directory, $".kk-{Guid.NewGuid():N}.tmp");
        bool Cancelled() => token.IsCancellationRequested;
        try
        {
            var result = TexTool.RepackPrepared(settings, path, staged, plan, 1024, "auto", quality, 1024,
                null, true, null, null, 0, null,
                progress == null ? null : (done, total) => progress(0, done, total), Cancelled);
            token.ThrowIfCancellationRequested();
            if (result.Rc == 5) throw new OperationCanceledException(token);
            if (result.Rc != 0 || result.Copied)
                throw new InvalidDataException(string.IsNullOrWhiteSpace(result.Reason) ? "没有可压缩的贴图" : result.Reason);
            if (!result.Verified(out _) || new FileInfo(staged).Length != result.CardAfter)
                throw new InvalidDataException("输出卡校验失败");
            var check = CardDiagnostics.Inspect(staged, null, _ => { }, Cancelled);
            token.ThrowIfCancellationRequested();
            if (check.Code != 0) throw new InvalidDataException(check.Error ?? "输出卡结构异常");
            var rows = result.Stats.Select(s => new DetailRow(s.Id?.ToString() ?? "", Classes.Short(s.Cls), s.Before,
                s.After, s.Fmt is "keep" or "orig" ? s.SourceFormat ?? s.Fmt : s.Fmt.TrimEnd('*'),
                s.InBytes, s.OutBytes, s.InBytes - s.OutBytes, s.Protection switch
                {
                    "mesh" => "密集镂空",
                    "alpha" => "透明细线",
                    "ink" => "明暗细线",
                    _ => "—"
                }, Decision(s, mode, settings), s.EncodedMae)).ToArray();

            // Publish only after validation. A concurrent writer can win any individual name.
            for (int i = 1; ; i++)
            {
                token.ThrowIfCancellationRequested();
                var output = Path.Combine(directory, i == 1 ? $"{stem}.png" : $"{stem}_{i}.png");
                if (CardOutput.Same(path, output) || Path.Exists(output)) continue;
                try { File.Move(staged, output, overwrite: false); }
                catch (IOException) when (Path.Exists(output)) { continue; }
                return new RunResult(output, result.CardAfter, rows);
            }
        }
        finally { File.Delete(staged); }
    }

    private static string Decision(TexStat stat, int mode, ProcessingOptions settings)
    {
        var rule = settings.OverrideFor(stat.Id);
        if (rule.Format == null || stat.Choice == "unsupported") return Explain(stat, mode, settings.Resolution.Limit);
        if (rule.Format == "keep") return "逐张保留原始字节（豁免上限）";
        int edge = settings.SizingFor(rule).Limit;
        string format = rule.Format == "auto" ? "自动" : stat.SourceFormat == "HDR" ? "保留 HDR" : "PNG";
        string limit = rule.Limit > 0 ? $" ≤ {edge}px" : "";
        return Texts.F("SpecialFormat", Texts.T(format), limit, Texts.T(Explain(stat, mode, edge)));
    }

    private static string Explain(TexStat stat, int mode, int edge) => stat.Choice switch
    {
        "failed" => "解码失败，保留原图",
        "unsupported" => "不支持的格式",
        "base" => "预算分配后保留初选",
        "full" => "采用较大候选",
        "retry" => "采用中间尺寸",
        "error" => "编码后收益不足",
        "source" => "保留源像素",
        _ when stat.Fmt == "keep" => "按规则保留",
        _ when stat.Fmt == "orig" => "沿用原数据",
        _ when stat.Fmt.EndsWith('*') => "保留源像素",
        _ when mode == 0 => "固定上限",
        _ when edge > 0 && stat.Before != stat.After &&
            (stat.After.StartsWith($"{edge}x") || stat.After.EndsWith($"x{edge}")) => "达到手动上限",
        _ when stat.Before == stat.After => "原尺寸重编码",
        _ => "逐图自动选择"
    };

    internal static string Check(string path, CancellationToken token = default)
    {
        var messages = new List<string>();
        var result = CardDiagnostics.Inspect(path, null, messages.Add, () => token.IsCancellationRequested);
        token.ThrowIfCancellationRequested();
        var message = string.Join(Environment.NewLine, messages);
        return result.Code switch
        {
            0 => message,
            7 => throw new IOException(message),
            _ => throw new InvalidDataException(message)
        };
    }
}

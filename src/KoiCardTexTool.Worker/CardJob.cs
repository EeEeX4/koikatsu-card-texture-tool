using System;
using System.IO;
using System.Linq;
using KoiCardTexTool;

namespace KKCardWorker;

internal static class CardJob
{
    internal static string Run(string input, string output, AdaptiveMode mode,
        Action<int, string> progress, Func<bool> cancelled, string profile)
    {
        if (!Path.IsPathFullyQualified(input) || !Path.IsPathFullyQualified(output))
            throw new InvalidDataException("必须使用绝对路径");
        input = Path.GetFullPath(input);
        output = Path.GetFullPath(output);
        if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(input), ".png", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(output), ".png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("输入和输出必须是不同的 PNG 文件");
        if (Path.Exists(output)) throw new IOException("输出文件已存在");
        string directory = Path.GetDirectoryName(output);
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("输出目录不存在");
        string stage = Path.Combine(directory, ".kk-worker-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            progress(0, "读取输入快照");
            // Hold a read-only handle throughout the operation to prevent changes to the snapshot.
            using var stream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > Array.MaxLength) throw new InvalidDataException("输入卡超过支持的大小");
            var snapshot = new byte[(int)stream.Length];
            stream.ReadExactly(snapshot);
            if (cancelled()) throw new OperationCanceledException();
            var document = CardDocument.Open(snapshot);
            var cache = new TextureFingerprintCache();
            var inputHashes = cache.ReadHashes(document);
            var protectedTextures = cache.FindProtected(inputHashes);
            if (inputHashes.Count > 0 && protectedTextures.Count == inputHashes.Count)
                throw new InvalidDataException("全部贴图均已处理，已保留原卡");
            int edge = 0, quality = 90;
            bool own = false;
            if (profile != null)
            {
                progress(2, "匹配桌面预设");
                var config = KoiCardTexTool.Worker.DesktopProfile.Apply(profile, snapshot, protectedTextures);
                mode = (AdaptiveMode)config.Mode;
                edge = config.Mode == 0 ? config.FixedEdge : config.LimitEnabled ? config.Limit : 0;
                quality = config.Quality;
                own = config.Mode != 0 && config.Own;
                progress(4, $"桌面预设 · JPEG {quality} · 上限 {(edge == 0 ? "自动" : edge.ToString())}");
            }
            var settings = new ProcessingOptions(mode, own, edge, protectedTextures);
            var plan = Classes.Order.ToDictionary(key => key, _ => new Rule("auto", edge) { Up = 0 });
            var pipeline = new RepackPipeline(settings, input, stage, plan, 1024, "auto", quality, 1024,
                null, null, null, 0, _ => { }, (done, total) =>
                    progress(5 + (int)(85L * done / Math.Max(1, total)), "处理贴图"), cancelled, false);
            var result = pipeline.Run(snapshot);
            if (cancelled()) throw new OperationCanceledException();
            if (result.Rc != 0 || result.Copied || !result.Verified(out _) ||
                !File.Exists(stage) || new FileInfo(stage).Length != result.CardAfter)
                throw new InvalidDataException(result.Rc == 3 ? "卡片没有可压缩的 MaterialEditor 贴图" :
                    string.IsNullOrWhiteSpace(result.Reason) ? "输出校验失败" : result.Reason);
            if (result.CardAfter >= result.CardBefore)
                throw new InvalidDataException("压缩后没有体积收益，已保留原卡");
            progress(95, "校验输出卡结构和贴图引用");
            var check = CardDiagnostics.Inspect(stage, null, _ => { }, cancelled);
            if (cancelled()) throw new OperationCanceledException();
            if (check.Code != 0 || !check.Textures.HasValue || check.Textures == 0)
                throw new InvalidDataException(check.Error ?? "输出卡结构异常");
            // Remember only payloads changed by this validated job. Other textures in
            // the same card must remain eligible for future processing.
            var outputDocument = CardDocument.Open(File.ReadAllBytes(stage));
            cache.RememberChanged(inputHashes, outputDocument);
            // Never replace any existing path, including the input.
            File.Move(stage, output, overwrite: false);
            progress(100, "输出校验完成");
            return $"完成，{result.CardBefore} → {result.CardAfter} 字节，{check.Textures} 张贴图";
        }
        finally
        {
            if (File.Exists(stage)) File.Delete(stage);
        }
    }
}

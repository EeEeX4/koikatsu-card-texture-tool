#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace KoiCardTexTool.Desktop;

internal sealed record PendingCard(string Path, long Bytes, DateTime Modified, Dictionary<long, TextureOverride> Rules);
internal sealed record SessionData(int Version, ProfileSettings? Settings, bool Recursive, string Output,
    bool RememberQueue, PendingCard[] Pending);

internal sealed class WorkspaceSession
{
    readonly WorkspaceViewModel model;
    readonly string file;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    PendingCard[] waiting = [];
    static readonly JsonSerializerOptions Options = new()
    {
        IgnoreReadOnlyProperties = true, RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false
    };

    internal WorkspaceSession(WorkspaceViewModel model, string file)
    {
        this.model = model;
        this.file = file;
        if (File.Exists(file))
        {
            try
            {
                var saved = JsonSerializer.Deserialize<SessionData>(File.ReadAllBytes(file), Options);
                if (saved == null || saved.Version != 1 || saved.Pending == null || saved.Output == null ||
                    saved.Settings != null && !saved.Settings.Valid(model.Edges))
                    throw new InvalidDataException();
                model.RememberSettings = saved.Settings != null;
                if (saved.Settings != null)
                {
                    saved.Settings.Apply(model);
                    model.Recursive = saved.Recursive;
                    if (saved.Output.Length > 0 && Directory.Exists(saved.Output)) model.OutputDirectory = saved.Output;
                    else if (saved.Output.Length > 0) model.Inform("上次的输出目录不可用，已恢复默认保存位置。");
                }
                model.RememberQueue = saved.RememberQueue;
                if (saved.RememberQueue)
                    waiting = saved.Pending.Where(c => c != null && !string.IsNullOrWhiteSpace(c.Path) && c.Rules != null).ToArray();
                model.PendingCount = waiting.Length;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                model.Inform("上次的工作区无法读取，已使用默认设置。");
            }
        }
        timer.Tick += (_, _) => Save();
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.RememberQueue) && !model.RememberQueue) Discard();
            else if (e.PropertyName is not (nameof(model.Status) or nameof(model.ShowStatus) or nameof(model.Elapsed)
                or nameof(model.Stage) or nameof(model.Percent)) && !timer.IsEnabled)
                timer.Start();
        };
    }

    internal void Discard()
    {
        waiting = [];
        model.PendingCount = 0;
        Save();
    }

    internal async Task RestoreAsync()
    {
        if (model.IsBusy || waiting.Length == 0) return;
        var original = waiting;
        var existing = model.Cards.Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = original.Where(c => c != null && !string.IsNullOrEmpty(c.Path)
            && Path.IsPathFullyQualified(c.Path) && Path.GetExtension(c.Path).Equals(".png", StringComparison.OrdinalIgnoreCase)
            && !existing.Contains(c.Path) && c.Rules != null && c.Rules.Values.All(r =>
                r.Format is "auto" or "png" or "keep" && (r.Limit == 0 || model.Edges.Contains(r.Limit))))
            .DistinctBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(c => c.Path, StringComparer.OrdinalIgnoreCase);
        int count = await model.RestoreAsync(candidates);
        if (count < 0 || original != waiting) return;
        Discard();
        model.Inform($"已恢复 {count} 张，跳过 {original.Length - count} 张已变更、缺失或重复的卡片。请确认后再开始压缩。");
    }

    internal void Save()
    {
        timer.Stop();
        var settings = model.RememberSettings ? ProfileSettings.Capture(model) : null;
        // Do not drop an unanswered recovery prompt when the app opens with new files.
        var pending = model.RememberQueue
            ? model.Cards.Where(c => c.Marked && c.Output.Length == 0 && c.Problem.Length == 0)
                .Select(c => new PendingCard(c.Path, c.Bytes, c.Modified, new(c.Rules)))
                .Concat(waiting.ExceptBy(model.Cards.Select(c => c.Path), c => c.Path, StringComparer.OrdinalIgnoreCase))
                .DistinctBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToArray()
            : [];
        var state = new SessionData(1, settings, settings == null || model.Recursive,
            settings == null ? "" : model.OutputDirectory, model.RememberQueue, pending);
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(state, Options));
                File.Move(temp, file, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            model.Inform("无法保存工作区，请检查用户数据目录的写入权限。");
        }
    }
}

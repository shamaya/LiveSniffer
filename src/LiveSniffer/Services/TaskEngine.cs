using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LiveSniffer.Models;
using Serilog;

namespace LiveSniffer.Services;

public class TaskEngine : ITaskEngine
{
    private readonly IFfmpegLocator _locator;
    private readonly IM3u8Resolver _resolver;
    private readonly IAppPaths _paths;

    private readonly List<MediaTask> _tasks = new();
    private readonly Dictionary<Guid, FfmpegTask> _runners = new();
    /// <summary>已预定的输出路径（并发创建任务时防止同名冲突，FFmpeg 尚未建文件前 File.Exists 不可靠）。</summary>
    private readonly HashSet<string> _reservedPaths = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<MediaTask> Tasks
    {
        get { lock (_tasks) return _tasks.ToList(); }
    }

    public event Action<MediaTask>? TaskAdded;
    public event Action<MediaTask>? TaskFinished;

    public TaskEngine(IFfmpegLocator locator, IM3u8Resolver resolver, IAppPaths paths)
    {
        _locator = locator;
        _resolver = resolver;
        _paths = paths;
    }

    public async Task<MediaTask> StartRecordingAsync(StreamItem item, CancellationToken cancellationToken = default)
    {
        var task = new MediaTask
        {
            SourceUrl = item.Url,
            Type = item.Type,
            Title = string.IsNullOrWhiteSpace(item.Title) ? StreamItem.FriendlyName(item.Url, item.Type) : item.Title,
            RequestHeaders = item.RequestHeaders,
            ResolvedUrl = item.Url
        };

        var ffmpeg = _locator.Find();
        if (ffmpeg == null)
        {
            task.Status = RecordStatus.Failed;
            task.Error = "未找到 ffmpeg：请在弹窗中指定 ffmpeg.exe 路径，或放到程序目录的 tools/ 下";
            Add(task);
            return task;
        }

        try
        {
            if (item.Type == "m3u8")
                task.ResolvedUrl = await _resolver.ResolveAsync(item.Url, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "m3u8 解析失败，回退原始地址 {Url}", item.Url);
        }

        task.OutputPath = BuildOutputPath(task.Title);
        Add(task);

        var runner = new FfmpegTask(ffmpeg, _paths.DownloadDir, task);
        lock (_runners) _runners[task.Id] = runner;

        _ = Task.Run(async () =>
        {
            try { await runner.RunAsync(cancellationToken).ConfigureAwait(false); }
            catch (Exception ex)
            {
                task.Status = RecordStatus.Failed;
                task.Error = ex.Message;
            }
            finally
            {
                lock (_runners) _runners.Remove(task.Id);
                TaskFinished?.Invoke(task);
            }
        }, cancellationToken);

        return task;
    }

    public async Task StopAsync(MediaTask task)
    {
        FfmpegTask? runner;
        lock (_runners) _runners.TryGetValue(task.Id, out runner);
        if (runner != null) await runner.StopAsync().ConfigureAwait(false);
    }

    public async Task StopAllAsync()
    {
        List<FfmpegTask> all;
        lock (_runners) all = _runners.Values.ToList();
        if (all.Count == 0) return;
        await Task.WhenAll(all.Select(r => r.StopAsync())).ConfigureAwait(false);
    }

    private void Add(MediaTask task)
    {
        lock (_tasks) _tasks.Add(task);
        TaskAdded?.Invoke(task);
    }

    /// <summary>文件命名：名称_yyyyMMdd_HHmmss.flv；直播录制统一 flv，非法字符替换、重名自动加序号。</summary>
    private string BuildOutputPath(string title)
    {
        const string ext = "flv";

        foreach (var c in Path.GetInvalidFileNameChars())
            title = title.Replace(c, '_');
        title = title.Trim().Trim('.');
        if (title.Length > 60) title = title[..60];
        if (string.IsNullOrWhiteSpace(title)) title = "直播流";

        Directory.CreateDirectory(_paths.DownloadDir);
        var stem = $"{title}_{DateTime.Now:yyyyMMdd_HHmmss}";
        lock (_reservedPaths)
        {
            var path = Path.Combine(_paths.DownloadDir, $"{stem}.{ext}");
            for (int i = 1; (File.Exists(path) || _reservedPaths.Contains(path)) && i < 1000; i++)
                path = Path.Combine(_paths.DownloadDir, $"{stem}-{i}.{ext}");
            _reservedPaths.Add(path);
            return path;
        }
    }
}

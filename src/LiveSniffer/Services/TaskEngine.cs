using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// <summary>已请求停止的任务（断流重连等待期间也能被停止）。</summary>
    private readonly HashSet<Guid> _stopRequested = new();
    /// <summary>已预定的输出路径（并发创建任务时防止同名冲突，FFmpeg 尚未建文件前 File.Exists 不可靠）。</summary>
    private readonly HashSet<string> _reservedPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>断流后最多自动重连次数，每次重连写入新文件。</summary>
    private const int MaxReconnectRetries = 3;
    private const int ReconnectDelaySeconds = 5;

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

        _ = Task.Run(async () =>
        {
            var retries = 0;
            try
            {
                while (true)
                {
                    var runner = new FfmpegTask(ffmpeg, _paths.DownloadDir, task);
                    lock (_runners) _runners[task.Id] = runner;

                    // 启动前就已被要求停止（例如重连等待期间点了「停止」）
                    if (IsStopRequested(task.Id))
                    {
                        task.Status = RecordStatus.Stopped;
                        task.Error = "";
                        break;
                    }

                    try { await runner.RunAsync(cancellationToken).ConfigureAwait(false); }
                    catch (Exception ex)
                    {
                        task.Status = RecordStatus.Failed;
                        task.Error = ex.Message;
                    }

                    // 只有「断流被看门狗停掉」才自动重连；用户停止/正常结束/启动失败都不重连
                    if (!runner.StoppedByStreamLoss) break;

                    if (IsStopRequested(task.Id) || cancellationToken.IsCancellationRequested)
                    {
                        task.Status = RecordStatus.Stopped;
                        task.Error = "";
                        break;
                    }

                    if (retries >= MaxReconnectRetries)
                    {
                        task.Error += $"（已自动重连 {MaxReconnectRetries} 次仍失败）";
                        Log.Warning("录制 {Title} 已重连 {Max} 次仍失败，停止重连", task.Title, MaxReconnectRetries);
                        break;
                    }

                    retries++;
                    task.IsReconnecting = true;
                    task.Status = RecordStatus.Queued;   // 保持「停止」按钮可用
                    task.Error = $"录制源已中断，{ReconnectDelaySeconds} 秒后自动重连（第 {retries}/{MaxReconnectRetries} 次）…";
                    Log.Information("录制 {Title} 断流，{Delay} 秒后自动重连（{Retry}/{Max}）",
                        task.Title, ReconnectDelaySeconds, retries, MaxReconnectRetries);

                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(ReconnectDelaySeconds), cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { task.Status = RecordStatus.Stopped; break; }

                    if (IsStopRequested(task.Id) || cancellationToken.IsCancellationRequested)
                    {
                        task.Status = RecordStatus.Stopped;
                        task.Error = "";
                        break;
                    }

                    // 重连后写入新文件，原片段保留
                    task.IsReconnecting = false;
                    task.OutputPath = BuildOutputPath(task.Title);
                    task.FileSize = 0;
                    task.ProgressText = "";
                    task.Speed = "";
                    task.Bitrate = "";
                    task.Error = "";
                }
            }
            finally
            {
                lock (_runners) _runners.Remove(task.Id);
                task.IsReconnecting = false;
                TaskFinished?.Invoke(task);
            }
        }, cancellationToken);

        return task;
    }

    public async Task StopAsync(MediaTask task)
    {
        lock (_stopRequested) _stopRequested.Add(task.Id);
        FfmpegTask? runner;
        lock (_runners) _runners.TryGetValue(task.Id, out runner);
        if (runner != null) await runner.StopAsync().ConfigureAwait(false);
    }

    public async Task StopAllAsync()
    {
        List<FfmpegTask> all;
        lock (_runners)
        {
            all = _runners.Values.ToList();
            lock (_stopRequested)
                foreach (var id in _runners.Keys) _stopRequested.Add(id);
        }
        if (all.Count == 0) return;
        await Task.WhenAll(all.Select(r => r.StopAsync())).ConfigureAwait(false);
    }

    private bool IsStopRequested(Guid taskId)
    {
        lock (_stopRequested) return _stopRequested.Contains(taskId);
    }

    public async Task TranscodeToMp4Async(MediaTask task, CancellationToken cancellationToken = default)
    {
        var ffmpeg = _locator.Find()
            ?? throw new InvalidOperationException("未找到 ffmpeg：请先指定 ffmpeg 路径");

        var input = task.OutputPath;
        if (string.IsNullOrEmpty(input) || !File.Exists(input))
            throw new InvalidOperationException("找不到录制文件：" + input);

        var output = Path.ChangeExtension(input, ".mp4");
        task.IsTranscoding = true;
        try
        {
            // 1) 无损转封装：H.264/AAC 的直播流通常几秒完成，画质不变
            var (ok, error) = await RunFfmpegAsync(ffmpeg, new[]
            {
                "-y", "-hide_banner", "-loglevel", "error", "-nostdin",
                "-i", input,
                "-c", "copy", "-movflags", "+faststart",
                output
            }, cancellationToken).ConfigureAwait(false);

            if (!ok || !IsUsableFile(output))
            {
                Log.Warning("无损转封装失败，改为重新编码：{Error}", error);
                TryDelete(output);

                // 2) 重新编码兜底：兼容无法直接封装进 mp4 的编码
                (ok, error) = await RunFfmpegAsync(ffmpeg, new[]
                {
                    "-y", "-hide_banner", "-loglevel", "error", "-nostdin",
                    "-i", input,
                    "-c:v", "libx264", "-preset", "veryfast", "-crf", "23",
                    "-c:a", "aac", "-b:a", "128k",
                    "-movflags", "+faststart",
                    output
                }, cancellationToken).ConfigureAwait(false);
            }

            if (!ok || !IsUsableFile(output))
                throw new InvalidOperationException(
                    "转码失败" + (string.IsNullOrWhiteSpace(error) ? "" : "：" + error));

            task.TranscodedPath = output;
            Log.Information("已转码 MP4：{Output}", output);
        }
        finally
        {
            task.IsTranscoding = false;
        }
    }

    private static bool IsUsableFile(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length > 0; }
        catch { return false; }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    /// <summary>运行一次 ffmpeg（参数走 ArgumentList，避免路径转义问题）。</summary>
    private static async Task<(bool Ok, string Error)> RunFfmpegAsync(
        string ffmpeg, IEnumerable<string> args, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        try { proc.Start(); }
        catch (Exception ex) { return (false, "无法启动 ffmpeg：" + ex.Message); }

        var stderrTask = proc.StandardError.ReadToEndAsync();
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        try
        {
            using var reg = cancellationToken.Register(() =>
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
            });
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        var error = (await stderrTask.ConfigureAwait(false)).Trim();
        await stdoutTask.ConfigureAwait(false);
        if (error.Length > 300) error = error[^300..];
        return (proc.ExitCode == 0, error);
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

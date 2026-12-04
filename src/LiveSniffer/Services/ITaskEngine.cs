using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LiveSniffer.Models;

namespace LiveSniffer.Services;

/// <summary>统一管理录制任务（多 ffmpeg 子进程）。</summary>
public interface ITaskEngine
{
    IReadOnlyList<MediaTask> Tasks { get; }
    event Action<MediaTask>? TaskAdded;

    /// <summary>任务结束（完成/失败/停止）时触发，供 UI 更新状态栏。</summary>
    event Action<MediaTask>? TaskFinished;

    Task<MediaTask> StartRecordingAsync(StreamItem item, CancellationToken cancellationToken = default);

    /// <summary>把录完的 flv 转为 mp4：先无损转封装，失败自动重编码；原 flv 保留。</summary>
    Task TranscodeToMp4Async(MediaTask task, CancellationToken cancellationToken = default);

    Task StopAsync(MediaTask task);
    Task StopAllAsync();
}

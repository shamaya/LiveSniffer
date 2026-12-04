using System;
using System.Collections.Generic;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LiveSniffer.Models;

/// <summary>任务状态。</summary>
public enum RecordStatus { Queued, Running, Completed, Failed, Stopped }

/// <summary>
/// 一个录制任务的 UI 绑定模型。
/// 进度类属性由 FfmpegTask 在后台线程更新（Avalonia 会自动把 INPC 封送到 UI 线程）。
/// </summary>
public partial class MediaTask : ObservableObject
{
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>源地址（展示用）。</summary>
    public string SourceUrl { get; init; } = "";

    /// <summary>m3u8 二级解析后的真实媒体地址；非 m3u8 等于 SourceUrl。</summary>
    public string ResolvedUrl { get; set; } = "";

    public string Type { get; init; } = "";

    /// <summary>录制时透传给 ffmpeg 的请求头（Referer/UA/Cookie/Origin）。</summary>
    public IReadOnlyDictionary<string, string>? RequestHeaders { get; init; }

    [ObservableProperty] private string _title = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(OutputFileName))]
    private string _outputPath = "";

    [ObservableProperty] private string _error = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText), nameof(IsActive))]
    private RecordStatus _status = RecordStatus.Queued;

    /// <summary>已录时长（hh:mm:ss），直播录制不显示百分比。</summary>
    [ObservableProperty] private string _progressText = "";

    [ObservableProperty] private string _speed = "";
    [ObservableProperty] private string _bitrate = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(FileSizeText))]
    private long _fileSize;

    [ObservableProperty] private DateTime _startedAt = DateTime.Now;

    /// <summary>任务是否在跑（决定「停止」按钮可用）。</summary>
    public bool IsActive => Status is RecordStatus.Running or RecordStatus.Queued;

    public string StatusText => Status switch
    {
        RecordStatus.Queued => "排队",
        RecordStatus.Running => "录制中",
        RecordStatus.Completed => "已结束",
        RecordStatus.Failed => "失败",
        RecordStatus.Stopped => "已停止",
        _ => Status.ToString()
    };

    /// <summary>列表展示：只显示文件名，完整路径放到悬停提示。</summary>
    public string OutputFileName => string.IsNullOrEmpty(OutputPath) ? "" : Path.GetFileName(OutputPath);

    public string FileSizeText => FileSize > 0 ? $"{FileSize / 1024.0 / 1024.0:F1} MB" : "";
}

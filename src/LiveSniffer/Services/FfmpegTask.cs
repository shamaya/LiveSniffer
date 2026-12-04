using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LiveSniffer.Models;

namespace LiveSniffer.Services;

/// <summary>
/// 封装单个 ffmpeg 子进程：启动、解析 stderr 进度、优雅停止（写 q）、超时强杀。
/// 一个实例对应一个 MediaTask。
/// </summary>
public sealed class FfmpegTask
{
    private readonly string _ffmpegPath;
    private readonly string _workDir;
    private readonly MediaTask _task;
    private Process? _proc;
    private bool _stopRequested;
    private string? _autoStopReason;
    private DateTime _lastActivityUtc;
    private bool _hasProgress;
    private string? _lastError;

    /// <summary>断流判定：超过该秒数没有任何进度输出则认为源已中断。</summary>
    private const int IdleTimeoutSeconds = 45;

    /// <summary>启动判定：开始时从未出数据，超过该秒数判定源不可用。</summary>
    private const int StartupTimeoutSeconds = 20;

    public MediaTask Task => _task;

    /// <summary>是否因断流被看门狗自动停止（用于上层判断是否自动重连）。</summary>
    public bool StoppedByStreamLoss => _autoStopReason != null;

    /// <summary>进度/状态变化时触发（可能在后台线程）。</summary>
    public event Action? Updated;

    public FfmpegTask(string ffmpegPath, string workDir, MediaTask task)
    {
        _ffmpegPath = ffmpegPath;
        _workDir = workDir;
        _task = task;
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo(_ffmpegPath, BuildArguments())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = false,
            RedirectStandardError = true,
            WorkingDirectory = _workDir
        };

        _proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        _proc.Exited += (_, _) =>
        {
            try { exit.TrySetResult(_proc.ExitCode); } catch { exit.TrySetResult(-1); }
        };
        try { _proc.Start(); }
        catch (Exception ex)
        {
            _task.Status = RecordStatus.Failed;
            _task.Error = "无法启动 ffmpeg：" + ex.Message;
            SafeUpdate();
            try { _proc.Dispose(); } catch { }
            return;
        }

        // ffmpeg 进度行以 \r 分隔原地刷新（非 \n），BeginErrorReadLine 按 \n 切拿不到逐行进度，
        // 故自行按 \r/\n 切分读取 stderr。
        var reading = ReadStderrAsync(_proc.StandardError, ParseLine);

        _task.StartedAt = DateTime.Now;
        _task.Status = RecordStatus.Running;
        _task.ProgressText = "00:00:00";
        _lastActivityUtc = DateTime.UtcNow;
        SafeUpdate();

        using var watchdogCts = new CancellationTokenSource();
        var watchdog = WatchdogAsync(watchdogCts.Token);

        int code;
        try
        {
            using var reg = cancellationToken.Register(() =>
            {
                try { _proc.Kill(entireProcessTree: true); } catch { }
            });
            code = await exit.Task.ConfigureAwait(false);
        }
        catch { code = -1; }

        watchdogCts.Cancel();
        try { await watchdog.ConfigureAwait(false); } catch { }

        try { await reading.ConfigureAwait(false); } catch { }
        RefreshFileSize();
        if (_autoStopReason != null)
        {
            // 源中断（长时间无数据）自动停止
            _task.Status = RecordStatus.Failed;
            _task.Error = _autoStopReason;
        }
        else if (_stopRequested)
            _task.Status = RecordStatus.Stopped;
        else if (code == 0)
            _task.Status = RecordStatus.Completed;
        else
        {
            _task.Status = RecordStatus.Failed;
            _task.Error = !string.IsNullOrEmpty(_lastError)
                ? $"{_lastError}（退出码 {code}）"
                : $"ffmpeg 退出码 {code}";
        }
        SafeUpdate();

        // 释放进程句柄，避免长时间多任务录制时句柄泄漏
        try { _proc?.Dispose(); } catch { }
        _proc = null;
    }

    private void SafeUpdate()
    {
        try { Updated?.Invoke(); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "任务状态更新订阅者异常"); }
    }

    /// <summary>
    /// 断流看门狗：启动宽限期后，若连续 IdleTimeoutSeconds 秒没有新的进度输出，
    /// 判定源已失效/中断，结束 ffmpeg 并标记失败（用户无需手动处理）。
    /// </summary>
    private async Task WatchdogAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await System.Threading.Tasks.Task.Delay(5000, ct).ConfigureAwait(false);
                if (_proc == null || _proc.HasExited) return;

                var idle = (DateTime.UtcNow - _lastActivityUtc).TotalSeconds;
                if (_hasProgress)
                {
                    // 已正常出数据：按断流阈值判定
                    if (idle <= IdleTimeoutSeconds) continue;
                    _autoStopReason = $"录制源已中断（超过 {IdleTimeoutSeconds} 秒无数据），已自动停止";
                }
                else
                {
                    // 从未出过数据：连接/拉流超时，尽早失败
                    if (idle <= StartupTimeoutSeconds) continue;
                    _autoStopReason = $"录制源无响应（{StartupTimeoutSeconds} 秒内未收到任何数据）";
                    if (!string.IsNullOrEmpty(_lastError))
                        _autoStopReason += "：" + _lastError;
                }

                Serilog.Log.Warning("录制 {Title} 自动停止：{Reason}", _task.Title, _autoStopReason);
                _task.Error = _autoStopReason;
                try { _proc.Kill(entireProcessTree: true); } catch { }
                return;
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>优雅停止：写 q（让 ffmpeg 写完 moov），6 秒未退则强杀。</summary>
    public async Task StopAsync()
    {
        _stopRequested = true;
        var proc = _proc;
        if (proc == null) return;
        try { if (proc.HasExited) return; } catch { return; }
        try
        {
            proc.StandardInput.Write("q");
            proc.StandardInput.Flush();
        }
        catch { /* 管道已断 */ }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try
        {
            while (true)
            {
                bool exited;
                try { exited = proc.HasExited; } catch { return; }
                if (exited) break;
                if (cts.IsCancellationRequested) break;
                await System.Threading.Tasks.Task.Delay(100, cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }

        bool stillRunning;
        try { stillRunning = !proc.HasExited; } catch { stillRunning = false; }
        if (stillRunning)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
        }
    }

    private string BuildArguments()
    {
        var sb = new StringBuilder();
        var headerStr = FormatHeaders(_task.RequestHeaders);

        // 录制：统一输出 flv，直播是持续过程，不显示百分比
        sb.Append("-y ");
        if (!string.IsNullOrEmpty(headerStr))
            sb.Append("-headers ").Append(Quote(headerStr)).Append(' ');
        // http(s) 源允许 ffmpeg 自动重连，配合看门狗处理短暂抖动/彻底断流
        if (_task.ResolvedUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            sb.Append("-reconnect 1 -reconnect_streamed 1 -reconnect_delay_max 5 ");
        sb.Append("-i ").Append(Quote(_task.ResolvedUrl)).Append(' ');

        sb.Append("-c copy ");
        // m3u8 的 aac 是 adts 封装，封装进 flv 前需转 asc
        if (_task.Type == "m3u8") sb.Append("-bsf:a aac_adtstoasc ");
        sb.Append("-f flv ").Append(Quote(_task.OutputPath));
        return sb.ToString();
    }

    private static string FormatHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers == null || headers.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var kv in headers)
            sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
        return sb.ToString();
    }

    // 注意：ffmpeg 统计行字段顺序不固定（size 可能在 time 之前），且单位会是 KiB/MB，
    // 故按字段独立提取，而非用一条长正则强行匹配整行。
    private static readonly Regex TimeRe =
        new(@"time=\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);

    private static readonly Regex SizeRe =
        new(@"size=\s*(\d+(?:\.\d+)?)\s*(KiB|kB|KB|MB|MiB|GB|GiB)", RegexOptions.Compiled);

    private static readonly Regex SpeedRe =
        new(@"speed=\s*([0-9.]+)", RegexOptions.Compiled);

    private static readonly Regex BitrateRe =
        new(@"bitrate=\s*([0-9.]+)\s*kbits/s", RegexOptions.Compiled);

    /// <summary>读取 ffmpeg stderr，按 \r 或 \n 切行后回调（兼容 ffmpeg 原地刷进度）。</summary>
    private static async Task ReadStderrAsync(StreamReader reader, Action<string> onLine)
    {
        var buffer = new char[4096];
        var sb = new StringBuilder();
        while (true)
        {
            int n;
            try { n = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false); }
            catch { break; }
            if (n <= 0) break;
            sb.Append(buffer, 0, n);
            int idx;
            while ((idx = IndexOfLineEnd(sb)) >= 0)
            {
                var line = sb.ToString(0, idx);
                sb.Remove(0, idx + 1);
                if (line.Length > 0) onLine(line);
            }
        }
        if (sb.Length > 0) onLine(sb.ToString());
    }

    private static int IndexOfLineEnd(StringBuilder sb)
    {
        for (int i = 0; i < sb.Length; i++)
        {
            var c = sb[i];
            if (c == '\r' || c == '\n') return i;
        }
        return -1;
    }

    private void ParseLine(string line)
    {
        // 记录 ffmpeg 的报错行，便于把真实原因展示给用户
        if (_lastError == null && LooksLikeError(line))
        {
            _lastError = line.Trim();
            if (_lastError.Length > 200) _lastError = _lastError[..200];
            Serilog.Log.Warning("ffmpeg（{Title}）：{Line}", _task.Title, _lastError);
        }

        var tm = TimeRe.Match(line);
        if (!tm.Success) return;

        var cur = ToSeconds(tm.Groups[1].Value, tm.Groups[2].Value, tm.Groups[3].Value);
        _lastActivityUtc = DateTime.UtcNow;   // 有进度输出即视为源仍存活
        _hasProgress = true;

        var sm = SizeRe.Match(line);
        if (sm.Success)
        {
            var val = double.Parse(sm.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var mul = sm.Groups[2].Value switch
            {
                "GB" or "GiB" => 1024L * 1024 * 1024,
                "MB" or "MiB" => 1024L * 1024,
                _ => 1024L // KiB / kB / KB
            };
            _task.FileSize = (long)(val * mul);
        }

        var spm = SpeedRe.Match(line);
        if (spm.Success) _task.Speed = spm.Groups[1].Value + "x";

        var bm = BitrateRe.Match(line);
        if (bm.Success) _task.Bitrate = bm.Groups[1].Value + " kbps";

        // 直播录制展示「已录时长」而不是百分比
        var ts = TimeSpan.FromSeconds(cur);
        _task.ProgressText = ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
        Updated?.Invoke();
    }

    private static bool LooksLikeError(string line) =>
        line.Contains("rror", StringComparison.Ordinal) ||
        line.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("Invalid", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("No such", StringComparison.OrdinalIgnoreCase);

    private static double ToSeconds(string h, string m, string s) =>
        int.Parse(h) * 3600.0 + int.Parse(m) * 60.0 + double.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    private void RefreshFileSize()
    {
        try
        {
            if (!string.IsNullOrEmpty(_task.OutputPath) && File.Exists(_task.OutputPath))
                _task.FileSize = new FileInfo(_task.OutputPath).Length;
        }
        catch { }
    }

    private static string Quote(string value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        var escaped = value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return "\"" + escaped + "\"";
    }
}

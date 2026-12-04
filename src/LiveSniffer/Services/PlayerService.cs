using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LiveSniffer.Models;
using Serilog;

namespace LiveSniffer.Services;

/// <summary>
/// 播放实现：按 mpv → PotPlayer → VLC → ffplay 的顺序找可用的播放器并拉起。
/// mpv / ffplay 支持把抓到的请求头（Referer/UA 等）透传给播放器，其余只传地址。
/// </summary>
public class PlayerService : IPlayerService
{
    private readonly IFfmpegLocator _ffmpeg;

    public PlayerService(IFfmpegLocator ffmpeg) => _ffmpeg = ffmpeg;

    public IReadOnlyList<string> GetAvailablePlayers()
    {
        var list = new List<string>();
        if (FindMpv() != null) list.Add("mpv");
        if (FindPotPlayer() != null) list.Add("PotPlayer");
        if (FindVlc() != null) list.Add("VLC");
        if (FindFfplay() != null) list.Add("ffplay");
        return list;
    }

    public Task<string> PlayAsync(StreamItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Url))
            throw new ArgumentException("流地址为空");

        return Task.Run(() =>
        {
            var title = string.IsNullOrWhiteSpace(item.Title) ? "直播神探播放" : item.Title;

            var mpv = FindMpv();
            if (mpv != null) { StartMpv(mpv, item, title); return "mpv"; }

            var pot = FindPotPlayer();
            if (pot != null)
            {
                Start(pot, new[] { item.Url }, title);
                return "PotPlayer";
            }

            var vlc = FindVlc();
            if (vlc != null)
            {
                Start(vlc, new[] { item.Url }, title);
                return "VLC";
            }

            var ffplay = FindFfplay();
            if (ffplay != null) { StartFfplay(ffplay, item, title); return "ffplay"; }

            throw new InvalidOperationException("未找到可用播放器（mpv / PotPlayer / VLC / ffplay 均不可用）");
        });
    }

    // ---------- 各播放器拉起 ----------

    private static void StartMpv(string exe, StreamItem item, string title)
    {
        var args = new List<string>
        {
            $"--force-media-title={title}",
            "--no-terminal"
        };
        var headers = BuildHeaderFields(item);
        if (headers.Count > 0) args.Add("--http-header-fields=" + string.Join(",", headers));
        args.Add(item.Url);
        Start(exe, args, title);
    }

    private static void StartFfplay(string exe, StreamItem item, string title)
    {
        var args = new List<string> { "-loglevel", "warning", "-window_title", title, "-autoexit" };
        // ffplay 的 -headers 仅对 http 系协议有效，rtmp 传了会报未知选项
        var httpHeaders = BuildHeaderLines(item);
        if (httpHeaders.Count > 0 && item.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-headers");
            args.Add(string.Concat(httpHeaders.Select(h => h + "\r\n")));
        }
        args.Add(item.Url);
        Start(exe, args, title);
    }

    private static void Start(string exe, IEnumerable<string> args, string title)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = false
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var p = Process.Start(psi) ?? throw new InvalidOperationException("启动播放器失败：" + exe);
        Log.Information("已拉起播放器 {Exe} (pid={Pid})：{Title}", exe, p.Id, title);
    }

    private static List<string> BuildHeaderLines(StreamItem item)
    {
        var lines = new List<string>();
        if (item.RequestHeaders == null) return lines;
        foreach (var kv in item.RequestHeaders)
        {
            if (string.IsNullOrWhiteSpace(kv.Value)) continue;
            lines.Add($"{kv.Key}: {kv.Value}");
        }
        return lines;
    }

    // mpv 的 --http-header-fields 用逗号分隔（值里不能含逗号）
    private static List<string> BuildHeaderFields(StreamItem item) =>
        BuildHeaderLines(item).Select(l => l.Replace(",", " ")).ToList();

    // ---------- 查找播放器 ----------

    private static string? FindMpv()
    {
        var exe = OperatingSystem.IsWindows() ? "mpv.exe" : "mpv";
        return Which(exe)
            ?? Existing(@"C:\Program Files\mpv\mpv.exe")
            ?? Existing(@"C:\Program Files (x86)\mpv\mpv.exe")
            ?? Existing("/Applications/mpv.app/Contents/MacOS/mpv");
    }

    private static string? FindPotPlayer()
    {
        if (!OperatingSystem.IsWindows()) return null;
        return Existing(@"C:\Program Files\DAUM\PotPlayer\PotPlayerMini64.exe")
            ?? Existing(@"C:\Program Files (x86)\DAUM\PotPlayer\PotPlayerMini.exe")
            ?? Which("PotPlayerMini64.exe");
    }

    private static string? FindVlc()
    {
        if (OperatingSystem.IsWindows())
        {
            return Existing(@"C:\Program Files\VideoLAN\VLC\vlc.exe")
                ?? Existing(@"C:\Program Files (x86)\VideoLAN\VLC\vlc.exe")
                ?? Which("vlc.exe");
        }
        if (OperatingSystem.IsMacOS())
            return Existing("/Applications/VLC.app/Contents/MacOS/VLC") ?? Which("vlc");
        return Which("vlc");
    }

    /// <summary>ffplay 与 ffmpeg 同目录（随程序分发的 tools/ 或系统 PATH）。</summary>
    private string? FindFfplay()
    {
        var ffmpeg = _ffmpeg.Find();
        if (!string.IsNullOrEmpty(ffmpeg))
        {
            var dir = Path.GetDirectoryName(ffmpeg);
            if (dir != null)
            {
                var name = OperatingSystem.IsWindows() ? "ffplay.exe" : "ffplay";
                var p = Path.Combine(dir, name);
                if (File.Exists(p)) return p;
            }
        }
        return Which(OperatingSystem.IsWindows() ? "ffplay.exe" : "ffplay");
    }

    private static string? Existing(string path) => File.Exists(path) ? path : null;

    private static string? Which(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;
        foreach (var dir in path.Split(Path.PathSeparator).Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            try
            {
                var full = Path.Combine(dir, name);
                if (File.Exists(full)) return full;
            }
            catch { /* 忽略非法 PATH 项 */ }
        }
        return null;
    }
}

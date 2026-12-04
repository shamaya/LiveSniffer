using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Serilog;

namespace LiveSniffer.Services;

public class FfmpegLocator : IFfmpegLocator
{
    private readonly string _settingsPath;

    private sealed class Settings
    {
        public string? FfmpegPath { get; set; }
    }

    public FfmpegLocator(IAppPaths paths)
    {
        _settingsPath = Path.Combine(paths.AppDataDir, "settings.json");
    }

    public string? Find()
    {
        var exeName = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";

        // 1) 用户上次手动指定的路径
        var saved = LoadPreference();
        if (!string.IsNullOrEmpty(saved) && File.Exists(saved)) return saved;

        // 2) 随程序分发的 tools/（发布版）
        var local = Path.Combine(AppContext.BaseDirectory, "tools", exeName);
        if (File.Exists(local)) return local;

        // 3) 工作目录 tools/（开发态）
        var cwdLocal = Path.Combine(Directory.GetCurrentDirectory(), "tools", exeName);
        if (File.Exists(cwdLocal)) return cwdLocal;

        // 4) PATH
        var fromPath = Which(exeName);
        if (fromPath != null) return fromPath;

        // 5) WinGet Links / Packages（winget 安装后不一定进当前进程的 PATH）
        if (OperatingSystem.IsWindows())
        {
            var winget = SearchWinget(exeName);
            if (winget != null) return winget;

            // 6) 常见安装位置
            foreach (var p in new[]
                     {
                         @"C:\ffmpeg\bin\ffmpeg.exe",
                         @"C:\Program Files\ffmpeg\bin\ffmpeg.exe",
                         @"C:\Program Files (x86)\ffmpeg\bin\ffmpeg.exe"
                     })
                if (File.Exists(p)) return p;
        }

        return null;
    }

    public void SavePreference(string ffmpegPath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            var json = JsonSerializer.Serialize(new Settings { FfmpegPath = ffmpegPath },
                new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsPath, json);
            Log.Information("已记住 ffmpeg 路径：{Path}", ffmpegPath);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "保存 ffmpeg 路径失败");
        }
    }

    private string? LoadPreference()
    {
        try
        {
            if (!File.Exists(_settingsPath)) return null;
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(_settingsPath));
            return s?.FfmpegPath;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "读取 settings.json 失败");
            return null;
        }
    }

    /// <summary>WinGet 相关目录：Links 快捷方式目录 + Packages 下 Gyan.FFmpeg* 的 bin。</summary>
    private static string? SearchWinget(string exeName)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var links = Path.Combine(localAppData, "Microsoft", "WinGet", "Links", exeName);
        if (File.Exists(links)) return links;

        var packages = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
        if (!Directory.Exists(packages)) return null;

        try
        {
            foreach (var dir in Directory.GetDirectories(packages, "Gyan.FFmpeg*"))
            {
                var hits = Directory.GetFiles(dir, exeName, SearchOption.AllDirectories);
                var bin = hits.FirstOrDefault(h =>
                    string.Equals(Path.GetFileName(Path.GetDirectoryName(h)), "bin", StringComparison.OrdinalIgnoreCase));
                if (bin != null) return bin;
                if (hits.Length > 0) return hits[0];
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "扫描 WinGet 目录失败");
        }
        return null;
    }

    private static string? Which(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;
        foreach (var dir in path.Split(Path.PathSeparator).Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            try
            {
                var full = Path.Combine(dir.Trim('"'), name);
                if (File.Exists(full)) return full;
            }
            catch { /* 忽略非法 PATH 项 */ }
        }
        return null;
    }
}

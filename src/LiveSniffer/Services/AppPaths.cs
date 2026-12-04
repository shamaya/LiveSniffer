using System;
using System.IO;

namespace LiveSniffer.Services;

public class AppPaths : IAppPaths
{
    public string AppDataDir { get; }
    public string CertDir { get; }
    public string RootPfxPath { get; }
    public string RootCertPath { get; }
    public string LogDir { get; }
    public string DownloadDir { get; }

    public AppPaths()
    {
        var baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LiveSniffer");
        AppDataDir = baseDir;
        CertDir = Path.Combine(baseDir, "certs");
        RootPfxPath = Path.Combine(CertDir, "rootCert.pfx");
        RootCertPath = Path.Combine(CertDir, "live-sniffer-ca.cer");
        LogDir = Path.Combine(baseDir, "logs");

        foreach (var dir in new[] { CertDir, LogDir })
            Directory.CreateDirectory(dir);

        DownloadDir = ResolveDownloadDir(baseDir);
    }

    /// <summary>
    /// 下载目录：
    /// Windows 优先「程序目录\download」（便携、用户好找），装在 Program Files 等无写权限位置时回退用户数据目录；
    /// Linux/macOS 默认放用户媒体库（XDG 视频目录 / ~/Movies）下的 LiveSniffer，
    /// 可用环境变量 LIVESNIFFER_DOWNLOAD_DIR 覆盖。
    /// </summary>
    private static string ResolveDownloadDir(string appDataBase)
    {
        if (OperatingSystem.IsWindows())
            return ResolveWindowsDownloadDir(appDataBase);

        var overrideDir = Environment.GetEnvironmentVariable("LIVESNIFFER_DOWNLOAD_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir))
        {
            var resolved = EnsureDir(overrideDir);
            if (resolved != null) return resolved;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var mediaRoot = OperatingSystem.IsMacOS()
            ? Path.Combine(home, "Movies")
            : ResolveXdgVideosDir(home);

        return EnsureDir(Path.Combine(mediaRoot, "LiveSniffer"))
               ?? EnsureDir(Path.Combine(appDataBase, "downloads"))!;
    }

    private static string ResolveWindowsDownloadDir(string appDataBase)
    {
        var preferred = Path.Combine(AppContext.BaseDirectory, "download");
        try
        {
            Directory.CreateDirectory(preferred);
            var probe = Path.Combine(preferred, ".write-test");
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return preferred;
        }
        catch
        {
            var fallback = Path.Combine(appDataBase, "downloads");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    /// <summary>读取 XDG 用户目录配置里的视频目录（中文系统上通常是 ~/视频 的映射）。</summary>
    private static string ResolveXdgVideosDir(string home)
    {
        try
        {
            var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            var configDir = string.IsNullOrWhiteSpace(configHome)
                ? Path.Combine(home, ".config")
                : configHome;
            var file = Path.Combine(configDir, "user-dirs.dirs");
            if (File.Exists(file))
            {
                foreach (var line in File.ReadAllLines(file))
                {
                    var text = line.Trim();
                    if (!text.StartsWith("XDG_VIDEOS_DIR=")) continue;
                    var value = text.Substring("XDG_VIDEOS_DIR=".Length).Trim().Trim('"');
                    value = value.Replace("${HOME}", home).Replace("$HOME", home);
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                }
            }
        }
        catch
        {
            // 配置损坏时用默认目录
        }

        return Path.Combine(home, "Videos");
    }

    private static string? EnsureDir(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            return dir;
        }
        catch
        {
            return null;
        }
    }
}

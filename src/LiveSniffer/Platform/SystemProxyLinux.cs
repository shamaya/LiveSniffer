using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Serilog;

namespace LiveSniffer.Platform;

/// <summary>
/// Linux 系统代理（GNOME/gsettings）：把 HTTP/HTTPS 代理指向本机抓包端口，
/// 关闭时恢复开启前的设置。非 GNOME 桌面（无 gsettings）会给出明确提示。
/// </summary>
public class SystemProxyLinux : ISystemProxy
{
    private const string Schema = "org.gnome.system.proxy";
    private string? _savedMode;
    private string? _savedHttpHost;
    private string? _savedHttpPort;
    private string? _savedHttpsHost;
    private string? _savedHttpsPort;
    private string? _savedIgnoreHosts;

    public bool IsEnabled { get; private set; }

    public Task EnableAsync(string host, int port) => Task.Run(() =>
    {
        if (!HasGsettings())
            throw new InvalidOperationException(
                $"当前桌面环境无法自动设置系统代理（需要 gsettings/GNOME）。请手动把 HTTP/HTTPS 代理设为 {host}:{port}");

        // 记录原值，关闭时还原；取不到说明缺少 GNOME 代理 schema（如 KDE/精简桌面）
        _savedMode = Get("mode");
        if (_savedMode == null)
            throw new InvalidOperationException(
                $"当前桌面环境未提供 GNOME 代理配置（缺少 org.gnome.system.proxy）。请手动把 HTTP/HTTPS 代理设为 {host}:{port}");

        _savedHttpHost = Get("http", "host");
        _savedHttpPort = Get("http", "port");
        _savedHttpsHost = Get("https", "host");
        _savedHttpsPort = Get("https", "port");
        _savedIgnoreHosts = Get("ignore-hosts");

        Set("mode", "'manual'");
        Set("http", "host", host);
        Set("http", "port", port.ToString());
        Set("https", "host", host);
        Set("https", "port", port.ToString());
        Set("ignore-hosts", "['localhost', '127.0.0.1', '::1']");

        IsEnabled = true;
        Log.Information("系统代理已设为 {Host}:{Port}（gsettings）", host, port);
    });

    public Task DisableAsync() => Task.Run(() =>
    {
        if (!HasGsettings())
        {
            IsEnabled = false;
            return;
        }

        try
        {
            if (_savedMode != null) Set("mode", _savedMode);
            else Set("mode", "'none'");

            if (_savedHttpHost != null) Set("http", "host", _savedHttpHost);
            if (_savedHttpPort != null) Set("http", "port", _savedHttpPort);
            if (_savedHttpsHost != null) Set("https", "host", _savedHttpsHost);
            if (_savedHttpsPort != null) Set("https", "port", _savedHttpsPort);
            if (_savedIgnoreHosts != null) Set("ignore-hosts", _savedIgnoreHosts);
            Log.Information("系统代理已恢复");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "恢复系统代理失败");
        }
        finally
        {
            IsEnabled = false;
        }
    });

    private static bool HasGsettings()
    {
        foreach (var p in new[] { "/usr/bin/gsettings", "/bin/gsettings", "/usr/local/bin/gsettings" })
            if (System.IO.File.Exists(p)) return true;
        return false;
    }

    private static string? Get(string key) => Get(null, key);

    private static string? Get(string? section, string key)
    {
        var schema = section == null ? Schema : $"{Schema}.{section}";
        var (code, output, _) = Run("gsettings", new[] { "get", schema, key });
        return code == 0 ? output.Trim() : null;
    }

    private static void Set(string key, string value) => Set(null, key, value);

    private static void Set(string? section, string key, string value)
    {
        var schema = section == null ? Schema : $"{Schema}.{section}";
        var (code, _, err) = Run("gsettings", new[] { "set", schema, key, value });
        if (code != 0)
            throw new InvalidOperationException($"gsettings 设置 {key} 失败：{err.Trim()}");
    }

    private static (int Code, string Output, string Error) Run(string file, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 gsettings");
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit(10000);
        return (p.HasExited ? p.ExitCode : -1, output, error);
    }
}

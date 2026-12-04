using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Microsoft.Win32;
using Serilog;

namespace LiveSniffer.Platform;

/// <summary>
/// Windows 系统代理：写注册表 + WinINet 通知刷新。
/// 退出时必须调用 DisableAsync，否则用户断网。
/// </summary>
[SupportedOSPlatform("windows")]
public class SystemProxyWindows : ISystemProxy
{
    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    private const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
    private const int INTERNET_OPTION_REFRESH = 37;
    private const string RegPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    public bool IsEnabled { get; private set; }

    public Task EnableAsync(string host, int port)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegPath, writable: true)!;
        key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
        key.SetValue("ProxyServer", $"{host}:{port}", RegistryValueKind.String);
        Refresh();
        IsEnabled = true;
        Log.Information("系统代理已设为 {Host}:{Port}", host, port);
        return Task.CompletedTask;
    }

    public Task DisableAsync()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegPath, writable: true)!;
        key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
        Refresh();
        IsEnabled = false;
        Log.Information("系统代理已关闭");
        return Task.CompletedTask;
    }

    private static void Refresh()
    {
        InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
        InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace LiveSniffer.Views;

/// <summary>手机抓取指引：显示代理地址与根证书路径，提供打开目录 / 复制路径。</summary>
public partial class MobileDialog : Window
{
    private string _certPath = "";

    public MobileDialog()
    {
        InitializeComponent();
    }

    /// <summary>addr 形如 "192.168.1.5:8888"；certPath 为导出的根证书文件路径。</summary>
    public void SetInfo(IReadOnlyList<string> addresses, string certPath)
    {
        _certPath = certPath;

        if (addresses.Count == 0)
        {
            AddressBox.Text = "未检测到局域网 IP（请确认已联网）";
            AddressBox.IsReadOnly = true;
        }
        else
        {
            AddressBox.Text = addresses[0];
            if (addresses.Count > 1)
                MoreAddressHint.Text = "其他可用地址：" + string.Join("，", addresses.Skip(1));
        }

        if (string.IsNullOrEmpty(certPath))
        {
            CertBox.Text = "尚未生成根证书：请先在主界面点一次「开始抓取」，再打开本窗口。";
            OpenCertBtn.IsEnabled = false;
            CopyPathBtn.IsEnabled = false;
        }
        else
        {
            CertBox.Text = certPath;
        }
    }

    private void OnOpenCertDir(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_certPath)) return;
        try
        {
            var dir = Path.GetDirectoryName(_certPath);
            if (string.IsNullOrEmpty(dir)) return;
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", dir);
            else
                Process.Start("xdg-open", dir);
        }
        catch { /* 打不开目录不影响指引 */ }
    }

    private async void OnCopyPath(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_certPath)) return;
        try
        {
            var clipboard = Clipboard;
            if (clipboard != null) await clipboard.SetTextAsync(_certPath);
        }
        catch { /* 忽略 */ }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}

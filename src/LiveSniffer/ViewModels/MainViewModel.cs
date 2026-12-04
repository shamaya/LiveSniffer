using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveSniffer.Models;
using LiveSniffer.Platform;
using LiveSniffer.Services;
using LiveSniffer.Views;
using Serilog;

namespace LiveSniffer.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly ISnifferService _sniffer;
    private readonly ISystemProxy _systemProxy;
    private readonly ICertStore _certStore;
    private readonly IAppPaths _paths;
    private readonly IStreamRecognizer _recognizer;
    private readonly ITaskEngine _engine;
    private readonly IPcapService _pcap;
    private readonly IPlayerService _player;
    private readonly IFfmpegLocator _locator;
    private readonly HashSet<string> _seen = new();

    public ObservableCollection<StreamItem> Streams { get; } = new();
    public ObservableCollection<MediaTask> Tasks { get; } = new();

    [ObservableProperty, NotifyPropertyChangedFor(nameof(SniffButtonText))]
    private bool _isSniffing;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ProxyButtonText))]
    private bool _systemProxyEnabled;

    [ObservableProperty] private bool _autoDownload;
    [ObservableProperty] private string _status = "就绪";
    [ObservableProperty] private StreamItem? _selectedStream;
    [ObservableProperty] private MediaTask? _selectedTask;
    [ObservableProperty] private string _videoUrl = "";

    /// <summary>底部名称框：编辑当前选中流的名称（选中变化时同步）。</summary>
    [ObservableProperty] private string _selectedStreamTitle = "";
    [ObservableProperty] private bool _hasSelectedStream;

    private bool _syncingTitle;

    public string SniffButtonText => IsSniffing ? "停止抓取" : "开始抓取";
    public string ProxyButtonText => SystemProxyEnabled ? "关闭HTTPS代理" : "开启HTTPS代理";

    // pcap 网卡抓包（RTMP 1935）
    public ObservableCollection<PcapDeviceInfo> Devices { get; } = new();

    /// <summary>本机局域网 IPv4 列表（手机抓取用）。</summary>
    public ObservableCollection<string> LanAddresses { get; } = new();

    [ObservableProperty] private PcapDeviceInfo? _selectedDevice;
    [ObservableProperty] private string _proxyAddressText = "未检测到局域网 IP";
    /// <summary>没有可用抓包网卡（通常是未安装 Npcap），UI 上显示安装引导按钮。</summary>
    [ObservableProperty] private bool _noPcapDevices;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PcapButtonText))]
    private bool _isPcapRunning;
    public string PcapButtonText => IsPcapRunning ? "停止抓包" : "开始抓包";

    public MainViewModel(ISnifferService sniffer, ISystemProxy systemProxy,
        ICertStore certStore, IAppPaths paths, IStreamRecognizer recognizer, ITaskEngine engine,
        IPcapService pcap, IPlayerService player, IFfmpegLocator locator)
    {
        _sniffer = sniffer;
        _systemProxy = systemProxy;
        _certStore = certStore;
        _paths = paths;
        _recognizer = recognizer;
        _engine = engine;
        _pcap = pcap;
        _player = player;
        _locator = locator;
        _sniffer.StreamFound += OnStreamFound;
        _engine.TaskAdded += task => Dispatcher.UIThread.Post(() =>
        {
            try { Tasks.Add(task); }
            catch (Exception ex) { Log.Error(ex, "任务加入列表失败"); }
        });
        _engine.TaskFinished += task => Dispatcher.UIThread.Post(() =>
        {
            try
            {
                Status = task.Status == RecordStatus.Failed
                    ? $"录制失败：{task.Title}（{task.Error}）"
                    : $"录制{task.StatusText}：{task.Title}";
            }
            catch (Exception ex) { Log.Error(ex, "更新任务结束状态失败"); }
        });
        _pcap.PushAddressFound += OnPcapAddressFound;
        RefreshDevices();   // 启动时枚举一次网卡
        RefreshNetworkInfo();
        if (_locator.Find() == null)
            Status = "就绪（未检测到 ffmpeg：录制时会提示选择路径）";
    }

    partial void OnSelectedStreamChanged(StreamItem? value)
    {
        HasSelectedStream = value != null;
        _syncingTitle = true;
        SelectedStreamTitle = value?.Title ?? "";
        _syncingTitle = false;
    }

    partial void OnSelectedStreamTitleChanged(string value)
    {
        if (_syncingTitle) return;
        if (SelectedStream != null && !string.Equals(SelectedStream.Title, value, StringComparison.Ordinal))
            SelectedStream.Title = value;
    }

    private void OnStreamFound(StreamItem item)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (!_seen.Add(item.Url)) return;
                Streams.Insert(0, item);   // 最新发现排在最上面
                if (AutoDownload)
                    _ = _engine.StartRecordingAsync(item);
            }
            catch (Exception ex) { Log.Error(ex, "添加抓取到的流失败"); }
        });
    }

    private void OnPcapAddressFound(RtmpPushInfo info)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (!_seen.Add(info.Url)) return;
                var kind = info.Kind == RtmpCaptureKind.Push ? "推流地址" : "播放地址";
                var title = $"{kind}：{info.Key ?? "(无流名)"}";
                Streams.Insert(0, new StreamItem(info.Url, "rtmp") { Title = title });
            }
            catch (Exception ex) { Log.Error(ex, "添加抓包地址失败"); }
        });
    }

    [RelayCommand]
    private void RefreshDevices()
    {
        try
        {
            Devices.Clear();
            foreach (var d in _pcap.GetDevices()) Devices.Add(d);
            if (Devices.Count > 0 && SelectedDevice == null) SelectedDevice = Devices[0];
            NoPcapDevices = Devices.Count == 0;
            Status = Devices.Count == 0
                ? "未发现网卡（请确认已安装 Npcap）"
                : $"发现 {Devices.Count} 块网卡";
        }
        catch (Exception ex) { Log.Error(ex, "枚举网卡失败"); Status = "枚举网卡失败：" + ex.Message; }
    }

    [RelayCommand]
    private void InstallNpcap()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://npcap.com/#download") { UseShellExecute = true });
            Status = "已打开 Npcap 下载页：安装时请勾选 WinPcap API 兼容模式，装完点「刷新」";
        }
        catch (Exception ex) { Log.Warning(ex, "打开 Npcap 下载页失败"); Status = "请手动访问 https://npcap.com 下载安装 Npcap"; }
    }

    [RelayCommand]
    private void TogglePcap()
    {
        try
        {
            if (IsPcapRunning)
            {
                _pcap.Stop();
                IsPcapRunning = false;
                Status = "抓包已停止";
            }
            else
            {
                if (SelectedDevice == null) { Status = "请先选择网卡"; return; }
                _pcap.Start(SelectedDevice.Name);
                IsPcapRunning = true;
                Status = $"抓包中：{SelectedDevice.Description}（监听 1935 端口 RTMP）";
            }
        }
        catch (Exception ex) { Log.Error(ex, "切换抓包失败"); Status = "失败：" + ex.Message; }
    }

    [RelayCommand]
    private void ToggleSniff()
    {
        try
        {
            if (IsSniffing)
            {
                _sniffer.Stop();
                IsSniffing = false;
                Status = "嗅探已停止";
            }
            else
            {
                _sniffer.Start();
                IsSniffing = true;
                Status = $"嗅探中… 代理端口 {_sniffer.Port}（需同时开启系统代理）";
            }
        }
        catch (Exception ex) { Log.Error(ex, "切换嗅探失败"); Status = "失败：" + ex.Message; }
    }

    [RelayCommand]
    private async Task ToggleSystemProxyAsync()
    {
        try
        {
            if (SystemProxyEnabled)
            {
                await _systemProxy.DisableAsync();
                SystemProxyEnabled = false;
                Status = "系统代理已关闭";
            }
            else
            {
                await _systemProxy.EnableAsync("127.0.0.1", _sniffer.Port);
                SystemProxyEnabled = true;
                Status = "系统代理已开启";
            }
        }
        catch (Exception ex) { Log.Error(ex, "切换系统代理失败"); Status = "失败：" + ex.Message; }
    }

    [RelayCommand]
    private async Task InstallCertificateAsync()
    {
        try
        {
            Status = "正在导出根证书…";
            var cert = _sniffer.GetRootCertificate()
                ?? throw new InvalidOperationException("根证书尚未生成，请先点一次“开始抓取”");
            await _certStore.ExportAsync(cert, _paths.RootCertPath);
            Status = "正在安装到受信任根（将请求管理员授权，请确认）…";
            await _certStore.InstallTrustedRootAsync(_paths.RootCertPath);
            Status = "证书安装完成，重启浏览器后 HTTPS 抓取生效";
        }
        catch (Exception ex) { Log.Error(ex, "安装证书失败"); Status = "失败：" + ex.Message; }
    }

    [RelayCommand]
    private void AddManual()
    {
        if (string.IsNullOrWhiteSpace(VideoUrl)) return;
        var type = _recognizer.Classify(VideoUrl) ?? "unknown";
        OnStreamFound(new StreamItem(VideoUrl, type));
        VideoUrl = "";
    }

    [RelayCommand]
    private void ClearList()
    {
        Streams.Clear();
        _seen.Clear();
        Status = "列表已清空";
    }

    /// <summary>录制指定流（列表行按钮 / 底部按钮共用）。</summary>
    [RelayCommand]
    private async Task RecordStreamAsync(StreamItem? item)
    {
        if (item == null) { Status = "请先在列表中选择一条流"; return; }

        // 先确保 ffmpeg 可用；缺失时引导用户选择并记住路径
        if (_locator.Find() == null && await ShowFfmpegDialogAsync() == null)
        {
            Status = "已取消录制：未指定 ffmpeg";
            return;
        }

        try
        {
            Status = $"开始录制：{item.Title}";
            var task = await _engine.StartRecordingAsync(item);
            if (task.Status == RecordStatus.Failed && !string.IsNullOrEmpty(task.Error))
                Status = "录制失败：" + task.Error;
            else
                Status = $"录制中：{System.IO.Path.GetFileName(task.OutputPath)}";
        }
        catch (Exception ex) { Log.Error(ex, "启动录制失败"); Status = "失败：" + ex.Message; }
    }

    [RelayCommand]
    private Task RecordSelectedAsync() => RecordStreamAsync(SelectedStream);

    private async Task<string?> ShowFfmpegDialogAsync()
    {
        var dialog = new FfmpegDialog();
        dialog.Init(_locator);
        var owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
            ?? throw new InvalidOperationException("无法获取主窗口");
        var ok = await dialog.ShowDialog<bool?>(owner);
        return ok == true ? dialog.SelectedPath : null;
    }

    [RelayCommand]
    private void OpenDownloadFolder()
    {
        try
        {
            Directory.CreateDirectory(_paths.DownloadDir);
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.DownloadDir}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", _paths.DownloadDir);
            else
                Process.Start("xdg-open", _paths.DownloadDir);
            Status = "下载目录：" + _paths.DownloadDir;
        }
        catch (Exception ex) { Log.Warning(ex, "打开下载目录失败"); Status = "打开下载目录失败：" + ex.Message; }
    }

    [RelayCommand]
    private async Task StopTaskAsync(MediaTask? task)
    {
        if (task == null) return;
        await _engine.StopAsync(task);
        Status = $"已停止：{task.OutputFileName}";
    }

    /// <summary>把录完的 flv 转成 mp4（原 flv 保留）。</summary>
    [RelayCommand]
    private async Task TranscodeTaskAsync(MediaTask? task)
    {
        if (task == null) return;

        if (_locator.Find() == null && await ShowFfmpegDialogAsync() == null)
        {
            Status = "已取消转码：未指定 ffmpeg";
            return;
        }

        try
        {
            Status = $"转码中：{task.OutputFileName}";
            await _engine.TranscodeToMp4Async(task);
            Status = $"已生成 MP4：{Path.GetFileName(task.TranscodedPath)}";
        }
        catch (Exception ex) { Log.Error(ex, "转码失败"); Status = "转码失败：" + ex.Message; }
    }

    [RelayCommand]
    private async Task PlayStreamAsync(StreamItem? item)
    {
        if (item == null) { Status = "请先在列表中选择一条流"; return; }
        try
        {
            Status = "正在启动播放器…";
            var player = await _player.PlayAsync(item);
            Status = $"已用 {player} 播放：{item.Title}";
        }
        catch (Exception ex) { Log.Error(ex, "播放失败"); Status = "播放失败：" + ex.Message; }
    }

    [RelayCommand]
    private async Task ShowMobileDialogAsync()
    {
        try
        {
            RefreshNetworkInfo();

            // 根证书：导出 .cer（Android/iOS 安装用）和 .pem（部分客户端用）
            string? certPath = null;
            var cert = _sniffer.GetRootCertificate();
            if (cert != null)
            {
                certPath = _paths.RootCertPath;
                await _certStore.ExportAsync(cert, certPath);
                try
                {
                    var pem = System.IO.Path.ChangeExtension(certPath, ".pem");
                    await System.IO.File.WriteAllTextAsync(pem, cert.ExportCertificatePem());
                }
                catch (Exception ex) { Log.Warning(ex, "导出 pem 失败"); }
            }

            var addrs = LanAddresses.Select(ip => $"{ip}:{_sniffer.Port}").ToList();
            var dialog = new MobileDialog();
            dialog.SetInfo(addrs, certPath ?? "");
            var owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
                ?? throw new InvalidOperationException("无法获取主窗口");
            await dialog.ShowDialog(owner);
            Status = "手机抓取：按提示把手机代理指向本机 IP:8888";
        }
        catch (Exception ex) { Log.Error(ex, "打开手机抓取指引失败"); Status = "失败：" + ex.Message; }
    }

    private void RefreshNetworkInfo()
    {
        var ips = NetworkHelper.GetLanIPv4();
        LanAddresses.Clear();
        foreach (var ip in ips) LanAddresses.Add(ip);
        ProxyAddressText = ips.Count > 0 ? $"{ips[0]}:{_sniffer.Port}" : "未检测到局域网 IP";
    }

    [RelayCommand]
    private async Task CopyUrlAsync(StreamItem? item)
    {
        if (item == null) return;
        try
        {
            var win = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            var clipboard = win?.Clipboard;
            if (clipboard != null)
            {
                await clipboard.SetTextAsync(item.Url);
                Status = "已复制地址到剪贴板";
            }
        }
        catch (Exception ex) { Log.Warning(ex, "复制失败"); Status = "复制失败：" + ex.Message; }
    }

    [RelayCommand]
    private void OpenFolder(MediaTask? task)
    {
        if (task == null || string.IsNullOrEmpty(task.OutputPath) || !File.Exists(task.OutputPath))
        {
            Status = "文件不存在或尚未生成";
            return;
        }
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{task.OutputPath}\"") { UseShellExecute = false });
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", Path.GetDirectoryName(task.OutputPath)!);
            else
                Process.Start("xdg-open", Path.GetDirectoryName(task.OutputPath)!);
        }
        catch (Exception ex) { Log.Warning(ex, "打开目录失败"); Status = "打开目录失败"; }
    }

    /// <summary>窗口关闭时调用：停止所有 ffmpeg、恢复系统代理、停止嗅探。</summary>
    public async Task CleanupAsync()
    {
        try { await _engine.StopAllAsync(); } catch { }
        try { _pcap.Stop(); IsPcapRunning = false; } catch { }
        try { _sniffer.Stop(); IsSniffing = false; } catch { }
        try { await _systemProxy.DisableAsync(); SystemProxyEnabled = false; } catch { }
    }
}

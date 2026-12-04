using System;
using System.Diagnostics;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LiveSniffer.Services;
using Serilog;

namespace LiveSniffer.Views;

/// <summary>ffmpeg 缺失引导：自动搜索 / 手动选择 / 打开下载页，选择结果会被记住。</summary>
public partial class FfmpegDialog : Window
{
    private IFfmpegLocator? _locator;

    public string? SelectedPath { get; private set; }

    public FfmpegDialog()
    {
        InitializeComponent();
    }

    public void Init(IFfmpegLocator locator) => _locator = locator;

    private void OnAutoSearch(object? sender, RoutedEventArgs e)
    {
        try
        {
            var p = _locator?.Find();
            if (!string.IsNullOrEmpty(p))
            {
                SelectedPath = p;
                _locator!.SavePreference(p);
                Close(true);
                return;
            }
            HintText.Text = "仍未找到。请点「浏览选择 ffmpeg.exe…」手动指定，或先安装（winget install ffmpeg）后重试。";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "自动搜索 ffmpeg 失败");
            HintText.Text = "自动搜索出错：" + ex.Message;
        }
    }

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 ffmpeg.exe",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("ffmpeg") { Patterns = new[] { "ffmpeg.exe", "ffmpeg" } },
                    FilePickerFileTypes.All
                }
            });
            var file = files.FirstOrDefault();
            var path = file?.TryGetLocalPath();
            if (string.IsNullOrEmpty(path)) return;
            if (!string.Equals(System.IO.Path.GetFileName(path), OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg",
                    StringComparison.OrdinalIgnoreCase))
            {
                HintText.Text = "请选择 ffmpeg.exe（不是 ffplay/ffprobe）。";
                return;
            }
            SelectedPath = path;
            _locator?.SavePreference(path);
            Close(true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "选择 ffmpeg 失败");
            HintText.Text = "选择失败：" + ex.Message;
        }
    }

    private void OnDownload(object? sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://www.gyan.dev/ffmpeg/builds/") { UseShellExecute = true });
            HintText.Text = "已打开下载页：下载 full build，解压后把 bin\\ffmpeg.exe 路径选进来即可；也可以执行 winget install ffmpeg。";
        }
        catch (Exception ex)
        {
            HintText.Text = "打开下载页失败，请手动访问 https://ffmpeg.org/download.html";
            Log.Warning(ex, "打开 ffmpeg 下载页失败");
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}

using System;
using System.IO;
using Avalonia;
using LiveSniffer.Platform;
using LiveSniffer.Services;
using LiveSniffer.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace LiveSniffer;

sealed class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        ConfigureLogging();
        HookGlobalExceptionHandlers();
        AppServices.Provider = ConfigureServices();
        LogEnvironment();

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "程序因未处理异常退出");
        }
        finally
        {
            // 兜底清理：无论怎么退出，都停止所有 ffmpeg 子进程、恢复系统代理、停止嗅探
            try { AppServices.Get<ITaskEngine>().StopAllAsync().Wait(TimeSpan.FromSeconds(5)); } catch { }
            try { AppServices.Get<IPcapService>().Stop(); } catch { }
            try { AppServices.Get<ISystemProxy>().DisableAsync().Wait(TimeSpan.FromSeconds(5)); } catch { }
            try { AppServices.Get<ISnifferService>().Stop(); } catch { }
            Log.CloseAndFlush();
        }
    }

    /// <summary>
    /// 全局异常兜底：UI 线程/后台线程的未捕获异常都先落盘，避免无声闪退无迹可查。
    /// </summary>
    private static void HookGlobalExceptionHandlers()
    {
        // UI 线程异常：拦截并记录，不让程序直接退出（录制中尤其重要）
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            try { Log.Error(e.Exception, "UI 线程未处理异常（已拦截，程序继续运行）"); } catch { }
            e.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { Log.Fatal(e.ExceptionObject as Exception, "未处理异常（进程即将退出）"); }
            catch { }
            Log.CloseAndFlush();
        };

        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "未观察的任务异常");
            e.SetObserved();   // 标记已处理，避免进程被升级终止
        };
    }

    /// <summary>启动时记录关键依赖是否就绪，便于用户反馈问题时定位。</summary>
    private static void LogEnvironment()
    {
        try
        {
            var ffmpeg = AppServices.Get<IFfmpegLocator>().Find();
            Log.Information("ffmpeg: {Path}", ffmpeg ?? "未找到（录制/推流不可用）");

            var devices = AppServices.Get<IPcapService>().GetDevices();
            Log.Information("抓包网卡: {Count} 个{NpcapHint}", devices.Count,
                devices.Count == 0 ? "（未安装 Npcap 或无可用网卡）" : "");

            Log.Information("下载目录: {Dir}", AppServices.Get<IAppPaths>().DownloadDir);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "环境自检失败");
        }
    }

    private static void ConfigureLogging()
    {
        var logDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LiveSniffer", "logs");
        Directory.CreateDirectory(logDir);

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(logDir, "live-sniffer-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: 20 * 1024 * 1024,
                rollOnFileSizeLimit: true)
            .CreateLogger();
    }

    private static IServiceProvider ConfigureServices()
    {
        var s = new ServiceCollection();
        s.AddSingleton<IAppPaths, AppPaths>();
        s.AddSingleton<IStreamRecognizer, StreamRecognizer>();
        s.AddSingleton<ISystemProxy>(_ =>
            OperatingSystem.IsWindows() ? new SystemProxyWindows()
            : OperatingSystem.IsLinux() ? new SystemProxyLinux()
            : new NullSystemProxy());
        s.AddSingleton<ICertStore>(_ =>
            OperatingSystem.IsWindows() ? new CertStoreWindows()
            : OperatingSystem.IsLinux() ? new CertStoreLinux()
            : new NullCertStore());
        s.AddSingleton<ISnifferService, ProxySnifferService>();
        s.AddSingleton<IM3u8Resolver, M3u8Resolver>();
        s.AddSingleton<IFfmpegLocator, FfmpegLocator>();
        s.AddSingleton<ITaskEngine, TaskEngine>();
        s.AddSingleton<IPcapService, PcapService>();
        s.AddSingleton<IPlayerService, PlayerService>();
        s.AddSingleton<MainViewModel>();
        return s.BuildServiceProvider();
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}

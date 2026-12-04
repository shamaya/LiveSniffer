using System;
using System.IO;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using LiveSniffer.Models;
using Serilog;
using Titanium.Web.Proxy;
using Titanium.Web.Proxy.EventArguments;
using Titanium.Web.Proxy.Models;

namespace LiveSniffer.Services;

/// <summary>
/// 基于 Titanium.Web.Proxy 的本地 MITM 嗅探服务：
/// 监听 0.0.0.0:8888，解密 HTTPS，对每个请求做流识别，命中后触发 StreamFound。
/// 手机抓取靠监听 0.0.0.0 + 手机走代理实现。
/// </summary>
public class ProxySnifferService : ISnifferService, IDisposable
{
    private readonly IStreamRecognizer _recognizer;
    private readonly IAppPaths _paths;
    private readonly ProxyServer _proxy = new();
    private ExplicitProxyEndPoint? _endPoint;

    public int Port { get; } = 8888;
    public bool IsRunning { get; private set; }
    public event Action<StreamItem>? StreamFound;

    public ProxySnifferService(IStreamRecognizer recognizer, IAppPaths paths)
    {
        _recognizer = recognizer;
        _paths = paths;
    }

    public void Start()
    {
        if (IsRunning) return;

        PrepareRootCertificate();

        _endPoint = new ExplicitProxyEndPoint(IPAddress.Any, Port, decryptSsl: true);
        _proxy.AddEndPoint(_endPoint);
        _proxy.BeforeRequest += OnBeforeRequest;
        _proxy.Start();
        IsRunning = true;
        Log.Information("代理嗅探已启动，监听 0.0.0.0:{Port}", Port);
    }

    /// <summary>
    /// 根证书统一放在应用数据目录的 certs 下：私钥不落在程序目录，避免被打包分发；
    /// 首次生成后复用，并自动导出 .cer 供安装到系统/手机。
    /// </summary>
    private void PrepareRootCertificate()
    {
        try
        {
            Directory.CreateDirectory(_paths.CertDir);
            MigrateLegacyPfx();
            _proxy.CertificateManager.PfxFilePath = _paths.RootPfxPath;
            _proxy.CertificateManager.EnsureRootCertificate();
            RestrictPfxPermission();

            var cert = _proxy.CertificateManager.RootCertificate;
            if (cert != null)
            {
                File.WriteAllBytes(_paths.RootCertPath, cert.Export(X509ContentType.Cert));
                Log.Information("根证书: {Pfx}，已导出 {Cer}", _paths.RootPfxPath, _paths.RootCertPath);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "准备根证书失败");
            throw;
        }
    }

    /// <summary>旧版本把 rootCert.pfx 生成在程序目录，迁移过来以复用已安装的根证书（否则已信任的证书会失效）。</summary>
    private void MigrateLegacyPfx()
    {
        if (File.Exists(_paths.RootPfxPath)) return;
        foreach (var dir in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            var legacy = Path.Combine(dir, "rootCert.pfx");
            if (!File.Exists(legacy)) continue;
            try
            {
                File.Move(legacy, _paths.RootPfxPath);
                Log.Information("已迁移旧版根证书: {From} -> {To}", legacy, _paths.RootPfxPath);
            }
            catch (Exception ex) { Log.Warning(ex, "迁移旧版根证书失败: {Path}", legacy); }
            return;
        }
    }

    /// <summary>pfx 含私钥，Linux/macOS 下收紧为仅当前用户可读写。</summary>
    private void RestrictPfxPermission()
    {
        if (OperatingSystem.IsWindows() || !File.Exists(_paths.RootPfxPath)) return;
        try
        {
            File.SetUnixFileMode(_paths.RootPfxPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) { Log.Warning(ex, "设置根证书私钥权限失败"); }
    }

    public void Stop()
    {
        if (!IsRunning) return;
        try
        {
            _proxy.BeforeRequest -= OnBeforeRequest;
            // 先移除端点再停代理：_proxy.Stop() 内部会清空端点，之后再移除会抛
            // "Cannot remove endPoints not added to proxy"
            if (_endPoint != null)
            {
                try { _proxy.RemoveEndPoint(_endPoint); } catch { }
                _endPoint = null;
            }
            _proxy.Stop();
        }
        catch (Exception ex) { Log.Warning(ex, "停止代理时出错"); }
        IsRunning = false;
        Log.Information("代理嗅探已停止");
    }

    public X509Certificate2? GetRootCertificate() => _proxy.CertificateManager.RootCertificate;

    private async Task OnBeforeRequest(object? sender, SessionEventArgs e)
    {
        try
        {
            var req = e.HttpClient.Request;
            var type = _recognizer.Classify(req.Url);
            if (type != null)
            {
                var item = new StreamItem(req.Url, type)
                {
                    RequestHeaders = CaptureHeaders(req)
                };
                StreamFound?.Invoke(item);
            }
        }
        catch (Exception ex) { Log.Warning(ex, "处理请求时出错"); }

        await Task.CompletedTask;
    }

    /// <summary>抽取录制时需要透传给 ffmpeg 的关键请求头。</summary>
    private static System.Collections.Generic.Dictionary<string, string> CaptureHeaders(
        Titanium.Web.Proxy.Http.Request req)
    {
        var d = new System.Collections.Generic.Dictionary<string, string>(
            System.StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var h in req.Headers)
            {
                if (h.Name is "Referer" or "Origin" or "User-Agent" or "Cookie")
                    d[h.Name] = h.Value;
            }
        }
        catch { /* 头集合类型差异，忽略 */ }
        return d;
    }

    public void Dispose() => Stop();
}

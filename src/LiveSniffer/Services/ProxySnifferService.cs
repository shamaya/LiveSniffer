using System;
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
    private readonly ProxyServer _proxy = new();
    private ExplicitProxyEndPoint? _endPoint;

    public int Port { get; } = 8888;
    public bool IsRunning { get; private set; }
    public event Action<StreamItem>? StreamFound;

    public ProxySnifferService(IStreamRecognizer recognizer)
    {
        _recognizer = recognizer;
    }

    public void Start()
    {
        if (IsRunning) return;

        // 生成/加载根证书（首次运行会在用户目录生成；后续复用）
        _proxy.CertificateManager.EnsureRootCertificate();

        _endPoint = new ExplicitProxyEndPoint(IPAddress.Any, Port, decryptSsl: true);
        _proxy.AddEndPoint(_endPoint);
        _proxy.BeforeRequest += OnBeforeRequest;
        _proxy.Start();
        IsRunning = true;
        Log.Information("代理嗅探已启动，监听 0.0.0.0:{Port}", Port);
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

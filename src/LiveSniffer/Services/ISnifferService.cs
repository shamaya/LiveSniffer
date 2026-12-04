using System;
using System.Security.Cryptography.X509Certificates;
using LiveSniffer.Models;

namespace LiveSniffer.Services;

/// <summary>嗅探服务抽象：启动/停止代理，发现流时触发事件，暴露根证书。</summary>
public interface ISnifferService
{
    int Port { get; }
    bool IsRunning { get; }
    event Action<StreamItem>? StreamFound;
    void Start();
    void Stop();
    X509Certificate2? GetRootCertificate();
}

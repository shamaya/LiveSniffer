using System.Collections.Generic;
using LiveSniffer.Models;

namespace LiveSniffer.Services;

/// <summary>网卡抓包服务：抓 1935 端口 RTMP，解析推流/播放地址。</summary>
public interface IPcapService
{
    /// <summary>当前是否正在抓包。</summary>
    bool IsRunning { get; }

    /// <summary>枚举可用网卡（未装 Npcap 时返回空列表）。</summary>
    IReadOnlyList<PcapDeviceInfo> GetDevices();

    /// <summary>在指定网卡上开始抓包，filter 默认只抓 RTMP(1935)。</summary>
    void Start(string deviceName, string filter = "tcp port 1935");

    void Stop();

    /// <summary>解析到 RTMP 地址时触发（在抓包线程上）。</summary>
    event Action<RtmpPushInfo>? PushAddressFound;
}

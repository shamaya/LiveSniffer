using System;
using System.Collections.Generic;
using System.IO;
using LiveSniffer.Models;
using PacketDotNet;
using SharpPcap;

namespace LiveSniffer.Services;

/// <summary>
/// 网卡抓包服务：在指定网卡上抓 tcp port 1935，做 TCP 流重组后喂给
/// RtmpStreamParser，把解析出的推流/播放地址通过事件上报。
/// 依赖 Npcap/WinPcap；未安装时 GetDevices 返回空列表。
/// </summary>
public class PcapService : IPcapService
{
    private ILiveDevice? _device;
    private readonly Dictionary<string, RtmpStreamParser> _parsers = new();
    private readonly Dictionary<string, uint> _lastSeq = new();
    private readonly object _lock = new();

    public bool IsRunning { get; private set; }
    public event Action<RtmpPushInfo>? PushAddressFound;

    public IReadOnlyList<PcapDeviceInfo> GetDevices()
    {
        try
        {
            var list = new List<PcapDeviceInfo>();
            foreach (var d in CaptureDeviceList.Instance)
                list.Add(new PcapDeviceInfo(d.Name, string.IsNullOrEmpty(d.Description) ? d.Name : d.Description));
            return list;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "枚举网卡失败（可能未安装 Npcap）");
            return Array.Empty<PcapDeviceInfo>();
        }
    }

    public void Start(string deviceName, string filter = "tcp port 1935")
    {
        Stop();

        ILiveDevice? dev = null;
        foreach (var d in CaptureDeviceList.Instance)
            if (d.Name == deviceName) { dev = d; break; }
        if (dev == null) throw new ArgumentException("找不到指定网卡：" + deviceName);

        dev.OnPacketArrival += OnPacket;
        dev.Open(DeviceModes.Promiscuous | DeviceModes.DataTransferUdp);
        dev.Filter = filter;
        dev.StartCapture();
        _device = dev;
        IsRunning = true;
        Serilog.Log.Information("pcap 抓包已启动：{Device}，filter={Filter}", deviceName, filter);
    }

    public void Stop()
    {
        if (_device == null) return;
        try { _device.StopCapture(); } catch { }
        try { _device.Close(); } catch { }
        try { _device.OnPacketArrival -= OnPacket; } catch { }
        _device = null;
        IsRunning = false;
        lock (_lock) { _parsers.Clear(); _lastSeq.Clear(); }
        Serilog.Log.Information("pcap 抓包已停止");
    }

    private void OnPacket(object sender, PacketCapture e)
    {
        try
        {
            var raw = e.GetPacket();
            var packet = Packet.ParsePacket(raw.LinkLayerType, raw.Data);
            var tcp = packet.Extract<TcpPacket>();
            if (tcp == null) return;

            var ip = packet.Extract<IPPacket>();
            if (ip == null) return;

            // 只关心到 1935 的出站流（connect/publish 命令由客户端发出）
            if (tcp.DestinationPort != 1935) return;

            var payload = tcp.PayloadData;
            if (payload == null || payload.Length == 0) return;

            var key = $"{ip.SourceAddress}:{tcp.SourcePort}->{ip.DestinationAddress}:{tcp.DestinationPort}";

            lock (_lock)
            {
                // 去重：同一 seq 的重传包跳过（本机流量基本有序，做个简单保护）
                uint seq = tcp.SequenceNumber;
                if (_lastSeq.TryGetValue(key, out var last) && last != 0 && seq == last) return;
                _lastSeq[key] = seq + (uint)payload.Length;

                if (!_parsers.TryGetValue(key, out var parser))
                {
                    parser = new RtmpStreamParser();
                    parser.PushUrlFound += info =>
                    {
                        try { PushAddressFound?.Invoke(info); }
                        catch (Exception ex) { Serilog.Log.Debug(ex, "转发抓包地址失败"); }
                    };
                    _parsers[key] = parser;
                }
                parser.Feed(payload, 0, payload.Length);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "pcap 包解析异常");
        }
    }
}

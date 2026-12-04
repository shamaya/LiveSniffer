using System;
using System.Collections.Generic;
using System.Text;

namespace LiveSniffer.Services;

/// <summary>抓到的 RTMP 地址种类。</summary>
public enum RtmpCaptureKind { Push, Play }

/// <summary>从 RTMP 流里解析出的地址信息。</summary>
public record RtmpPushInfo(string Url, string Server, string? Key, string? App, RtmpCaptureKind Kind);

/// <summary>
/// 增量解析单条 TCP 流（客户端→服务器，目的端口 1935）中的 RTMP 协议：
/// 跳过客户端握手(C0/C1/C2) → 重组 RTMP chunk → 解析 AMF0 命令 →
/// 提取 connect 的 tcUrl 与 publish/play 的流名，拼成完整地址。
/// 每个 TCP 流一个实例，单线程顺序喂入数据，无需加锁。
/// </summary>
public class RtmpStreamParser
{
    // 客户端握手：C0(1) + C1(1536) + C2(1536) = 3073 字节
    private const int HandshakeSize = 1 + 1536 + 1536;

    private readonly List<byte> _data = new();
    private int _pos;
    private bool _handshakeConsumed;

    private readonly Dictionary<int, ChunkStream> _streams = new();
    private int _chunkSize = 128;

    private string? _tcUrl;
    private string? _app;
    private string? _streamName;
    private RtmpCaptureKind _kind;
    private bool _emitted;

    /// <summary>解析出完整地址时触发（每条流最多触发一次）。</summary>
    public event Action<RtmpPushInfo>? PushUrlFound;

    public void Feed(byte[] data, int offset, int count)
    {
        for (int i = 0; i < count; i++) _data.Add(data[offset + i]);
        TryProcess();
    }

    private void TryProcess()
    {
        if (!_handshakeConsumed)
        {
            if (_data.Count - _pos < HandshakeSize) return;
            _pos += HandshakeSize;
            _handshakeConsumed = true;
        }
        ParseChunks();
    }

    private void ParseChunks()
    {
        while (true)
        {
            int avail = _data.Count - _pos;
            if (avail < 1) return;

            int b = _data[_pos];
            int fmt = b >> 6;
            int csid = b & 0x3f;
            int basicLen = 1;
            if (csid == 0)
            {
                if (avail < 2) return;
                csid = _data[_pos + 1] + 64;
                basicLen = 2;
            }
            else if (csid == 1)
            {
                if (avail < 3) return;
                csid = _data[_pos + 1] + (_data[_pos + 2] << 8) + 64;
                basicLen = 3;
            }

            int msgHeaderLen = fmt switch { 0 => 11, 1 => 7, 2 => 3, _ => 0 };
            int headerTotal = basicLen + msgHeaderLen;
            if (avail < headerTotal) return;

            // 解析消息头
            int timestamp = 0;
            int timestampDelta = 0;
            int messageLength = 0;
            byte typeId = 0;
            uint messageStreamId = 0;
            bool extended = false;

            switch (fmt)
            {
                case 0:
                    timestamp = ReadUInt24(_data, _pos + basicLen);
                    messageLength = ReadUInt24(_data, _pos + basicLen + 3);
                    typeId = _data[_pos + basicLen + 6];
                    messageStreamId = ReadUInt32LE(_data, _pos + basicLen + 7);
                    if (timestamp == 0xffffff) extended = true;
                    break;
                case 1:
                    timestampDelta = ReadUInt24(_data, _pos + basicLen);
                    messageLength = ReadUInt24(_data, _pos + basicLen + 3);
                    typeId = _data[_pos + basicLen + 6];
                    if (timestampDelta == 0xffffff) extended = true;
                    break;
                case 2:
                    timestampDelta = ReadUInt24(_data, _pos + basicLen);
                    if (timestampDelta == 0xffffff) extended = true;
                    break;
            }

            int extendedLen = extended ? 4 : 0;
            int chunkStart = _pos;
            int payloadOffset = chunkStart + headerTotal + extendedLen;

            // 取/建该 csid 的流状态
            if (!_streams.TryGetValue(csid, out var cs))
            {
                cs = new ChunkStream();
                _streams[csid] = cs;
            }

            // fmt3 且有未完成消息：沿用上次的 extended 标记
            if (fmt == 3)
            {
                extended = cs.ExpectExtended;
                extendedLen = extended ? 4 : 0;
                payloadOffset = chunkStart + basicLen + extendedLen;
            }

            // 更新流状态
            switch (fmt)
            {
                case 0:
                    cs.Timestamp = timestamp;
                    cs.MessageLength = messageLength;
                    cs.MessageTypeId = typeId;
                    cs.MessageStreamId = messageStreamId;
                    cs.Remaining = messageLength;
                    cs.MessageBuffer = new List<byte>(messageLength);
                    break;
                case 1:
                    cs.Timestamp += timestampDelta;
                    cs.MessageLength = messageLength;
                    cs.MessageTypeId = typeId;
                    cs.Remaining = messageLength;
                    cs.MessageBuffer = new List<byte>(messageLength);
                    break;
                case 2:
                    cs.Timestamp += timestampDelta;
                    break;
            }
            cs.ExpectExtended = extended;

            // 本 chunk 携带的 payload 长度
            int payloadLen = Math.Min(cs.Remaining, _chunkSize);
            if (payloadLen <= 0)
            {
                // fmt3 无新数据但无未完成消息：跳过这个空 chunk 头
                _pos = payloadOffset;
                continue;
            }

            if (_data.Count - _pos < headerTotal + extendedLen + payloadLen)
                return; // 数据不够，等下一批

            // 拷贝 payload
            for (int i = 0; i < payloadLen; i++)
                cs.MessageBuffer!.Add(_data[payloadOffset + i]);
            cs.Remaining -= payloadLen;
            _pos = payloadOffset + payloadLen;

            // 消息完整
            if (cs.Remaining == 0 && cs.MessageBuffer != null)
            {
                var payload = cs.MessageBuffer.ToArray();
                HandleMessage(cs.MessageTypeId, payload);
                cs.MessageBuffer = null;
            }
        }
    }

    private void HandleMessage(byte typeId, byte[] payload)
    {
        // 1 = Set Chunk Size
        if (typeId == 1 && payload.Length >= 4)
        {
            _chunkSize = ReadInt32BE(payload, 0);
            if (_chunkSize <= 0) _chunkSize = 128;
            return;
        }

        // 20 = AMF0 command, 17 = AMF3 command
        if (typeId != 20 && typeId != 17) return;

        int off = 0;
        if (typeId == 17) { if (payload.Length < 1) return; off = 1; } // 跳过 AMF3 标记

        try
        {
            var cmd = ReadAmf0String(payload, ref off);
            if (cmd == null) return;

            switch (cmd)
            {
                case "connect":
                    ReadAmf0Value(payload, ref off); // transaction id
                    var obj = ReadAmf0Value(payload, ref off);
                    if (obj is Dictionary<string, object?> d)
                    {
                        if (d.TryGetValue("tcUrl", out var u) && u is string su) _tcUrl = su;
                        if (d.TryGetValue("app", out var a) && a is string sa) _app = sa;
                    }
                    _kind = RtmpCaptureKind.Push; // 默认推流方向，若后续是 play 再改
                    TryEmit();
                    break;

                case "publish":
                    ReadAmf0Value(payload, ref off); // tx id
                    ReadAmf0Value(payload, ref off); // null
                    var pubName = ReadAmf0String(payload, ref off);
                    if (pubName != null) { _streamName = pubName; _kind = RtmpCaptureKind.Push; TryEmit(); }
                    break;

                case "play":
                    ReadAmf0Value(payload, ref off); // tx id
                    ReadAmf0Value(payload, ref off); // null
                    var playName = ReadAmf0String(payload, ref off);
                    if (playName != null) { _streamName = playName; _kind = RtmpCaptureKind.Play; TryEmit(); }
                    break;
            }
        }
        catch { /* 解析失败忽略，不影响后续包 */ }
    }

    private void TryEmit()
    {
        if (_emitted) return;
        // 只在 tcUrl(服务器/应用) + 流名 都拿到后上报完整地址，避免半成品重复行
        if (string.IsNullOrEmpty(_tcUrl) || string.IsNullOrEmpty(_streamName)) return;

        string url = _tcUrl!.TrimEnd('/') + "/" + _streamName;
        _emitted = true; // 每条流只上报一次
        PushUrlFound?.Invoke(new RtmpPushInfo(url, _tcUrl!, _streamName, _app, _kind));
    }

    // ---------- AMF0 读取 ----------

    private static string? ReadAmf0String(byte[] d, ref int o)
    {
        return ReadAmf0Value(d, ref o) as string;
    }

    private static object? ReadAmf0Value(byte[] d, ref int o)
    {
        if (o >= d.Length) return null;
        byte t = d[o++];
        switch (t)
        {
            case 0x00: // Number (double, big-endian)
                if (o + 8 > d.Length) return null;
                o += 8;
                return BitConverter.Int64BitsToDouble(ReadInt64BE(d, o - 8));
            case 0x01: // Boolean
                if (o >= d.Length) return null;
                return d[o++] != 0;
            case 0x02: // String (2-byte length)
                return ReadAmf0ShortString(d, ref o);
            case 0x03: // Object
            case 0x08: // ECMA array
                return ReadAmf0Object(d, ref o, t == 0x08);
            case 0x04: // MovieClip (reserved)
            case 0x05: // Null
            case 0x06: // Undefined
            case 0x07: // Reference
                return null;
            case 0x0A: // Strict array
                {
                    if (o + 4 > d.Length) return null;
                    int count = ReadInt32BE(d, o); o += 4;
                    var arr = new object?[count];
                    for (int i = 0; i < count; i++) arr[i] = ReadAmf0Value(d, ref o);
                    return arr;
                }
            case 0x0C: // Long string (4-byte length)
                {
                    if (o + 4 > d.Length) return null;
                    int len = ReadInt32BE(d, o); o += 4;
                    if (o + len > d.Length) return null;
                    var s = Encoding.UTF8.GetString(d, o, len); o += len;
                    return s;
                }
            default:
                return null;
        }
    }

    private static string? ReadAmf0ShortString(byte[] d, ref int o)
    {
        if (o + 2 > d.Length) return null;
        int len = ReadUInt16BE(d, o); o += 2;
        if (o + len > d.Length) return null;
        var s = Encoding.UTF8.GetString(d, o, len); o += len;
        return s;
    }

    private static Dictionary<string, object?>? ReadAmf0Object(byte[] d, ref int o, bool ecmaArray)
    {
        if (ecmaArray)
        {
            if (o + 4 > d.Length) return null;
            o += 4; // 关联计数，忽略
        }
        var dict = new Dictionary<string, object?>();
        while (true)
        {
            if (o + 2 > d.Length) return null;
            int klen = ReadUInt16BE(d, o); o += 2;
            if (klen == 0) return dict; // 结束标记 0x00 0x00
            if (o + klen > d.Length) return null;
            var key = Encoding.UTF8.GetString(d, o, klen); o += klen;
            dict[key] = ReadAmf0Value(d, ref o);
        }
    }

    // ---------- 大/小端读取 ----------

    private static int ReadUInt24(List<byte> d, int o) => (d[o] << 16) | (d[o + 1] << 8) | d[o + 2];
    private static uint ReadUInt32LE(List<byte> d, int o) => (uint)(d[o] | (d[o + 1] << 8) | (d[o + 2] << 16) | (d[o + 3] << 24));
    private static int ReadUInt16BE(byte[] d, int o) => (d[o] << 8) | d[o + 1];
    private static int ReadInt32BE(byte[] d, int o) => (d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3];
    private static long ReadInt64BE(byte[] d, int o)
    {
        long v = 0;
        for (int i = 0; i < 8; i++) v = (v << 8) | d[o + i];
        return v;
    }

    private class ChunkStream
    {
        public int Timestamp;
        public int MessageLength;
        public byte MessageTypeId;
        public uint MessageStreamId;
        public int Remaining;
        public List<byte>? MessageBuffer;
        public bool ExpectExtended;
    }
}

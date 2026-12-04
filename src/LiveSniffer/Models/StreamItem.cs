using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LiveSniffer.Models;

/// <summary>
/// 识别到的一条视频流（直播源 / 短视频 / RTMP 推流地址）。
/// 可直接被 DataGrid 绑定显示。
/// </summary>
public partial class StreamItem : ObservableObject
{
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _url = "";
    [ObservableProperty] private string _type = "";   // rtmp / flv / m3u8 / mp4 / unknown
    [ObservableProperty] private DateTime _addedAt = DateTime.Now;

    /// <summary>抓到该请求时的关键请求头，录制时透传给 ffmpeg（Referer/UA/Cookie/Origin）。</summary>
    public IReadOnlyDictionary<string, string>? RequestHeaders { get; set; }

    public StreamItem() { }

    public StreamItem(string url, string type)
    {
        _url = url;
        _type = type;
        _title = FriendlyName(url, type);
    }

    /// <summary>按域名生成可读名称（如「抖音直播」）；识别不出时用「直播流」。文件名另加时间戳。</summary>
    public static string FriendlyName(string url, string type)
    {
        try
        {
            var host = new Uri(url).Host.ToLowerInvariant();
            if (host.Contains("douyin") || host.Contains("douyinvod") || host.Contains("bytedance") || host.Contains("byteimg"))
                return "抖音直播";
            if (host.Contains("kuaishou") || host.Contains("gifshow") || host.Contains("kwimgs"))
                return "快手直播";
            if (host.Contains("huya")) return "虎牙直播";
            if (host.Contains("douyu")) return "斗鱼直播";
            if (host.Contains("bilibili") || host.Contains("bilivideo")) return "哔哩哔哩";
            if (host.Contains("xiaohongshu") || host.Contains("xhscdn")) return "小红书";
            if (host.Contains("taobao") || host.Contains("alicdn") || host.Contains("tbcdn")) return "淘宝直播";
            if (host.Contains("twitch")) return "Twitch";
            if (host.Contains("youtube") || host.Contains("googlevideo")) return "YouTube";
            if (host.Contains("weixin") || host.Contains("wxapp")) return "微信直播";
        }
        catch { /* 非法 URL 走默认名 */ }
        return "直播流";
    }
}

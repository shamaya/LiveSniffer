using System;
using System.Text.RegularExpressions;

namespace LiveSniffer.Services;

public class StreamRecognizer : IStreamRecognizer
{
    private static readonly (string Type, Regex Rx)[] Patterns =
    {
        ("rtmp", new Regex(@"^rtmps?://", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))),
        ("flv",  new Regex(@"\.flv(\?|$)",  RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))),
        ("m3u8", new Regex(@"\.m3u8(\?|$)", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))),
        ("mp4",  new Regex(@"\.mp4(\?|$)",  RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))),
    };

    public string? Classify(string url, string? contentType = null)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        foreach (var (type, rx) in Patterns)
            if (rx.IsMatch(url)) return type;

        var ct = (contentType ?? string.Empty).ToLowerInvariant();
        if (ct.Contains("mpegurl")) return "m3u8";
        if (ct.Contains("x-flv")) return "flv";
        if (ct.Contains("video/mp4")) return "mp4";
        return null;
    }
}

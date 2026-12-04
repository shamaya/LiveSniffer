using System;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LiveSniffer.Services;

public class M3u8Resolver : IM3u8Resolver
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    static M3u8Resolver()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
    }

    public async Task<string> ResolveAsync(string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        try
        {
            var text = await Http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
            if (!text.Contains("#EXT-X-STREAM-INF", StringComparison.Ordinal))
                return url; // 不是 master playlist，ffmpeg 自己处理

            var baseUri = new Uri(url);
            long bestBw = -1;
            string? bestUri = null;

            var lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (!line.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal)) continue;
                var bw = ParseBandwidth(line);
                // 下一条非空非注释行即该变体的 URI
                for (int j = i + 1; j < lines.Length; j++)
                {
                    var u = lines[j].Trim();
                    if (u.Length == 0 || u.StartsWith("#", StringComparison.Ordinal)) continue;
                    if (bw > bestBw) { bestBw = bw; bestUri = u; }
                    i = j;
                    break;
                }
            }

            if (string.IsNullOrEmpty(bestUri)) return url;
            return new Uri(baseUri, bestUri).AbsoluteUri;
        }
        catch
        {
            // 解析失败不阻塞录制：回退到原始地址，让 ffmpeg 自己尝试
            return url;
        }
    }

    private static readonly Regex BwRegex = new(@"BANDWIDTH=(\d+)", RegexOptions.Compiled);

    private static long ParseBandwidth(string line)
    {
        var m = BwRegex.Match(line);
        return m.Success && long.TryParse(m.Groups[1].Value, out var v) ? v : 0;
    }
}

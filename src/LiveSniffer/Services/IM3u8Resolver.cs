using System.Threading;
using System.Threading.Tasks;

namespace LiveSniffer.Services;

/// <summary>
/// m3u8 二级解析：若 URL 是 master playlist（含 #EXT-X-STREAM-INF），
/// 选出最高码率的子 playlist 并补全相对路径，返回真实媒体地址；否则原样返回。
/// </summary>
public interface IM3u8Resolver
{
    Task<string> ResolveAsync(string url, CancellationToken cancellationToken = default);
}

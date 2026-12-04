using System.Collections.Generic;
using System.Threading.Tasks;
using LiveSniffer.Models;

namespace LiveSniffer.Services;

/// <summary>播放服务：优先用本机外部播放器，找不到则退回 ffplay。</summary>
public interface IPlayerService
{
    /// <summary>可用的播放器名称列表（mpv / PotPlayer / VLC / ffplay）。</summary>
    IReadOnlyList<string> GetAvailablePlayers();

    /// <summary>播放指定流，返回实际使用的播放器名；无可用播放器时抛异常。</summary>
    Task<string> PlayAsync(StreamItem item);
}

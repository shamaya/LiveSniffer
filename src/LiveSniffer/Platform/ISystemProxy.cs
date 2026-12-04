using System.Threading.Tasks;

namespace LiveSniffer.Platform;

/// <summary>系统代理开关抽象（Win / mac / Linux 各自实现）。</summary>
public interface ISystemProxy
{
    bool IsEnabled { get; }
    Task EnableAsync(string host, int port);
    Task DisableAsync();
}

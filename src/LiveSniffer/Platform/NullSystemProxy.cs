using System.Threading.Tasks;

namespace LiveSniffer.Platform;

/// <summary>非 Windows 平台占位实现（mac/Linux 待 M8 补全）。</summary>
public class NullSystemProxy : ISystemProxy
{
    public bool IsEnabled => false;
    public Task EnableAsync(string host, int port) => Task.CompletedTask;
    public Task DisableAsync() => Task.CompletedTask;
}

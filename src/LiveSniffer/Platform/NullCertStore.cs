using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

namespace LiveSniffer.Platform;

/// <summary>非 Windows 平台占位实现（mac/Linux 待 M8 补全）。</summary>
public class NullCertStore : ICertStore
{
    public Task ExportAsync(X509Certificate2 cert, string path) => Task.CompletedTask;
    public Task InstallTrustedRootAsync(string certPath) => Task.CompletedTask;
}

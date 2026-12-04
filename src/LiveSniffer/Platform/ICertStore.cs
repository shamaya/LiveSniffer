using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

namespace LiveSniffer.Platform;

/// <summary>根证书导出与安装到系统受信任根（Win / mac / Linux 各自实现）。</summary>
public interface ICertStore
{
    Task ExportAsync(X509Certificate2 cert, string path);
    Task InstallTrustedRootAsync(string certPath);
}

namespace LiveSniffer.Services;

/// <summary>应用运行期用到的各目录与关键文件路径（跨平台自动适配）。</summary>
public interface IAppPaths
{
    string AppDataDir { get; }
    string CertDir { get; }
    string RootCertPath { get; }
    string LogDir { get; }
    string DownloadDir { get; }
}

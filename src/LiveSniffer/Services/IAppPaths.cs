namespace LiveSniffer.Services;

/// <summary>应用运行期用到的各目录与关键文件路径（跨平台自动适配）。</summary>
public interface IAppPaths
{
    string AppDataDir { get; }
    string CertDir { get; }
    /// <summary>根证书私钥文件（pfx），含私钥，权限需收紧。</summary>
    string RootPfxPath { get; }
    /// <summary>根证书公钥文件（cer），供安装到系统/手机。</summary>
    string RootCertPath { get; }
    string LogDir { get; }
    string DownloadDir { get; }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Serilog;

namespace LiveSniffer.Platform;

/// <summary>
/// Windows 根证书：导出 .cer 文件；通过 certutil（触发 UAC 提权）安装到受信任根。
/// </summary>
public class CertStoreWindows : ICertStore
{
    public Task ExportAsync(X509Certificate2 cert, string path) => Task.Run(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, cert.Export(X509ContentType.Cert));
        Log.Information("根证书已导出到 {Path}", path);
    });

    public Task InstallTrustedRootAsync(string certPath) => Task.Run(() =>
    {
        var psi = new ProcessStartInfo("certutil.exe", $"-addstore Root \"{certPath}\"")
        {
            UseShellExecute = true,
            Verb = "runas",
            CreateNoWindow = false
        };
        var p = Process.Start(psi);
        p?.WaitForExit();
        Log.Information("certutil 退出码 {Code}", p?.ExitCode);
    });
}

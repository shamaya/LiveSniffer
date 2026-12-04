using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Serilog;

namespace LiveSniffer.Platform;

/// <summary>
/// Linux 根证书：导出 .cer 文件；安装时复制到 /usr/local/share/ca-certificates
/// 并执行 update-ca-certificates。优先用 pkexec 弹图形化提权，失败给出可复制的命令。
/// </summary>
public class CertStoreLinux : ICertStore
{
    private const string SystemCertPath = "/usr/local/share/ca-certificates/live-sniffer-ca.crt";

    public Task ExportAsync(X509Certificate2 cert, string path) => Task.Run(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, cert.Export(X509ContentType.Cert));
        Log.Information("根证书已导出到 {Path}", path);
    });

    public Task InstallTrustedRootAsync(string certPath) => Task.Run(() =>
    {
        var cmd = $"install -m 644 '{certPath}' '{SystemCertPath}' && update-ca-certificates";

        if (IsRoot())
        {
            RunShell(cmd);
            Log.Information("根证书已安装到系统受信任根");
            return;
        }

        if (FindExecutable("pkexec") != null)
        {
            var (code, _, err) = Run("pkexec", new[] { "/bin/sh", "-c", cmd }, 180000);
            if (code != 0)
                throw new InvalidOperationException($"pkexec 安装证书失败（退出码 {code}）：{err.Trim()}");
            Log.Information("根证书已通过 pkexec 安装到系统受信任根");
            return;
        }

        if (CanSudoWithoutPassword())
        {
            var (code, _, err) = Run("sudo", new[] { "-n", "/bin/sh", "-c", cmd }, 60000);
            if (code != 0)
                throw new InvalidOperationException($"sudo 安装证书失败（退出码 {code}）：{err.Trim()}");
            Log.Information("根证书已通过 sudo 安装到系统受信任根");
            return;
        }

        throw new InvalidOperationException(
            "需要管理员权限安装证书。请运行：sudo install -m 644 " +
            $"\"{certPath}\" {SystemCertPath} && sudo update-ca-certificates" +
            "（Firefox 使用独立证书库，需在浏览器设置中单独导入）");
    });

    private static bool IsRoot()
    {
        var (code, output, _) = Run("id", new[] { "-u" }, 5000);
        return code == 0 && output.Trim() == "0";
    }

    private static bool CanSudoWithoutPassword()
    {
        var (code, _, _) = Run("sudo", new[] { "-n", "true" }, 10000);
        return code == 0;
    }

    private static string? FindExecutable(string name)
    {
        foreach (var dir in new[] { "/usr/bin", "/bin", "/usr/local/bin", "/usr/sbin", "/sbin" })
        {
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static void RunShell(string cmd)
    {
        var (code, _, err) = Run("/bin/sh", new[] { "-c", cmd }, 60000);
        if (code != 0)
            throw new InvalidOperationException($"安装证书失败（退出码 {code}）：{err.Trim()}");
    }

    private static (int Code, string Output, string Error) Run(string file, string[] args, int timeoutMs)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {file}");
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return (-1, output, error + "（超时）");
        }
        return (p.ExitCode, output, error);
    }
}

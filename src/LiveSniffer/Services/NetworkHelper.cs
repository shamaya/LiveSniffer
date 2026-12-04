using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LiveSniffer.Services;

/// <summary>局域网信息：手机抓取时告诉用户该把代理设成哪个 IP。</summary>
public static class NetworkHelper
{
    /// <summary>本机所有可用的 IPv4 局域网地址（排除回环/虚拟网卡的无地址项）。</summary>
    public static IReadOnlyList<string> GetLanIPv4()
    {
        var list = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    if (ip.StartsWith("169.254.")) continue; // APIPA 自动地址，手机连不上
                    if (!list.Contains(ip)) list.Add(ip);
                }
            }
        }
        catch { /* 枚举网卡失败时返回已收集的 */ }
        return list;
    }
}

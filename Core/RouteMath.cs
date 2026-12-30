using System;
using System.Net;
using System.Net.Sockets;

namespace TailscaleRouteManager.Core;

/// <summary>CIDR 校验与网段计算。</summary>
public static class RouteMath
{
    /// <summary>
    /// 校验并规范化 CIDR。支持 "192.168.3.0/24"、"192.168.3.5/24"（自动归一到网络地址）、"fd00::/64"。
    /// </summary>
    public static bool TryNormalize(string input, out string cidr, out string error)
    {
        cidr = string.Empty;
        error = string.Empty;

        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            error = "请输入网段，例如 192.168.3.0/24";
            return false;
        }

        var slash = text.IndexOf('/');
        if (slash <= 0 || slash == text.Length - 1)
        {
            error = "请使用 CIDR 格式，例如 192.168.3.0/24";
            return false;
        }

        var ipPart = text.Substring(0, slash).Trim();
        var prefixPart = text.Substring(slash + 1).Trim();

        IPAddress ip;
        if (!IPAddress.TryParse(ipPart, out ip))
        {
            error = "IP 地址无效：" + ipPart;
            return false;
        }

        var maxPrefix = ip.AddressFamily == AddressFamily.InterNetworkV6 ? 128 : 32;
        int prefix;
        if (!int.TryParse(prefixPart, out prefix) || prefix < 0 || prefix > maxPrefix)
        {
            error = "前缀长度无效：/" + prefixPart + "（0~" + maxPrefix + "）";
            return false;
        }

        var bytes = ip.GetAddressBytes();
        var network = new byte[bytes.Length];
        Array.Copy(bytes, network, bytes.Length);

        for (var i = 0; i < network.Length; i++)
        {
            var bitStart = i * 8;
            var bitsHere = prefix - bitStart;
            if (bitsHere < 0) bitsHere = 0;
            if (bitsHere > 8) bitsHere = 8;
            var mask = bitsHere == 0 ? 0 : (byte)(0xFF << (8 - bitsHere));
            network[i] = (byte)(network[i] & mask);
        }

        cidr = new IPAddress(network) + "/" + prefix;
        return true;
    }

    /// <summary>是否为 100.64.0.0/10（Tailscale 自身地址段）。</summary>
    public static bool IsTailscaleRange(IPAddress ip)
    {
        if (ip == null || ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 100 && b[1] >= 64 && b[1] <= 127;
    }

    /// <summary>根据 IP + 前缀长度给出规范化网段。</summary>
    public static string FromAddress(IPAddress ip, int prefix)
    {
        string cidr;
        string error;
        return TryNormalize(ip + "/" + prefix, out cidr, out error) ? cidr : null;
    }

    /// <summary>解析 CIDR（必须是规范网络地址），失败返回 false。</summary>
    private static bool TryParse(string cidr, out IPAddress network, out int prefix)
    {
        network = null;
        prefix = 0;
        if (string.IsNullOrWhiteSpace(cidr)) return false;

        var text = cidr.Trim();
        var slash = text.IndexOf('/');
        if (slash <= 0 || slash == text.Length - 1) return false;

        if (!IPAddress.TryParse(text.Substring(0, slash).Trim(), out network)) return false;
        if (!int.TryParse(text.Substring(slash + 1).Trim(), out prefix)) return false;

        var max = network.AddressFamily == AddressFamily.InterNetworkV6 ? 128 : 32;
        return prefix >= 0 && prefix <= max;
    }

    /// <summary>
    /// 两个网段是否重叠（相同网段、或一方包含另一方）。用于识别“与其他设备子网路由冲突”。
    /// </summary>
    public static bool Overlaps(string a, string b)
    {
        IPAddress na, nb;
        int pa, pb;
        if (!TryParse(a, out na, out pa)) return false;
        if (!TryParse(b, out nb, out pb)) return false;
        if (na.AddressFamily != nb.AddressFamily) return false;

        var ba = na.GetAddressBytes();
        var bb = nb.GetAddressBytes();
        var shorter = Math.Min(pa, pb);

        // 只看较短前缀范围内的位：两个网段在此范围内完全一致即视为重叠（一个是另一个的子网）
        var fullBytes = shorter / 8;
        var restBits = shorter % 8;
        if (shorter == 0) return true;                       // 0.0.0.0/0 与任何网段都重叠

        for (var i = 0; i < fullBytes; i++)
        {
            if (ba[i] != bb[i]) return false;
        }

        if (restBits == 0) return true;

        var mask = (byte)(0xFF << (8 - restBits));
        return (ba[fullBytes] & mask) == (bb[fullBytes] & mask);
    }
}

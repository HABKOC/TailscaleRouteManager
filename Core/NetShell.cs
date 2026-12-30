using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace TailscaleRouteManager.Core;

public sealed class NetInterfaceInfo
{
    public int IfIndex { get; set; }
    public string Alias { get; set; } = "";
    public bool Forwarding { get; set; }
    public string State { get; set; } = "";
    public List<string> Addresses { get; set; } = new List<string>();

    public bool IsTailscale
        => Alias.IndexOf("Tailscale", StringComparison.OrdinalIgnoreCase) >= 0;

    public bool IsConnected
        => string.Equals(State, "Connected", StringComparison.OrdinalIgnoreCase);

    public string AddressText
        => Addresses.Count == 0 ? "无 IPv4 地址" : string.Join("、", Addresses.ToArray());

    /// <summary>该网卡上的直连（同网段）网段，用于一键添加到子网路由。</summary>
    public IEnumerable<string> DirectSubnets()
    {
        foreach (var addr in Addresses)
        {
            var parts = addr.Split('/');
            if (parts.Length != 2) continue;

            IPAddress ip;
            if (!IPAddress.TryParse(parts[0], out ip)) continue;
            int prefix;
            if (!int.TryParse(parts[1], out prefix)) continue;
            if (ip.AddressFamily != AddressFamily.InterNetwork) continue;

            var b = ip.GetAddressBytes();
            if (b[0] == 127) continue;                              // 环回
            if (b[0] == 169 && b[1] == 254) continue;                // 自动专用地址
            if (RouteMath.IsTailscaleRange(ip)) continue;            // Tailscale 自身
            if (prefix < 8 || prefix > 30) continue;                 // 过宽或点对点/单机

            var cidr = RouteMath.FromAddress(ip, prefix);
            if (cidr != null) yield return cidr;
        }
    }
}

/// <summary>通过系统 PowerShell 操作 Windows 网络与转发。</summary>
public static class NetShell
{
    private const string InterfaceScript = @"
$rows = Get-NetIPInterface -AddressFamily IPv4 | Sort-Object ifIndex
$out = New-Object System.Collections.ArrayList
foreach ($i in $rows) {
    $ips = @()
    try {
        $ips = @(Get-NetIPAddress -InterfaceIndex $i.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue |
                 ForEach-Object { $_.IPAddress + '/' + $_.PrefixLength })
    } catch { }
    $null = $out.Add([pscustomobject]@{
        ifIndex    = [int]$i.ifIndex
        alias      = [string]$i.InterfaceAlias
        forwarding = [string]$i.Forwarding
        state      = [string]$i.ConnectionState
        addresses  = $ips
    })
}
ConvertTo-Json -InputObject $out -Depth 4 -Compress
";

    /// <summary>枚举 IPv4 网卡及其转发状态。</summary>
    public static async Task<List<NetInterfaceInfo>> GetInterfacesAsync(Action<string> log)
    {
        var result = await Ps.RunScriptAsync(InterfaceScript).ConfigureAwait(false);
        if (!result.Ok)
        {
            if (log != null) log(result.Combined);
            return new List<NetInterfaceInfo>();
        }

        var json = result.StdOut.Trim();
        if (json.Length == 0)
        {
            if (log != null) log("未获取到网卡信息");
            return new List<NetInterfaceInfo>();
        }

        try
        {
            var root = Json.Parse(json);
            var items = new List<NetInterfaceInfo>();

            var array = Json.AsArray(root);
            if (array != null)
            {
                foreach (var element in array)
                {
                    var obj = Json.AsObject(element);
                    if (obj != null) items.Add(ParseInterface(obj));
                }
            }
            else
            {
                var obj = Json.AsObject(root);
                if (obj != null) items.Add(ParseInterface(obj));
            }

            return items.Where(i => i.Alias.IndexOf("Loopback", StringComparison.OrdinalIgnoreCase) < 0 && i.IfIndex != 1)
                        .Where(i => i.IsConnected || i.Addresses.Any(a => !a.StartsWith("169.254", StringComparison.Ordinal)))
                        .OrderByDescending(i => i.IsConnected)
                        .ThenByDescending(i => i.IsTailscale)
                        .ThenBy(i => i.Alias, StringComparer.CurrentCulture)
                        .ToList();
        }
        catch (Exception ex)
        {
            if (log != null) log("解析网卡信息失败：" + ex.Message);
            return new List<NetInterfaceInfo>();
        }
    }

    private static NetInterfaceInfo ParseInterface(IDictionary<string, object> obj)
    {
        var info = new NetInterfaceInfo
        {
            Alias = Json.GetString(obj, "alias"),
            State = Json.GetString(obj, "state"),
        };

        object idxValue;
        if (obj.TryGetValue("ifIndex", out idxValue) && idxValue is double)
            info.IfIndex = (int)(double)idxValue;

        object fwdValue;
        if (obj.TryGetValue("forwarding", out fwdValue))
            info.Forwarding = string.Equals(fwdValue as string, "Enabled", StringComparison.OrdinalIgnoreCase);

        object addrValue;
        if (obj.TryGetValue("addresses", out addrValue))
        {
            var array = addrValue as IList<object>;
            if (array != null)
            {
                foreach (var a in array)
                {
                    var text = a as string;
                    if (!string.IsNullOrEmpty(text)) info.Addresses.Add(text);
                }
            }
            else
            {
                var single = addrValue as string;
                if (!string.IsNullOrEmpty(single)) info.Addresses.Add(single);
            }
        }

        return info;
    }

    /// <summary>设置某个网卡的接口级 IPv4 转发（立即生效，需管理员）。</summary>
    public static Task<ProcResult> SetInterfaceForwardingAsync(int ifIndex, bool enabled)
    {
        var value = enabled ? "Enabled" : "Disabled";
        var script = @"
Set-NetIPInterface -InterfaceIndex " + ifIndex + @" -AddressFamily IPv4 -Forwarding " + value + @" -ErrorAction Stop
$v = (Get-NetIPInterface -InterfaceIndex " + ifIndex + @" -AddressFamily IPv4).Forwarding
'FORWARDING=' + $v
";
        return Ps.RunScriptAsync(script);
    }

    /// <summary>批量设置接口级转发。</summary>
    public static Task<ProcResult> SetInterfaceForwardingBulkAsync(IEnumerable<int> ifIndexes, bool enabled)
    {
        var indexes = ifIndexes.Distinct().ToArray();
        if (indexes.Length == 0) return Task.FromResult(new ProcResult(0, "没有需要处理的网卡", ""));

        var value = enabled ? "Enabled" : "Disabled";
        var script = @"
$indexes = @(" + string.Join(",", indexes.Select(i => i.ToString()).ToArray()) + @")
$failed = @()
foreach ($i in $indexes) {
    try { Set-NetIPInterface -InterfaceIndex $i -AddressFamily IPv4 -Forwarding " + value + @" -ErrorAction Stop }
    catch { $failed += ($i.ToString() + ':' + $_.Exception.Message) }
}
if ($failed.Count -eq 0) { 'OK' } else { 'PARTIAL'; $failed }
";
        return Ps.RunScriptAsync(script);
    }

    /// <summary>读取服务状态（Running / Stopped / NOSERVICE）。</summary>
    public static Task<ProcResult> GetServiceStatusAsync(string serviceName)
    {
        var script = @"
$svc = Get-Service -Name '" + serviceName + @"' -ErrorAction SilentlyContinue
if (-not $svc) { 'NOSERVICE' } else { $svc.Status.ToString() }
";
        return Ps.RunScriptAsync(script, 20000);
    }

    /// <summary>启动服务（已经运行则返回 ALREADY，不存在返回 NOSERVICE）。</summary>
    public static Task<ProcResult> StartServiceAsync(string serviceName)
    {
        var script = @"
$name = '" + serviceName + @"'
$svc = Get-Service -Name $name -ErrorAction SilentlyContinue
if (-not $svc) { 'NOSERVICE'; exit }
if ($svc.Status -eq 'Running') { 'ALREADY'; exit }
Start-Service -Name $name -ErrorAction Stop
for ($i = 0; $i -lt 20; $i++) {
    Start-Sleep -Milliseconds 300
    $now = (Get-Service -Name $name).Status
    if ($now -eq 'Running') { break }
}
'STATUS=' + (Get-Service -Name $name).Status
";
        return Ps.RunScriptAsync(script, 30000);
    }

    /// <summary>重启服务（不存在返回 NOSERVICE），用于把卡住的 tailscaled 后端拉回可用状态。</summary>
    public static Task<ProcResult> RestartServiceAsync(string serviceName)
    {
        var script = @"
$name = '" + serviceName + @"'
$svc = Get-Service -Name $name -ErrorAction SilentlyContinue
if (-not $svc) { 'NOSERVICE'; exit }
try {
    if ($svc.Status -ne 'Stopped') { Stop-Service -Name $name -Force -ErrorAction Stop }
    $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(15))
} catch {
    'STOPFAIL=' + $_.Exception.Message
}
try {
    Start-Service -Name $name -ErrorAction Stop
} catch {
    'STARTFAIL=' + $_.Exception.Message
    exit
}
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Milliseconds 300
    if ((Get-Service -Name $name).Status -eq 'Running') { break }
}
'STATUS=' + (Get-Service -Name $name).Status
";
        return Ps.RunScriptAsync(script, 60000);
    }

    /// <summary>重启 Remote Access Connection Manager，使 IPEnableRouter 立即生效（多数环境无需重启系统）。</summary>
    public static Task<ProcResult> ApplyForwardingNowAsync()
    {
        const string script = @"
$name = 'RemoteAccess'
$svc = Get-Service -Name $name -ErrorAction SilentlyContinue
if (-not $svc) { 'NOSERVICE'; exit }
if ($svc.Status -eq 'Running') {
    Restart-Service -Name $name -Force -ErrorAction Stop
    'RESTARTED'
} else {
    Start-Service -Name $name -ErrorAction Stop
    'STARTED'
}
Start-Sleep -Milliseconds 800
'STATUS=' + (Get-Service -Name $name).Status
";
        return Ps.RunScriptAsync(script, 30000);
    }

    /// <summary>查看访问某个目标地址时实际走哪块网卡（需要管理员）。</summary>
    public static async Task<LoadResult<string>> DiagnoseRouteAsync(string target)
    {
        IPAddress ip;
        if (!IPAddress.TryParse(target, out ip))
            return LoadResult<string>.Fail("目标地址无效：" + target);

        var script = @"
$rows = Find-NetRoute -RemoteIPAddress '" + ip + @"' -ErrorAction Stop | Select-Object -First 4
foreach ($r in $rows) {
    'IP=' + [string]$r.IPAddress
    'IF=' + [string]$r.InterfaceAlias
    'IDX=' + [string]$r.InterfaceIndex
    'NH=' + [string]$r.NextHop
    'DEST=' + [string]$r.DestinationPrefix
}
";
        var result = await Ps.RunScriptAsync(script, 20000).ConfigureAwait(false);
        if (!result.Ok) return LoadResult<string>.Fail(result.Combined);
        return LoadResult<string>.Success(result.StdOut.Trim());
    }
}

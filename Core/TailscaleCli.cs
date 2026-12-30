using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace TailscaleRouteManager.Core;

public sealed class TailscalePeer
{
    public string Name { get; set; } = "";
    public bool Online { get; set; }
    /// <summary>该节点当前被批准并由其提供的子网路由（PrimaryRoutes）。</summary>
    public List<string> Routes { get; set; } = new List<string>();
}

public sealed class TailscaleStatus
{
    public string BackendState { get; set; } = "";
    public string Version { get; set; } = "";
    public string HostName { get; set; } = "";
    public string DnsName { get; set; } = "";
    public bool Online { get; set; }
    public List<string> Ips { get; set; } = new List<string>();
    public List<string> ApprovedRoutes { get; set; } = new List<string>();
    public List<string> Health { get; set; } = new List<string>();
    public string MagicDnsSuffix { get; set; } = "";
    public string RawJson { get; set; } = "";
    /// <summary>其他节点（Peer）及其子网路由，用于与本机待广播网段做冲突检测。</summary>
    public List<TailscalePeer> Peers { get; set; } = new List<TailscalePeer>();
}

public sealed class TailscalePrefs
{
    public List<string> AdvertiseRoutes { get; set; } = new List<string>();
    public bool AcceptRoutes { get; set; }
    public bool WantRunning { get; set; }
    public bool LoggedOut { get; set; }
    public string RawJson { get; set; } = "";
}

/// <summary>Tailscale CLI 封装（Windows 桌面版）。</summary>
public static class TailscaleCli
{
    private static string _exePath;
    private static bool _located;

    public static string ExePath
    {
        get
        {
            if (!_located)
            {
                _exePath = Locate();
                _located = true;
            }
            return _exePath;
        }
    }

    public static void Invalidate()
    {
        _located = false;
        _exePath = null;
    }

    private static string Locate()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Tailscale", "tailscale.exe"),
            @"C:\Program Files\Tailscale\tailscale.exe",
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim().Trim('"'), "tailscale.exe");
                if (File.Exists(p)) return p;
            }
            catch
            {
                // 忽略非法 PATH 项
            }
        }

        return null;
    }

    private static Task<ProcResult> RunAsync(params string[] args)
    {
        var exe = ExePath;
        if (exe == null) throw new FileNotFoundException("未找到 tailscale.exe，请先安装 Tailscale 客户端。");
        return Proc.RunAsync(exe, args, 25000);
    }

    public static async Task<string> GetVersionAsync()
    {
        var result = await RunAsync("version").ConfigureAwait(false);
        if (!result.Ok) return "";
        var first = result.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return (first ?? "").Trim();
    }

    /// <summary>tailscale status --json</summary>
    public static async Task<LoadResult<TailscaleStatus>> GetStatusAsync()
    {
        var result = await RunAsync("status", "--json").ConfigureAwait(false);
        var json = result.StdOut.Trim();
        if (json.Length == 0)
        {
            return LoadResult<TailscaleStatus>.Fail(
                string.IsNullOrWhiteSpace(result.StdErr) ? "tailscale status 执行失败" : result.StdErr.Trim());
        }

        try
        {
            var root = Json.AsObject(Json.Parse(json));
            if (root == null) return LoadResult<TailscaleStatus>.Fail("tailscale status 输出格式异常");

            var status = new TailscaleStatus
            {
                BackendState = Json.GetString(root, "BackendState"),
                Version = Json.GetString(root, "Version"),
                MagicDnsSuffix = Json.GetString(root, "MagicDNSSuffix"),
                RawJson = json,
            };

            var self = Json.GetObject(root, "Self");
            if (self != null)
            {
                status.HostName = Json.GetString(self, "HostName");
                status.DnsName = Json.GetString(self, "DNSName");
                status.Online = Json.GetBool(self, "Online");
                status.Ips = Json.GetStringArray(self, "TailscaleIPs");
                status.ApprovedRoutes = Json.GetStringArray(self, "PrimaryRoutes");
            }

            status.Health = Json.GetStringArray(root, "Health");

            // 其他节点的子网路由：Peer 是“节点ID → 节点信息”的对象
            var peerMap = Json.GetObject(root, "Peer");
            if (peerMap != null)
            {
                foreach (var pair in peerMap)
                {
                    var peerObj = Json.AsObject(pair.Value);
                    if (peerObj == null) continue;

                    var name = Json.GetString(peerObj, "HostName");
                    if (string.IsNullOrWhiteSpace(name)) name = Json.GetString(peerObj, "DNSName").TrimEnd('.');

                    var routes = Json.GetStringArray(peerObj, "PrimaryRoutes");
                    if (string.IsNullOrWhiteSpace(name) && routes.Count == 0) continue;

                    status.Peers.Add(new TailscalePeer
                    {
                        Name = string.IsNullOrWhiteSpace(name) ? pair.Key : name,
                        Online = Json.GetBool(peerObj, "Online"),
                        Routes = routes,
                    });
                }
            }

            return LoadResult<TailscaleStatus>.Success(status);
        }
        catch (Exception ex)
        {
            return LoadResult<TailscaleStatus>.Fail("解析 tailscale status 输出失败：" + ex.Message);
        }
    }

    /// <summary>tailscale debug prefs（返回当前偏好设置 JSON）。</summary>
    public static async Task<LoadResult<TailscalePrefs>> GetPrefsAsync()
    {
        var result = await RunAsync("debug", "prefs").ConfigureAwait(false);
        var json = result.StdOut.Trim();
        if (json.Length == 0)
        {
            return LoadResult<TailscalePrefs>.Fail(
                string.IsNullOrWhiteSpace(result.StdErr) ? "读取 prefs 失败" : result.StdErr.Trim());
        }

        try
        {
            var root = Json.AsObject(Json.Parse(json));
            if (root == null) return LoadResult<TailscalePrefs>.Fail("prefs 输出格式异常");

            return LoadResult<TailscalePrefs>.Success(new TailscalePrefs
            {
                AdvertiseRoutes = Json.GetStringArray(root, "AdvertiseRoutes"),
                AcceptRoutes = Json.GetBool(root, "RouteAll"),
                WantRunning = Json.GetBool(root, "WantRunning"),
                LoggedOut = Json.GetBool(root, "LoggedOut"),
                RawJson = json,
            });
        }
        catch (Exception ex)
        {
            return LoadResult<TailscalePrefs>.Fail("解析 prefs 输出失败：" + ex.Message);
        }
    }

    /// <summary>设置广播的子网路由（传空集合表示停止广播）。</summary>
    public static Task<ProcResult> SetAdvertiseRoutesAsync(IEnumerable<string> routes)
    {
        var list = routes.Where(r => !string.IsNullOrWhiteSpace(r))
                         .Select(r => r.Trim())
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .ToList();
        return RunAsync("set", "--advertise-routes=" + string.Join(",", list));
    }

    public static Task<ProcResult> SetAcceptRoutesAsync(bool enabled)
    {
        return RunAsync("set", "--accept-routes=" + (enabled ? "true" : "false"));
    }

    /// <summary>托盘进程在做的事：拉起 tailscale-ipn.exe，让右下角出现 Tailscale 图标。</summary>
    public static string TrayExePath
    {
        get
        {
            var exe = ExePath;
            if (exe == null) return null;
            try
            {
                var p = Path.Combine(Path.GetDirectoryName(exe), "tailscale-ipn.exe");
                if (File.Exists(p)) return p;
            }
            catch
            {
                // 忽略路径异常
            }
            return null;
        }
    }

    /// <summary>托盘（tailscale-ipn.exe）是否正在运行。</summary>
    public static bool IsTrayRunning()
    {
        try
        {
            return System.Diagnostics.Process.GetProcessesByName("tailscale-ipn").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>启动托盘进程；成功返回 null，失败返回错误说明。</summary>
    public static string StartTray()
    {
        if (IsTrayRunning()) return null;
        var ipn = TrayExePath;
        if (ipn == null) return "未找到 tailscale-ipn.exe";
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(ipn)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(ipn),
            };
            System.Diagnostics.Process.Start(psi);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>连接 / 拉起 Tailscale（等价于 tailscale up）。</summary>
    public static async Task<ProcResult> UpAsync()
    {
        var exe = ExePath;
        if (exe == null) throw new FileNotFoundException("未找到 tailscale.exe，请先安装 Tailscale 客户端。");
        return await Proc.RunAsync(exe, new[] { "up" }, 45000).ConfigureAwait(false);
    }

    /// <summary>打开登录流程（等价于 tailscale login，浏览器会自动打开登录页）。</summary>
    public static async Task<ProcResult> LoginAsync()
    {
        var exe = ExePath;
        if (exe == null) throw new FileNotFoundException("未找到 tailscale.exe，请先安装 Tailscale 客户端。");
        return await Proc.RunAsync(exe, new[] { "login" }, 90000).ConfigureAwait(false);
    }

    /// <summary>从命令输出里提取登录链接（没有则返回 null）。</summary>
    public static string ExtractLoginUrl(string output)
    {
        if (string.IsNullOrEmpty(output)) return null;
        var match = Regex.Match(output, @"https://login\.tailscale\.com/[^\s""'<>)]+");
        return match.Success ? match.Value : null;
    }
}

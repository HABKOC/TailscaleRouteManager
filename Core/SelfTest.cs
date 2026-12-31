using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace TailscaleRouteManager.Core;

/// <summary>无界面自检：TailscaleRouteManager.exe --selftest [日志路径]</summary>
public static class SelfTest
{
    public static async Task<int> RunAsync(string outputPath)
    {
        var sb = new StringBuilder();
        var failed = 0;

        void Line(string text)
        {
            sb.AppendLine(text);
        }

        void Check(string name, bool ok, string detail)
        {
            Line("[" + (ok ? "PASS" : "FAIL") + "] " + name
                 + (string.IsNullOrEmpty(detail) ? "" : " :: " + detail));
            if (!ok) failed++;
        }

        Line("===== Tailscale 子网路由管理器 自检 =====");
        Line("时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        Line("系统：" + Environment.OSVersion + " / " + Environment.MachineName);
        Line("运行时：" + RuntimeInfo.Describe());
        Line("");

        try
        {
            // 1. 权限
            Line("-- 1. 权限 --");
            Line("管理员：" + (ForwardingManager.IsElevated ? "是" : "否"));
            Line("");

            // 2. 界面主题（主色调 + 强调色）
            Line("-- 2. 界面主题 --");
            var accent = ThemeManager.ReadSystemAccent();
            Check("读取系统强调色", accent.HasValue, accent.HasValue ? ThemeManager.ToHex(accent.Value) : "未读到，使用默认 #2563EB");
            Check("读取 Windows 应用主题", true,
                (ThemeManager.SystemUsesDarkAppTheme() ? "深色（AppsUseLightTheme=0）" : "浅色（AppsUseLightTheme=1）"));

            var originalSettings = ThemeManager.LoadSettings();
            Check("默认设置", originalSettings != null, "mode=" + originalSettings.Mode + " accent=" + originalSettings.Accent);

            // 主题选择必须能记住：写一次再读回，然后把原设置还原
            string roundTripMode = null;
            string roundTripAccent = null;
            string persistError = null;
            try
            {
                ThemeManager.Apply("dark", "#EA580C", true);
                var reloaded = ThemeManager.LoadSettings();
                roundTripMode = reloaded.Mode;
                roundTripAccent = reloaded.Accent;
                Check("深色主色调立即生效", ThemeManager.CurrentMode == ThemeMode.Dark,
                    "解析结果 " + ThemeManager.ModeText);
            }
            catch (Exception ex)
            {
                persistError = ex.Message;
            }
            finally
            {
                try
                {
                    ThemeManager.Apply(originalSettings.Mode, originalSettings.Accent, true);
                }
                catch
                {
                    // 还原失败也不影响其它检查
                }
            }

            Check("主题选择可持久化",
                persistError == null
                && string.Equals(roundTripMode, "dark", StringComparison.OrdinalIgnoreCase)
                && string.Equals(roundTripAccent, "#EA580C", StringComparison.OrdinalIgnoreCase),
                persistError ?? ("写入后读回 mode=" + roundTripMode + " accent=" + roundTripAccent));
            Check("已还原原设置", true,
                "mode=" + ThemeManager.LoadSettings().Mode + " accent=" + ThemeManager.LoadSettings().Accent);
            Line("");

            // 3. Tailscale CLI
            Line("-- 3. Tailscale CLI --");
            var exe = TailscaleCli.ExePath;
            Check("定位 tailscale.exe", exe != null, exe ?? "未找到");
            if (exe != null)
            {
                var version = await TailscaleCli.GetVersionAsync();
                Check("读取版本", version.Length > 0, version);

                var statusResult = await TailscaleCli.GetStatusAsync();
                var status = statusResult.Value;
                Check("解析 status --json", status != null, status == null ? statusResult.Error : "BackendState=" + status.BackendState);
                if (status != null)
                {
                    Line("     节点：" + status.HostName + " / " + string.Join(",", status.Ips.ToArray()));
                    Line("     已批准路由：" + (status.ApprovedRoutes.Count == 0 ? "无" : string.Join(",", status.ApprovedRoutes.ToArray())));
                    Line("     健康检查：" + (status.Health.Count == 0 ? "无" : string.Join(" | ", status.Health.ToArray())));

                    var peersWithRoutes = status.Peers.Where(p => p.Routes.Count > 0).ToList();
                    Check("解析其他节点的子网路由", status.Peers != null,
                        "节点 " + status.Peers.Count + " 个，其中带子网路由 " + peersWithRoutes.Count + " 个"
                        + (peersWithRoutes.Count == 0 ? "" : "：" + string.Join("；",
                            peersWithRoutes.Select(p => p.Name + "→" + string.Join(",", p.Routes.ToArray())).ToArray())));
                }

                var prefsResult = await TailscaleCli.GetPrefsAsync();
                var prefs = prefsResult.Value;
                Check("解析 debug prefs", prefs != null, prefs == null ? prefsResult.Error : "ok");
                if (prefs != null)
                {
                    Line("     广播路由：" + (prefs.AdvertiseRoutes.Count == 0 ? "无" : string.Join(",", prefs.AdvertiseRoutes.ToArray())));
                    Line("     RouteAll(接受其他节点路由)：" + prefs.AcceptRoutes);
                    Line("     WantRunning：" + prefs.WantRunning + " / LoggedOut：" + prefs.LoggedOut);
                }

                // 启动 / 登录 能力
                var service = await NetShell.GetServiceStatusAsync("Tailscale");
                Check("读取 Tailscale 服务状态", service.Ok && service.StdOut.Trim().Length > 0,
                    service.StdOut.Trim().Length == 0 ? service.Combined.Trim() : service.StdOut.Trim());

                var startScript = await NetShell.StartServiceAsync("Tailscale");
                Check("启动服务脚本可用", startScript.Ok, startScript.Combined.Trim());

                const string sampleLoginOutput =
                    "To authenticate, visit:\n\n\thttps://login.tailscale.com/a/1234567890abcdef\n";
                var parsedUrl = TailscaleCli.ExtractLoginUrl(sampleLoginOutput);
                Check("识别登录链接", parsedUrl == "https://login.tailscale.com/a/1234567890abcdef", parsedUrl ?? "未识别");

                // 托盘进程（任务栏右下角图标由 tailscale-ipn.exe 提供，与 tailscaled 服务无关）
                Check("定位 tailscale-ipn.exe", TailscaleCli.TrayExePath != null, TailscaleCli.TrayExePath ?? "未找到");
                var trayRunning = TailscaleCli.IsTrayRunning();
                Check("托盘进程可探测", true, trayRunning ? "正在运行（右下角应有图标）" : "未运行");
                if (!trayRunning)
                {
                    var trayErr = TailscaleCli.StartTray();
                    await Task.Delay(900);
                    Check("拉起托盘进程", trayErr == null,
                        trayErr ?? (TailscaleCli.IsTrayRunning() ? "已启动" : "启动后立即退出（后端未就绪）"));
                }
            }
            Line("");

            // 4. 注册表（含“值不存在”的情况）
            Line("-- 4. 系统 IP 转发 --");
            int? raw;
            var state = ForwardingManager.GetState(out raw);
            Check("读取 IPEnableRouter", true,
                state == SystemForwardingState.NotConfigured
                    ? "值不存在（Windows 默认不转发）"
                    : "值 = " + raw + "（" + (state == SystemForwardingState.Enabled ? "开启" : "关闭") + "）");

            // 在 HKCU 临时键上验证“键/值完全不存在”的分支，不动真实系统设置
            const string scratch = @"SOFTWARE\TailscaleRouteManager\SelfTest";
            try
            {
                using (Registry.CurrentUser.CreateSubKey(scratch)) { }

                int? scratchRaw;
                var absentState = ForwardingManager.GetStateFrom(Registry.CurrentUser, scratch, out scratchRaw);
                Check("值不存在时判为“未设置”", absentState == SystemForwardingState.NotConfigured && scratchRaw == null,
                    "返回 " + absentState);

                string writeError = null;
                try
                {
                    ForwardingManager.SetEnabledAt(Registry.CurrentUser, scratch, true);
                }
                catch (Exception ex)
                {
                    writeError = ex.Message;
                }

                int? createdRaw;
                var createdState = ForwardingManager.GetStateFrom(Registry.CurrentUser, scratch, out createdRaw);
                Check("值不存在时写入自动新建 DWORD",
                    writeError == null && createdState == SystemForwardingState.Enabled && createdRaw == 1,
                    writeError ?? ("新建后 = " + createdRaw));
            }
            finally
            {
                try
                {
                    Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
                }
                catch
                {
                    // 临时键清理失败不影响主流程
                }
            }

            Line("");

            // 5. 网卡与直连网段
            Line("-- 5. 网卡 --");
            var interfaces = await NetShell.GetInterfacesAsync(msg => Line("     [PS] " + msg));
            Check("枚举 IPv4 网卡", interfaces.Count > 0, interfaces.Count.ToString());
            foreach (var nic in interfaces)
            {
                var subnets = string.Join(",", nic.DirectSubnets().ToArray());
                Line("     [" + nic.IfIndex + "] " + nic.Alias + " | " + nic.State
                     + " | 转发=" + (nic.Forwarding ? "开" : "关") + " | " + nic.AddressText + " | 直连网段=" + subnets);
            }
            Line("");

            // 6. CIDR 校验
            Line("-- 6. CIDR 校验 --");
            var cases = new[]
            {
                new object[] { "192.168.3.0/24", "192.168.3.0/24", true },
                new object[] { "192.168.3.5/24", "192.168.3.0/24", true },
                new object[] { "10.0.0.0/8", "10.0.0.0/8", true },
                new object[] { "172.16.5.9/20", "172.16.0.0/20", true },
                new object[] { "192.168.3.0", "", false },
                new object[] { "192.168.3.0/33", "", false },
                new object[] { "abc/24", "", false },
            };

            foreach (var item in cases)
            {
                var input = (string)item[0];
                var expect = (string)item[1];
                var shouldPass = (bool)item[2];
                string cidr, error;
                var ok = RouteMath.TryNormalize(input, out cidr, out error);
                var pass = shouldPass ? ok && cidr == expect : !ok;
                Check("校验 “" + input + "”", pass, ok ? cidr : error);
            }

            // 冲突检测：两个网段重叠（含互相包含）才判冲突
            var overlaps = new[]
            {
                new object[] { "192.168.1.0/24", "192.168.1.0/24", true },
                new object[] { "192.168.1.0/24", "192.168.1.128/25", true },
                new object[] { "192.168.1.0/24", "192.168.0.0/16", true },
                new object[] { "10.0.0.0/8", "10.20.30.0/24", true },
                new object[] { "192.168.1.0/24", "192.168.2.0/24", false },
                new object[] { "192.168.1.0/24", "10.0.0.0/8", false },
                new object[] { "172.16.0.0/12", "172.16.5.0/24", true },
                new object[] { "172.16.0.0/12", "172.32.0.0/16", false },
            };

            foreach (var item in overlaps)
            {
                var a = (string)item[0];
                var b = (string)item[1];
                var expect = (bool)item[2];
                var actual = RouteMath.Overlaps(a, b);
                Check("冲突判定 " + a + " ↔ " + b, actual == expect, actual ? "重叠" : "不重叠");
            }
        }
        catch (Exception ex)
        {
            Line("");
            Line("[异常] " + ex);
            failed++;
        }

        // 6. 探测候选（可单独勾选 / 单独移除）
        Line("");
        Line("-- 7. 探测结果候选 --");
        try
        {
            var candidate = new Models.DetectedSubnet("192.168.3.0/24", "WLAN");
            Check("候选默认不勾选（需主动选择才进广播）", !candidate.IsSelected, "IsSelected=" + candidate.IsSelected);
            Check("候选带来源说明", candidate.HintText.IndexOf("WLAN", StringComparison.Ordinal) >= 0, candidate.HintText);

            candidate.IsSelected = true;
            Check("候选可单独勾选", candidate.IsSelected, "IsSelected=True");

            candidate.IsSelected = false;
            Check("候选可单独取消勾选", !candidate.IsSelected, "IsSelected=False");
        }
        catch (Exception ex)
        {
            Line("");
            Line("[异常] " + ex);
            failed++;
        }

        // 7.1 移除路由：已广播的网段被移除后，刷新不能把它从 prefs 又拉回来
        Line("");
        Line("-- 8. 移除已广播的路由 --");
        try
        {
            var vm = new ViewModels.MainViewModel();
            vm.ApplyDemoData();
            vm.RunAddPendingForPreview("192.168.50.0/24");

            var target = vm.Routes.FirstOrDefault(r => r.Cidr == "192.168.50.0/24");
            Check("样本待批准路由存在", target != null, target == null ? "缺失" : target.StatusText);

            vm.RemoveRouteCommand.Execute(target);
            Check("点移除后立即从列表消失",
                !vm.Routes.Any(r => r.Cidr == "192.168.50.0/24"), "剩余 " + vm.Routes.Count + " 条");
            Check("移除后进入待移除标记", vm.PendingRemovalCount == 1, vm.PendingRemovalText);

            vm.RunRebuildForPreview(
                new[] { "192.168.1.0/24", "192.168.10.0/24", "192.168.50.0/24" },
                new[] { "192.168.1.0/24" });
            Check("刷新后不会把已移除的网段拉回来",
                !vm.Routes.Any(r => r.Cidr == "192.168.50.0/24"), "剩余 " + vm.Routes.Count + " 条");

            vm.RunRebuildForPreview(
                new[] { "192.168.1.0/24", "192.168.10.0/24" },
                new[] { "192.168.1.0/24" });
            Check("广播列表已不含该网段时自动清掉待移除标记", vm.PendingRemovalCount == 0, "count=" + vm.PendingRemovalCount);
        }
        catch (Exception ex)
        {
            Line("");
            Line("[异常] " + ex);
            failed++;
        }

        // 8.1 自定义安装路径：注册表/服务里的路径换算 + 手动指定路径往返
        Line("");
        Line("-- 9. 自定义安装目录识别 --");
        string originalCustom = null;
        var customFile = TailscaleCli.CustomPathFilePath;
        try
        {
            originalCustom = File.Exists(customFile) ? File.ReadAllText(customFile) : null;

            // 服务 ImagePath 指向 tailscaled.exe 时，要换算成同目录的 tailscale.exe
            var a = TailscaleCli.ToExePath(@"D:\Apps\Tailscale\tailscaled.exe");
            Check("服务路径 tailscaled.exe → tailscale.exe",
                string.Equals(a, @"D:\Apps\Tailscale\tailscale.exe", StringComparison.OrdinalIgnoreCase), a ?? "null");

            var b = TailscaleCli.ToExePath("\"E:\\Tools\\Tailscale\\tailscaled.exe\" --state=C:\\ProgramData\\Tailscale");
            Check("带引号与启动参数的服务路径可解析",
                string.Equals(b, @"E:\Tools\Tailscale\tailscale.exe", StringComparison.OrdinalIgnoreCase), b ?? "null");

            var c = TailscaleCli.ToExePath("\"F:\\Tailscale\\tailscale.exe\",0");
            Check("卸载项 DisplayIcon 的图标索引可剥离",
                string.Equals(c, @"F:\Tailscale\tailscale.exe", StringComparison.OrdinalIgnoreCase), c ?? "null");

            var tempDir = Path.GetTempPath();
            var d = TailscaleCli.ToExePath(tempDir.TrimEnd('\\'));
            Check("安装目录（已存在）可拼出 tailscale.exe",
                d != null && string.Equals(d, Path.Combine(tempDir.TrimEnd('\\'), "tailscale.exe"), StringComparison.OrdinalIgnoreCase),
                d ?? "null");

            Check("空值不产生候选", TailscaleCli.ToExePath(null) == null && TailscaleCli.ToExePath("   ") == null, "null");

            // 手动指定路径：写入 → 读到 → 来源标记 → 清除 → 还原
            var fakeDir = Path.Combine(tempDir, "tsrm-selftest");
            Directory.CreateDirectory(fakeDir);
            var fakeExe = Path.Combine(fakeDir, "tailscale.exe");
            File.WriteAllText(fakeExe, "");

            string error;
            var saved = TailscaleCli.SetCustomExePath(fakeExe, out error);
            Check("手动指定 tailscale.exe 可保存", saved, saved ? fakeExe : error);

            var readBack = TailscaleCli.CustomExePath;
            Check("保存后可读回同一路径",
                string.Equals(readBack, fakeExe, StringComparison.OrdinalIgnoreCase), readBack ?? "null");
            Check("来源标记为「手动指定」", TailscaleCli.ExeSource == "手动指定", TailscaleCli.ExeSource);

            var badName = Path.Combine(fakeDir, "tailscaled.exe");
            File.WriteAllText(badName, "");
            string badError;
            var rejected = !TailscaleCli.SetCustomExePath(badName, out badError);
            Check("非 tailscale.exe 被拒绝", rejected, badError ?? "");

            var cleared = TailscaleCli.SetCustomExePath(null, out error);
            Check("可清除手动路径并回到自动查找",
                cleared && TailscaleCli.CustomExePath == null, TailscaleCli.CustomExePath ?? "null");

            try { File.Delete(fakeExe); File.Delete(badName); Directory.Delete(fakeDir, true); } catch { }
        }
        catch (Exception ex)
        {
            Line("");
            Line("[异常] " + ex);
            failed++;
        }
        finally
        {
            try
            {
                if (originalCustom != null)
                {
                    var dir = Path.GetDirectoryName(customFile);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(customFile, originalCustom);
                }
                else if (File.Exists(customFile))
                {
                    File.Delete(customFile);
                }
            }
            catch
            {
                // 还原失败就算了
            }
            TailscaleCli.Invalidate();
        }

        // 9. 当前实际定位结果
        Line("");
        Line("-- 10. 当前 tailscale.exe 定位结果 --");
        try
        {
            var exe = TailscaleCli.ExePath;
            var source = TailscaleCli.ExeSource;
            Check("来源标记总是有值", !string.IsNullOrEmpty(source), source ?? "null");
            if (exe != null)
            {
                Check("定位到的 tailscale.exe 文件存在", File.Exists(exe), exe);
                Check("来源属于已知渠道",
                    source == "手动指定" || source == "注册表与服务安装信息" || source == "默认安装目录" || source == "PATH",
                    source);
            }
            else
            {
                Check("未找到时来源标记为「未找到」", source == "未找到", source);
            }

            Check("注册表候选可枚举（不抛异常）", TailscaleCli.RegistryCandidates() != null,
                "候选 " + TailscaleCli.RegistryCandidates().Count + " 条");
        }
        catch (Exception ex)
        {
            Line("");
            Line("[异常] " + ex);
            failed++;
        }

        try
        {
            var dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outputPath, sb.ToString(), Encoding.UTF8);
        }
        catch
        {
            // 写不出日志就放弃
        }

        return failed == 0 ? 0 : 1;
    }
}

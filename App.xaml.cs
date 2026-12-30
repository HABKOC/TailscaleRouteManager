using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using TailscaleRouteManager.Core;

namespace TailscaleRouteManager;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // 界面主题：深浅主色调（默认跟随 Windows 应用主题）+ 强调色（默认跟随系统强调色）。
        // --mode / --theme 仅覆盖本次运行，不写配置。
        var saved = ThemeManager.LoadSettings();
        var modeSetting = saved.Mode;
        var themeSetting = saved.Accent;

        var modeIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--mode", StringComparison.OrdinalIgnoreCase));
        if (modeIndex >= 0 && modeIndex + 1 < e.Args.Length) modeSetting = e.Args[modeIndex + 1];

        var themeIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--theme", StringComparison.OrdinalIgnoreCase));
        if (themeIndex >= 0 && themeIndex + 1 < e.Args.Length) themeSetting = e.Args[themeIndex + 1];

        try
        {
            ThemeManager.Apply(modeSetting, themeSetting, persist: false);
        }
        catch
        {
            ThemeManager.Apply(ThemeManager.FollowSystem, ThemeManager.FollowSystem, persist: false);
        }

        // 无界面自检模式：TailscaleRouteManager.exe --selftest [输出日志路径]
        if (e.Args.Any(a => string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var outPath = e.Args.FirstOrDefault(a => a.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                          ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest.log");
            int code;
            try
            {
                // 在独立线程上运行，避免 WPF 调度器在同步等待时死锁
                code = Task.Run(() => SelfTest.RunAsync(outPath)).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                File.AppendAllText(outPath, "[FATAL] " + ex + Environment.NewLine, Encoding.UTF8);
                code = 2;
            }
            Shutdown(code);
            return;
        }

        // 动作诊断模式（不开窗口，直接走界面按钮的同一套逻辑）：
        //   --action start|login|restart|tray [--action-log 输出路径]
        var actionIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--action", StringComparison.OrdinalIgnoreCase));
        if (actionIndex >= 0 && actionIndex + 1 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var kind = e.Args[actionIndex + 1];
            var logIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--action-log", StringComparison.OrdinalIgnoreCase));
            var actionLog = (logIndex >= 0 && logIndex + 1 < e.Args.Length)
                ? e.Args[logIndex + 1]
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "action.log");
            _ = RunActionAsync(kind, actionLog);
            return;
        }

        // 界面渲染模式（不显示窗口，仅导出 PNG）：--screenshot 输出路径 [--demo] [--popup] [--missing] [--about]
        var shotIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--screenshot", StringComparison.OrdinalIgnoreCase));
        if (shotIndex >= 0 && shotIndex + 1 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var path = e.Args[shotIndex + 1];
            var demo = e.Args.Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase));
            var popup = e.Args.Any(a => string.Equals(a, "--popup", StringComparison.OrdinalIgnoreCase));
            var missing = e.Args.Any(a => string.Equals(a, "--missing", StringComparison.OrdinalIgnoreCase));
            var about = e.Args.Any(a => string.Equals(a, "--about", StringComparison.OrdinalIgnoreCase));
            var waitMs = 0;
            var waitIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--wait", StringComparison.OrdinalIgnoreCase));
            if (waitIndex >= 0 && waitIndex + 1 < e.Args.Length) int.TryParse(e.Args[waitIndex + 1], out waitMs);

            // --apply-theme #RRGGBB / system：界面加载完成后再切换强调色（验证运行期换色是否即时生效）
            string runtimeTheme = null;
            var applyIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--apply-theme", StringComparison.OrdinalIgnoreCase));
            if (applyIndex >= 0 && applyIndex + 1 < e.Args.Length) runtimeTheme = e.Args[applyIndex + 1];

            // --apply-mode light / dark / system：界面加载完成后再切换主色调（验证整套配色是否即时生效）
            string runtimeMode = null;
            var applyModeIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--apply-mode", StringComparison.OrdinalIgnoreCase));
            if (applyModeIndex >= 0 && applyModeIndex + 1 < e.Args.Length) runtimeMode = e.Args[applyModeIndex + 1];

            // --as-state stopped|needslogin：模拟 Tailscale 已停止 / 需要登录，核对右上角动作按钮
            string actionState = null;
            var stateIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--as-state", StringComparison.OrdinalIgnoreCase));
            if (stateIndex >= 0 && stateIndex + 1 < e.Args.Length) actionState = e.Args[stateIndex + 1];

            // --detect：渲染前跑一次“探测直连网段”，核对候选网段的勾选/移除样式
            var detectSubnets = e.Args.Any(a => string.Equals(a, "--detect", StringComparison.OrdinalIgnoreCase));

            // --demo-remove：渲染前模拟“移除一条待批准路由”，核对路由列表与待移除提示
            var demoRemove = e.Args.Any(a => string.Equals(a, "--demo-remove", StringComparison.OrdinalIgnoreCase));

            _ = RenderWindowAsync(path, demo, popup, missing, about, waitMs, runtimeTheme, runtimeMode, actionState, detectSubnets, demoRemove);
            return;
        }

        base.OnStartup(e);
    }

    private async Task RunActionAsync(string kind, string logPath)
    {
        try
        {
            var vm = new ViewModels.MainViewModel();
            var summary = await vm.RunActionForDiagnosticsAsync(kind);
            var text = "== action " + kind + " ==\r\n" + summary + "\r\n\r\n" + vm.LogText;
            File.WriteAllText(logPath, text, Encoding.UTF8);
            Shutdown(0);
        }
        catch (Exception ex)
        {
            try
            {
                File.AppendAllText(logPath, "[FATAL] " + ex + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // 忽略
            }
            Shutdown(3);
        }
    }

    private async Task RenderWindowAsync(string path, bool demo, bool popup, bool missing, bool about, int waitMs,
        string runtimeTheme, string runtimeMode, string actionState, bool detectSubnets, bool demoRemove)
    {
        try
        {
            var window = new MainWindow();
            await window.RenderPreviewAsync(path, 1260, 920, demo, popup, missing, about, waitMs, runtimeTheme,
                runtimeMode, actionState, detectSubnets, demoRemove);
            Shutdown(0);
        }
        catch (Exception ex)
        {
            try
            {
                File.WriteAllText(path + ".error.txt", ex.ToString(), Encoding.UTF8);
            }
            catch
            {
                // 忽略
            }
            Shutdown(3);
        }
    }
}

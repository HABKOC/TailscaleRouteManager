using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace TailscaleRouteManager.Core;

/// <summary>用 Windows PowerShell（5.1，系统自带）执行脚本，避免依赖 PowerShell 7 或额外模块。</summary>
public static class Ps
{
    private static readonly string ExePath =
        Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    public static async Task<ProcResult> RunScriptAsync(string script, int timeoutMs = 40000)
    {
        var full = "$ProgressPreference='SilentlyContinue';"
                 + "$ErrorActionPreference='Stop';"
                 + "try{[Console]::OutputEncoding=[System.Text.Encoding]::UTF8}catch{};"
                 + script;

        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        return await Proc.RunAsync(ExePath, new[]
        {
            "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded
        }, timeoutMs).ConfigureAwait(false);
    }
}

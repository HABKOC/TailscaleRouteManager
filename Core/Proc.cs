using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;

namespace TailscaleRouteManager.Core;

public sealed class ProcResult
{
    public ProcResult(int exitCode, string stdOut, string stdErr)
    {
        ExitCode = exitCode;
        StdOut = stdOut ?? string.Empty;
        StdErr = stdErr ?? string.Empty;
    }

    public int ExitCode { get; }
    public string StdOut { get; }
    public string StdErr { get; }

    public bool Ok => ExitCode == 0;

    public string Combined
    {
        get
        {
            if (string.IsNullOrWhiteSpace(StdErr)) return StdOut.Trim();
            return (StdOut.Trim() + Environment.NewLine + StdErr.Trim()).Trim();
        }
    }
}

/// <summary>隐藏窗口执行外部命令并捕获输出（.NET Framework 4.8 版本）。</summary>
public static class Proc
{
    public static async Task<ProcResult> RunAsync(string fileName, IEnumerable<string> args, int timeoutMs = 30000)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = BuildArguments(args),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.SystemDirectory,
        };

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        using (var process = new Process())
        {
            process.StartInfo = psi;
            process.OutputDataReceived += (s, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
            process.ErrorDataReceived += (s, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };

            var exited = new TaskCompletionSource<bool>();
            process.EnableRaisingEvents = true;
            process.Exited += (s, e) => exited.TrySetResult(true);

            try
            {
                process.Start();
            }
            catch (Exception ex)
            {
                return new ProcResult(-1, string.Empty,
                    "无法启动进程：" + fileName + Environment.NewLine + ex.Message);
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var completed = await Task.WhenAny(exited.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (completed != exited.Task)
            {
                try { process.Kill(); } catch { /* 进程可能已退出 */ }
                return new ProcResult(-1, stdout.ToString(),
                    stderr + Environment.NewLine + "[超时 " + timeoutMs + " ms，已终止]");
            }

            // 进程已退出，等待异步读取把缓冲区刷完
            process.WaitForExit(2000);
            return new ProcResult(process.ExitCode, stdout.ToString(), stderr.ToString());
        }
    }

    /// <summary>按 Windows 命令行规则拼参数（.NET Framework 没有 ArgumentList）。</summary>
    private static string BuildArguments(IEnumerable<string> args)
    {
        var sb = new StringBuilder();
        if (args == null) return string.Empty;
        foreach (var arg in args)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(Quote(arg ?? string.Empty));
        }
        return sb.ToString();
    }

    private static string Quote(string value)
    {
        if (value.Length == 0) return "\"\"";
        if (value.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return value;

        var sb = new StringBuilder();
        sb.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var backslashes = 0;
            while (i < value.Length && value[i] == '\\')
            {
                backslashes++;
                i++;
            }

            if (i == value.Length)
            {
                sb.Append('\\', backslashes * 2);
                break;
            }

            if (value[i] == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
            }
            else
            {
                sb.Append('\\', backslashes);
                sb.Append(value[i]);
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}

using System;
using Microsoft.Win32;

namespace TailscaleRouteManager.Core;

/// <summary>运行环境描述。net48 程序的 Environment.Version 只是 CLR 版本，这里读注册表 Release 换算出真实框架版本。</summary>
public static class RuntimeInfo
{
    private const string NdpKey = @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full";

    /// <summary>返回 "4.8.1"/"4.8"/… ；读不到返回 null。</summary>
    public static string FrameworkName()
    {
        try
        {
            using (var key = Registry.LocalMachine.OpenSubKey(NdpKey))
            {
                if (key == null) return null;
                var releaseValue = key.GetValue("Release");
                if (releaseValue == null) return null;

                var release = Convert.ToInt32(releaseValue);
                if (release >= 533320) return "4.8.1";
                if (release >= 528040) return "4.8";
                if (release >= 461808) return "4.7.2";
                return "4.7 或更早";
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>用于界面与自检的一行描述。</summary>
    public static string Describe()
    {
        var name = FrameworkName();
        if (name == null) return ".NET Framework（CLR " + Environment.Version + "）";
        return ".NET Framework " + name + "（CLR " + Environment.Version + "）";
    }
}

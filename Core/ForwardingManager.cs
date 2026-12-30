using System;
using System.Security.Principal;
using Microsoft.Win32;

namespace TailscaleRouteManager.Core;

/// <summary>系统级 IP 转发的三种状态：值不存在也算一种状态。</summary>
public enum SystemForwardingState
{
    /// <summary>注册表中完全没有 IPEnableRouter 值</summary>
    NotConfigured,
    Disabled,
    Enabled,
}

/// <summary>系统级 IP 转发开关（注册表 IPEnableRouter）。</summary>
public static class ForwardingManager
{
    private const string TcpipParameters = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters";
    private const string ValueName = "IPEnableRouter";

    public static bool IsElevated { get; private set; }

    static ForwardingManager()
    {
        IsElevated = CheckElevated();
    }

    private static bool CheckElevated()
    {
        try
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>读取当前状态；值或键不存在都返回 NotConfigured，不抛异常。</summary>
    public static SystemForwardingState GetState(out int? rawValue)
    {
        return GetStateFrom(Registry.LocalMachine, TcpipParameters, out rawValue);
    }

    /// <summary>在指定注册表根与路径上读取状态（自检用临时键验证“值不存在”的分支）。</summary>
    public static SystemForwardingState GetStateFrom(RegistryKey root, string subKeyPath, out int? rawValue)
    {
        rawValue = null;
        try
        {
            using (var key = root.OpenSubKey(subKeyPath, false))
            {
                if (key == null) return SystemForwardingState.NotConfigured;
                var raw = key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (raw == null) return SystemForwardingState.NotConfigured;

                int value;
                try
                {
                    value = Convert.ToInt32(raw);
                }
                catch
                {
                    return SystemForwardingState.NotConfigured;
                }

                rawValue = value;
                return value != 0 ? SystemForwardingState.Enabled : SystemForwardingState.Disabled;
            }
        }
        catch
        {
            return SystemForwardingState.NotConfigured;
        }
    }

    public static SystemForwardingState GetState()
    {
        int? raw;
        return GetState(out raw);
    }

    public static bool IsEnabled()
    {
        return GetState() == SystemForwardingState.Enabled;
    }

    /// <summary>写入开关。值不存在时会新建（DWORD），键缺失时会尝试创建。</summary>
    public static void SetEnabled(bool enabled)
    {
        SetEnabledAt(Registry.LocalMachine, TcpipParameters, enabled);
    }

    /// <summary>在指定注册表根与路径上写入开关（自检用临时键验证“新建”分支）。</summary>
    public static void SetEnabledAt(RegistryKey root, string subKeyPath, bool enabled)
    {
        using (var key = root.OpenSubKey(subKeyPath, true)
                         ?? root.CreateSubKey(subKeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree))
        {
            if (key == null)
                throw new InvalidOperationException(@"无法打开注册表键 " + subKeyPath);

            key.SetValue(ValueName, enabled ? 1 : 0, RegistryValueKind.DWord);
        }
    }
}

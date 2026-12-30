using System;
using System.Collections.Generic;
using System.Linq;
using TailscaleRouteManager.Core;

namespace TailscaleRouteManager.Models;

public enum RouteState
{
    /// <summary>已在后台批准并生效</summary>
    Approved,
    /// <summary>已广播，等待后台批准</summary>
    Pending,
    /// <summary>本地待广播（尚未提交）</summary>
    Local,
}

/// <summary>子网路由列表项。</summary>
public sealed class RouteItem : ObservableObject
{
    private string _conflictText;

    public RouteItem(string cidr, RouteState state)
    {
        Cidr = cidr;
        State = state;
    }

    public string Cidr { get; }
    public RouteState State { get; }

    /// <summary>与其他设备子网路由冲突的说明（无冲突为 null）。</summary>
    public string ConflictText
    {
        get { return _conflictText; }
        private set
        {
            if (Set(ref _conflictText, value)) OnPropertyChanged(nameof(HasConflict));
        }
    }

    public bool HasConflict => !string.IsNullOrWhiteSpace(_conflictText);

    /// <summary>由 ViewModel 在刷新状态或列表变化后写入冲突说明。</summary>
    public void SetConflict(string text)
    {
        ConflictText = string.IsNullOrWhiteSpace(text) ? null : text;
    }

    public string StatusText
    {
        get
        {
            switch (State)
            {
                case RouteState.Approved: return "已批准";
                case RouteState.Pending: return "待批准";
                default: return "未广播";
            }
        }
    }

    /// <summary>用于 XAML 触发器：ok / wait / off。</summary>
    public string StatusKind
    {
        get
        {
            switch (State)
            {
                case RouteState.Approved: return "ok";
                case RouteState.Pending: return "wait";
                default: return "off";
            }
        }
    }

    public string HintText
    {
        get
        {
            switch (State)
            {
                case RouteState.Approved: return "已生效，远端设备可访问该网段";
                case RouteState.Pending: return "需在 Tailscale 后台批准";
                default: return "点击“应用广播”提交";
            }
        }
    }
}

/// <summary>「探测直连网段」的候选行：可单独勾选后加入广播列表，也可单独移除。</summary>
public sealed class DetectedSubnet : ObservableObject
{
    private bool _isSelected;

    public DetectedSubnet(string cidr, string source)
    {
        Cidr = cidr;
        Source = source;
    }

    public string Cidr { get; }

    /// <summary>探测来源（网卡别名），用于区分同一网段来自哪块网卡。</summary>
    public string Source { get; }

    public string HintText => string.IsNullOrWhiteSpace(Source) ? "本机直连网段" : "来自网卡：" + Source;

    /// <summary>是否需要广播该网段：默认不勾选，勾选后才进入待广播列表。</summary>
    public bool IsSelected
    {
        get { return _isSelected; }
        set { Set(ref _isSelected, value); }
    }
}

/// <summary>网卡列表行（含可观察的转发状态）。</summary>
public sealed class InterfaceRow : ObservableObject
{
    private bool _isForwarding;

    public InterfaceRow(NetInterfaceInfo info)
    {
        Info = info;
        _isForwarding = info.Forwarding;
    }

    public NetInterfaceInfo Info { get; }

    public int IfIndex => Info.IfIndex;
    public string Alias => Info.Alias;
    public string AddressText => Info.AddressText;
    public bool IsTailscale => Info.IsTailscale;
    public bool IsConnected => Info.IsConnected;

    public string KindText
    {
        get
        {
            if (Info.IsTailscale) return "Tailscale 虚拟网卡";
            return Info.IsConnected ? "已连接" : "未连接";
        }
    }

    public bool IsForwarding
    {
        get { return _isForwarding; }
        set
        {
            if (Set(ref _isForwarding, value)) OnPropertyChanged(nameof(ForwardingText));
        }
    }

    public string ForwardingText => IsForwarding ? "转发已开启" : "转发已关闭";

    /// <summary>操作被拒绝时，把界面上被拨动的开关拉回真实状态。</summary>
    public void Resync() => OnPropertyChanged(nameof(IsForwarding));
}

/// <summary>主题色色块。</summary>
public sealed class ThemeSwatch : ObservableObject
{
    private bool _isCurrent;

    public ThemeSwatch(string name, string hex, System.Windows.Media.Color color)
    {
        Name = name;
        Hex = hex;
        Brush = new System.Windows.Media.SolidColorBrush(color);
        if (Brush.CanFreeze) Brush.Freeze();
    }

    public string Name { get; }
    public string Hex { get; }
    public System.Windows.Media.Brush Brush { get; }

    public bool IsCurrent
    {
        get { return _isCurrent; }
        set => Set(ref _isCurrent, value);
    }
}

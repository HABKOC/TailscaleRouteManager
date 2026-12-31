using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using TailscaleRouteManager.Core;
using TailscaleRouteManager.Models;

namespace TailscaleRouteManager.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    public const string AdminConsoleUrl = "https://login.tailscale.com/admin/machines";
    public const string DownloadUrl = "https://pkgs.tailscale.com/stable/";
    public const string DocsUrl = "https://tailscale.com/kb/1019/subnets";

    private const string DefaultMissingMessage =
        "本机没有自动找到 tailscale.exe（已查默认安装目录、注册表/服务安装信息、PATH）。"
        + "子网路由广播、状态读取都需要 Tailscale 客户端；若装在自定义目录，可点「手动指定 tailscale.exe」直接选文件，"
        + "装好后点「重新检测」即可，不用重启本程序。";

    private readonly List<string> _logLines = new List<string>();
    private readonly DispatcherTimer _autoRefreshTimer;
    private bool _missingPromptShown;
    private bool _suppressLog;

    public MainViewModel()
    {
        IsElevated = ForwardingManager.IsElevated;

        RefreshCommand = new AsyncRelayCommand(() => RefreshAllAsync());
        AddRouteCommand = new RelayCommand(AddRoute);
        RemoveRouteCommand = new RelayCommand(p => RemoveRoute(p as RouteItem));
        DetectSubnetsCommand = new RelayCommand(DetectSubnets);
        _addSelectedDetectedCommand = new RelayCommand(AddSelectedDetected, () => HasSelectedDetected);
        AddSelectedDetectedCommand = _addSelectedDetectedCommand;
        RemoveDetectedCommand = new RelayCommand(p => RemoveDetected(p as DetectedSubnet));
        SelectAllDetectedCommand = new RelayCommand(SelectAllDetected);
        ClearDetectedCommand = new RelayCommand(ClearDetected);
        ApplyRoutesCommand = new AsyncRelayCommand(ApplyRoutesAsync);
        StopAdvertisingCommand = new AsyncRelayCommand(StopAdvertisingAsync);
        ToggleAcceptRoutesCommand = new AsyncRelayCommand(p => ToggleAcceptRoutesAsync(p is bool && (bool)p));
        ToggleSystemForwardingCommand = new AsyncRelayCommand(p => ToggleSystemForwardingAsync(p is bool && (bool)p));
        ApplyForwardingNowCommand = new AsyncRelayCommand(ApplyForwardingNowAsync);
        SetInterfaceForwardingCommand = new AsyncRelayCommand(p => SetInterfaceForwardingAsync(p as InterfaceRow));
        EnableAllInterfacesCommand = new AsyncRelayCommand(() => SetAllInterfacesAsync(true));
        DisableAllInterfacesCommand = new AsyncRelayCommand(() => SetAllInterfacesAsync(false));
        DiagnoseCommand = new AsyncRelayCommand(DiagnoseAsync);
        ClearLogCommand = new RelayCommand(ClearLog);
        OpenAdminConsoleCommand = new RelayCommand(() => OpenUrl(AdminConsoleUrl));
        OpenDocsCommand = new RelayCommand(() => OpenUrl(DocsUrl));
        OpenDownloadCommand = new RelayCommand(() => OpenUrl(DownloadUrl));
        RestartElevatedCommand = new RelayCommand(RestartElevated);
        BrowseTailscaleExeCommand = new AsyncRelayCommand(() => BrowseTailscaleExeAsync());
        ClearTailscalePathCommand = new AsyncRelayCommand(() => ClearTailscalePathAsync());
        OneKeyConfigureCommand = new AsyncRelayCommand(OneKeyConfigureAsync);
        OpenThemePopupCommand = new RelayCommand(() => IsThemePopupOpen = true);
        ApplyThemeCommand = new RelayCommand(p => ApplyTheme(p as string));
        ApplyModeCommand = new RelayCommand(p => ApplyMode(p as string));
        RecheckTailscaleCommand = new AsyncRelayCommand(RecheckTailscaleAsync);
        TailscaleActionCommand = new AsyncRelayCommand(TailscaleActionAsync);
        OpenLoginUrlCommand = new RelayCommand(() => { if (HasLoginUrl) OpenUrl(LoginUrl); });
        RestartServiceCommand = new AsyncRelayCommand(RestartServiceAsync);
        ShowTrayCommand = new AsyncRelayCommand(ShowTrayAsync);
        CloseMissingDialogCommand = new RelayCommand(() => IsMissingDialogOpen = false);
        ShowAboutCommand = new RelayCommand(ShowAbout);
        CloseAboutCommand = new RelayCommand(() => IsAboutOpen = false);

        // 状态自动刷新：每 10 秒一次，正在执行命令（IsBusy）或弹层打开时跳过
        _autoRefreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(AutoRefreshSeconds),
        };
        _autoRefreshTimer.Tick += OnAutoRefreshTick;

        BuildThemeSwatches();
    }

    public const int AutoRefreshSeconds = 10;

    #region 状态属性

    public bool IsElevated { get; }
    public string ElevationText => IsElevated ? "管理员模式" : "普通权限";
    public string ElevationKind => IsElevated ? "ok" : "warn";

    private bool _tailscaleMissing;
    public bool TailscaleMissing
    {
        get { return _tailscaleMissing; }
        private set
        {
            if (Set(ref _tailscaleMissing, value)) OnPropertyChanged(nameof(IsTrayHintVisible));
        }
    }

    private string _stateText = "读取中…";
    public string StateText
    {
        get { return _stateText; }
        private set { Set(ref _stateText, value); }
    }

    private string _stateKind = "idle";
    public string StateKind
    {
        get { return _stateKind; }
        private set { Set(ref _stateKind, value); }
    }

    private string _stateHint = "正在读取 Tailscale 状态";
    public string StateHint
    {
        get { return _stateHint; }
        private set { Set(ref _stateHint, value); }
    }

    // Tailscale 需要用户操作时显示的动作按钮：none / start / login
    private string _tailscaleActionKind = "none";

    private bool _tailscaleActionBusy;

    public bool IsTailscaleActionVisible => !string.Equals(_tailscaleActionKind, "none", StringComparison.OrdinalIgnoreCase);

    public bool IsTailscaleActionLogin => string.Equals(_tailscaleActionKind, "login", StringComparison.OrdinalIgnoreCase);

    public bool IsTailscaleActionBusy
    {
        get { return _tailscaleActionBusy; }
        private set
        {
            if (Set(ref _tailscaleActionBusy, value))
            {
                OnPropertyChanged(nameof(TailscaleActionText));
                OnPropertyChanged(nameof(IsTailscaleActionEnabled));
            }
        }
    }

    public bool IsTailscaleActionEnabled => !_tailscaleActionBusy;

    public string TailscaleActionText
    {
        get
        {
            if (_tailscaleActionBusy) return IsTailscaleActionLogin ? "正在登录…" : "正在启动…";
            return IsTailscaleActionLogin ? "登录 Tailscale" : "启动 Tailscale";
        }
    }

    /// <summary>动作执行后的可见结果提示（界面卡片里显示，不只在日志里）。</summary>
    private string _actionFeedback;
    public string ActionFeedback
    {
        get { return _actionFeedback; }
        private set
        {
            if (Set(ref _actionFeedback, value)) OnPropertyChanged(nameof(HasActionFeedback));
        }
    }

    public bool HasActionFeedback => !string.IsNullOrWhiteSpace(ActionFeedback);

    private void SetActionFeedback(string text)
    {
        ActionFeedback = string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>右下角托盘图标（tailscale-ipn.exe）是否在运行。</summary>
    private bool _trayRunning;
    public bool TrayRunning
    {
        get { return _trayRunning; }
        private set
        {
            if (Set(ref _trayRunning, value)) OnPropertyChanged(nameof(IsTrayHintVisible));
        }
    }

    public bool IsTrayHintVisible => !TrayRunning && !TailscaleMissing;

    public string TrayHintText => TrayRunning ? "托盘图标已显示" : "未检测到托盘图标（tailscale-ipn.exe 未运行）";

    public string TailscaleActionHint
    {
        get
        {
            return IsTailscaleActionLogin
                ? "执行 tailscale login，浏览器会自动打开登录页完成账号登录"
                : "启动 Tailscale 服务并执行 tailscale up 连接（未登录时会自动打开登录页）";
        }
    }

    private string _loginUrl;
    public string LoginUrl
    {
        get { return _loginUrl; }
        private set
        {
            if (Set(ref _loginUrl, value)) OnPropertyChanged(nameof(HasLoginUrl));
        }
    }

    public bool HasLoginUrl => !string.IsNullOrWhiteSpace(LoginUrl);

    private void SetTailscaleAction(string kind)
    {
        _tailscaleActionKind = string.IsNullOrWhiteSpace(kind) ? "none" : kind.Trim().ToLowerInvariant();
        OnPropertyChanged(nameof(IsTailscaleActionVisible));
        OnPropertyChanged(nameof(IsTailscaleActionLogin));
        OnPropertyChanged(nameof(TailscaleActionText));
        OnPropertyChanged(nameof(TailscaleActionHint));
    }

    private string _nodeName = "-";
    public string NodeName
    {
        get { return _nodeName; }
        private set { Set(ref _nodeName, value); }
    }

    private string _nodeIpText = "-";
    public string NodeIpText
    {
        get { return _nodeIpText; }
        private set { Set(ref _nodeIpText, value); }
    }

    private string _versionText = "-";
    public string VersionText
    {
        get { return _versionText; }
        private set { Set(ref _versionText, value); }
    }

    private SystemForwardingState _forwardingState = SystemForwardingState.NotConfigured;
    public SystemForwardingState ForwardingState
    {
        get { return _forwardingState; }
        private set
        {
            if (Set(ref _forwardingState, value))
            {
                OnPropertyChanged(nameof(SystemForwarding));
                OnPropertyChanged(nameof(SystemForwardingText));
                OnPropertyChanged(nameof(SystemForwardingKind));
            }
        }
    }

    public bool SystemForwarding => ForwardingState == SystemForwardingState.Enabled;

    public string SystemForwardingText
    {
        get
        {
            switch (ForwardingState)
            {
                case SystemForwardingState.Enabled: return "已开启";
                case SystemForwardingState.Disabled: return "已关闭";
                default: return "未设置";
            }
        }
    }

    public string SystemForwardingKind
    {
        get
        {
            switch (ForwardingState)
            {
                case SystemForwardingState.Enabled: return "ok";
                case SystemForwardingState.Disabled: return "bad";
                default: return "warn";
            }
        }
    }

    private string _systemForwardingHint = "注册表 IPEnableRouter";
    public string SystemForwardingHint
    {
        get { return _systemForwardingHint; }
        private set { Set(ref _systemForwardingHint, value); }
    }

    private int _approvedCount;
    public int ApprovedCount
    {
        get { return _approvedCount; }
        private set
        {
            if (Set(ref _approvedCount, value)) OnPropertyChanged(nameof(RouteSummaryText));
        }
    }

    private int _advertisedCount;
    public int AdvertisedCount
    {
        get { return _advertisedCount; }
        private set
        {
            if (Set(ref _advertisedCount, value)) OnPropertyChanged(nameof(RouteSummaryText));
        }
    }

    public string RouteSummaryText => ApprovedCount + " 已批准 / " + AdvertisedCount + " 广播中";

    private bool _acceptRoutes;
    public bool AcceptRoutes
    {
        get { return _acceptRoutes; }
        private set { Set(ref _acceptRoutes, value); }
    }

    private string _newRouteText = string.Empty;
    public string NewRouteText
    {
        get { return _newRouteText; }
        set { Set(ref _newRouteText, value); }
    }

    private string _diagTarget = string.Empty;
    public string DiagTarget
    {
        get { return _diagTarget; }
        set { Set(ref _diagTarget, value); }
    }

    private string _logText = string.Empty;
    public string LogText
    {
        get { return _logText; }
        private set { Set(ref _logText, value); }
    }

    private string _lastRefreshText = "--:--:--";
    public string LastRefreshText
    {
        get { return _lastRefreshText; }
        private set { Set(ref _lastRefreshText, value); }
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get { return _isBusy; }
        private set { Set(ref _isBusy, value); }
    }

    private string _statusBarText = "就绪";
    public string StatusBarText
    {
        get { return _statusBarText; }
        private set { Set(ref _statusBarText, value); }
    }

    public ObservableCollection<RouteItem> Routes { get; } = new ObservableCollection<RouteItem>();
    public ObservableCollection<InterfaceRow> Interfaces { get; } = new ObservableCollection<InterfaceRow>();
    public ObservableCollection<ThemeSwatch> ThemeSwatches { get; } = new ObservableCollection<ThemeSwatch>();

    /// <summary>「探测直连网段」的候选结果：可单独勾选加入广播列表，也可单独移除。</summary>
    public ObservableCollection<DetectedSubnet> DetectedSubnets { get; } = new ObservableCollection<DetectedSubnet>();

    public bool HasDetectedSubnets => DetectedSubnets.Count > 0;

    /// <summary>已勾选的候选项数量。</summary>
    public int SelectedDetectedCount
    {
        get
        {
            var n = 0;
            foreach (var item in DetectedSubnets) if (item.IsSelected) n++;
            return n;
        }
    }

    /// <summary>至少勾选了一项才允许「添加选中项」。</summary>
    public bool HasSelectedDetected => SelectedDetectedCount > 0;

    public string DetectedTitle => "探测到 " + DetectedSubnets.Count + " 个直连网段（勾选所需项后加入，或单项移除）";

    /// <summary>候选区右侧的勾选统计，未勾选时提示怎么操作。</summary>
    public string DetectedSelectionText
    {
        get
        {
            return HasSelectedDetected
                ? "已选 " + SelectedDetectedCount + " / " + DetectedSubnets.Count
                : "尚未勾选";
        }
    }

    #endregion

    #region 界面主题（主色调 + 强调色）

    private bool _isThemePopupOpen;
    public bool IsThemePopupOpen
    {
        get { return _isThemePopupOpen; }
        set { Set(ref _isThemePopupOpen, value); }
    }

    public string ThemeSummaryText
    {
        get
        {
            var hex = ThemeManager.ToHex(ThemeManager.CurrentColor);
            var accent = ThemeManager.IsFollowingSystem ? "强调色跟随系统 " + hex : "强调色 " + hex;
            return ThemeManager.IsSystemMode
                ? "跟随系统（" + ThemeManager.ModeText + "） · " + accent
                : ThemeManager.ModeText + "主色调 · " + accent;
        }
    }

    public string ModeSummaryText
    {
        get
        {
            return ThemeManager.IsSystemMode
                ? "主色调：跟随系统 · 当前" + ThemeManager.ModeText
                : "主色调：" + ThemeManager.ModeText;
        }
    }

    public bool IsSystemMode => ThemeManager.IsSystemMode;

    public bool IsLightMode => !ThemeManager.IsSystemMode && ThemeManager.CurrentMode == ThemeMode.Light;

    public bool IsDarkMode => !ThemeManager.IsSystemMode && ThemeManager.CurrentMode == ThemeMode.Dark;

    public string SystemModeText => IsSystemMode ? "跟随系统  ✓" : "跟随系统";
    public string LightModeText => IsLightMode ? "浅色  ✓" : "浅色";
    public string DarkModeText => IsDarkMode ? "深色  ✓" : "深色";

    private void BuildThemeSwatches()
    {
        ThemeSwatches.Clear();
        foreach (var preset in ThemeManager.Presets)
        {
            var color = ThemeManager.DefaultAccent;
            ThemeManager.TryParseHex(preset.Hex, out color);
            var isCurrent = !ThemeManager.IsFollowingSystem
                            && string.Equals(preset.Hex, ThemeManager.ToHex(ThemeManager.CurrentColor),
                                StringComparison.OrdinalIgnoreCase);
            ThemeSwatches.Add(new ThemeSwatch(preset.Name, preset.Hex, color) { IsCurrent = isCurrent });
        }
    }

    private void ApplyTheme(string setting)
    {
        ApplyThemeInternal(ThemeManager.CurrentModeSetting, setting, persist: true, closePopup: true);
    }

    private void ApplyMode(string setting)
    {
        ApplyThemeInternal(setting, ThemeManager.CurrentSetting, persist: true, closePopup: false);
    }

    /// <summary>仅供界面截图核对：切一次强调色但不写配置。</summary>
    internal void ApplyThemeForPreview(string setting)
    {
        ApplyThemeInternal(ThemeManager.CurrentModeSetting, setting, persist: false, closePopup: false);
    }

    /// <summary>仅供界面截图核对：切一次主色调但不写配置。</summary>
    internal void ApplyModeForPreview(string setting)
    {
        ApplyThemeInternal(setting, ThemeManager.CurrentSetting, persist: false, closePopup: false);
    }

    private void ApplyThemeInternal(string modeSetting, string accentSetting, bool persist, bool closePopup)
    {
        var mode = string.IsNullOrWhiteSpace(modeSetting) ? ThemeManager.FollowSystem : modeSetting;
        var accent = string.IsNullOrWhiteSpace(accentSetting) ? ThemeManager.FollowSystem : accentSetting;
        try
        {
            ThemeManager.Apply(mode, accent, persist);
            Log("[主题] 已切换为 " + ThemeSummaryText);
            StatusBarText = "主色调 " + ThemeManager.ModeText + " · 强调色 " + ThemeManager.ToHex(ThemeManager.CurrentColor);
        }
        catch (Exception ex)
        {
            Log("[主题] 切换失败：" + ex.Message);
        }

        BuildThemeSwatches();
        OnPropertyChanged(nameof(ThemeSummaryText));
        OnPropertyChanged(nameof(ModeSummaryText));
        OnPropertyChanged(nameof(IsSystemMode));
        OnPropertyChanged(nameof(IsLightMode));
        OnPropertyChanged(nameof(IsDarkMode));
        OnPropertyChanged(nameof(SystemModeText));
        OnPropertyChanged(nameof(LightModeText));
        OnPropertyChanged(nameof(DarkModeText));
        OnPropertyChanged(nameof(AboutThemeText));
        if (closePopup) IsThemePopupOpen = false;
    }

    #endregion

    #region 命令

    public ICommand RefreshCommand { get; }
    public ICommand AddRouteCommand { get; }
    public ICommand RemoveRouteCommand { get; }
    public ICommand DetectSubnetsCommand { get; }
    public ICommand AddSelectedDetectedCommand { get; }
    private readonly RelayCommand _addSelectedDetectedCommand;
    public ICommand RemoveDetectedCommand { get; }
    public ICommand SelectAllDetectedCommand { get; }
    public ICommand ClearDetectedCommand { get; }
    public ICommand ApplyRoutesCommand { get; }
    public ICommand StopAdvertisingCommand { get; }
    public ICommand ToggleAcceptRoutesCommand { get; }
    public ICommand ToggleSystemForwardingCommand { get; }
    public ICommand ApplyForwardingNowCommand { get; }
    public ICommand SetInterfaceForwardingCommand { get; }
    public ICommand EnableAllInterfacesCommand { get; }
    public ICommand DisableAllInterfacesCommand { get; }
    public ICommand DiagnoseCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand OpenAdminConsoleCommand { get; }
    public ICommand OpenDocsCommand { get; }
    public ICommand OpenDownloadCommand { get; }
    public ICommand RestartElevatedCommand { get; }
    public ICommand OneKeyConfigureCommand { get; }
    public ICommand OpenThemePopupCommand { get; }
    public ICommand ApplyThemeCommand { get; }
    public ICommand ApplyModeCommand { get; }
    public ICommand RecheckTailscaleCommand { get; }
    public ICommand TailscaleActionCommand { get; }
    public ICommand OpenLoginUrlCommand { get; }
    public ICommand RestartServiceCommand { get; }
    public ICommand ShowTrayCommand { get; }
    public ICommand CloseMissingDialogCommand { get; }
    public ICommand ShowAboutCommand { get; }
    public ICommand CloseAboutCommand { get; }

    #endregion

    public async Task InitializeAsync()
    {
        Log("程序启动 · 权限：" + ElevationText + " · 会话：" + Environment.UserName);
        Log("Tailscale CLI：" + (TailscaleCli.ExePath ?? "未找到") + "（" + TailscaleCli.ExeSource + "）");
        Log("界面主题：" + ThemeSummaryText);
        await RefreshAllAsync();
        Log("提示：本程序只负责“广播”子网路由，是否放行由 Tailscale 后台的 Machines 页面批准。");
        _autoRefreshTimer.Start();
        Log("状态自动刷新已开启：每 " + AutoRefreshSeconds + " 秒一次");
    }

    #region 未安装 Tailscale 提示

    private bool _isMissingDialogOpen;
    public bool IsMissingDialogOpen
    {
        get { return _isMissingDialogOpen; }
        set { Set(ref _isMissingDialogOpen, value); }
    }

    private string _missingDialogMessage = DefaultMissingMessage;
    public string MissingDialogMessage
    {
        get { return _missingDialogMessage; }
        private set { Set(ref _missingDialogMessage, value); }
    }

    public string DownloadUrlText => DownloadUrl;

    /// <summary>当前使用的 tailscale.exe 路径（未找到时提示）。</summary>
    public string TailscaleExePathText => TailscaleCli.ExePath ?? "未找到 tailscale.exe";

    /// <summary>该路径是怎么找到的：手动指定 / 注册表与服务安装信息 / 默认安装目录 / PATH。</summary>
    public string TailscaleExeSourceText => "来源：" + (TailscaleCli.ExeSource ?? "未找到");

    /// <summary>是否已手动指定过路径（决定「清除手动路径」是否可用）。</summary>
    public bool HasCustomTailscalePath => !string.IsNullOrEmpty(TailscaleCli.CustomExePath);

    public ICommand BrowseTailscaleExeCommand { get; }
    public ICommand ClearTailscalePathCommand { get; }

    private void NotifyTailscalePathChanged()
    {
        OnPropertyChanged(nameof(TailscaleExePathText));
        OnPropertyChanged(nameof(TailscaleExeSourceText));
        OnPropertyChanged(nameof(HasCustomTailscalePath));
        OnPropertyChanged(nameof(AboutTailscaleText));
    }

    /// <summary>手动指定 tailscale.exe（自定义安装目录时用），保存后立即重新检测。</summary>
    private async Task BrowseTailscaleExeAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择 tailscale.exe",
            Filter = "tailscale.exe|tailscale.exe|可执行文件 (*.exe)|*.exe",
            CheckFileExists = true,
        };

        var current = TailscaleCli.ExePath;
        if (!string.IsNullOrEmpty(current))
        {
            try { dialog.InitialDirectory = Path.GetDirectoryName(current); } catch { }
        }

        if (dialog.ShowDialog() != true) return;

        string error;
        if (!TailscaleCli.SetCustomExePath(dialog.FileName, out error))
        {
            Log("[安装] 手动指定路径失败：" + error);
            MissingDialogMessage = "这个路径不能用：" + error;
            return;
        }

        Log("[安装] 已手动指定 tailscale.exe：" + dialog.FileName);
        TailscaleCli.Invalidate();
        await RefreshAllAsync();
        NotifyTailscalePathChanged();

        if (!TailscaleMissing)
        {
            IsMissingDialogOpen = false;
            MissingDialogMessage = DefaultMissingMessage;
            StatusBarText = "已使用指定的 tailscale.exe";
        }
        else
        {
            MissingDialogMessage = "已指定 " + dialog.FileName + "，但仍读不到 Tailscale 状态；请确认这就是官方客户端，且服务已安装。";
            StatusBarText = "指定路径后仍未就绪";
        }
    }

    /// <summary>清除手动指定的路径，回到自动查找（注册表 / 默认目录 / PATH）。</summary>
    private async Task ClearTailscalePathAsync()
    {
        string error;
        if (!TailscaleCli.SetCustomExePath(null, out error))
        {
            Log("[安装] 清除手动路径失败：" + error);
            StatusBarText = "清除失败：" + error;
            return;
        }

        Log("[安装] 已清除手动指定的路径，回到自动查找。");
        TailscaleCli.Invalidate();
        await RefreshAllAsync();
        NotifyTailscalePathChanged();
        StatusBarText = TailscaleMissing ? "已清除手动路径（仍未自动找到）" : "已清除手动路径";
    }

    /// <summary>仅供界面截图核对：把界面置为“未安装”状态（本机已装 Tailscale 时也能渲染出缺失态）。</summary>
    internal void ApplyMissingStateForPreview()
    {
        TailscaleMissing = true;
        StateText = "未安装";
        StateKind = "bad";
        StateHint = "未找到 tailscale.exe，请先安装客户端（下载页可一键打开）";
        NodeName = "-";
        NodeIpText = "-";
        VersionText = "-";
        _missingPromptShown = true;
    }

    /// <summary>重新检测：安装完 Tailscale 后不用重启程序。</summary>
    private async Task RecheckTailscaleAsync()
    {
        Log("[安装] 重新检测 Tailscale CLI …");
        TailscaleCli.Invalidate();
        await RefreshAllAsync();

        if (!TailscaleMissing)
        {
            MissingDialogMessage = DefaultMissingMessage;
            IsMissingDialogOpen = false;
            Log("[安装] 已检测到 Tailscale：" + TailscaleCli.ExePath + "（" + TailscaleCli.ExeSource + "）");
        }
        else
        {
            MissingDialogMessage = "仍然没有自动找到 tailscale.exe。请确认安装已完成，或稍等几秒再试；"
                                   + "装在自定义目录时，点「手动指定 tailscale.exe」直接选文件最省事。";
            Log("[安装] 仍未检测到 Tailscale");
        }

        NotifyTailscalePathChanged();
    }

    #endregion

    #region 启动 / 登录 Tailscale

    /// <summary>按当前状态执行「启动 Tailscale」或「登录 Tailscale」。</summary>
    private async Task TailscaleActionAsync()
    {
        if (IsBusy) return;
        if (TailscaleMissing || TailscaleCli.ExePath == null)
        {
            Log("[启动] 未找到 tailscale.exe，无法启动或登录。");
            StatusBarText = "未安装 Tailscale，请先安装";
            IsMissingDialogOpen = true;
            return;
        }

        var isLogin = IsTailscaleActionLogin;
        IsBusy = true;
        IsTailscaleActionBusy = true;
        SetActionFeedback(null);
        StatusBarText = isLogin ? "正在打开登录流程…" : "正在启动 Tailscale…";
        try
        {
            // 1) 服务必须先跑起来，否则后面 up / login 只会报 access denied 或无响应
            var svcState = await EnsureServiceRunningAsync("启动");
            if (string.Equals(svcState, "NOSERVICE", StringComparison.OrdinalIgnoreCase))
            {
                SetActionFeedback("系统里没有 Tailscale 服务，可能只装了 CLI，请重装 Tailscale 客户端");
                StatusBarText = "找不到 Tailscale 服务";
                return;
            }
            if (!string.Equals(svcState, "Running", StringComparison.OrdinalIgnoreCase))
            {
                SetActionFeedback("Tailscale 服务没能启动（" + svcState + "），请点“以管理员身份重启”后再试");
                StatusBarText = "Tailscale 服务未运行";
                return;
            }

            // 2) 托盘图标：右下角图标由 tailscale-ipn.exe 提供，服务起来并不会自动出现
            var trayErr = TailscaleCli.StartTray();
            if (trayErr == null)
            {
                await Task.Delay(700).ConfigureAwait(true);
                TrayRunning = TailscaleCli.IsTrayRunning();
                Log("[启动] 已拉起托盘进程 tailscale-ipn.exe，任务栏右下角应出现 Tailscale 图标。");
            }
            else
            {
                Log("[启动] 拉起托盘进程失败：" + trayErr);
            }

            // 3) 执行 up / login
            Log(isLogin ? "[登录] 执行 tailscale login（浏览器会自动打开登录页）" : "[启动] 执行 tailscale up");
            var result = isLogin ? await TailscaleCli.LoginAsync() : await TailscaleCli.UpAsync();

            var output = result.Combined.Trim();
            if (output.Length > 0)
            {
                var prefix = isLogin ? "[登录] " : "[启动] ";
                foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var text = line.Trim();
                    if (text.Length > 0) Log(prefix + text);
                }
            }

            var url = TailscaleCli.ExtractLoginUrl(output);
            if (!string.IsNullOrWhiteSpace(url))
            {
                LoginUrl = url;
                Log("[登录] 需要完成账号登录，若浏览器没有自动打开，点界面上「打开登录页」或手动访问：" + url);
            }

            if (!result.Ok)
            {
                if (result.ExitCode == -1)
                {
                    Log("[提示] 命令超时（可能仍在等待浏览器授权），稍后自动刷新会显示最新状态。");
                }
                else if (output.IndexOf("access denied", StringComparison.OrdinalIgnoreCase) >= 0
                         || output.IndexOf("administrator", StringComparison.OrdinalIgnoreCase) >= 0
                         || output.IndexOf("管理员", StringComparison.Ordinal) >= 0)
                {
                    Log("[提示] 该操作需要管理员权限，请先点「以管理员身份重启」再试。");
                    SetActionFeedback("该操作需要管理员权限，请点“以管理员身份重启”后再试");
                }
            }

            // 4) 结果校验：只看退出码不够，后端卡住时 up 是空操作（exit 0、无输出、状态不变）
            //    Starting 是过渡态，等它跑完再判断；只有长时间停在 Stopped / NoState / 读不到 才认作后端卡住
            var backend = await WaitBackendStateAsync(18000);
            Log("[启动] 执行后 BackendState=" + (backend ?? "读取失败"));

            if (!isLogin && !IsSettledBackend(backend))
            {
                Log("[启动] 执行 up 后仍为「" + DescribeBackend(backend) + "」，判定为后端未就绪，自动重启 Tailscale 服务一次…");
                SetActionFeedback("后端未就绪（" + DescribeBackend(backend) + "），正在自动重启 Tailscale 服务，约需 10~20 秒…");
                var restart = await NetShell.RestartServiceAsync("Tailscale");
                Log("[启动] Restart-Service Tailscale → " + restart.Combined.Trim());
                TailscaleCli.StartTray();

                backend = await WaitBackendStateAsync(30000);
                Log("[启动] 重启服务后 BackendState=" + (backend ?? "读取失败"));

                if (!IsSettledBackend(backend))
                {
                    // 服务刚起来时后端可能还没就绪，再补一次 up
                    Log("[启动] 重启后仍未就绪，再次执行 tailscale up…");
                    await TailscaleCli.UpAsync();
                    backend = await WaitBackendStateAsync(18000);
                    Log("[启动] 再次 up 后 BackendState=" + (backend ?? "读取失败"));
                }
            }

            if (string.Equals(backend, "Running", StringComparison.OrdinalIgnoreCase))
            {
                SetActionFeedback("Tailscale 已连接（Running），托盘图标已显示");
                StatusBarText = "Tailscale 已启动并连接";
            }
            else if (string.Equals(backend, "NeedsLogin", StringComparison.OrdinalIgnoreCase))
            {
                SetActionFeedback(TrayRunning ? "已启动，等待登录（点“打开登录页”完成授权）" : "已启动，等待登录；托盘图标未能拉起");
                StatusBarText = "已启动，请在浏览器完成登录";
            }
            else
            {
                SetActionFeedback("启动后状态仍为「" + DescribeBackend(backend) + "」，请点“重启 Tailscale 服务”或以管理员身份重启本程序");
                StatusBarText = "启动后状态未就绪：" + DescribeBackend(backend);
            }
        }
        catch (Exception ex)
        {
            Log("[异常] 启动/登录失败：" + ex.Message);
            SetActionFeedback("启动或登录失败：" + ex.Message);
            StatusBarText = "启动或登录失败，详见日志";
        }
        finally
        {
            IsTailscaleActionBusy = false;
            IsBusy = false;
        }

        await RefreshAllAsync();
    }

    /// <summary>确保 Tailscale 服务处于 Running，返回最终状态（或 NOSERVICE）。</summary>
    private async Task<string> EnsureServiceRunningAsync(string tag)
    {
        var svcResult = await NetShell.GetServiceStatusAsync("Tailscale");
        var svcState = (svcResult.StdOut ?? "").Trim();
        if (svcState.Length == 0) svcState = (svcResult.Combined ?? "").Trim();
        Log("[" + tag + "] Tailscale 服务当前状态：" + svcState);

        if (string.Equals(svcState, "Running", StringComparison.OrdinalIgnoreCase)) return svcState;
        if (string.Equals(svcState, "NOSERVICE", StringComparison.OrdinalIgnoreCase)) return svcState;

        var startResult = await NetShell.StartServiceAsync("Tailscale");
        Log("[" + tag + "] Start-Service Tailscale → " + startResult.Combined.Trim());
        if (!startResult.Ok)
        {
            Log("[" + tag + "] 启动服务失败；若提示权限不足，请先点「以管理员身份重启」。");
        }

        var again = await NetShell.GetServiceStatusAsync("Tailscale");
        return ((again.StdOut ?? "").Trim().Length > 0)
            ? again.StdOut.Trim()
            : (again.Combined ?? "").Trim();
    }

    /// <summary>读取当前 BackendState（读不到返回 null）。</summary>
    private static async Task<string> ReadBackendStateAsync()
    {
        var status = await TailscaleCli.GetStatusAsync();
        if (!status.Ok || status.Value == null) return null;
        return status.Value.BackendState;
    }

    /// <summary>轮询等待后端进入稳定状态（Running / NeedsLogin / NeedsMachineAuth）；Starting 是过渡态，继续等。</summary>
    private static async Task<string> WaitBackendStateAsync(int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        var backend = await ReadBackendStateAsync();
        while (!IsSettledBackend(backend) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(900);
            backend = await ReadBackendStateAsync();
        }
        return backend;
    }

    /// <summary>Running / NeedsLogin / NeedsMachineAuth 是稳定态；Stopped / NoState / Starting / 读不到 都还要继续等或需要重启服务。</summary>
    private static bool IsSettledBackend(string backendState)
    {
        if (string.IsNullOrWhiteSpace(backendState)) return false;
        return string.Equals(backendState, "Running", StringComparison.OrdinalIgnoreCase)
            || string.Equals(backendState, "NeedsLogin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(backendState, "NeedsMachineAuth", StringComparison.OrdinalIgnoreCase);
    }

    private static string DescribeBackend(string backendState)
    {
        if (string.IsNullOrWhiteSpace(backendState)) return "读取不到状态";
        if (string.Equals(backendState, "Running", StringComparison.OrdinalIgnoreCase)) return "已连接";
        if (string.Equals(backendState, "NeedsLogin", StringComparison.OrdinalIgnoreCase)) return "需要登录";
        if (string.Equals(backendState, "NeedsMachineAuth", StringComparison.OrdinalIgnoreCase)) return "设备待授权";
        if (string.Equals(backendState, "Starting", StringComparison.OrdinalIgnoreCase)) return "启动中";
        if (string.Equals(backendState, "Stopped", StringComparison.OrdinalIgnoreCase)) return "已停止";
        return backendState;
    }

    /// <summary>诊断用：不开窗口，直接执行界面按钮对应的同一套逻辑（--action start|login|restart|tray）。</summary>
    internal async Task<string> RunActionForDiagnosticsAsync(string kind)
    {
        await InitializeAsync();

        var k = (kind ?? "").Trim().ToLowerInvariant();
        if (k == "restart") await RestartServiceAsync();
        else if (k == "tray") await ShowTrayAsync();
        else
        {
            SetTailscaleAction(k == "login" ? "login" : "start");
            await TailscaleActionAsync();
        }

        return "StateText=" + StateText
             + " | StateHint=" + StateHint
             + " | ActionFeedback=" + (ActionFeedback ?? "(无)")
             + " | TrayRunning=" + (TrayRunning ? "是" : "否")
             + " | ActionKind=" + _tailscaleActionKind
             + " | LoginUrl=" + (LoginUrl ?? "(无)");
    }

    /// <summary>卡片上的「重启 Tailscale 服务」：把卡在后端未就绪的 tailscaled 复位，并重新拉起托盘。</summary>
    private async Task RestartServiceAsync()
    {
        if (IsBusy) return;
        if (TailscaleMissing || TailscaleCli.ExePath == null)
        {
            IsMissingDialogOpen = true;
            return;
        }

        IsBusy = true;
        SetActionFeedback(null);
        StatusBarText = "正在重启 Tailscale 服务…";
        try
        {
            Log("[服务] 重启 Tailscale 服务…");
            var result = await NetShell.RestartServiceAsync("Tailscale");
            var text = result.Combined.Trim();
            Log("[服务] Restart-Service Tailscale → " + text);

            var backend = await WaitBackendStateAsync(30000);
            Log("[服务] 重启后 BackendState=" + (backend ?? "读取失败"));

            var trayErr = TailscaleCli.StartTray();
            if (trayErr != null) Log("[服务] 拉起托盘进程失败：" + trayErr);

            if (!result.Ok)
            {
                SetActionFeedback("重启服务失败（多半是权限不足），请点“以管理员身份重启”后重试");
                StatusBarText = "重启服务失败";
            }
            else if (string.Equals(backend, "Running", StringComparison.OrdinalIgnoreCase))
            {
                SetActionFeedback("服务已重启，Tailscale 已连接");
                StatusBarText = "服务已重启（Running）";
            }
            else if (string.Equals(backend, "NeedsLogin", StringComparison.OrdinalIgnoreCase))
            {
                SetActionFeedback("服务已重启，等待登录（点“登录 Tailscale”）");
                StatusBarText = "服务已重启，需要登录";
            }
            else
            {
                SetActionFeedback("服务已重启，当前状态「" + DescribeBackend(backend) + "」，请稍等自动刷新");
                StatusBarText = "服务已重启：" + DescribeBackend(backend);
            }
        }
        catch (Exception ex)
        {
            Log("[异常] 重启服务失败：" + ex.Message);
            SetActionFeedback("重启服务失败：" + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }

        await RefreshAllAsync();
    }

    /// <summary>卡片上的「显示托盘图标」：单独拉起 tailscale-ipn.exe。</summary>
    private async Task ShowTrayAsync()
    {
        if (IsBusy) return;
        if (TailscaleMissing || TailscaleCli.ExePath == null)
        {
            IsMissingDialogOpen = true;
            return;
        }

        var err = TailscaleCli.StartTray();
        await Task.Delay(900).ConfigureAwait(true);
        TrayRunning = TailscaleCli.IsTrayRunning();

        if (err != null)
        {
            Log("[托盘] 启动 tailscale-ipn.exe 失败：" + err);
            SetActionFeedback("托盘进程启动失败：" + err);
        }
        else if (TrayRunning)
        {
            Log("[托盘] 已启动 tailscale-ipn.exe。");
            SetActionFeedback("托盘图标已显示（任务栏右下角）");
        }
        else
        {
            Log("[托盘] tailscale-ipn.exe 启动后立即退出：通常是 tailscaled 后端未就绪，先在卡片点“重启 Tailscale 服务”。");
            SetActionFeedback("托盘进程启动后又退出，通常是后端未就绪，请先“重启 Tailscale 服务”");
        }

        await RefreshAllAsync();
    }

    #endregion

    #region 关于
    private bool _isAboutOpen;
    public bool IsAboutOpen
    {
        get { return _isAboutOpen; }
        set { Set(ref _isAboutOpen, value); }
    }

    public string AppNameText => "Tailscale 子网路由管理器";

    public string AppVersionText
    {
        get
        {
            try
            {
                var v = typeof(MainViewModel).Assembly.GetName().Version;
                return v.Major + "." + v.Minor + "." + v.Build;
            }
            catch
            {
                return "1.2.1";
            }
        }
    }

    public string AppTaglineText => "管理本机子网路由广播 · Windows IP 转发开关与状态";

    public string AboutRuntimeText => RuntimeInfo.Describe();

    private string _aboutTailscaleText = "检测中…";
    public string AboutTailscaleText
    {
        get { return _aboutTailscaleText; }
        private set { Set(ref _aboutTailscaleText, value); }
    }

    public string AboutConfigPathText => ThemeManager.SettingsFilePath;

    public string AboutThemeText => ThemeSummaryText;

    public string CopyrightText => "本软件版权归 HABKOC 所有";

    public string AutoRefreshText => "自动刷新 · 每 " + AutoRefreshSeconds + " 秒";

    private void ShowAbout()
    {
        RefreshAboutInfo();
        IsThemePopupOpen = false;
        IsAboutOpen = true;
    }

    private void RefreshAboutInfo()
    {
        var exe = TailscaleCli.ExePath;
        if (exe == null)
        {
            AboutTailscaleText = "未安装（未找到 tailscale.exe）";
        }
        else
        {
            AboutTailscaleText = exe + (VersionText == "-" ? "" : "（v" + VersionText + "）")
                                 + " · " + TailscaleCli.ExeSource;
        }
    }

    private async void OnAutoRefreshTick(object sender, EventArgs e)
    {
        if (IsBusy || IsThemePopupOpen || IsMissingDialogOpen || IsAboutOpen) return;
        // 后台自动刷新，日志里只留异常，避免每 10 秒刷屏
        await RefreshAllAsync(quiet: true);
    }

    #endregion

    #region 刷新

    public async Task RefreshAllAsync(bool quiet = false)
    {
        if (IsBusy) return;
        _suppressLog = quiet;
        IsBusy = true;
        StatusBarText = "正在刷新…";
        try
        {
            await RefreshTailscaleAsync();
            RefreshForwarding();
            await RefreshInterfacesAsync();
            LastRefreshText = DateTime.Now.ToString("HH:mm:ss");
            StatusBarText = "刷新完成 · " + LastRefreshText;
        }
        catch (Exception ex)
        {
            Log("[异常] " + ex.Message);
            StatusBarText = "刷新失败：" + ex.Message;
        }
        finally
        {
            IsBusy = false;
            _suppressLog = false;
        }
    }

    private async Task RefreshTailscaleAsync()
    {
        TailscaleCli.Invalidate();

        if (TailscaleCli.ExePath == null)
        {
            TailscaleMissing = true;
            StateText = "未安装";
            StateKind = "bad";
            StateHint = "未找到 tailscale.exe，请先安装客户端（下载页可一键打开）";
            NodeName = "-";
            NodeIpText = "-";
            VersionText = "-";
            SetTailscaleAction("none");
            LoginUrl = null;
            RebuildRoutes(new List<string>(), new List<string>());
            ApprovedCount = 0;
            AdvertisedCount = 0;
            SetPeerRoutes(null);

            // 只在第一次检测到“未安装”时弹提示，避免每次自动刷新都弹
            if (!_missingPromptShown)
            {
                _missingPromptShown = true;
                MissingDialogMessage = DefaultMissingMessage;
                IsThemePopupOpen = false;
                IsMissingDialogOpen = true;
                Log("[安装] 未检测到 Tailscale 客户端，已提示下载：" + DownloadUrl);
            }
            return;
        }

        TailscaleMissing = false;
        _missingPromptShown = false;
        TrayRunning = TailscaleCli.IsTrayRunning();

        var statusResult = await TailscaleCli.GetStatusAsync();
        var status = statusResult.Value;
        var statusError = statusResult.Error;

        var prefsResult = await TailscaleCli.GetPrefsAsync();
        var prefs = prefsResult.Value;
        var prefsError = prefsResult.Error;

        if (status == null)
        {
            StateText = "不可用";
            StateKind = "bad";
            StateHint = statusError;
            SetTailscaleAction("start");
            Log("[Tailscale] 读取状态失败：" + statusError);
            NodeName = "-";
            NodeIpText = "-";
            RebuildRoutes(new List<string>(), new List<string>());
            ApprovedCount = 0;
            AdvertisedCount = 0;
            SetPeerRoutes(null);
        }
        else
        {
            string text, kind, hint, action;
            MapState(status.BackendState, out text, out kind, out hint, out action);
            StateText = text;
            StateKind = kind;
            StateHint = hint;
            SetTailscaleAction(action);
            if (string.Equals(action, "none", StringComparison.OrdinalIgnoreCase))
            {
                LoginUrl = null;
                SetActionFeedback(null);   // 状态已恢复，清掉上一次动作的提示
            }
            NodeName = string.IsNullOrWhiteSpace(status.HostName) ? "-" : status.HostName;
            NodeIpText = status.Ips.Count == 0 ? "尚无 Tailscale 地址" : string.Join("  ", status.Ips.ToArray());
            VersionText = string.IsNullOrWhiteSpace(status.Version) ? "未知" : ShortVersion(status.Version);
            Log("Tailscale 状态：" + status.BackendState + "（" + text + "）· 节点 " + NodeName + " · " + NodeIpText);
            foreach (var health in status.Health.Take(4)) Log("[健康检查] " + health);

            // 其他节点的子网路由：用于显示“将广播的网段是否与其他设备冲突”
            SetPeerRoutes(status.Peers);
        }

        if (prefs == null)
        {
            if (!string.IsNullOrWhiteSpace(prefsError)) Log("[Tailscale] 读取 prefs 失败：" + prefsError);
            RebuildRoutes(new List<string>(), status == null ? new List<string>() : status.ApprovedRoutes);
        }
        else
        {
            AcceptRoutes = prefs.AcceptRoutes;
            RebuildRoutes(prefs.AdvertiseRoutes, status == null ? new List<string>() : status.ApprovedRoutes);
            Log("当前广播：" + (prefs.AdvertiseRoutes.Count == 0 ? "无" : string.Join(", ", prefs.AdvertiseRoutes.ToArray()))
                + "；接受其他节点路由：" + (prefs.AcceptRoutes ? "开" : "关"));
        }

        ApprovedCount = Routes.Count(r => r.State == RouteState.Approved);
        AdvertisedCount = Routes.Count(r => r.State != RouteState.Local);
        RecomputeRouteConflicts();
    }

    private void RefreshForwarding()
    {
        int? raw;
        var state = ForwardingManager.GetState(out raw);
        ForwardingState = state;

        switch (state)
        {
            case SystemForwardingState.Enabled:
                SystemForwardingHint = "注册表 IPEnableRouter = 1（已允许数据包在网卡间转发）";
                break;
            case SystemForwardingState.Disabled:
                SystemForwardingHint = "注册表 IPEnableRouter = 0（未允许转发，子网路由不会真正通）";
                break;
            default:
                SystemForwardingHint = "注册表中没有 IPEnableRouter 项（Windows 默认不转发，打开开关会新建该项）";
                break;
        }
    }

    private async Task RefreshInterfacesAsync()
    {
        var list = await NetShell.GetInterfacesAsync(msg => Log("[网卡] " + msg));
        Interfaces.Clear();
        foreach (var info in list) Interfaces.Add(new InterfaceRow(info));
        Log("网卡：" + Interfaces.Count + " 个 IPv4 接口，其中转发已开启 "
            + Interfaces.Count(i => i.IsForwarding) + " 个");
    }

    private void RebuildRoutes(IReadOnlyCollection<string> advertised, IReadOnlyCollection<string> approved)
    {
        var localOnly = Routes.Where(r => r.State == RouteState.Local).Select(r => r.Cidr).ToList();

        // 已经不在广播里了（提交成功或被别的途径清掉）：待移除标记作废
        // advertised 为空时可能是读取失败或已停止广播，保留标记交给「停止广播」统一清理
        if (advertised.Count > 0
            && _pendingRemovals.RemoveAll(c => !advertised.Any(a => string.Equals(a, c, StringComparison.OrdinalIgnoreCase))) > 0)
            NotifyPendingRemovalChanged();

        Routes.Clear();

        foreach (var cidr in advertised)
        {
            if (_pendingRemovals.Any(c => string.Equals(c, cidr, StringComparison.OrdinalIgnoreCase))) continue;
            var isApproved = approved.Any(a => string.Equals(a, cidr, StringComparison.OrdinalIgnoreCase));
            Routes.Add(new RouteItem(cidr, isApproved ? RouteState.Approved : RouteState.Pending));
        }

        foreach (var cidr in approved)
        {
            if (_pendingRemovals.Any(c => string.Equals(c, cidr, StringComparison.OrdinalIgnoreCase))) continue;
            if (Routes.Any(r => string.Equals(r.Cidr, cidr, StringComparison.OrdinalIgnoreCase))) continue;
            Routes.Add(new RouteItem(cidr, RouteState.Approved));
        }

        foreach (var cidr in localOnly)
        {
            if (Routes.Any(r => string.Equals(r.Cidr, cidr, StringComparison.OrdinalIgnoreCase))) continue;
            Routes.Add(new RouteItem(cidr, RouteState.Local));
        }

        RecomputeRouteConflicts();
    }

    private static void MapState(string backendState, out string text, out string kind, out string hint, out string action)
    {
        action = "none";
        switch (backendState)
        {
            case "Running":
                text = "运行中"; kind = "ok"; hint = "已连接 Tailscale 网络，可作为子网路由器使用"; break;
            case "Starting":
                text = "启动中"; kind = "warn"; hint = "Tailscale 服务正在启动，请稍后刷新"; break;
            case "NeedsLogin":
                text = "需要登录"; kind = "bad"; hint = "尚未登录账号，点右上「登录 Tailscale」完成登录"; action = "login"; break;
            case "NeedsMachineAuth":
                text = "待授权"; kind = "warn"; hint = "本机节点等待管理员在后台批准"; break;
            case "Stopped":
                text = "已停止"; kind = "bad"; hint = "Tailscale 已停止，点右上「启动 Tailscale」拉起服务并连接"; action = "start"; break;
            case "NoState":
            case "":
                text = "服务未就绪"; kind = "bad"; hint = "tailscaled 无状态（刚启动或未登录），可点右上「启动 Tailscale」"; action = "start"; break;
            default:
                text = string.IsNullOrEmpty(backendState) ? "未知" : backendState;
                kind = "idle"; hint = "状态未知"; break;
        }
    }

    private static string ShortVersion(string version)
    {
        var match = Regex.Match(version, @"^\d+\.\d+\.\d+");
        return match.Success ? match.Value : version;
    }

    /// <summary>诊断用：模拟“已停止 / 需要登录”，便于核对右上角动作按钮的显示。</summary>
    internal void ApplyTailscaleActionPreview(string state)
    {
        var kind = string.IsNullOrWhiteSpace(state) ? "start" : state.Trim().ToLowerInvariant();
        if (string.Equals(kind, "login", StringComparison.OrdinalIgnoreCase)
            || string.Equals(kind, "needslogin", StringComparison.OrdinalIgnoreCase))
        {
            StateText = "需要登录";
            StateKind = "bad";
            StateHint = "尚未登录账号，点右上「登录 Tailscale」完成登录";
            SetTailscaleAction("login");
            LoginUrl = "https://login.tailscale.com/a/example-preview-token";
        }
        else
        {
            StateText = "已停止";
            StateKind = "bad";
            StateHint = "Tailscale 已停止，点右上「启动 Tailscale」拉起服务并连接";
            SetTailscaleAction("start");
            LoginUrl = null;
        }
    }

    /// <summary>诊断用：渲染截图前跑一次探测，核对候选列表样式（不写任何配置）。</summary>
    internal void RunDetectForPreview()
    {
        DetectSubnets();
    }

    /// <summary>诊断用：用给定的广播/批准列表模拟一次刷新（不访问系统），便于核对路由列表的合并逻辑。</summary>
    internal void RunRebuildForPreview(IEnumerable<string> advertised, IEnumerable<string> approved)
    {
        RebuildRoutes(new List<string>(advertised), new List<string>(approved));
        ApprovedCount = Routes.Count(r => r.State == RouteState.Approved);
        AdvertisedCount = Routes.Count(r => r.State != RouteState.Local);
    }

    /// <summary>诊断用：把某条路由当作「待批准」项，用于核对移除行为。</summary>
    internal void RunAddPendingForPreview(string cidr)
    {
        Routes.Add(new RouteItem(cidr, RouteState.Pending));
        AdvertisedCount = Routes.Count(r => r.State != RouteState.Local);
        RecomputeRouteConflicts();
    }

    /// <summary>诊断用：模拟“点移除一条待批准路由”，核对列表与待移除提示（不写任何配置）。</summary>
    internal void RunRemovePendingForPreview(string cidr)
    {
        RunAddPendingForPreview(cidr);
        var item = Routes.FirstOrDefault(r => string.Equals(r.Cidr, cidr, StringComparison.OrdinalIgnoreCase));
        RemoveRoute(item);
    }

    /// <summary>诊断用：填入样本路由，便于核对列表样式。</summary>
    internal void ApplyDemoData()
    {
        Routes.Clear();
        Routes.Add(new RouteItem("192.168.1.0/24", RouteState.Approved));
        Routes.Add(new RouteItem("192.168.10.0/24", RouteState.Pending));
        Routes.Add(new RouteItem("192.168.3.0/24", RouteState.Local));
        ApprovedCount = 1;
        AdvertisedCount = 2;
        NewRouteText = "";
        DiagTarget = "192.168.1.10";

        // 样本：其他设备已提供的子网路由，用于核对“冲突状态”展示
        SetPeerRoutes(new List<TailscalePeer>
        {
            new TailscalePeer { Name = "PC-OFFICE", Online = true, Routes = new List<string> { "192.168.1.0/24" } },
            new TailscalePeer { Name = "NAS-01", Online = true, Routes = new List<string> { "192.168.10.0/24" } },
            new TailscalePeer { Name = "EDGE-02", Online = true, Routes = new List<string> { "10.0.0.0/8" } },
        });
    }

    #endregion

    #region 子网路由

    private void AddRoute()
    {
        string cidr, error;
        if (!RouteMath.TryNormalize(NewRouteText, out cidr, out error))
        {
            Log("[输入] " + error);
            StatusBarText = error;
            return;
        }

        if (Routes.Any(r => string.Equals(r.Cidr, cidr, StringComparison.OrdinalIgnoreCase)))
        {
            Log("[输入] " + cidr + " 已在列表中，无需重复添加");
            StatusBarText = cidr + " 已存在";
            return;
        }

        // 之前标记过待移除的同一网段，现在又要广播了：撤掉该标记
        ClearPendingRemoval(cidr);

        Routes.Add(new RouteItem(cidr, RouteState.Local));
        NewRouteText = string.Empty;
        RecomputeRouteConflicts();
        Log("[添加] " + cidr + "（尚未广播，点击“应用广播”提交）");
        StatusBarText = "已添加 " + cidr + "，待广播";
    }

    private void RemoveRoute(RouteItem item)
    {
        if (item == null) return;

        // 已在 Tailscale 里广播（待批准/已批准）的网段：只从列表删掉还不够，10 秒自动刷新会把 prefs 里的它拉回来，
        // 所以先记成“待移除”，等「应用广播」把新的广播列表提交上去。
        var advertised = item.State != RouteState.Local;
        Routes.Remove(item);
        if (advertised) MarkPendingRemoval(item.Cidr);

        RecomputeRouteConflicts();
        Log("[移除] " + item.Cidr + (advertised
            ? "（已标记为待移除，点「应用广播」后才停止广播）"
            : "（本机新增项，已从列表删除）"));
        StatusBarText = advertised
            ? "已移除 " + item.Cidr + "，点「应用广播」生效"
            : "已移除 " + item.Cidr;
    }

    /// <summary>用户已点「移除」但还没点「应用广播」的网段：自动刷新时不能把它们从 Tailscale 现有广播里又拉回列表。</summary>
    private readonly List<string> _pendingRemovals = new List<string>();

    /// <summary>待移除（已从列表删掉、尚未提交）的网段数量。</summary>
    public int PendingRemovalCount => _pendingRemovals.Count;

    /// <summary>有待移除项时的提示文字，显示在路由列表下方。</summary>
    public string PendingRemovalText => _pendingRemovals.Count == 0
        ? null
        : "已标记移除 " + _pendingRemovals.Count + " 条：" + string.Join("、", _pendingRemovals.ToArray())
          + "（点「应用广播」后才真正停止广播）";

    public bool HasPendingRemoval => _pendingRemovals.Count > 0;

    private void MarkPendingRemoval(string cidr)
    {
        if (string.IsNullOrEmpty(cidr)) return;
        if (_pendingRemovals.Any(c => string.Equals(c, cidr, StringComparison.OrdinalIgnoreCase))) return;
        _pendingRemovals.Add(cidr);
        NotifyPendingRemovalChanged();
    }

    private void ClearPendingRemoval(string cidr)
    {
        if (string.IsNullOrEmpty(cidr)) return;
        if (_pendingRemovals.RemoveAll(c => string.Equals(c, cidr, StringComparison.OrdinalIgnoreCase)) > 0)
            NotifyPendingRemovalChanged();
    }

    private void ClearAllPendingRemoval()
    {
        if (_pendingRemovals.Count == 0) return;
        _pendingRemovals.Clear();
        NotifyPendingRemovalChanged();
    }

    private void NotifyPendingRemovalChanged()
    {
        OnPropertyChanged(nameof(PendingRemovalCount));
        OnPropertyChanged(nameof(PendingRemovalText));
        OnPropertyChanged(nameof(HasPendingRemoval));
    }

    /// <summary>探测本机直连网段：结果只放进候选列表，由用户勾选后单独添加或单独移除。</summary>
    private void DetectSubnets()
    {
        var found = new List<DetectedSubnet>();
        foreach (var row in Interfaces)
        {
            foreach (var subnet in row.Info.DirectSubnets())
            {
                if (Routes.Any(r => string.Equals(r.Cidr, subnet, StringComparison.OrdinalIgnoreCase))) continue;
                if (found.Any(f => string.Equals(f.Cidr, subnet, StringComparison.OrdinalIgnoreCase))) continue;
                found.Add(new DetectedSubnet(subnet, row.Info.Alias));
            }
        }

        DetectedSubnets.Clear();
        foreach (var item in found)
        {
            item.PropertyChanged += DetectedItemPropertyChanged;
            DetectedSubnets.Add(item);
        }
        NotifyDetectedChanged();

        if (found.Count == 0)
        {
            Log("[探测] 没有未在列表中的直连网段（现有广播列表已覆盖全部）。");
            StatusBarText = "没有新的直连网段";
            return;
        }

        Log("[探测] 发现 " + found.Count + " 个直连网段："
            + string.Join("，", found.Select(f => f.Cidr + "（" + f.Source + "）").ToArray())
            + "。勾选后点“添加选中项”，或点单项“移除”丢弃。");
        StatusBarText = "探测到 " + found.Count + " 个直连网段，可勾选后添加";
    }

    /// <summary>把候选列表里勾选（或全部）的网段加入广播列表。</summary>
    private int AddDetectedSubnets(bool onlySelected)
    {
        var picked = DetectedSubnets.Where(d => !onlySelected || d.IsSelected).ToList();
        if (picked.Count == 0)
        {
            Log("[探测] 没有勾选任何网段。");
            StatusBarText = "未勾选任何网段";
            return 0;
        }

        var added = 0;
        foreach (var item in picked)
        {
            if (!Routes.Any(r => string.Equals(r.Cidr, item.Cidr, StringComparison.OrdinalIgnoreCase)))
            {
                ClearPendingRemoval(item.Cidr);
                Routes.Add(new RouteItem(item.Cidr, RouteState.Local));
                added++;
            }
            DetectedSubnets.Remove(item);
        }

        NotifyDetectedChanged();
        RecomputeRouteConflicts();
        if (added > 0) Log("[探测] 已加入广播列表：" + string.Join(", ", picked.Select(p => p.Cidr).ToArray()) + "（尚未广播，点“应用广播”提交）");
        StatusBarText = added == 0 ? "所选网段已在列表中" : "已加入 " + added + " 个网段，待广播";
        return added;
    }

    private void AddSelectedDetected()
    {
        AddDetectedSubnets(true);
    }

    private void RemoveDetected(DetectedSubnet item)
    {
        if (item == null) return;
        DetectedSubnets.Remove(item);
        NotifyDetectedChanged();
        Log("[探测] 已从候选结果中移除：" + item.Cidr + "（不影响广播列表）");
        StatusBarText = "已移除候选 " + item.Cidr;
    }

    private void SelectAllDetected()
    {
        foreach (var item in DetectedSubnets) item.IsSelected = true;
        NotifyDetectedChanged();
        StatusBarText = "已全选 " + DetectedSubnets.Count + " 个候选网段";
    }

    private void ClearDetected()
    {
        DetectedSubnets.Clear();
        NotifyDetectedChanged();
        Log("[探测] 已清空候选结果。");
        StatusBarText = "已清空候选结果";
    }

    private void NotifyDetectedChanged()
    {
        OnPropertyChanged(nameof(HasDetectedSubnets));
        OnPropertyChanged(nameof(DetectedTitle));
        OnPropertyChanged(nameof(SelectedDetectedCount));
        OnPropertyChanged(nameof(HasSelectedDetected));
        OnPropertyChanged(nameof(DetectedSelectionText));
        if (_addSelectedDetectedCommand != null) _addSelectedDetectedCommand.RaiseCanExecuteChanged();
    }

    /// <summary>勾选/取消勾选某个候选项后，刷新统计与按钮可用状态。</summary>
    private void DetectedItemPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != "IsSelected" && !string.IsNullOrEmpty(e.PropertyName)) return;
        OnPropertyChanged(nameof(SelectedDetectedCount));
        OnPropertyChanged(nameof(HasSelectedDetected));
        OnPropertyChanged(nameof(DetectedSelectionText));
        if (_addSelectedDetectedCommand != null) _addSelectedDetectedCommand.RaiseCanExecuteChanged();
    }

    /// <summary>其他节点当前提供的子网路由（节点名 + 网段），用于冲突检测。</summary>
    private readonly List<PeerRouteRef> _peerRoutes = new List<PeerRouteRef>();

    private sealed class PeerRouteRef
    {
        public string Peer { get; set; }
        public string Cidr { get; set; }
    }

    private string _conflictSummary;
    private int _lastConflictCount = -1;

    /// <summary>冲突汇总（无冲突为 null），显示在“子网路由”状态卡片里。</summary>
    public string ConflictSummary
    {
        get { return _conflictSummary; }
        private set
        {
            if (Set(ref _conflictSummary, value)) OnPropertyChanged(nameof(HasConflicts));
        }
    }

    public bool HasConflicts => !string.IsNullOrWhiteSpace(ConflictSummary);

    /// <summary>把其他节点的子网路由灌进冲突检测器（来自 tailscale status 的 Peer.PrimaryRoutes）。</summary>
    private void SetPeerRoutes(List<TailscalePeer> peers)
    {
        _peerRoutes.Clear();
        if (peers != null)
        {
            foreach (var peer in peers)
            {
                if (peer == null || peer.Routes == null) continue;
                foreach (var cidr in peer.Routes)
                {
                    if (string.IsNullOrWhiteSpace(cidr)) continue;
                    _peerRoutes.Add(new PeerRouteRef { Peer = peer.Name, Cidr = cidr.Trim() });
                }
            }
        }
        RecomputeRouteConflicts();
    }

    /// <summary>重算“将要广播的本机网段”与其他设备子网路由的重叠情况。</summary>
    private void RecomputeRouteConflicts()
    {
        var conflicted = 0;
        var details = new List<string>();

        foreach (var route in Routes)
        {
            var hits = _peerRoutes
                .Where(p => RouteMath.Overlaps(route.Cidr, p.Cidr))
                .GroupBy(p => p.Peer + " " + p.Cidr)
                .Select(g => g.Key)
                .ToList();

            if (hits.Count == 0)
            {
                route.SetConflict(null);
                continue;
            }

            conflicted++;
            var text = string.Join("、", hits.ToArray());
            route.SetConflict("与本机待广播网段重叠：" + text);
            details.Add(route.Cidr + " ↔ " + text);
        }

        ConflictSummary = conflicted == 0
            ? null
            : "检测到 " + conflicted + " 条路由与其他设备冲突：同一网段只能由一个节点提供，请先停用一端的广播";

        if (conflicted != _lastConflictCount)
        {
            _lastConflictCount = conflicted;
            if (conflicted == 0) Log("[冲突检测] 本机待广播网段与其他设备无重叠。");
            else Log("[冲突检测] " + conflicted + " 条冲突：" + string.Join("；", details.ToArray()));
        }
    }

    private async Task ApplyRoutesAsync()
    {
        if (!EnsureElevated("应用子网路由广播")) return;
        if (TailscaleMissing)
        {
            MessageBox.Show("未找到 tailscale.exe，无法应用广播。", "Tailscale 不可用",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var list = Routes.Select(r => r.Cidr).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Log("[执行] tailscale set --advertise-routes=" + string.Join(",", list.ToArray()));

        var result = await TailscaleCli.SetAdvertiseRoutesAsync(list);
        LogResult(result);

        if (result.Ok)
        {
            Log("已提交广播。若新网段一直显示“待批准”，请到后台 Machines 页面批准。");
            StatusBarText = list.Count == 0 ? "已停止广播" : "已广播 " + list.Count + " 个子网路由";
        }
        else
        {
            StatusBarText = "应用广播失败，详见日志";
            MessageBox.Show("应用广播失败：\n\n" + result.Combined, "执行失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }

        await RefreshTailscaleAsync();
    }

    private async Task StopAdvertisingAsync()
    {
        if (!EnsureElevated("停止广播子网路由")) return;
        var confirm = MessageBox.Show("确定停止广播本机所有子网路由吗？\n远端设备将无法再通过本机访问这些网段。",
            "停止广播", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        Log("[执行] tailscale set --advertise-routes=（清空）");
        var result = await TailscaleCli.SetAdvertiseRoutesAsync(new string[0]);
        LogResult(result);
        if (result.Ok) ClearAllPendingRemoval();
        StatusBarText = result.Ok ? "已停止广播" : "停止广播失败，详见日志";
        await RefreshTailscaleAsync();
    }

    private async Task ToggleAcceptRoutesAsync(bool enabled)
    {
        if (!EnsureElevated("切换“接受其他节点路由”"))
        {
            OnPropertyChanged(nameof(AcceptRoutes));
            return;
        }

        Log("[执行] tailscale set --accept-routes=" + (enabled ? "true" : "false"));
        var result = await TailscaleCli.SetAcceptRoutesAsync(enabled);
        LogResult(result);

        if (!result.Ok)
        {
            StatusBarText = "切换失败，详见日志";
            OnPropertyChanged(nameof(AcceptRoutes));
            return;
        }

        AcceptRoutes = enabled;
        StatusBarText = enabled ? "已开启接受其他节点路由" : "已关闭接受其他节点路由";
        await RefreshTailscaleAsync();
    }

    #endregion

    #region IP 转发

    private async Task ToggleSystemForwardingAsync(bool enabled)
    {
        if (!EnsureElevated("切换系统 IP 转发"))
        {
            OnPropertyChanged(nameof(SystemForwarding));
            return;
        }

        var before = ForwardingState;
        try
        {
            ForwardingManager.SetEnabled(enabled);
            Log("[注册表] IPEnableRouter → " + (enabled ? 1 : 0)
                + (before == SystemForwardingState.NotConfigured ? "（该项原本不存在，已新建）" : ""));
            RefreshForwarding();
            StatusBarText = enabled ? "系统 IP 转发已写入开启" : "系统 IP 转发已写入关闭";
            Log("提示：系统级开关通常需要重启 Remote Access 服务或重启系统后生效，点“立即生效”可尝试免重启。");

            await RefreshInterfacesAsync();
        }
        catch (Exception ex)
        {
            Log("[错误] 写入注册表失败：" + ex.Message);
            StatusBarText = "写入注册表失败：" + ex.Message;
            MessageBox.Show("写入注册表失败（需要管理员权限）：\n\n" + ex.Message, "操作失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
            RefreshForwarding();
            OnPropertyChanged(nameof(SystemForwarding));
        }
    }

    private async Task ApplyForwardingNowAsync()
    {
        if (!EnsureElevated("立即生效（重启 Remote Access 服务）")) return;

        var confirm = MessageBox.Show(
            "将重启 Windows 服务“Remote Access Connection Manager”(RemoteAccess)，让 IPEnableRouter 立即生效。\n"
            + "若本机正在使用 VPN / 远程访问功能，该操作可能短暂中断连接。是否继续？",
            "立即生效", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        Log("[执行] 重启 RemoteAccess 服务以应用 IP 转发设置…");
        var result = await NetShell.ApplyForwardingNowAsync();
        LogResult(result);
        StatusBarText = result.Ok ? "已尝试应用，正在核对网卡转发状态" : "应用失败，详见日志";
        await RefreshInterfacesAsync();
    }

    private async Task SetInterfaceForwardingAsync(InterfaceRow row)
    {
        if (row == null || IsBusy) return;
        if (!EnsureElevated("切换网卡“" + row.Alias + "”的转发"))
        {
            row.Resync();
            return;
        }

        var target = !row.IsForwarding;
        Log("[执行] Set-NetIPInterface -InterfaceIndex " + row.IfIndex + " -Forwarding " + (target ? "Enabled" : "Disabled"));
        var result = await NetShell.SetInterfaceForwardingAsync(row.IfIndex, target);
        LogResult(result);

        if (result.Ok)
        {
            row.IsForwarding = target;
            StatusBarText = row.Alias + "：" + row.ForwardingText;
        }
        else
        {
            StatusBarText = "设置网卡转发失败，详见日志";
            await RefreshInterfacesAsync();
        }
    }

    private async Task SetAllInterfacesAsync(bool enabled)
    {
        if (!EnsureElevated("批量设置网卡转发")) return;

        var targets = Interfaces.Where(i => i.IsConnected).Select(i => i.IfIndex).ToList();
        if (targets.Count == 0)
        {
            StatusBarText = "没有已连接的网卡";
            return;
        }

        Log("[执行] 批量" + (enabled ? "开启" : "关闭") + " " + targets.Count + " 个已连接网卡的接口转发");
        var result = await NetShell.SetInterfaceForwardingBulkAsync(targets, enabled);
        LogResult(result);
        StatusBarText = result.Ok
            ? "已" + (enabled ? "开启" : "关闭") + " " + targets.Count + " 个网卡的转发"
            : "批量设置部分失败，详见日志";
        await RefreshInterfacesAsync();
    }

    #endregion

    #region 一键配置 / 诊断

    private async Task OneKeyConfigureAsync()
    {
        if (!EnsureElevated("一键配置为子网路由器")) return;
        if (TailscaleMissing)
        {
            var answer = MessageBox.Show("未找到 tailscale.exe，是否打开下载页面？", "未安装 Tailscale",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.Yes) OpenUrl(DownloadUrl);
            return;
        }

        var confirm = MessageBox.Show(
            "将依次执行：\n"
            + "1) 打开系统 IP 转发（注册表 IPEnableRouter=1，不存在则新建）\n"
            + "2) 尝试重启 RemoteAccess 服务使其立即生效\n"
            + "3) 开启所有已连接网卡的接口转发\n"
            + "4) 探测本机直连网段并加入广播列表\n"
            + "5) 提交广播（仍需在 Tailscale 后台批准）\n\n"
            + "是否继续？",
            "一键配置为子网路由器", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        IsBusy = true;
        StatusBarText = "一键配置中…";
        try
        {
            Log("========== 一键配置开始 ==========");

            var before = ForwardingState;
            ForwardingManager.SetEnabled(true);
            Log("[1/5] IPEnableRouter → 1"
                + (before == SystemForwardingState.NotConfigured ? "（原本不存在，已新建）" : ""));
            RefreshForwarding();

            Log("[2/5] 重启 RemoteAccess 服务…");
            var apply = await NetShell.ApplyForwardingNowAsync();
            LogResult(apply);

            Log("[3/5] 开启所有已连接网卡的接口转发…");
            var connected = Interfaces.Where(i => i.IsConnected).Select(i => i.IfIndex).ToList();
            var bulk = await NetShell.SetInterfaceForwardingBulkAsync(connected, true);
            LogResult(bulk);

            Log("[4/5] 探测直连网段…");
            DetectSubnets();
            // 一键配置是用户显式的一次性操作：这里代用户把探测结果全部勾选后再加入
            var autoAdded = 0;
            if (HasDetectedSubnets)
            {
                SelectAllDetected();
                autoAdded = AddDetectedSubnets(true);
            }
            Log("[4/5] 探测结果已全部加入广播列表（" + autoAdded + " 个新的）。");

            Log("[5/5] 提交广播…");
            var list = Routes.Select(r => r.Cidr).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var result = await TailscaleCli.SetAdvertiseRoutesAsync(list);
            LogResult(result);

            await RefreshTailscaleAsync();
            await RefreshInterfacesAsync();

            Log("========== 一键配置结束 ==========");
            StatusBarText = result.Ok
                ? "一键配置完成，请到后台批准新广播的网段"
                : "一键配置完成（广播提交失败，详见日志）";
        }
        catch (Exception ex)
        {
            Log("[一键配置异常] " + ex.Message);
            StatusBarText = "一键配置失败：" + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task DiagnoseAsync()
    {
        var target = (DiagTarget ?? "").Trim();
        if (target.Length == 0)
        {
            StatusBarText = "请输入要诊断的目标 IP，例如 192.168.1.10";
            return;
        }

        Log("---------- 路径诊断：" + target + " ----------");

        var diagnosis = await NetShell.DiagnoseRouteAsync(target);
        var text = diagnosis.Value ?? string.Empty;
        var error = diagnosis.Error;
        if (!string.IsNullOrWhiteSpace(error))
        {
            Log("[路由] 查询失败：" + error);
        }
        else
        {
            foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                Log("[路由] " + line.Trim());

            Log(text.IndexOf("Tailscale", StringComparison.OrdinalIgnoreCase) >= 0
                ? "[判定] 该目标走 Tailscale 虚拟网卡 —— 说明子网路由已在本机生效。"
                : "[判定] 该目标未走 Tailscale 网卡 —— 可能尚未接受路由、路由未批准，或目标不在广播网段内。");
        }

        try
        {
            using (var ping = new Ping())
            {
                var reply = await ping.SendPingAsync(target, 1500);
                Log("[Ping] " + target + " → " + reply.Status + "，往返 " + reply.RoundtripTime + " ms");
            }
        }
        catch (Exception ex)
        {
            Log("[Ping] 失败：" + ex.Message);
        }

        StatusBarText = "诊断完成，详见日志";
    }

    #endregion

    #region 工具

    private bool EnsureElevated(string action)
    {
        if (IsElevated) return true;

        Log("[权限] “" + action + "”需要管理员权限");
        StatusBarText = "需要管理员权限";
        var answer = MessageBox.Show(
            "“" + action + "”需要管理员权限。\n\n是否以管理员身份重启本程序？",
            "需要管理员权限", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Yes) RestartElevated();
        return false;
    }

    public void RestartElevated()
    {
        var exe = CurrentExePath();
        if (string.IsNullOrEmpty(exe)) return;

        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
            };
            Process.Start(psi);
            if (Application.Current != null) Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Log("[权限] 提权启动被取消或失败：" + ex.Message);
        }
    }

    private static string CurrentExePath()
    {
        try
        {
            var asm = System.Reflection.Assembly.GetEntryAssembly();
            if (asm != null && !string.IsNullOrEmpty(asm.Location)) return asm.Location;
            return Process.GetCurrentProcess().MainModule.FileName;
        }
        catch
        {
            return null;
        }
    }

    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            Log("[打开] " + url);
        }
        catch (Exception ex)
        {
            Log("[打开失败] " + url + " → " + ex.Message);
        }
    }

    private void LogResult(ProcResult result)
    {
        foreach (var line in result.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Take(20))
            Log("  " + line.TrimEnd());
        foreach (var line in result.StdErr.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Take(20))
            Log("  ! " + line.TrimEnd());
        Log("  退出码：" + result.ExitCode + "（" + (result.Ok ? "成功" : "失败") + "）");
    }

    private void ClearLog()
    {
        _logLines.Clear();
        LogText = string.Empty;
    }

    private void Log(string message)
    {
        // 自动刷新（quiet）时只保留异常与失败信息，避免日志被每 10 秒的常规输出冲掉
        if (_suppressLog
            && message.IndexOf("异常", StringComparison.Ordinal) < 0
            && message.IndexOf("失败", StringComparison.Ordinal) < 0
            && message.IndexOf("[安装]", StringComparison.Ordinal) < 0)
        {
            return;
        }

        _logLines.Add("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message);
        if (_logLines.Count > 400) _logLines.RemoveRange(0, _logLines.Count - 400);
        LogText = string.Join(Environment.NewLine, _logLines.ToArray());
    }

    #endregion
}

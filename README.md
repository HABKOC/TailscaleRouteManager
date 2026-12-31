# Tailscale 子网路由管理器

Windows 桌面工具（**WPF / .NET Framework 4.8**，v1.4.7），用于**创建和管理本机 Tailscale 子网路由广播**，并**控制 Windows IP 转发的开关与状态**。
界面与日志全部中文，支持**界面主题（浅色 / 深色 / 跟随系统整套配色）**、**强调色切换**、**Tailscale 未运行 / 未登录时一键「启动」或「登录」**、**与其他设备子网路由冲突提示**、**每 10 秒自动刷新状态**、**未安装 Tailscale 时弹窗引导下载**，右下角带「关于」。

- 解决方案：`TailscaleRouteManager.sln`（可直接用 Visual Studio 2026 打开，目标框架 `net48`）
- 可直接运行的成品：`publish\TailscaleRouteManager.exe`（另带一个 `TailscaleRouteManager.exe.config`，同目录一起拷走即可）
- 程序图标：`app.ico`
- 界面预览：`preview.png`（浅色主色调）、`preview-dark.png`（深色主色调）、`preview-system.png`（跟随系统 + 主题面板）、`preview-theme.png`（运行期切深色 + 橙色强调色）、`preview-stopped.png`（已停止 → 启动按钮）、`preview-login.png`（需登录 → 登录按钮 + 打开登录页）、`preview-reallogin.png`（真实“需要登录”状态）、`preview-missing.png` / `preview-missing-dark.png`（未安装提示弹窗，含当前查找结果与「手动指定 tailscale.exe…」）、`preview-about.png`（关于弹窗）、`preview-detect.png` / `preview-detect-dark.png`（探测候选，默认未勾选）、`preview-remove.png` / `preview-remove-dark.png`（移除待批准路由后的待移除提示）、`preview-conflict.png` / `preview-conflict-dark.png`（与其他设备子网路由冲突提示，样本数据）

> 运行前提：系统已装 .NET Framework 4.8（Windows 10 1903+/Windows 11 自带 4.8，无需另装）。

---

## 一、功能清单

### 1. 子网路由（广播 / 批准）
| 操作 | 说明 |
| --- | --- |
| 添加网段 | 输入 CIDR（如 `192.168.3.0/24`），自动把 `192.168.3.5/24` 归一到 `192.168.3.0/24`，并做重复与格式校验 |
| 探测直连网段 | 读取本机所有网卡地址，自动算出直连网段（排除环回、169.254、100.64/10、/31、/32） |
| 应用广播 | `tailscale set --advertise-routes=a,b,c` 提交；列表为空时等于停止广播 |
| 停止广播 | `tailscale set --advertise-routes=` 清空 |
| 移除网段 | 从列表删掉；若它已在 Tailscale 里广播，会先记成“待移除”并在列表下方提示，点「应用广播」才真正停止广播（自动刷新不会把它拉回来） |
| 状态区分 | **已批准**（后台已放行，真正生效）/ **待批准**（已广播未审批）/ **未广播**（本地新增未提交） |
| 接受其他节点路由 | `tailscale set --accept-routes=true/false`，做“客户端”访问别人广播的网段时用 |
| 后台审批页 | 一键打开 `login.tailscale.com/admin/machines` |
| 冲突提示 | 与 tailnet 其他节点已批准的子网路由做重叠判断，卡片红字汇总 + 每条路由标注对手 |

### 2. IP 转发开关与状态
系统级开关读的是注册表 `HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\IPEnableRouter`，程序把它分成**三种状态**：

| 状态 | 判定条件 | 界面表现 |
| --- | --- | --- |
| **已开启** | 值存在且非 0 | 绿色圆点，“已开启 · IPEnableRouter” |
| **已关闭** | 值存在且等于 0 | 红色圆点，“已关闭 · IPEnableRouter” |
| **未设置** | **键不存在 / 值不存在 / 值类型异常无法转换** | 琥珀色圆点，“未设置”并提示“注册表中没有 IPEnableRouter 项，Windows 默认不转发”，此时拨开关会**自动新建 DWORD 值** |

- 开关写入用 `RegistryValueKind.DWord`，键缺失时 `CreateSubKey` 兜底，日志会写明“该项原本不存在，已新建”。
- 系统级转发通常需重启才完全生效；程序提供「立即生效」按钮，重启 `RemoteAccess` 服务免重启生效。
- 接口级：`Set-NetIPInterface -InterfaceIndex N -Forwarding Enabled/Disabled`，**立即生效**；作为子网路由器时入口与出口网卡都要开。
- 网卡列表实时显示每块网卡的转发状态，可单块切换，也可“全部开启 / 全部关闭”（只作用于已连接网卡），已自动隐藏环回与仅 169.254 地址的无效接口。

### 3. 界面主题（浅色 / 深色 / 跟随系统 + 强调色）
顶部「界面主题」按钮打开面板，分两块：

**主色调**（整窗配色：窗口底色、卡片、行、文字三级、输入框/次要按钮表面、开关轨道、日志底色、状态徽标、权限提示条、弹窗表面、滚动条滑块）
| 选项 | 行为 |
| --- | --- |
| 跟随系统 | 读 `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme`：`1` → 浅色，`0` → 深色。默认就是这个 |
| 浅色 | 固定浅色（底色 `#F4F6F9`、卡片白、文字深灰） |
| 深色 | 固定深色（底色 `#0E1524`、卡片 `#162032`、文字浅灰、状态色改为亮色系，避免刺眼） |

**强调色**：第一项「跟随系统」读 `HKCU\Software\Microsoft\Windows\DWM\AccentColor`（回退 `ColorizationColor` / `Explorer\Accent\AccentColorMenu`，灰度视为无效则默认蓝 `#2563EB`），另有 11 个预设色（蓝、靛蓝、紫、粉、红、橙、琥珀、绿、青绿、青、石板灰）。深色主题下强调色文字会自动提亮，浅色下自动加深，保证对比度。

- **点选立刻生效，不用重启**：所有配色画刷在 XAML 里一律 `DynamicResource` 引用，运行期替换资源即整套换肤（`MainWindow.xaml` 里再无写死的浅色值）。
- 保存到 `%APPDATA%\TailscaleRouteManager\settings.ini`：
  ```
  mode=system            # system | light | dark
  accent=system          # system | #RRGGBB
  ```
  旧版本只有 `accent=` 一行的配置可继续读，`mode` 缺项按“跟随系统”处理。
- 选择“跟随系统”时读的是**当时**的系统设置；之后在 Windows 里改了应用主题/强调色，需重新点一次对应“跟随系统”（或重启程序）才会跟上。
- 点击面板外任意位置或按 `Esc` 关闭面板。

### 4. 未安装 Tailscale 的引导
- 启动时自动查找 `tailscale.exe`，按 **手动指定 → 注册表与服务安装信息 → 默认安装目录 → PATH** 的顺序依次尝试（见第 4.1 节）。全部落空才弹出「未检测到 Tailscale」提示：说明缺什么、哪些功能依赖它，给出**当前查找结果**（试过的路径与来源），并附官方下载页 `https://pkgs.tailscale.com/stable/`。
- 弹窗按钮：**手动指定 tailscale.exe…**（选文件后记住路径并立即重检）、**清除手动路径**（有手动路径时才出现）、**打开下载页**（默认浏览器打开）、**重新检测**（即时重扫，装好后无需重启程序）、**稍后再说**。
- 只在首次检测到“未安装”时弹一次，之后不会随自动刷新反复弹；状态卡片显示「未安装」红色圆点 + 「下载安装包」链接。
- 未安装时仍可使用与 Tailscale 无关的功能：系统 IP 转发开关、各网卡接口转发、主题色、关于。

### 4.1 装在自定义目录也能识别
Tailscale 没装在 `C:\Program Files\Tailscale`、也没有加进 PATH 时，程序按下面的顺序找：

| 顺序 | 来源 | 说明 |
| --- | --- | --- |
| 1 | **手动指定** | 在「未检测到 Tailscale」弹窗里点「手动指定 tailscale.exe…」选文件；路径存在 `%APPDATA%\TailscaleRouteManager\tailscale-path.txt`，下次启动直接用 |
| 2 | **注册表与服务安装信息** | 服务 `HKLM\SYSTEM\CurrentControlSet\Services\Tailscale` 的 `ImagePath`（最可靠）；`App Paths\tailscale.exe`（HKLM / HKCU）；卸载项 `InstallLocation` / `DisplayIcon`（HKLM、WOW6432Node、HKCU） |
| 3 | **默认安装目录** | `%ProgramFiles%\Tailscale`、`%ProgramFiles(x86)%\Tailscale`、`C:\Program Files\Tailscale` |
| 4 | **PATH** | 逐项拼 `tailscale.exe` |

- 注册表里的值会先做形态归一：去引号、剥 `DisplayIcon` 的 `,0` 图标索引、剥 `" --state=..."` 之类的启动参数、展开 `%ProgramFiles%` 之类环境变量；给的是目录就拼 `tailscale.exe`，给的是 `tailscaled.exe` 就取同目录的 `tailscale.exe`。
- 托盘图标进程 `tailscale-ipn.exe` 与状态目录 `C:\ProgramData\Tailscale` 都跟着这个 exe 推导，自定义路径下同样有效；服务名固定是 `Tailscale`，与安装位置无关。
- 找到的路径与来源会写进运行日志（`Tailscale CLI：...（来源）`）和「关于」弹窗，便于确认到底用的是哪一个 exe。
- 手动路径只在文件确实存在时生效；文件被卸载/移动后自动退回自动查找，不会卡在失效路径上。

### 5. 未运行 / 未登录：一键「启动」或「登录」
Tailscale 装好了但没跑起来或没登录时，顶部会按状态出现一个动作按钮（正常情况下不显示）：

| BackendState | 卡片状态 | 顶部按钮 | 点下去做什么 |
| --- | --- | --- | --- |
| `Stopped` | 已停止（红点）· 卡片带「重启服务 / 显示托盘图标」 | **启动 Tailscale** | 先 `Get-Service Tailscale` 查服务，没在跑就 `Start-Service Tailscale` 并轮询到 Running；拉起托盘进程 `tailscale-ipn.exe`；再执行 `tailscale up` 连接 |
| `NoState` / 空 | 服务未就绪（红点） | **启动 Tailscale** | 同上（覆盖 tailscaled 刚启动、状态未就绪的情况） |
| 状态读取失败 | 不可用（红点） | **启动 Tailscale** | 同上，用来兜底“服务停了导致 CLI 读不到状态” |
| `NeedsLogin` | 需要登录（红点） | **登录 Tailscale** | 执行 `tailscale login`，浏览器自动打开登录页；输出里的 `https://login.tailscale.com/a/...` 会写进日志，并在卡片上给出「打开登录页」链接 |
| `Running` / `Starting` / `NeedsMachineAuth` | 正常/进行中 | 不显示 | — |
| 未安装 | 未安装（红点） | 不显示 | 走「未安装」弹窗 + 下载页 |

- 动作执行完会自动刷新一次；每 10 秒的自动刷新也会把状态变化（例如浏览器里点完登录）反映到界面和按钮上。
- 按钮执行期间文案变成「正在启动… / 正在登录…」并置灰，避免看起来像没反应；结果以红字提示直接显示在状态卡片里，不再只写日志。
- **右下角托盘图标**：图标由 `tailscale-ipn.exe` 提供，和 `tailscaled` 服务是两件事，服务起来并不等于图标出现。缺图标时点卡片上的「显示托盘图标」即可拉起；本程序在「启动 / 重启服务 / 一键配置」后会自动补拉。
- **后端卡住**（服务 Running、但状态一直 NoState 或读不到）：程序判定后端未就绪，自动重启一次 `Tailscale` 服务，并轮询最多 30 秒等回到 Running，仍不行再补一次 `tailscale up`；过程写在日志与卡片提示里。也可以手工点卡片上的「重启服务」。
- 命令输出、退出码、`access denied` 之类权限提示都写进运行日志；超时（命令还在等浏览器授权）会提示“稍后自动刷新”。
- 服务管理、`tailscale up` / `login` 一般需要管理员：普通权限下会提示先点「以管理员身份重启」。
- 对应命令：`Start-Service Tailscale`、`tailscale up`、`tailscale login`。

### 6. 状态自动刷新
- 每 **10 秒**自动刷新一次：Tailscale 状态、广播/批准路由、注册表 IP 转发状态、网卡转发状态（右上「上次刷新」与底部状态栏时间会更新）。
- 正在执行命令、或主题面板 / 安装提示 / 关于弹窗打开时自动跳过，避免打断操作。
- 自动刷新只把「异常 / 失败」写进日志，常规输出不刷屏。

### 7. 关于
- 主界面右下角「关于」打开关于弹窗：版本号、运行环境（.NET Framework 版本 + CLR）、Tailscale CLI 路径与版本、界面主题、配置文件路径、功能说明、版权（本软件版权归 HABKOC 所有），并提供管理后台 / 官方文档 / 下载页入口。

### 8. 探测直连网段：勾选后添加，单项可移除
- 点「探测直连网段」不会往广播列表里塞任何东西，只是把本机各网卡直连网段列为**候选**（默认**全部不勾选**，带来源网卡说明）；只有你勾选并点「添加选中项」的网段，才会以“未广播（待批准）”的身份进入左侧列表。
- 候选区操作：单条打勾/取消勾选（右侧实时显示“已选 N / M”，一项都没勾时显示“尚未勾选”且「添加选中项」为置灰不可点）→「添加选中项」加入广播列表；「全选」快速勾满；单条「移除」把这条从候选里丢掉（不影响广播列表）；「清空」丢弃全部候选。
- 已在广播列表里的网段不会重复出现；同一网段出现在多块网卡上只列一次。
- 「一键配置为子网路由器」是一次性显式操作：探测后由程序代你把候选**全部勾选**再一起加入并广播，与上面的手动流程结果是同一套代码路径。

### 9. 与 tailnet 中其他设备的子网路由冲突提示
- 每次刷新会读取 `tailscale status --json` 中每个节点的 `PrimaryRoutes`（该节点**已批准**的子网路由），与本机**将要广播**的每条网段做重叠判断。
- 「子网路由」状态卡片出现红字汇总：`检测到 N 条路由与其他设备冲突：同一网段只能由一个节点提供，请先停用一端的广播`。
- 列表里每条冲突路由下方直接标出对手：`与本机待广播网段重叠：PC-OFFICE 192.168.1.0/24`。
- 判定规则是**网段重叠**而非仅字符串相同：同网段、父子网段（如 `192.168.1.0/24` 与 `192.168.0.0/16`）、`0.0.0.0/0` 与任何 IPv4 网段都会判为冲突；不同地址族、互不包含的网段不报。
- 冲突只提示、不阻止广播（是否继续由你决定）；改完路由（添加/移除/探测加入）会立即重算，不必等 10 秒刷新。
- 口径限制：`status --json` 只暴露其他节点**已被后台批准**的路由，对方“已广播但未批准”的网段看不到，因此这类潜在冲突不会被提示。

### 10. 一键配置为子网路由器
依次执行：打开系统 IP 转发 → 重启 RemoteAccess 使其生效 → 开启所有已连接网卡的接口转发 → 探测直连网段 → 提交广播。
（最后仍需要到 Tailscale 后台批准新网段。）

### 11. 诊断与日志
- **路径诊断**：`Find-NetRoute` 查访问目标 IP 时实际走的网卡/下一跳，并判断是否走 Tailscale 虚拟网卡；同时 Ping 一次。
- **运行日志**：所有执行的命令、退出码、Tailscale 输出、健康检查告警都记录在窗口底部，可清空。

---

## 二、运行要求

- Windows 10 / 11（64 位），已装 .NET Framework 4.8
- 已安装 Tailscale 客户端（`C:\Program Files\Tailscale\tailscale.exe`，支持 `tailscale set` 的版本，1.62+）
- **管理员权限**：读取状态不需要；写注册表、改网卡转发、应用广播都需要。程序默认以普通权限启动，顶部会提示并提供「以管理员身份重启」。

---

## 三、典型使用流程

1. 在要当“子网路由器”的机器上运行程序，点右上角「刷新状态」确认 Tailscale 为**运行中**。
2. 点「一键配置为子网路由器」→ 确认。程序会开转发并广播本机直连网段。
3. 到 `login.tailscale.com/admin/machines` 找到该节点 → 批准子网路由。
4. 回到程序点「刷新状态」，对应网段应变为**已批准**。
5. 远端电脑开启 `--accept-routes`（本程序左下开关），即可访问这些网段里的设备。
6. 若不通：用「路径诊断」看目标是否走 Tailscale 网卡，逐项排查“是否批准 / 是否接受路由 / 转发是否开启”。

### 与命令行的对照
```powershell
# 广播
tailscale set --advertise-routes=192.168.1.0/24,192.168.10.0/24
# 停止广播
tailscale set --advertise-routes=
# 接受其他节点路由
tailscale set --accept-routes=true
# 系统转发（值不存在时这条命令会自动新建）
reg add HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters /v IPEnableRouter /t REG_DWORD /d 1 /f
Restart-Service RemoteAccess -Force
# 接口转发
Set-NetIPInterface -InterfaceIndex 4 -AddressFamily IPv4 -Forwarding Enabled
```

---

## 四、构建与发布

```powershell
# 调试编译
dotnet build TailscaleRouteManager.sln -c Debug

# 发布（net48 为框架依赖，没有单文件形态；产物是 exe + exe.config）
dotnet publish TailscaleRouteManager.csproj -c Release -o publish
```

Visual Studio 2026 直接打开 `TailscaleRouteManager.sln` 即可，目标框架 `net48`（WPF）。
本机已安装 .NET Framework 4.8 参考程序集（`C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8`），无需额外 NuGet 包。

### 诊断参数
```powershell
# 无界面自检（权限、界面主题与持久化、Tailscale 定位与解析、IPEnableRouter 三态、网卡、CIDR 校验、探测候选、待移除标记、自定义安装目录识别）
TailscaleRouteManager.exe --selftest test.log

# 把主界面渲染成 PNG
#   --demo    填入样本路由
#   --mode system|light|dark   指定主色调（启动前应用，不写配置）
#   --theme system|#RRGGBB     指定强调色（启动前应用，不写配置）
#   --popup   展开主题面板；--missing  打开“未检测到 Tailscale”弹窗（并把界面置为未安装态）
#   --about   打开关于弹窗；--wait 毫秒  渲染前等待，可用于验证 10 秒自动刷新确实在跑
#   --as-state stopped|needslogin  模拟“已停止 / 需要登录”，核对顶部动作按钮（不接触真实 Tailscale）
#   --action start|login|restart|tray [--action-log 路径]   不开窗口，直接跑界面按钮的同一套逻辑并写日志（诊断用）
#   --detect   渲染截图前跑一次“探测直连网段”，核对候选网段的勾选/移除样式
#   --demo-remove  渲染截图前模拟“移除一条待批准路由”，核对列表消失与待移除提示
#   --apply-mode light|dark|system   界面加载完成后再切主色调，验证整套配色即时生效（不写配置）
#   --apply-theme system|#RRGGBB     界面加载完成后再切强调色，验证即时生效（不写配置）
TailscaleRouteManager.exe --screenshot preview.png --demo --mode light
TailscaleRouteManager.exe --screenshot preview-dark.png --demo --mode dark
TailscaleRouteManager.exe --screenshot preview-system.png --demo --mode system --popup
TailscaleRouteManager.exe --screenshot preview-theme.png --demo --popup --mode light --apply-mode dark --apply-theme #EA580C
TailscaleRouteManager.exe --screenshot preview-detect.png --demo --mode light --detect
TailscaleRouteManager.exe --screenshot preview-detect-dark.png --demo --mode dark --detect
TailscaleRouteManager.exe --screenshot preview-stopped.png --demo --mode light --as-state stopped
TailscaleRouteManager.exe --screenshot preview-login.png --demo --mode dark --as-state needslogin
TailscaleRouteManager.exe --screenshot preview-missing.png --demo --missing
TailscaleRouteManager.exe --screenshot preview-about.png --demo --mode dark --about
TailscaleRouteManager.exe --screenshot preview-remove.png --demo --mode light --demo-remove
TailscaleRouteManager.exe --screenshot preview-remove-dark.png --demo --mode dark --demo-remove
```

`--mode` / `--theme` / `--apply-mode` / `--apply-theme` / `--as-state` 都只影响本次渲染 / 本次运行，不写入配置。

---

## 五、代码结构

```
TailscaleRouteManager/
├─ TailscaleRouteManager.sln
├─ TailscaleRouteManager.csproj      # net48 / WPF / 图标 / manifest
├─ app.manifest                      # asInvoker + PerMonitorV2 DPI
├─ app.ico
├─ App.xaml(.cs)                     # 启动 + 提前应用主题（--mode/--theme）+ --selftest / --screenshot 模式
├─ MainWindow.xaml(.cs)              # 界面 + 界面主题浮层（主色调/强调色）+ 安装提示/关于弹窗 + 截图渲染
├─ Themes/Theme.xaml                 # 浅/深两套配色画刷 + 卡片/按钮/开关/输入框/滚动条样式（全部 DynamicResource）
├─ ViewModels/MainViewModel.cs       # 全部业务逻辑、命令、10 秒自动刷新、主题/弹窗状态
├─ Models/Models.cs                  # RouteItem / InterfaceRow / ThemeSwatch
└─ Core/
   ├─ TailscaleCli.cs                # tailscale status/prefs/set/up/login 封装（含 Peer 子网路由解析，LoadResult 返回错误）
   ├─ NetShell.cs                    # 网卡枚举、接口转发、服务状态/启动、RemoteAccess、Find-NetRoute
   ├─ ForwardingManager.cs           # IPEnableRouter 读写（含“值不存在”三态）+ 管理员判断
   ├─ ThemeManager.cs                # 深浅主色调调色板、系统应用主题/强调色读取、配置持久化、画刷换色
   ├─ RuntimeInfo.cs                 # .NET Framework 真实版本（读注册表 Release）
   ├─ RouteMath.cs                   # CIDR 校验、网段归一、Overlaps 网段重叠判定
   ├─ Json.cs                        # 极简 JSON 解析（不依赖 System.Text.Json）
   ├─ Proc.cs / Ps.cs                # 隐藏窗口执行命令（PowerShell 用 EncodedCommand）
   ├─ LoadResult.cs / RelayCommand.cs / ObservableObject.cs / Converters.cs
   └─ SelfTest.cs                    # 无界面自检
```

### net48 移植要点（后续维护请注意）
- 不能用：`ArgumentList`、`WaitForExitAsync`、`Process.Kill(bool)`、`Environment.ProcessPath`、`Math.Clamp`、范围索引 `[..n]`、`Contains(string, StringComparison)`、`System.Text.Json`、`record`/`init`、`ImplicitUsings`。
- `async` 方法不能带 `out` 参数，因此 Tailscale 状态、prefs、路由诊断统一返回 `LoadResult<T>`（含 `Value` 与 `Error`）。
- 进程执行用 `Arguments` 字符串 + 手工 `Quote()`，超时用 `Task.WhenAny` + `Process.Kill()` 实现。
- 配置与截图渲染都不依赖 WinForms，避免额外引用。
- **主题相关引用必须 `DynamicResource`**：`ThemeManager.SetBrush` 在画刷已冻结时会“替换资源字典条目”，若 XAML 用 `StaticResource` 引用，运行期换肤不会生效（v1.2.1 踩过这个坑）。新增控件请用 `{DynamicResource XxxBrush}` 并从 `ThemeManager.Apply` 的浅/深两份调色板里补齐同名键。








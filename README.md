# 360WiFi3Shell

360随身WiFi 3（MediaTek MT7603U，USB `0E8D:760C`）的轻量控制壳源码。

## 结构

- `Program.cs`：x86 主程序（WinForms），MediaTek AP API、内置 DHCP、设备列表、主人确认、WinDivert 统计。
- `IcsHelper64.cs`：x64 ICS 助手源码。32 位主程序直接调 `HNetCfg` 只能写 IP，初始化不了 ICS 的 NAT/共享，所以由它负责启用/停用 Windows ICS、设置热点网卡静态 IP 并确认 `ipnat` 服务；`deps/IcsHelper64.exe` 是这个源码的预编译版本。
- `app.manifest` / `app.config`：管理员权限、PerMonitorV2 DPI。
- `360WiFi3Shell.ico`：程序图标（豆包生成的 Wi-Fi 图标）。
- `AssemblyInfo.cs`：版本信息。

## 构建

### 环境

- Windows 10/11 x64
- .NET Framework 4.x（系统自带 `csc.exe`）
- 不需要 Visual Studio、NuGet 或额外 SDK

### 一键构建

在仓库根目录运行：

```bat
build.cmd
```

生成（都在仓库根目录）：

- `360WiFi3Shell.exe`：x86 主程序
- `IcsHelper64.exe`：x64 ICS 助手
- `360WiFi3Shell.exe.config`：由 `app.config` 复制

`build.cmd` 的步骤：

1. 用 `%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe` 编译 `Program.cs` + `AssemblyInfo.cs`，生成 x86 WinForms 程序，嵌入 `app.manifest` 和 `360WiFi3Shell.ico`。
2. 用 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe` 编译 `IcsHelper64.cs`，生成 x64 控制台助手。
3. 复制 `app.config` 为 `360WiFi3Shell.exe.config`。

### 手动构建（与 build.cmd 等价）

```bat
%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe -nologo -target:winexe -platform:x86 -optimize+ -r:System.ServiceProcess.dll -win32icon:360WiFi3Shell.ico -out:360WiFi3Shell.exe -win32manifest:app.manifest Program.cs AssemblyInfo.cs
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe -nologo -target:exe -platform:x64 -optimize+ -r:System.ServiceProcess.dll -out:IcsHelper64.exe IcsHelper64.cs
copy /Y app.config 360WiFi3Shell.exe.config
```

### 组装运行目录

1. 新建一个空目录作为运行目录（不要在源码目录里直接运行）。
2. 复制构建生成的 `360WiFi3Shell.exe`。
3. 把 `deps\` 根目录下的运行文件复制到该目录（`deps\driver\` 是驱动，不需要复制进运行目录）。其中 `deps\IcsHelper64.exe` 是 `IcsHelper64.cs` 的预编译助手，正常直接使用；如果修改过 `IcsHelper64.cs`，用 `build.cmd` 新生成的 `IcsHelper64.exe` 覆盖它。
4. `settings.ini` 不需要复制，首次运行会自动生成。

### 安装驱动

1. 以管理员身份运行 `deps\driver\7603U_1.5.39.193.exe`（实机验证：`mtkwlux 10.0.2.79`）。
2. 备用：`deps\driver\mtk_drv_win7_x64_10_0_2_52.zip`（旧版，未在本机实测）。
3. 设备管理器出现 `802.11n USB Wireless LAN Card` 表示驱动就绪。

### 运行

以管理员身份运行 `360WiFi3Shell.exe`（`app.manifest` 会自动请求 UAC）。

## 运行时文件

依赖放在 `deps/`，说明和哈希见 `deps/README.md`、`deps/SHA256SUMS.txt`；驱动在 `deps/driver/`。
`deps/IcsHelper64.exe` 是本项目 `IcsHelper64.cs` 的预编译 x64 ICS 助手（不是 MediaTek/360 文件），主程序通过 `IcsHelper64.exe enable|disable <上行网卡> <热点网卡>` 调用它。

`RaAPAPI.dll` 等 MediaTek 文件与驱动版权归 MediaTek/COMFAST；WinDivert 遵循 LGPL。这些第三方文件不在本仓库代码许可证（PolyForm Noncommercial 1.0.0）的覆盖范围内，仅按各自原许可使用。

## 实现要点

- `MTK_AP_Run` 返回 `-29` 是 MediaTek 自带 ICS 步骤失败；壳忽略它，AP 仍正常。
- 启动提速：`MTK_AP_SetAPSetting` 会在 AP 网卡上发起一次 Native WiFi 连接，随后 `MTK_AP_Run` 里的 `SetVistaWindowsProfile` 删除/重建 WLAN 配置文件时会被 Windows WLAN AutoConfig 卡住约 9 秒。壳在 `SetAPSetting` 后对 360 网卡单独调用 `WlanDisconnect`（按 `802.11n USB Wireless LAN Card` 匹配，不碰其他网卡），再执行 `Run`，约 0.6–0.8 秒返回，AP 正常启动。本机实测：首次开启约 2 秒，关闭约 0.7 秒，再次开启约 1.1 秒。
- WinDivert 服务路径：`WinDivert.dll` 会把驱动的绝对路径注册到系统服务 `WinDivert`，搬动便携目录后会指向旧路径。程序启动网速统计前会检查该路径，不一致时删除旧服务并让 WinDivert 按当前目录重新安装；若安全软件拦截驱动加载（如火绒“漏洞驱动拦截”），需把当前目录的 `WinDivert64.sys` 加到“系统防护 → 漏洞驱动拦截 → 例外驱动”。
- 无密码：密码留空时 `enumAuthenMode = 0` 且 PSK 为空，走驱动的开放网络分支；非空为 WPA2-PSK（`9`）。
- 共享使用 Windows ICS：由 64 位 `IcsHelper64.exe` 配置共享、静态 IP 并确认 `ipnat` 运行；不再等待 ICS DNS 代理就绪（DNS 由内置 DHCP 直接下发上游/公共 DNS）。共享已是启用状态时跳过停用重配。
- AP 启动后先启动内置 DHCP，ICS 配置在后台线程完成后才把状态切为“已开启”（期间界面保持“启动中...”）；关闭时停止 AP、DHCP 和 WFP 阻断后显示“已关闭”，程序运行期间保留 ICS 配置供下次快速开启，退出程序时才停用 ICS。
- DHCP 由壳内置 UDP 服务负责（`192.168.137.2-254`，网关/DNS `192.168.137.1` + 上游 DNS）。
- 启动时自动创建防火墙放行规则 `360WiFi3Shell_DHCP`（UDP 67）和 `360WiFi3Shell_DNS`（UDP 53），并屏蔽 svchost 自带 ICS DHCP（`360WiFi3Shell_BlockIcsDHCP_In/Out`），保证只有壳的 DHCP 分配地址。
- 每台设备上下行由 WinDivert 在热点网卡按 IP 统计。
- 主人确认：启用后 DHCP 只给白名单 MAC 分配地址，未确认/被拒的 MAC 拿不到新地址；同时用 WFP 在 `IPFORWARD_V4` 层丢弃该 MAC 对应 IP 的转发包（上传和下载都丢弃），`MTK_AP_WriteStaAccessInternetFlag` 和 `netsh advfirewall` 按 IP 规则作为兜底。确认弹窗带 15 秒倒计时，倒计时结束未选择自动按“禁止”处理；点“允许”后解除阻断并分配地址。

## 校园网模式说明（不适配）

本壳**不提供**原版 360 随身WiFi 的“校园网模式”，校园网认证环境（Dr.COM、锐捷、iNode、深澜等限制多设备/检测共享的网络）不在支持范围内。原因：

- **没有实测环境**：开发机没有校园网和认证客户端，无法验证兼容性，不能保证对任何学校生效。
- **原版实现侵入性太强**：拆 `360WifiSchool.dll` 看到的做法是向校园网认证客户端进程注入 DLL（`CreateRemoteThread`/`rundll32`），内联 Hook `GetAdaptersInfo`/`GetAdaptersAddresses`、WMI、注册表、`OpenService`/`ControlService`、`CreateProcess`（伪造 `netsh`/`ipconfig` 输出）、`ZwQuerySystemInformation` 等大量系统 API 来隐藏热点网卡、ICS 服务和 360AP 进程，另外还带内核驱动 `netfilter.sys` 的 ioctl 去关掉限 WiFi 驱动。本壳不逆向/不调用 360 的闭源组件，也不引入进程注入和内核驱动这种高风险、容易被安全软件拦截的实现。
- **本壳只做标准共享**：使用 Windows ICS NAT + 自带 DHCP + 主人确认/WFP 阻断，没有做 TTL、UA 或网卡/服务隐藏等反检测伪装，连上校园网的认证客户端后很可能被识别为多设备共享。
- **合规与稳定性**：多数学校禁止私自共享/多设备上网，绕过检测可能违反校规并导致断网、冻结账号；新版认证客户端也会更新检测手段，这类绕过本来就不稳定。

适用场景：家庭/普通宽带/手机热点等正常网络环境。

### 附：原版 `360WifiSchool.dll` 静态分析记录

以下为对备份的 `360WifiSchool.dll` / `360WifiSchool64.dll`（版本 5.3.0.3005）做静态分析（导出表、导入表、字符串）得到的逻辑摘要，未运行，也未分析 `APCore.dll` / `ApServer.dll`。

#### 1. 找出并注入校园网客户端

- 内置几十个客户端进程白名单：`DrClient.exe`（Dr.COM）、`iNode Client.exe`（H3C）、`rjwifi.exe` / `8021x.exe`（锐捷）、`ESurfingClient.exe`（天翼）、`Netkeeper.exe`、`SRun3K.exe`（深澜/思迅）、`ARClient.exe`、`WhistlePlatform.exe`、`DigitalChinaSupplicant.exe`、`Supplicant.exe` 等；既按进程名，也按文件描述和版本识别。
- 注入方式：`OpenProcess` → `VirtualAllocEx` → `WriteProcessMemory` → `CreateRemoteThread`（还试 `NtCreateThreadEx`）/ `rundll32` 调导出序号 `RunDllFoo`，把 32/64 位对应的 `360WifiSchool.dll` / `360WifiSchool64.dll` 注入目标进程。
- 导出的 `CanStartStub` / `CanStartStubEx` / `StartStub` / `StopStub` / `DoStub` / `EnableX` / `DoWorkBySafemon` 是给 360AP 主程序和安全卫士服务调用的入口；带 mutex / “already hooked” 防重复注入。

#### 2. 注入后的 Hook 引擎（核心）

- 自己的内联 Hook 引擎：改函数开头字节、`VirtualProtect`、`FlushInstructionCache`、`AddVectoredExceptionHandler`，支持 x86/x64 和 hotpatch；字符串里能看到 `InlineHookEngineStub`、`func_fake_*` 系列假函数。
- 主要 Hook 点（都在校园客户端进程里伪造返回值）：
  - **网卡枚举**：`GetAdaptersInfo`、`GetAdaptersAddresses`、`GetIfEntry`、`GetUdpTable`、SetupAPI `MacEnum_GetNextAdapterInfoHandle`（W32N55/W64N55）、WMI `CWbemObjectGet` / `Win32_NetworkAdapterConfiguration`、抓包库 `pcap_findalldevs` / `PacketOpenAdapter`，过滤掉 `802.11` / `wifi` / `Microsoft Hosted Network Virtual Adapter` / `Microsoft Virtual WiFi Miniport` / `360AP` 等条目。
  - **网络配置 COM**：内联 hook `CoCreateInstance(CLSID_CNetCfg)` 和 `INetCfgBindingPath::IsEnabled` / `Enable` 的 vtable，隐藏热点网卡绑定，并假造 `DisableSharing`、`EnumNetBindingsForService` 等结果。
  - **注册表**：hook `RegOpenKeyExA/W`、`RegQueryValueExA/W`，过滤 `NetworkCards`、`Class\{4D36E972-...}`、`Tcpip\Parameters\Interfaces` 下热点网卡的 `IPAddress` / `DhcpIPAddress` / `Description` / `NetCfgInstanceId` / `ProxyEnable` 等值。
  - **服务/进程/窗口**：hook `OpenServiceA`、`ControlService` 隐藏 `SharedAccess`（ICS）、`ipnat`、`360wifinat/64`、`QHNAT`、`360AP`；`CreateToolhelp32Snapshot`、`Module32NextW`、`ZwQuerySystemInformation`（进程/模块/句柄枚举）隐藏 `360AP.exe`、`360WiFi` 模块；`FindWindowEx` / `EnumWindows` 隐藏 `Q360APWinClass` 等窗口。
  - **命令行输出**：hook `CreateProcessA/W`、`GetExitCodeProcess`、`CreateFileA/W`，拦截 `netsh ... hostednetwork`、`ipconfig`、`cmd`、`rgwpasvc.exe`、`SRun3K` 等调用并伪造输出。
  - **定时器**：针对 Dr.COM 和锐捷 4.0 的检测周期（60s/120s）hook `SetTimer` / `PostThreadMessageA`。
- 另外还尝试加载内核驱动 `netfilter.sys`（设备 `\\.\netfilter`），通过 `DeviceIoControl` 的 “ShutdownWIFIlimit” 等 ioctl 关掉部分校园客户端自带的限 WiFi 驱动，并 hook `WlanHostedNetworkForceStop` 防止客户端强行关热点。

## 许可证

本仓库原创代码与文档采用 [PolyForm Noncommercial License 1.0.0](LICENSE.md) 授权：仅允许非商业用途使用、修改和分发，详见 `LICENSE.md`。

第三方组件（`deps/` 下的 MediaTek/COMFAST 文件与驱动包、WinDivert）版权归各自权利人，遵循各自许可，不在上述许可证范围内。

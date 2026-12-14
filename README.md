# 360WiFi3Shell

360随身WiFi 3（MediaTek MT7603U，USB `0E8D:760C`）的轻量控制壳源码。

## 结构

- `Program.cs`：x86 主程序（WinForms），MediaTek AP API、内置 DHCP、设备列表、主人确认、WinDivert 统计。
- `IcsHelper64.cs`：x64 ICS 助手。32 位进程直接调 `HNetCfg` 只能写 IP，初始化不了 ICS 的 DNS/NAT。
- `app.manifest` / `app.config`：管理员权限、PerMonitorV2 DPI。
- `360WiFi3Shell.ico`：程序图标（豆包生成的 Wi-Fi 图标）。
- `AssemblyInfo.cs`：版本信息。

## 构建

需要 .NET Framework 4.x，仓库根目录的 [build.cmd](build.cmd)：

```bat
build.cmd
```

## 运行时文件

依赖放在 `deps/`，编译后把 `deps/` 里的文件复制到 exe 同目录；网卡驱动在 `deps/driver/`。清单与哈希见 `deps/README.md`、`deps/SHA256SUMS.txt`。

`RaAPAPI.dll` 等 MediaTek 文件与驱动版权归 MediaTek/COMFAST；WinDivert 遵循 LGPL。仓库为私有个人备份，不要再分发。

## 实现要点

- `MTK_AP_Run` 返回 `-29` 是 MediaTek 自带 ICS 步骤失败；壳忽略它，AP 仍正常。
- 共享使用 Windows ICS：由 64 位 `IcsHelper64.exe` 配置并自检 DNS；失败时壳后台每 15 秒重试。
- DHCP 由壳内置 UDP 服务负责（`192.168.137.2-254`，网关/DNS `192.168.137.1` + 上游 DNS）。
- 每台设备上下行由 WinDivert 在热点网卡按 IP 统计。
- 主人确认：新 MAC 先加 `netsh advfirewall` 阻断规则，弹窗允许后删除规则并写白名单。

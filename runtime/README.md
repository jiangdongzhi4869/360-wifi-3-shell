# 运行时依赖清单

> 已由仓库里的 `deps/` 目录取代；本文件保留作历史说明。实际文件见 `deps/`。

这些文件需要放到 `360WiFi3Shell.exe` 同目录。

## 必需（AP / 设备识别）

| 文件 | 说明 |
|---|---|
| `RaAPAPI.dll` | MediaTek SoftAP API（1.1.13.9，x86） |
| `APDefault.ini` | MediaTek AP 默认配置 |
| `HWID.ini` | 设备识别 |
| `device.dat` | 设备识别 |
| `LibOuiAp.dat` | OUI/AP 数据 |

来源：360AP 便携版 5.3.0.5010 的 MediaTek 组件（MT7603U / mtkwlux 驱动配套）。

## DHCP 兼容（MediaTek 路径会读）

| 文件 | 说明 |
|---|---|
| `ICSDHCP.dll` | MediaTek DHCP/NAT 组件 |
| `ICSDHCP.ini` | DHCP 配置，`DHCPServer_ICS=0` |
| `360APDHCPSvr.ini` | DHCP 地址池配置 |

实际 DHCP 由壳内置的 `DhcpServer` 负责；这些文件用于满足 MediaTek API 的加载/识别。

## 抓包统计（每台手机上下行）

| 文件 | 说明 |
|---|---|
| `WinDivert.dll` | WinDivert 2.2.2 x86 DLL |
| `WinDivert32.sys` | 32 位签名驱动 |
| `WinDivert64.sys` | 64 位签名驱动（本程序 x86 实际用 32 位） |
| `WinDivert-LICENSE.txt` | LGPL 许可证 |

来源：<https://github.com/basil00/WinDivert/releases> 的 `WinDivert-2.2.2-A.zip`，x86 目录。
不需要每台速度时，可以删除这 3 个二进制；壳会自动跳过抓包，速度列显示 0。

## 共享 / ICS

| 文件 | 说明 |
|---|---|
| `IcsHelper64.exe` | 由 `IcsHelper64.cs` 编译的 x64 ICS 助手 |
| `360WiFi3Shell.exe.config` | 由 `app.config` 复制，DPI 设置 |

## 可选（360AP 带的 Realtek 兼容件）

`AP_API_IHV.dll`、`RtlLib.dll`、`rtlApAPI.dll` 是 360AP 带的 Realtek 路径 DLL。MT7603U 走 MediaTek 路径，理论上不需要；保留是为了兼容，删掉前建议实测。

## 校验

`SHA256SUMS.txt` 是当前运行目录的哈希清单，可用于确认依赖版本是否一致。

## 版权

- `RaAPAPI.dll` 等 MediaTek 文件版权归 MediaTek，仅供个人自用，不要再分发。
- WinDivert 遵循其 LGPL 许可证，见 `WinDivert-LICENSE.txt`。

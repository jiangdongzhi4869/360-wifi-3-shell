# deps — 运行依赖

把本目录的所有文件复制到 `360WiFi3Shell.exe` 同目录；另外把仓库根目录构建生成的 `360WiFi3Shell.exe`、`IcsHelper64.exe` 也放进该目录即可运行。

> 新机器先装网卡驱动：见 `driver/README.md`（优先 `driver/7603U_1.5.39.193.exe`）。

## 必需

| 文件 | 说明 |
|---|---|
| `RaAPAPI.dll` | MediaTek SoftAP API（1.1.13.9，x86） |
| `APDefault.ini` / `HWID.ini` / `device.dat` / `LibOuiAp.dat` | MediaTek 设备识别与默认配置 |
| `ICSDHCP.dll` / `ICSDHCP.ini` / `360APDHCPSvr.ini` | MediaTek DHCP/NAT 兼容组件 |
| `360WiFi3Shell.exe.config` | DPI 配置（由 `app.config` 复制） |

`IcsHelper64.exe` 不在本目录保存：运行根目录 `build.cmd` 时会由 `IcsHelper64.cs` 编译生成，再和 `360WiFi3Shell.exe` 一起复制到运行目录。

## 每台设备速度（可选）

| 文件 | 说明 |
|---|---|
| `WinDivert.dll` / `WinDivert32.sys` / `WinDivert64.sys` | WinDivert 2.2.2，签名驱动 |
| `WinDivert-LICENSE.txt` | LGPL 许可证 |

不需要每台速度时，可以删除这三个二进制；壳会跳过抓包。

## 可选兼容件

`AP_API_IHV.dll`、`RtlLib.dll`、`rtlApAPI.dll` 是 360AP 带的 Realtek 路径 DLL；MT7603U 走 MediaTek 路径，保留是为了兼容。

## 来源

- MediaTek：360AP 便携版 5.3.0.5010 的 MediaTek 组件。
- WinDivert：<https://github.com/basil00/WinDivert/releases> 的 `WinDivert-2.2.2-A.zip`（x86）。

## 校验

`SHA256SUMS.txt` 是本目录文件的哈希。

## 版权

MediaTek 文件版权归 MediaTek，仅供个人自用，不要再分发；WinDivert 遵循 LGPL。

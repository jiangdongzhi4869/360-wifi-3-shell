# deps/driver — MediaTek MT7603U 网卡驱动

新机器需要先装驱动，否则设备管理器 Code 28，`360WiFi3Shell.exe` 找不到网卡。

## 文件

| 文件 | 说明 |
|---|---|
| `7603U_1.5.39.193.exe` | COMFAST CF-WU713N 官方驱动安装包（约 40 MB）。**这台 Win11 24H2 实际用它装出 `mtkwlux 10.0.2.79`，已验证可用**，优先用这个。 |
| `mtk_drv_win7_x64_10_0_2_52.zip` | 360AP 便携版自带的 MediaTek 驱动包（10.0.2.52，x64，约 1 MB）。旧版本，**未在这台机器实测**，作为备用。 |

## 安装

1. 插上 360随身WiFi 3。
2. 以管理员运行 `7603U_1.5.39.193.exe`，按提示装完（不需要安装 360AP 界面）。
3. 设备管理器里应出现 `802.11n USB Wireless LAN Card`，驱动服务为 `mtkwlux`。
4. 如果装了 360AP/MediaTek 无线客户端，确认它没有开机自启抢网卡。

备用包 `mtk_drv_win7_x64_10_0_2_52.zip` 解压后通过 `pnputil /add-driver ... /install` 或设备管理器“更新驱动”安装；不保证 Win11 24H2 兼容。

## 校验

`SHA256SUMS.txt` 是本目录的哈希。

## 版权

驱动版权归 MediaTek/COMFAST 各自所有，仅作个人设备备份，不要再分发。

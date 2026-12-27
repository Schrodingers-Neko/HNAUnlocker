# HNAUnlocker

[![GitHub Release](https://img.shields.io/github/v/release/Schrodingers-Neko/HNAUnlocker?color=3b82f6&logo=github)](https://github.com/Schrodingers-Neko/HNAUnlocker/releases/latest)
[![CI](https://github.com/Schrodingers-Neko/HNAUnlocker/actions/workflows/build.yml/badge.svg)](https://github.com/Schrodingers-Neko/HNAUnlocker/actions/workflows/build.yml)
[![License: GPL-3.0](https://img.shields.io/badge/License-GPL--3.0-10b981.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows-0078D6?logo=windows)](https://github.com/Schrodingers-Neko/HNAUnlocker/releases/latest)

简体中文 · [English](README.en.md)

**崩坏：因缘精灵（Honkai: Nexus Anima）** 帧率解锁工具，基于 [L1angYun/HSRUnlocker](https://github.com/L1angYun/HSRUnlocker)（GPL-3.0）改编移植。

> 非官方工具：修改游戏进程可能违反游戏服务条款并带来账号风险，请自行评估后使用。

## 下载与要求

从[发布页](https://github.com/Schrodingers-Neko/HNAUnlocker/releases)下载最新安装包 `HNAUnlocker-版本号-win-x64-Setup.exe`（可对照 `SHA256SUMS.txt` 校验 SHA-256）。需要 Windows 10 22H2（19045）或更新版本（x64）与管理员权限。安装包内含 .NET 10 和 Windows App SDK 运行时，安装时无需下载运行时。

## 使用方法

1. 运行安装程序并使用快捷方式打开工具；首次启动会自动扫描 `NexusAnima.exe`（仅一个时自动保存，多个时供选择，未找到时可手动浏览）。
2. 设置目标帧率与选项后，点击「启动游戏」，或点击「连接游戏」附加到已运行的客户端。启动新游戏进程前，可在主页选择窗口模式和分辨率。固定分辨率不可用时，使用主屏幕的当前分辨率。
3. 点击「停止并还原」结束当前会话并还原内存修改，游戏继续运行。点击「结束游戏」并确认后，工具会还原修改并关闭游戏。最小化后可双击托盘图标恢复窗口。

## 功能说明

- **帧率与镜头**支持 10–240 FPS 上限、FOV 偏移和反虚化。
- **启动显示设置**可选择窗口模式，以及跟随游戏、使用主屏幕分辨率或指定受支持的固定分辨率。
- **结束游戏**会提示未保存的进度将丢失，确认后还原修改并关闭游戏。
- 使用主页的「创建桌面快捷方式」保存当前帧率、FOV、反虚化、窗口模式和分辨率。
- **更新与诊断**支持通过 GitHub Releases 检查和校验更新，并从「运行日志」或异常提示导出脱敏诊断 TXT（安全问题请参阅[安全说明](SECURITY.md)）。
- 当前 PC 测试版无法使用移动端 UI，因为以移动模式启动时不会显示触屏界面。

## 命令行

```powershell
HNAUnlocker.exe --launch --fps 144 --anti-fade on
```

| 选项 | 作用 |
|---|---|
| `--launch` | 启动游戏并解锁（游戏已运行时直接连接） |
| `--attach` | 连接到正在运行的游戏 |
| `--fps <10–240>` | 帧率上限 |
| `--fov <-60–60>` | 视野调整（度，接受小数和 `1e-05` 这类指数写法） |
| `--anti-fade on\|off` | 反虚化 |
| `--window-mode default\|fullscreen\|windowed` | 启动时跟随游戏设置、全屏或窗口化 |
| `--resolution default\|screen\|<width>x<height>` | 启动时跟随游戏设置、使用主屏幕分辨率或指定固定分辨率 |
| `--game <路径>` | 要使用的 `NexusAnima.exe` 完整路径 |
| `--stop` | 停止正在运行的会话、还原游戏并关闭该实例；须单独使用 |
| `--end-game` | 停止会话、还原并结束游戏，再关闭该实例；须单独使用 |
| `--help` | 在窗口中显示选项说明 |
| `-- <参数>` | `--` 之后的内容会在工具启动游戏时传给 `NexusAnima.exe` |

启动器和脚本请参阅[完整命令行参考](docs/command-line.md)。

## 开发与构建

```powershell
dotnet build .\gui\HNAUnlocker.csproj -c Release -r win-x64
dotnet run   --project .\tests\HNAUnlocker.Tests\HNAUnlocker.Tests.csproj -c Release
```

完整构建、测试与打包流程见[参与开发](CONTRIBUTING.md)，底层实现说明见 [docs/HNA-Internals.md](docs/HNA-Internals.md)。

## 开源协议与致谢

本项目基于 [L1angYun/HSRUnlocker](https://github.com/L1angYun/HSRUnlocker) 改编，自研源码采用 [GPL-3.0-only](LICENSE) 开源；第三方组件许可见[第三方组件与许可](THIRD_PARTY_NOTICES.md)。本项目在开发中使用 AI 辅助，未经独立安全审计。

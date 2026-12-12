# DisplayDeck（多屏台）

[![Build](https://github.com/lazybuttalented/DisplayDeck/actions/workflows/build.yml/badge.svg)](https://github.com/lazybuttalented/DisplayDeck/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/lazybuttalented/DisplayDeck?include_prereleases)](https://github.com/lazybuttalented/DisplayDeck/releases)
[![Downloads](https://img.shields.io/github/downloads/lazybuttalented/DisplayDeck/total)](https://github.com/lazybuttalented/DisplayDeck/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6)

[English](README.md) | 简体中文

一款轻量、原生的 Windows 多显示器场景切换与配置管理工具，基于 **.NET 10 WPF** 与 **Windows CCD (`SetDisplayConfig`) 底层显示 API** 构建，零外部 NuGet 依赖。

专为多屏工作站、高刷 HDR 游戏主屏、笔记本外接多屏、竖屏副屏以及独显 + 核显混合输出 / IP-KVM 场景打造。

![DisplayDeck 主界面](docs/screenshots/main.png)

<table>
  <tr>
    <td><img src="docs/screenshots/minimal.png" alt="极简模式"></td>
    <td><img src="docs/screenshots/monitors.png" alt="显示器实时控制"></td>
    <td><img src="docs/screenshots/rollback.png" alt="15 秒自动回滚"></td>
  </tr>
  <tr>
    <td align="center">极简模式</td>
    <td align="center">显示器实时控制</td>
    <td align="center">15 秒安全回滚</td>
  </tr>
</table>

---

## 下载与使用

**[下载 Windows x64 安装器](https://github.com/lazybuttalented/DisplayDeck/releases/latest/download/DisplayDeck-Setup.exe)** · [全部版本与校验值](https://github.com/lazybuttalented/DisplayDeck/releases/latest)

| 文件 | 适用场景 |
| --- | --- |
| `DisplayDeck-Setup.exe`（约 73 MiB） | 推荐。可安装到电脑，也可离线解压便携版。 |
| [DisplayDeck.exe](https://github.com/lazybuttalented/DisplayDeck/releases/latest/download/DisplayDeck.exe) 或 `*-portable.zip` | 内置 .NET 10，放到可写目录即可运行。 |
| `*-net10.zip`（小于 1 MB） | 已安装 [.NET 10 桌面运行时 x64](https://dotnet.microsoft.com/download/dotnet/10.0) 的电脑。请保留解压后的完整目录。 |

### 安装与首次启动

向导根据 Windows 显示语言自动选择中文或英文。点击 **开始设置**，选择常规或极简模式，再选择安装方式。最后可修改位置并选择是否创建桌面快捷方式。

| 欢迎页 | 安装方式 |
| --- | --- |
| ![欢迎使用 DisplayDeck](docs/screenshots/welcome-zh.png) | ![三种安装方式](docs/screenshots/scopes-zh.png) |

| 安装方式 | 默认位置 | 权限 |
| --- | --- | --- |
| 仅为当前用户安装（默认） | `%LOCALAPPDATA%\Programs\DisplayDeck` | 默认目录通常无需管理员权限 |
| 为所有用户安装 | `%ProgramFiles%\DisplayDeck` | 需要管理员权限 |
| 独立便携版 | 桌面上的 `DisplayDeck Portable` 空目录 | 无需管理员权限，桌面快捷方式默认关闭 |

前两种方式使用共享运行时。若向导提示缺少运行时，点击 **下载运行时**，完成微软安装程序后返回向导。此步骤可能需要管理员权限。安装完成后点击 **打开 DisplayDeck**。开机自启默认关闭。点击主窗口左上角图标可查看版本号。

### 配置、迁移与卸载

- **安装版**默认将每个账户的数据保存到 `%APPDATA%\DisplayDeck`。自定义数据目录是固定路径，使用者需有写权限。
- **便携版**优先使用程序旁的 `data\`，无法写入时回退到 `%APPDATA%\DisplayDeck`。从旧版迁移前，请从托盘退出并备份新旧目录，再复制 `profiles.json` 和 `settings.json`。向导不会自动迁移旧版配置。
- **卸载安装版**可从 Windows「已安装的应用」或程序目录的 `Uninstall.exe` 启动。卸载器会自动退出对应实例。确认后默认清除所示目录中的方案、设置、备份和日志。如需保留，请勾选 **保留用户文件和配置**。共享运行时会保留。便携版无需注册卸载，备份后可直接删除其目录和快捷方式。

> 发布文件未签名，Windows 可能显示 SmartScreen 提示。可用 `Get-FileHash .\DisplayDeck-Setup.exe -Algorithm SHA256` 对照同一版本的 `SHA256SUMS.txt`。

---

## 核心特性

- **一键切换场景 & 15 秒安全确认自动回滚**：完整捕捉当前所有显示器的分辨率、刷新率、坐标排列、竖屏旋转、主屏归属、镜像复制（支持跨独显/核显混合镜像）以及单屏 **HDR 开关状态**；切换后默认弹出 **15 秒倒计时安全确认窗**，如遇黑屏或画面异常未确认，倒计时结束自动恢复原布局。
- **配置联动亮度与 ICM/ICC 色彩**：保存或编辑配置时可勾选联动硬件亮度与 `.icm / .icc` 颜色配置，切到游戏/办公/修图场景时一步同步亮度与校色曲线。
- **单实例唤醒、系统托盘驻留与开机自启**：重复打开自动唤醒已有窗口，不再多开；支持关闭窗口时最小化到系统托盘，右键托盘菜单一键切换任意配置，并支持开启 Windows 开机静默自启（`--minimized`）。
- **配置独立全局快捷键 & 热插拔自动刷新**：可为任意自定义配置绑定独立全局快捷键（如 `Ctrl + Alt + 1`，即使缩入托盘仍可全局盲切）；监听系统 `WM_DISPLAYCHANGE` 事件，插拔显示器或系统设置变更后自动防抖刷新状态。
- **监视器实时控制（外接 DDC/CI + 笔记本内置 WMI + ICM/ICC）**：
  - 外接显示器支持 **DDC/CI** 实时平滑调节硬件亮度，内置重试机制与自动调光上限持久化记忆（支持在「环境光等比映射」与「1:1 原始值」之间一键切换）。
  - 笔记本内置屏幕（eDP / LVDS / Internal）自动回退使用 Windows 原生 **WMI (`root\wmi`)** 亮度接口，台式机与笔记本无缝兼容。
  - 支持单屏一键开关 **HDR** 以及加载/切换 **ICM / ICC 颜色配置文件**（自动解析并实时应用内嵌 `vcgt` 校色伽马曲线）。
- **顶部置顶快捷栏 & 比例拓扑预览**：最多置顶 3 个常用配置到顶部 Hero 横幅；每张卡片按真实比例绘制居中拓扑图（主屏 `★`、镜像组 `1|2`、竖屏、刷新率与 HDR 标签）。
- **通用系统预设**：内置适用于任意电脑的通用模式（扩展全部显示器 / 仅保留主显示器 / 镜像复制显示），开箱即用。
- **中英文一键切换、深浅平滑主题与极简模式**：右上角一键切换中/英；支持浅色、深色与跟随系统（带 GPU 快照交叉淡入淡出过渡）；提供**极简模式**（竖排「我的配置」+ 末尾 `+` 卡片，支持鼠标滚轮平滑左右滑动与边缘半透明渐变）。
- **配置导入导出 & 无界面命令行切换**：支持 JSON 备份/分享，并支持通过 CLI 参数绑定全局快捷键、桌面快捷方式或 Stream Deck。

---

## 兼容性与已知限制

| 功能 | 要求 / 说明 |
|------|-------------|
| 显示布局切换 | Windows 10 / 11 x64（CCD API），不限显卡厂商。 |
| 单屏 HDR 开关 | Windows 10 1803+（推荐 Windows 11），且显示器与连接线路支持 HDR。 |
| 外接显示器亮度 | 需显示器支持并在 OSD 中开启 **DDC/CI**。部分扩展坞、USB-C Hub、KVM 与 DisplayLink 转接器不透传 DDC/CI。 |
| 笔记本内屏亮度 | 使用 WMI（`root\wmi`），取决于 OEM 驱动是否提供 `WmiMonitorBrightnessMethods`。 |
| ICM / ICC 色彩配置 | 内嵌 `vcgt` 伽马曲线会立即应用；部分显卡驱动或 HDR 模式下可能被覆盖或忽略。 |
| 跨显卡（独显 + 核显）镜像 | 取决于驱动；程序会尝试多种回退策略，但部分组合仍可能被 Windows 拒绝。 |
| 配置与显示器匹配 | 按 设备路径 → 接口 UID → 型号 ID → 适配器/Target ID 依次匹配。更换接口/扩展坞或使用两台同型号显示器时可能对应错屏，此时使用「更新快照」重新保存即可。 |

15 秒安全确认仅对图形界面中的切换生效；命令行（`--apply` / `--mode`）切换会直接生效，不弹出回滚确认。

---

## 命令行（CLI）用法

不打开图形界面，后台静默切换显示配置（CLI 调用不受单实例锁限制，即使主程序在托盘运行也可正常触发）：

```powershell
# 按配置名称或 ID 应用自定义配置（若配置开启了亮度/色彩联动也会同步应用）
DisplayDeck.exe --apply "游戏 HDR 模式"

# 切换 Windows 通用显示模式
DisplayDeck.exe --mode extend
DisplayDeck.exe --mode primary
DisplayDeck.exe --mode clone

# 启动主程序并静默驻留系统托盘
DisplayDeck.exe --minimized
```

---

## 从源码编译与自动发布

### 环境要求
- Windows 10 / Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### 本地编译

```powershell
dotnet build DisplayDeck.csproj -c Release
```

编译产物位于 `bin\Release\net10.0-windows\`（框架依赖版，复制到其他电脑需保留整个目录并安装 .NET 10 Desktop Runtime）。也可以直接用 Visual Studio 2026 / JetBrains Rider 打开 `DisplayDeck.sln`。

### 构建安装器

```powershell
pwsh -NoProfile -File ./Installer/Build.ps1
# artifacts/DisplayDeck-Setup.exe
```

### 打包免安装独立单文件（便携版）

如需打包成单个 `DisplayDeck.exe`，直接复制到其他 Windows 10/11 (x64) 电脑免安装运行（无需预装 .NET）：

```powershell
dotnet publish DisplayDeck.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=None `
  -p:DebugSymbols=false `
  -o publish/portable
```

生成的单文件位于 `publish\portable\DisplayDeck.exe`（若目标电脑为 ARM64 Windows，将 `-r win-x64` 改为 `-r win-arm64`）。

项目内置 GitHub Actions 工作流：

- `.github/workflows/build.yml`：每次 push / PR 自动编译检查（`-warnaserror`）。
- `.github/workflows/release.yml`：推送 `v*` 标签（如 `v1.1.0`）即自动构建并发布安装器、框架依赖版 ZIP、便携版 EXE 和 ZIP 以及 `SHA256SUMS.txt`，版本号自动写入 exe。

---

## 参与贡献

欢迎提交 Bug 反馈、功能建议与 Pull Request，详见 [CONTRIBUTING.md](CONTRIBUTING.md) 与 [更新日志](CHANGELOG.md)。

## 开源协议

[MIT](LICENSE)

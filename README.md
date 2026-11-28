# GamingBoxLite

[![CI](https://github.com/MaxCrazy1101/GamingBoxLite/actions/workflows/ci.yml/badge.svg)](https://github.com/MaxCrazy1101/GamingBoxLite/actions/workflows/ci.yml)
[![GitHub Release](https://img.shields.io/github/v/release/MaxCrazy1101/GamingBoxLite)](https://github.com/MaxCrazy1101/GamingBoxLite/releases/latest)

**小米 Redmi G 2021（及兼容清华同方 / Inventec MIFS WMI 协议机型）现代 Windows 11 轻量控制中心**

用原生 **.NET 11 + WPF Fluent (Mica)** 重写并精简原厂 `GamingBox` 智控中心，彻底解决老版本在 Windows 11 多屏异构缩放、高分屏 DPI 动态切换时界面模糊、错位或溢出屏幕的问题，且 **零第三方 NuGet 依赖**、无需安装常驻后台服务。

---

## 下载与使用（Releases）

可直接前往 [**Releases 最新版本页**](https://github.com/MaxCrazy1101/GamingBoxLite/releases/latest) 下载由 GitHub Actions 自动构建的压缩包：

- **`GamingBoxLite-vX.Y.Z-win-x64-standalone.zip`（推荐，单文件免环境版）**：内置精简 .NET 运行时，**无需额外安装 .NET 11**，解压后双击 `GamingBoxLite.exe` 即可运行。
- **`GamingBoxLite-vX.Y.Z-win-x64-fxdependent.zip`（轻量版）**：仅包含精简程序与配置，适合电脑已安装 `.NET 11 Windows Desktop Runtime (x64)` 的用户。

---

## 核心特性

- **组合窗口形态（托盘卡片 + 独立桌面窗口）**
  - 默认左键点击系统托盘图标弹出 Windows 11 **Mica** 磨砂卡片（点击外部自动收起）。
  - 点击顶部 `📌` 图钉按钮（或托盘右键菜单）可随时固定为可拖动、有任务栏图标的独立桌面窗口，并记忆窗口位置与置顶偏好。
- **Per-Monitor DPI v2 原生适配**
  - 声明 `PerMonitorV2` 感知，根据目标显示器工作区与缩放倍率（100%–200%+）实时计算物理像素到 WPF DIP 的精确位置，彻底告别跨屏移动与 DPI 切换错位。
- **三档性能模式与电源智能联动**
  - 支持 **安静 / 均衡 / 极速** 模式切换（WMI `0x0800`）。
  - 未接交流电源时自动保护禁止极速模式；插拔电源自动切换对应预设模式（并持久化配置）；实时监听机身快捷键 `HID_EVENT20` 弹出无焦点桌面 OSD 提示。
- **独显直连 MUX 安全切换**
  - 支持 **混合输出（Hybrid）** 与 **独显直连（DiscreteOnly）** 切换（WMI `0x0B00`）。
  - 切换独显直连前通过 `CfgMgr32` 检查 NVIDIA 独显设备健康状态，若独显在设备管理器中被禁用或异常则拦截切换并提示，避免重启后黑屏。
- **零唤醒风扇与温度监控**
  - 每 2 秒轮询 CPU/GPU 风扇转速与核心温度（WMI `0x0900`）。
  - 混合模式下先通过 `DEVPKEY_Device_PowerData` 检查独显电源状态，仅在独显唤醒（`D0`）时读取 NVML / EC 温度；独显处于 `D3cold` 休眠时显示 **休眠省电**，绝不因读取温度而意外唤醒独显耗电。
- **硬件快捷开关与免 UAC 自启**
  - 触控板开关（`0x0A00/0`）、Fn 键锁定（`0x0A00/1`）、Win 键锁定（`0x0A00/2`）、方向键/小键盘切换（`0x0A00/4`，机型不支持时自动隐藏）。
  - 支持通过 Windows 计划任务（`HighestAvailable`）注册开机静默启动托盘（`--tray`），无需每次弹 UAC 确认框。

---

## 已验证机型与底层协议

已在以下真机环境实测验证通过：

- **测试机型**：小米 Redmi G 2021 锐龙版（`TIMI A7S` / 主板 `TM2037` / SKU `TM2037-35171`）
- **BIOS 版本**：`RMGCZ6T0P0909`
- **独显**：`NVIDIA GeForce RTX 3060 Laptop GPU`

### WMI / ACPI 协议映射（`root\wmi`）

通过独立 MTA 线程原生 COM vtable 调用 `MICommonInterface.InstanceName='ACPI\PNP0C14\MIFS_0'` 的 `MiInterface` 方法，并半同步监听 `HID_EVENT20` 事件：

| 功能编码 | 用途 | 备注 |
| --- | --- | --- |
| `0x0800` | 性能模式读/写 | 写入 `0`=极速, `1`=均衡, `2`=安静（实测 `RMGCZ6T0P0909` 极速态读回为 `3`） |
| `0x0900` | 风扇与温度遥测 | 解析 CPU/GPU RPM、CPU 温度与 EC GPU 温度（`Aux`/`TSR7`） |
| `0x0A00` | 硬件开关读/写 | SubID `0` 触控板（反极性 `0`=开/`1`=关）、`1` Fn 锁、`2` Win 键锁、`4` 方向键 |
| `0x0B00` | 显卡直连 MUX 切换 | `0`=混合输出, `1`=独显直连（写入后需重启生效） |
| `HID_EVENT20` | 机身快捷键通知 | `0x16` 性能模式热键、`0x06` 触控板、`0x07` Fn 锁 |

---

## 项目结构

```text
GamingBoxLite.sln
├── Directory.Build.props                # 统一框架、分析器（AnalysisLevel=latest-recommended）配置
├── .editorconfig                        # C# / XAML 代码风格与 dotnet format 规则
├── NuGet.Config                         # 仅保留官方 nuget.org 供单文件发布拉取运行时，无任何第三方包
├── .github/workflows/                   # GitHub Actions 自动 CI Lint/测试与 Release 单文件打包
├── src/
│   ├── GamingBoxLite.Core/              # 硬件协议编解码、原生 WMI COM 客户端、CfgMgr32/NVML、配置与定位计算
│   └── GamingBoxLite.App/               # .NET 11 WPF Fluent UI、Mica 窗口、无依赖 Win32 托盘与 OSD
└── tests/
    └── GamingBoxLite.Tests/             # 协议、DPI 定位、计划任务 XML 与真机抓包回归测试（51 项）
```

---

## 构建、测试与运行

### 环境要求
- Windows 11（x64）
- [.NET 11 SDK](https://dotnet.microsoft.com/)（`net11.0-windows`）

### 构建与测试

```powershell
# 还原（零第三方 NuGet 包）、严格编译与静态分析（警告视为错误）
dotnet restore GamingBoxLite.sln
dotnet build GamingBoxLite.sln -c Release -warnaserror

# 运行 51 项单元测试
dotnet run --project tests\GamingBoxLite.Tests\GamingBoxLite.Tests.csproj -c Release

# 运行无提权 UI 布局与 DPI 自检（Mock 模式）
dotnet run --project src\GamingBoxLite.App\GamingBoxLite.App.csproj -c Release -- --self-test-ui
```

### 命令行参数

| 参数 | 说明 |
| --- | --- |
| `--tray` | 启动后静默驻留系统托盘，不自动弹出卡片 |
| `--demo` | 使用 `MockHardwareController` 演示 UI（不访问真实 BIOS WMI） |
| `--no-elevate` | 不自动请求 UAC 管理员提权（调试用） |
| `--probe [outFile]` | 只读探测全部 MIFS WMI 接口与显卡状态并输出 JSON 报告 |
| `--self-test-ui` | 自动校验 Flyout/独立窗口切换与多档 DPI 布局计算 |

---

## 注意事项

- 访问 `root\wmi` 的 BIOS `MICommonInterface` 接口需要 **管理员权限**；正常双击运行会自动通过 UAC 提权，如需无 UAC 静默运行可在软件内开启「开机自动启动」。
- 切换 **独显直连** 前请勿在设备管理器禁用独立显卡，软件已内置健康检查拦截保护，但仍请谨慎操作 BIOS 写入。

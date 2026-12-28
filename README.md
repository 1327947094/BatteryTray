# BatteryTray

Windows 系统托盘小工具：定时读取 2.4G 无线鼠标、键盘、耳机的电量，并在电量过低时提醒。

基于 WinUI 3（Windows App SDK）与 .NET 8，仅支持 Windows x64。

## 功能

- **设备电量**：托盘常驻，主界面以卡片展示设备电量与充电状态，托盘图标显示当前电量
- **多协议读取**：按设备依次尝试标准 HID 电量与厂商协议，读取失败时给出提示
- **低电量提醒**：低于阈值（默认 15%）时提醒；充电中不提醒；同一设备默认 24 小时提醒一次（间隔设为 0 表示每次都提醒）
- **设置**：刷新间隔、开机自启、低电量阈值与提醒间隔均可在主界面调整
- **调试工具**：内置 HID 调试窗口，可转储 Feature、监听 Input、探测 Report、手动标定电量解析方式

### 已适配设备

| 设备 | VID | PID | 协议链（按顺序尝试） |
| --- | --- | --- | --- |
| 达尔优 EM901 鼠标 | 0x260D | 0x1074 | jm-battery → nordic-atk → standard-hid → vendor-table → hidpp → manual |
| Hecate G5 Max 耳机 | 0x35BB | 0xA00B | hc-battery → jl-rcsp → standard-hid → manual |
| 达尔优 A98 键盘 | 0x260D | 0x0037 | dareu-tg → standard-hid → manual |

耳机接收器（dongle）的 HID VID 为 0x3654 时也会被识别。

> 其他型号暂未适配；可在调试窗口通过「手动标定」添加解析规则，或参考 `src/BatteryTray/Protocols` 新增协议。

## 环境要求

- Windows 10 1809（17763）及以上，x64
- .NET 8 SDK
- Windows App SDK 1.8（由 NuGet 自动还原）

## 构建与运行

用 Visual Studio 2022 打开 `BatteryTray.sln`，平台选择 `x64`，还原 NuGet 包后生成并运行 `src/BatteryTray`。

也可以使用 .NET CLI：

```powershell
dotnet build src/BatteryTray/BatteryTray.csproj -c Release -r win-x64 -p:Platform=x64
```

生成产物位于 `src/BatteryTray/bin/x64/Release/` 下。

## 使用

启动 `BatteryTray.exe` 后常驻系统托盘，点击托盘图标打开电量面板，主界面可调整刷新间隔、低电量提醒和开机自启。

运行数据默认写在 exe 所在目录：`settings.json` 保存设置与标定，`runtime.log` 记录运行日志（超过 512KB 轮转为 `runtime.log.old`）。目录不可写时回落到 `%LOCALAPPDATA%\BatteryTray\`。这些是本机运行数据，已在 `.gitignore` 中排除。

## 命令行参数

| 参数 | 说明 |
| --- | --- |
| `--debug` | 附加或新建控制台，输出调试信息 |
| `--once` | 读取一次电量并输出后退出 |
| `--list-hid` | 列出 HID 接口 |
| `--probe <VID:PID>` | 探测指定设备的接口与报表 |
| `--listen <VID:PID> [秒]` | 轮询监听 Input Report，默认 15 秒 |
| `--icon-preview <电量\|-1> <normal\|charging\|fast> <mouse\|keyboard\|headset> <输出.png>` | 渲染托盘图标预览图 |

参数细节见 `src/BatteryTray/Program.cs` 与 `src/BatteryTray/Commands.cs`。

## 目录结构

```text
BatteryTray.sln
src/BatteryTray/
  Core/        设备模型、HID 枚举与通道、电量服务、设置与日志
  Protocols/   各厂商电量协议实现
  Native/      Win32 P/Invoke 封装
  Tray/        托盘线程与图标绘制
  Shell/       开机自启、桌面快捷方式
  Assets/      图标与产品图资源
assets/icons/  图标设计源文件（SVG）
findheadset.ps1  查找耳机 / 接收器 HID 设备的 PowerShell 诊断脚本
```

## 说明

本项目为个人项目，与达尔优、Hecate 等品牌无关；产品名称仅用于说明兼容设备。

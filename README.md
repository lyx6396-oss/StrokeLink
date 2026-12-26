# StrokeLink

**StrokeLink** 是一款面向三端电位计行程控制板的 Windows 桌面上位机软件，通过串口完成实时行程监控、目标位置运动、设备标定、设备参数配置与串口帧监视。软件配套 `AP_Control_3Terminal` 固件（三端协议 V7），采用单窗口自绘界面，内置深色 / 浅色双主题，并支持无需硬件的离线演示模式。

当前版本：**1.0.0**

## 仓库内容

本仓库同时包含上位机与配套固件工程：

- **StrokeLink 上位机**（仓库根目录）：Windows 桌面上位机软件，本文档其余部分介绍的内容。
- **AP_Control_3Terminal 固件**（`AP_Control_3Terminal/`）：配套 STM32F030F4P6 三端控制板固件工程（GCC / Make + STM32F0 HAL），构建、烧录与协议说明见 [`AP_Control_3Terminal/README.md`](AP_Control_3Terminal/README.md)。

## 功能特性

### 实时行程控制

- 实时显示当前位置、目标位置、偏差、ADC 原始值、估算电流、运动状态与行程进度
- 实时趋势模块（Sparkline）显示最近位置采样，并标注 50.0 / 0.0 mm 参考值
- 行程进度条支持点击或拖动设定目标，同时标示当前位置与目标位置
- 目标位置输入框与“移动到目标位置”左右同排，提供 0 / 25 / 50 mm 快捷点位
- 支持目标位置运动、按住伸出 / 缩回点动（松开、失焦自动停止）、急停与清除故障
- 位置反馈异常时，标题栏显示“⚠ 位置反馈无效”警示胶囊，底部显示对应提示或故障说明
- 遥测超时（超过 1.2 s）自动发送 `STOP` 并禁止运动与标定

### 设备标定

- 固定顶部录入区 + 固定底部操作栏，仅标定表数据区内部滚动（超过 6 行时）
- 两端均支持 ADC 测量采集；加入标定点前需手动输入位置（mm），并校验范围、精度与重复点
- 标定表新增、编辑、采集、测点、软删除与撤销均先写入本地草稿，点击“保存到控制板”后才写入控制板 Flash
- 行内操作区：已修改 / 新增行显示恢复“↺”与删除“🗑”；删除后进入软删除态，可原地撤销；保存失败时保留本地草稿与待删除标记以便重试
- 串口握手成功（收到 `READY_3PIN_V7`）或切换到离线演示时，自动读取一次控制板标定表并刷新列表
- “清空标定”需二次确认，确认后仅做全行软删除，仍需保存才会写入控制板

### 设备参数

- 手风琴分组：位置参数 / 运动参数 / 电流保护，默认展开位置参数，切换分组时自动收起其余组
- 可配置总行程、运行 PWM、接近距离、接近 PWM、到位容差、电流阈值、启动过流延时、过流确认时间与电机方向反转
- “应用（临时生效）”与“保存到控制板”分两步：无草稿时两者为低对比静默态；有有效草稿时“应用”转为实心主操作，应用后尚未写入 Flash 时“保存到控制板”高亮为主操作

### 串口监视

- 记录实际收发的原始串口帧，显示时间戳、帧方向与数量
- 支持暂停显示与清空记录
- 串口每 20 ms 轮询一次，按行解析遥测帧、标定表帧与应答帧；非法帧会被丢弃并触发保护

### 界面与交互

- **单窗口零子控件**：整个界面只有一个主窗体、一个 HWND、0 个 WinForms 子控件；所有按钮、输入框、下拉弹层、Toggle 开关、确认面板与滚动条均在单块 32bpp PArgb 内存位图上由 GDI+ 自绘，再通过 `UpdateLayeredWindow` 原子提交整帧
- **无边框圆角窗口**：22 px 抗锯齿圆角与柔和阴影逐像素 Alpha 绘制；支持标题拖动、双击最大化、八方向边缘 / 四角缩放，以及右上角最小化 / 最大化 / 关闭
- **高 DPI 矢量缩放**：`SetProcessDPIAware()` + `AutoScaleMode.None`，以 1120×680 逻辑基准通过 `ScaleTransform` 全局等比缩放，窗口放大时字体、圆角、图标与控件保持矢量清晰
- **Chrome 中性色阶双主题**：深色为默认主题，可一键切换浅色；浅色主操作使用 Chrome 蓝 `#0B57D0`，深色实心主操作使用 `#8AB4F8` 浅蓝底 + 深色字
- **内联数字输入**：光标闪烁、全选、Tab 切换、回车提交、Esc 取消、Ctrl+C / V，不挂载原生 Win32 子句柄
- **按需重绘**：有效帧 / 应答处理完才置脏，33 ms 定时器仅在窗口可见且脏时重绘一次，空闲不重画
- 自绘 6 px 无箭头圆角细滚动条（支持拖动、点击轨道与滚轮同步）

### 离线演示

- 在串口下拉菜单中选择“离线演示”，无需连接控制板即可体验完整界面与操作
- 演示模式不会连接串口或驱动电机，模拟指令也不会计入真实串口监视器

## 环境要求

- Windows 10 / 11（x64）
- .NET Framework 4.x（使用系统自带的 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe` 编译，无需安装 Visual Studio 或 .NET SDK）
- PowerShell 5.1 及以上

## 构建

在仓库根目录执行：

```powershell
.\build.ps1
```

构建输出：`bin\StrokeLink.exe`。

可用 `-OutputName` 指定其他输出文件名：

```powershell
.\build.ps1 -OutputName StrokeLink.Test.exe
```

## 运行

```powershell
.\bin\StrokeLink.exe              # 正常启动（默认深色主题）
.\bin\StrokeLink.exe --light      # 浅色主题启动
.\bin\StrokeLink.exe --demo       # 离线演示模式
```

### 命令行参数

| 参数 | 说明 |
| --- | --- |
| `--demo` | 以离线演示模式启动 |
| `--light` | 以浅色主题启动 |
| `--snapshot <文件> [宽 高]` | 不显示窗口，直接输出界面截图 PNG（默认 1136×696） |
| `--settings` | 截图时展开“设备参数”抽屉 |
| `--monitor` | 截图时展开“串口监视”抽屉 |
| `--motion` / `--current` | 截图时定位到“运动参数” / “电流保护”分组 |
| `--maximized` | 截图时按最大化状态渲染 |

示例：

```powershell
.\bin\StrokeLink.exe --demo --snapshot .\preview.png 1136 696
.\bin\StrokeLink.exe --demo --snapshot .\settings.png 1136 696 --settings --motion
```

## 硬件连接与通信协议

### 接线与串口

- USB 转 TTL：TX、RX、GND 接控制板串口
- 波特率 115200，8N1
- 连接后客户端发送 `PING`，要求控制板返回 `READY_3PIN_V7`，遥测帧版本号为 `7`
- 固件版本不匹配、遥测超时、位置无效或控制板保护故障时，软件会限制相应操作

### 主要指令

| 指令 | 说明 |
| --- | --- |
| `PING` / `STATUS` | 握手 / 查询状态，应答 `A,OK,READY_3PIN_V7` |
| `MOVE <mm>` | 移动到目标位置，等待 `MOVE_ACCEPTED` 应答 |
| `JOG EXTEND` / `JOG RETRACT` | 按住伸出 / 缩回，松开或失焦后发送 `STOP` |
| `STOP` | 立即停止 |
| `CLEAR_FAULT` | 清除故障，等待 `FAULT_CLEARED` 应答 |
| `CAL_LIST` | 读取标定表（应答 `C,<数量>,<位置>,<ADC>,...`） |
| `CAL_SET <mm> <adc>` / `CAL_EDIT` / `CAL_DELETE` | 新增 / 修改 / 删除标定点 |
| `CAL_CLEAR` | 清空标定 |
| `SET SPAN` / `SPEED` / `APPROACH` / `TOL` / `LIMIT` / `STARTUP_DELAY` / `OVERCURRENT_CONFIRM` / `INVERT <值>` | 修改设备参数 |
| `SAVE` | 保存到控制板 Flash，应答 `SAVED` |

### 遥测帧

`T,raw,pos,target,current,state,status,fault,mask,span,speed,tolerance,limit,invert,7,count,dirty,capacity,near_tenth,near_duty,startup_delay_ms,overcurrent_confirm_ms`

共 22 个字段，第 15 个字段为协议版本（必须为 `7`）。完整字段含义与校验规则见 [`Protocol.cs`](Protocol.cs)。

- 状态 `state`：`IDLE` / `MOVE` / `SETTLE` / `JOG_EXT` / `JOG_RET`
- 状态 `status`：`OK` / `TARGET_REACHED` / `UNCALIBRATED` / `SENSOR_INVALID` / `ADC_ERROR`
- 故障 `fault`：`NONE` / `OVERCURRENT` / `STALL` / `MOVE_TIMEOUT` / `POSITION_UNSTABLE`

## 测试

```powershell
.\tests\run-tests.ps1
```

脚本会编译 `tests\CanvasTests.cs` 并运行自包含测试集，覆盖：

- 遥测帧与标定表解析校验（合法帧接受、非法帧与非法标定表拒绝）
- 主题色板与字体
- 单窗口宿主（单 HWND、零子控件、窗口样式）
- 布局几何与 4 列对齐
- 输入状态机、左卡片交互、内联数字输入
- 设备参数草稿 / 应用 / 保存流程
- 标定页草稿、软删除与撤销、保存失败重试等流程
- 反馈提示、位置反馈警示胶囊、月牙图标与程序集版本
- 串口协议 / 监视器模拟回灌
- 整屏重绘性能（1136×696 软件 GDI+）

测试全部使用模拟串口回灌与离线演示数据，不会连接真实控制板，也不会驱动电机。测试产物输出到 `verification\canvas_tests.exe`。

## 项目结构

| 文件 | 说明 |
| --- | --- |
| `AP_Control_3Terminal/` | 配套 STM32F030F4P6 三端控制板固件工程（详见其 `README.md`） |
| `Program.cs` | 程序入口、命令行参数解析与程序集版本信息 |
| `Protocol.cs` | `Telemetry` 遥测帧、`CalibrationPoint` 标定表、`PendingCommand` 待应答命令的解析与校验 |
| `CanvasHost.cs` | 无边框分层窗口宿主：窗口样式、`UpdateLayeredWindow` 呈现、命中测试、缩放热区、DPI 与恢复边界保护 |
| `CanvasLogic.cs` | 串口收发与轮询、连接状态机、遥测处理、指令队列与应答匹配、标定 / 参数草稿逻辑、离线演示数据 |
| `CanvasUi.cs` | 命中区域、鼠标与键盘交互分发、抽屉切换、滚动条与内联输入状态机 |
| `CanvasPaint.cs` | 通用绘制辅助（文本、圆角、图标、按钮）及顶栏、主界面绘制 |
| `CanvasDrawers.cs` | 设备参数、设备标定、串口监视等右侧抽屉的绘制 |
| `CanvasTheme.cs` | Chrome 风格深浅色板 `CanvasTheme`、字体 `UiFonts`、绘图辅助 `Dp` |
| `build.ps1` | 使用系统自带 csc 编译 `bin\StrokeLink.exe` |
| `tests\CanvasTests.cs` | 自包含的无硬件测试集（模拟串口） |
| `tests\run-tests.ps1` | 编译并运行测试 |

## 说明与限制

- 本软件面向三端电位计控制板，不能替代两线 Demo 客户端。
- 参数范围：总行程 1.0–500.0 mm；运行 PWM 25–100%；接近距离 0.1–10.0 mm；接近 PWM 25–100%（默认 3.0 mm / 75%）；到位容差 0.0–5.0 mm（0.1 mm 步进）；电流保护阈值 0–1200 mA；启动过流延时与过流确认时间 0–2550 ms（10 ms 步进，0 表示首个过流采样即触发）；运行 PWM 默认 90%。
- 标定原始 ADC 为 0 时仍可作为有效端点值。
- 离线演示与自动化测试均不接触真实硬件；电机方向、限位、电流保护、近端起动能力与定位精度仍需在样机上实机确认。

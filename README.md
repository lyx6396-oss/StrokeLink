# StrokeLink

**StrokeLink** 是一款面向三端电位计行程控制板的 Windows 桌面上位机软件，通过串口完成实时行程监控、目标位置运动、设备标定、设备参数配置与串口帧监视。软件配套 `AP_Control_3Terminal` 固件（三端协议 V8），采用单窗口自绘界面，内置深色 / 浅色双主题，并支持无需硬件的离线演示模式。

当前版本 **1.1.0**

## 仓库内容

本仓库同时包含上位机与配套固件工程：

- **StrokeLink 上位机**（仓库根目录）：Windows 桌面上位机软件，本文档其余部分介绍的内容。
- **AP_Control_3Terminal 固件**（`AP_Control_3Terminal/`）：配套 STM32F030F4P6 三端控制板固件工程（GCC / Make + STM32F0 HAL），构建、烧录与协议说明见 [`AP_Control_3Terminal/README.md`](AP_Control_3Terminal/README.md)。

## 从 1.0.0 升级

请配套升级上位机和固件。V8 将遥测和标定数据的距离单位由 0.1 mm 改为 0.001 mm，旧版 V7 不能混用。上位机检测到协议不匹配时会禁用运动及标定。

升级时请备份原参数并保留 Flash 末尾的 1 KiB 参数页。新固件在 RAM 中迁移有效的三端 V1 至 V4 参数。核对总行程、方向、保护参数和标定表后，在“设备参数”页选择“保存到控制板”写入 V5。旧固件无法直接读取 V5。若旧 V1 表满 250 个点，迁移时保留首尾，省略倒数第二个点。

位置、目标和参数均以 1 µm 为最小单位。日常界面按毫米显示两位小数，输入或移动光标时可以编辑第三位。例如输入 `12.345`，界面显示 `12.35 mm`，控制板仍接收 `12.345`。手动输入的毫米值最多 3 位小数。串口监视器保留原始帧。

## 功能特性

### 实时行程控制

- 实时显示当前位置、目标位置、偏差、ADC 原始值、估算电流、运动状态与行程进度
- 实时趋势模块（Sparkline）显示最近位置采样，标尺随已应用的总行程变化
- 行程进度条支持点击或拖动设定目标，同时标示当前位置与目标位置
- 目标位置输入框与“移动到目标位置”左右同排，快捷点位分别取起点、当前行程的一半和终点。中点落在半微米时向上取整。点击只填写目标，点击移动或按 Enter 才执行
- 支持目标位置运动、按住伸出 / 缩回点动（松开、失焦自动停止）、急停与清除故障
- 位置反馈异常时，标题栏显示“⚠ 位置反馈无效”警示胶囊，底部显示对应提示或故障说明
- 遥测超时（超过 1.2 s）自动发送 `STOP` 并禁止运动与标定

### 设备标定

- 固定顶部录入区 + 固定底部操作栏，仅标定表数据区内部滚动（超过 6 行时）
- “测量该位置 ADC”可直接采样，无需预填位置。确认页用返回的平均 ADC 和当前有效的缩回端、伸出端线性估算位置，包含已采集但尚未保存的端点。ADC 可以反向变化，也可以为零。缺少任一端点时默认 0.00 mm
- 标定位置可改成尺量值。测量和手动增加点位遇到相同位置时，先显示新旧 ADC，确认后只更新该行。重新输入表中显示的两位小数会保留该点原有的微米位置。取消、数据冲突或中途断连都不会执行该次覆盖
- 位置按升序排列，相邻至少相隔 0.50 mm，ADC 单调且相邻至少相差 8 码，两端至少相差 100 码。标定表上限仍为 249 个点，满表可更新已有行
- 标定表新增、编辑、采集、测点、软删除与撤销均先写入本地草稿，点击“保存到控制板”后才写入控制板 Flash
- 行内操作区：已修改 / 新增行显示恢复“↺”与删除“🗑”；删除后进入软删除态，可原地撤销；保存失败时保留本地草稿与待删除标记以便重试
- 串口握手成功（收到 `READY_3PIN_V8`）或切换到离线演示时，自动读取一次控制板标定表并刷新列表
- “清空标定”需二次确认，确认后仅做全行软删除，仍需保存才会写入控制板

### 设备参数

- 手风琴分组：位置参数 / 运动参数 / 电流保护，默认展开位置参数，切换分组时自动收起其余组
- 可配置总行程、运行 PWM、接近距离、接近 PWM、到位容差、电流阈值、启动过流延时、过流确认时间与电机方向反转
- 可选择“应用（临时生效）”试用参数，也可直接“应用并保存”。只发送变动的参数，收到每项成功应答后再写入 Flash
- 更改总行程会清空原标定，需要确认。其他参数修改不会刷新标定表或覆盖本地标定草稿。存在标定草稿时，先保存或撤销标定修改，再永久保存参数

### 串口监视

- 记录实际收发的原始串口帧，显示时间戳、帧方向与数量
- 支持暂停显示与清空记录
- 串口每 20 ms 轮询一次，按行解析遥测帧、标定表帧与应答帧；非法帧会被丢弃并触发保护

### 界面与交互

- **单窗口零子控件**：整个界面只有一个主窗体、一个 HWND、0 个 WinForms 子控件；所有按钮、输入框、下拉弹层、Toggle 开关、确认面板与滚动条均在单块 32bpp PArgb 内存位图上由 GDI+ 自绘，再通过 `UpdateLayeredWindow` 原子提交整帧
- **无边框圆角窗口**：22 px 抗锯齿圆角与柔和阴影逐像素 Alpha 绘制；支持标题拖动、双击最大化、八方向边缘 / 四角缩放，以及右上角最小化 / 最大化 / 关闭
- **高 DPI 矢量缩放**：`SetProcessDPIAware()` + `AutoScaleMode.None`，以 1120×680 逻辑基准通过 `ScaleTransform` 全局等比缩放，窗口放大时字体、圆角、图标与控件保持矢量清晰
- **Chrome 中性色阶双主题**：深色为默认主题，可一键切换浅色；浅色主操作使用 Chrome 蓝 `#0B57D0`，深色实心主操作使用 `#8AB4F8` 浅蓝底 + 深色字
- 输入框与表格单元格全选时以 1.8 秒周期缓慢变亮、变暗。支持 Tab 切换、回车提交及 Ctrl+C / V，Esc 仍执行急停并关闭弹层
- 按钮悬停时在 150 ms 内轻微放大，保持原点击区域。切换工具页使用 190 ms 的滑动指示和淡入过渡。系统关闭动画或开启高对比度时会停用动效
- 33 ms 定时器按需重绘，动画结束后停止请求额外帧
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
- 连接后客户端发送 `PING`，要求控制板返回 `READY_3PIN_V8`，遥测帧版本号为 `8`
- 固件版本不匹配、遥测超时、位置无效或控制板保护故障时，软件会限制相应操作

### 主要指令

| 指令 | 说明 |
| --- | --- |
| `PING` / `STATUS` | 握手 / 查询状态，应答 `A,OK,READY_3PIN_V8` |
| `MOVE <mm>` | 移动到目标位置，等待 `MOVE_ACCEPTED` 应答 |
| `JOG EXTEND` / `JOG RETRACT` | 按住伸出 / 缩回，松开或失焦后发送 `STOP` |
| `STOP` | 立即停止 |
| `CLEAR_FAULT` | 清除故障，等待 `FAULT_CLEARED` 应答 |
| `CAL_LIST` | 读取标定表，返回 `C,<数量>,<位置µm>,<ADC>,...` |
| `CAL_MEASURE <mm>` | 位置参数作为请求标记，返回 `A,OK,CAL_MEASURED,<标记µm>,<平均ADC>,<最低ADC>,<最高ADC>` |
| `CAL_SET <mm> <adc>` / `CAL_EDIT` / `CAL_DELETE` | 新增 / 修改 / 删除标定点 |
| `CAL_CLEAR` | 清空标定 |
| `SET SPAN` / `SPEED` / `APPROACH` / `TOL` / `LIMIT` / `STARTUP_DELAY` / `OVERCURRENT_CONFIRM` / `INVERT <值>` | 修改设备参数 |
| `SAVE` | 保存到控制板 Flash，应答 `SAVED` |

### 遥测帧

`T,raw,pos_um,target_um,state,status,fault,current_ma,mask,span_um,speed,tolerance_um,limit_ma,invert,8,count,dirty,capacity,near_um,near_duty,startup_delay_ms,overcurrent_confirm_ms`

共 22 个字段，第 15 个字段为协议版本（必须为 `8`）。完整字段含义与校验规则见 [`Protocol.cs`](Protocol.cs)。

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

### 固件宿主测试

在 Linux 或 WSL 中使用 GCC 和 Make 运行 `make -C tests/firmware check`。测试编译实际的 `control.c`，用模拟 HAL 验证命令解析、正反向 ADC 分段插值、满表增改、参数迁移、Flash 校验和运动保护。实际固件构建与目标芯片要求见 [固件说明](AP_Control_3Terminal/README.md)。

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
- 总行程为 1–500 mm，接近距离为 0.001–10 mm，到位容差为 0–5 mm，距离步进均为 0.001 mm。运行和接近 PWM 均为 25–100%。三端固件出厂运行 PWM 为 35%，接近距离和 PWM 为 3 mm / 60%。离线演示采用 90% 和 75%
- 电流保护阈值为 0–1200 mA。启动过流延时与过流确认时间为 0–2550 ms，步进 10 ms。过流确认时间为 0 时，首个过流采样即触发
- 0.001 mm 表示数值分辨率。实际可分辨的位移受 ADC 有效码数、传感器噪声和机构回差限制。50 mm 行程即使覆盖 4095 个 ADC 间隔，每码仍约为 0.0122 mm。请根据实测重复性设定到位容差
- 标定原始 ADC 为 0 时仍可作为有效端点值。
- 离线演示与自动化测试均不接触真实硬件；电机方向、限位、电流保护、近端起动能力与定位精度仍需在样机上实机确认。

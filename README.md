# StrokeLink

**StrokeLink** 是一款面向三端电位计行程控制板的 Windows 桌面上位机软件，与本仓库内的 **`AP_Control_3Terminal`** STM32F030F4P6 固件配套使用，通过串口完成实时行程监控、目标位置闭环运动、设备标定、3×3 设备参数矩阵配置与串口帧监视。上位机采用零子控件单窗口 GDI+ 自绘画布（`WS_EX_LAYERED`），内置深色 / 浅色双主题，并支持无需硬件的离线演示模式。

当前同步发布版本：**`1.0.6`**。完整版本演进见 [CHANGELOG.md](CHANGELOG.md)，固件硬件电路与烧录说明见 [`AP_Control_3Terminal/README.md`](AP_Control_3Terminal/README.md)。

## 版本与协议标识说明

为避免产品版本与底层协议、Flash 数据格式代号混淆，全仓统一采用以下三级标识：

| 维度 | 当前标识 | 作用与范围 |
| --- | --- | --- |
| **产品版本** | **`1.0.6`** | 上位机（`Program.cs` `AppInfo.Version` / 程序集 `1.0.6.0`）与固件（`FIRMWARE_VERSION "1.0.6"`）同步语义化版本号；界面右下角状态胶囊仅展示此版本号 |
| **通信协议** | **`Protocol Rev 8`** | 三端串口协议第 8 版（握手应答 `READY_3PIN_V8`，22 字段 `T` 遥测帧第 15 字段固定为 `8`；下行指令传小数 `mm`，上行帧回整数 `µm`） |
| **Flash 结构** | **`Layout Rev 5`** | STM32 `0x08003C00` 起始 `1 KiB` 参数页第 5 版（魔数 `"3POS"`，32 位单点打包最多 `249` 个标定点，上电支持在 RAM 中迁移旧 `Rev 1–4` 参数） |

## 仓库内容

- **StrokeLink 上位机**（仓库根目录）：Windows 桌面上位机软件源码、构建脚本 `build.ps1` 与自动化测试 `tests/`。
- **AP_Control_3Terminal 固件**（`AP_Control_3Terminal/`）：配套 STM32F030F4P6 三端控制板固件工程（GCC / Make + STM32F0 HAL）及宿主机单元测试 `tests/firmware/`。
- **持续集成与发版流水线**（`.github/workflows/ci.yml`）：双端自动编译、回归测试与标签自动打包发版。

## 升级与兼容性须知

请配套使用支持 **`Protocol Rev 8`** 的上位机（`1.0.5` / `1.0.6` 及以上）与 `AP_Control_3Terminal` 固件：

- `Protocol Rev 8` 将上行遥测与标定数据的距离单位由旧版 `0.1 mm` 升级为 **`0.001 mm`（`1 µm`）**，与早期 `1.0.0` Release（`Protocol Rev 7`）不能混用；上位机检测到协议不匹配时会自动锁定运动与标定功能。
- 升级固件时请保留芯片 Flash 末尾 `0x08003C00` 处的 `1 KiB` 参数页。新固件启动时会在 RAM 中无损校验并迁移旧三端 `Layout Rev 1–4` 参数（旧距离值自动 `× 100` 转为微米并标记 `Dirty = 1`；若旧 `Rev 1` 表满 250 点则保留首尾、略去倒数第二个点）。联机核对总行程、方向、保护参数和标定表无误后，点击“应用并保存”或“保存到控制板”即可正式写入 `Layout Rev 5`（写入后旧版固件无法直接回读）。
- 位置、目标和距离参数均以 `1 µm` 为最小内部单位。日常界面按毫米显示两位小数，聚焦编辑时支持输入最多 3 位小数（如输入 `12.345`，界面常规显示 `12.35 mm`，控制板精确接收并执行 `12.345 mm`）。

## 功能特性

### 实时行程控制

- 实时显示当前位置、目标位置、偏差、ADC 原始值、估算电流、运动状态与行程进度；四格仪表整合为一体式内凹读数舱，电流格底部带 `2 px` 动态负载指示条（达阈值 75% 转琥珀色，达 100% 转红）。
- 实时趋势图（Sparkline）显示最近位置采样，标尺随已应用的总行程自适应缩放。
- 左卡片黄金比例弹性排版：将“行程进度”轨道锚定在卡片高度约 49% 的垂直中心腰线，分隔上方监测读数区与下方运动控制区；支持点击或拖动进度条设定目标。
- 目标位置输入框与“移动到目标位置”同排对齐，提供起点、行程中点（奇微米向上取整）与终点三个快捷预设按钮（点击仅填入目标，按 `Enter` 或点移动按钮才执行）。
- 支持闭环目标运动、按住伸出 / 缩回点动（松开或窗口失焦自动发 `STOP`）、`Esc` 全局急停与保护故障清除。常态静默隐藏“位置反馈有效”与“清除故障”按钮；仅在异常或锁存故障时显示对应警示胶囊，故障清除确认后以 `320 ms` 缓出渐隐并释放热区。
- 遥测超时（超过 `1.2 s` 无有效帧）自动发送 `STOP` 并锁定运动与标定。

### 设备标定

- 固定顶部采点录入区 + 固定底部操作栏，仅中间标定表数据区在超过 6 行时启用自绘细滚动条滚动。
- “测量该位置 ADC”无需预填位置即可触发控制板连续 50 次采样去极值求平均；确认面板使用返回的平均 ADC 按**当前有效标定表（含未保存本地草稿点）执行多点分段线性插值**给出建议毫米值（与固件 `RefreshPosition` 解算完全同构，支持正反向单调 ADC 及 `raw = 0` 端点）。
- 遇到相同位置且 ADC 改变时弹出居中模态对比框展示新旧 ADC，相同 ADC 免弹窗直接提示未变化；重输显示的两位小数会自动保留该行原有的微米精度位。
- 几何约束双端一致：位置升序且相邻至少间隔 `0.50 mm`（`500 µm`），ADC 严格单调且相邻至少相差 `8` 码，首尾覆盖满量程时两端 ADC 差至少 `100` 码，最多存储 `249` 个标定点。
- 本地草稿与**事务级下发回滚保护**：新增、行内双击编辑、端点采集、软删除（分段删除线 + 原地撤销）均先暂存于本地草稿；点击“保存到控制板”时按 `CAL_CLEAR` → 逐点 `CAL_SET` → `SAVE` → `CAL_LIST` 串行提交。若 `CAL_CLEAR` 执行后中途发生指令拒绝或超时且串口在线，上位机会**自动回放原基线恢复控制板内存标定表**，同时保留本地草稿供修正重试。
- 三层标定表自愈同步：握手或板载重启后延迟 `100 ms` 首读、`350 ms` 超时自动重试（最多 4 次）、遥测自愈补读；后台 `16 KB` 环形字节流拼包后经 `BeginInvoke` 封送 UI 线程重算行缓存与滚动钳制；固件侧通过 `256 B` 非阻塞环形缓冲分片流式输出满表数据，杜绝丢包与控制循环阻塞。

### 设备参数（3×3 参数矩阵）

- 固定展开“位置参数 / 运动参数 / 电流保护”三个等高分组容器，每组 3 列等宽双行小卡（高 `64 px`、圆角 `12 px`），9 项参数一屏全览零滚动：
  - **位置参数**：实际总行程（`1–500 mm`）、接近减速距离（`0.001–10 mm`）、到位容差（`0–5 mm`）
  - **运动参数**：运行 PWM（`25–100%`）、接近 PWM（`25–100%`）、反转电机伸出方向（Toggle 开关）
  - **电流保护**：电流保护阈值估算（`0–1200 mA`）、启动过流延时（`0–2550 ms`，步进 `10 ms`）、持续过流确认时间（`0–2550 ms`，步进 `10 ms`）
- 单击数值小卡任意位置进入全选呼吸闪烁编辑态，`Tab` 在 9 项参数间顺序循环（聚焦布尔卡可按 `Space` / `Enter` 切换）；与板上值不一致的小卡右上角显示 `6 px` 琥珀色脏点并高亮描边。
- 支持“应用 (临时生效)”仅修改控制板 RAM 试用，或“应用并保存”按变动项应答后写入 Flash；修改总行程会提示确认清空旧标定表。

### 串口监视、行程运行诊断日志与界面架构

- **实时帧监视与伺服轨迹高亮**：实时记录收发原始帧、时间戳与帧计数，支持暂停显示与清空画面记录；自动高亮控制板输出的 `M,*` 实时伺服里程碑帧（`START` / `NEAR` / `BRAKE` / `SETTLE` / `CORR` / `DONE`）。
- **推杆行程全过程日志导出**：自动记录每次目标位置闭环运动（`MOVE`）的全生命周期——包含参数快照、起始/目标位置、进入接近减速区时刻、**首次制动停稳位置与初停偏差**、**逐次微脉冲纠偏明细表（模式、方向、PWM、脉宽 `ms`、纠偏停稳位置与单步位移）**、峰值/平均电流、ADC 变化区间及自动调参建议。点击串口监视页右上角 **“导出运动日志”**（或按快捷键 `Ctrl+L`）即可一键导出至 `logs\StrokeLink_MotionLog_<时间戳>.md` 诊断报告与配套 UTF-8 BOM `.csv` 轨迹表（可直接用 Excel / Python / VOFA+ 绘图分析；兼容 `M,*` 实时埋点与纯 `T` 帧状态重建）。
- **单窗口零子控件分层渲染**：全界面仅 1 个 `HWND`、0 个 WinForms 子控件，所有图元在 `32bpp PArgb` DIB 上绘制后经 `UpdateLayeredWindow` 原子呈现，支持高 DPI 等比矢量缩放（`1120×680` 逻辑画布）、深浅双主题切换、按钮悬停 `1.028x`（行内图标 `1.08x`）/ 按压 `0.98x` 中心缩放动效及防切边裁剪出血。
- **离线演示模式**：在顶部串口下拉框选择“离线演示”，无需连接硬件即可体验完整交互。

## 环境要求与构建

- Windows 10 / 11（x64），PowerShell 5.1+
- 系统自带 .NET Framework 4.x（直接调用 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，无需安装 Visual Studio 或额外 SDK）

在仓库根目录执行：

```powershell
# 默认编译并更新本地可执行文件 bin\StrokeLink.exe
.\build.ps1

# 生成带版本号的独立归档可执行文件
.\build.ps1 -OutputName StrokeLink-1.0.6.exe
```

## 运行与命令行参数

```powershell
.\bin\StrokeLink.exe              # 正常启动（默认深色主题）
.\bin\StrokeLink.exe --light      # 浅色主题启动
.\bin\StrokeLink.exe --demo       # 离线演示模式
```

| 参数 | 说明 |
| --- | --- |
| `--demo` | 以离线演示模式启动 |
| `--light` | 以浅色主题启动 |
| `--snapshot <文件> [宽 高]` | 无窗口静默渲染界面截图 PNG（默认 `1136×696`） |
| `--settings` / `--monitor` | 截图时切换到“设备参数”或“串口监视”页 |
| `--motion` / `--current` | 截图时定位到“运动参数”或“电流保护”分组 |
| `--maximized` | 截图时按最大化直角无边距状态渲染 |

## 硬件连接与通信协议（`Protocol Rev 8`）

- **串口连接**：USB-TTL（`3.3V TTL`）交叉连接控制板 `TX`、`RX` 并共地 `GND`，参数 `115200 8N1`。
- **握手与安全门禁**：连接后发送 `PING`，控制板返回 `A,OK,READY_3PIN_V8`；固件启用 `IWDG` 独立看门狗（`~300 ms` 超时），若发生看门狗复位上电会额外输出 `I,WATCHDOG_RESET`。

### 主要串口指令

| 指令 | 说明 |
| --- | --- |
| `PING` / `STATUS` | 握手 / 查询就绪状态，返回 `A,OK,READY_3PIN_V8` |
| `VERSION` | 查询固件版本与协议/存储代数，返回 `A,OK,VERSION,1.0.6,PROTOCOL_V8,FLASH_V5` |
| `MOVE <mm>` | 闭环移动到目标位置（最多 3 位小数），返回 `A,OK,MOVE_ACCEPTED` |
| `JOG EXTEND` / `JOG RETRACT` | 租约式点动伸出 / 缩回（`350 ms` 续租，松开后发 `STOP`） |
| `STOP` | 立即停止电机驱动或中止采点 |
| `CLEAR_FAULT` | 清除锁存保护故障，返回 `A,OK,FAULT_CLEARED` |
| `CAL_LIST` | 非阻塞分片流式输出 `C,<数量>,<位置µm>,<ADC>,...` 及 `A,OK,CAL_LIST` |
| `CAL_MEASURE <mm>` | 采集 50 组稳定样本去极值求均值，返回 `A,OK,CAL_MEASURED,<标记µm>,<均值>,<最低>,<最高>` |
| `CAL_SET <mm> <adc>` / `CAL_EDIT` / `CAL_DELETE` | 新增或覆盖 / 修改位置与 ADC / 删除单个标定点 |
| `CAL_CLEAR` | 清空控制板 RAM 中的标定表 |
| `SET SPAN` / `SPEED` / `APPROACH` / `TOL` / `LIMIT` / `STARTUP_DELAY` / `OVERCURRENT_CONFIRM` / `INVERT` | 修改对应运行与保护参数 |
| `SET TRACE 0\|1` | 开关 `M,*` 实时伺服里程碑轨迹帧输出（上电默认 `1` 开启） |
| `SAVE` | 静止状态下将 RAM 参数与标定表写入 Flash `Layout Rev 5`，返回 `A,OK,SAVED` |

### 22 字段遥测帧（`100 ms` 周期）

```text
T,raw,pos_um,target_um,state,status,fault,current_ma,mask,span_um,speed,tolerance_um,limit_ma,invert,8,count,dirty,capacity,near_um,near_duty,startup_delay_ms,overcurrent_confirm_ms
```

- `state`：`IDLE` / `MOVE` / `SETTLE` / `JOG_EXT` / `JOG_RET`
- `status`：`OK` / `TARGET_REACHED` / `UNCALIBRATED` / `SENSOR_INVALID` / `ADC_ERROR`
- `fault`：`NONE` / `OVERCURRENT` / `STALL` / `MOVE_TIMEOUT` / `POSITION_UNSTABLE`

## 自动化测试

```powershell
# Windows：编译并运行上位机无硬件全量回归测试（输出至 verification\canvas_tests.exe）
.\tests\run-tests.ps1
```

```bash
# Linux / WSL：使用 GCC + UBSan 编译真实固件 control.c 运行宿主机单元测试
make -C tests/firmware check
```

## 项目结构

| 路径 | 说明 |
| --- | --- |
| `AP_Control_3Terminal/` | STM32F030F4P6 三端控制板固件工程（详见其 `README.md`） |
| `.github/workflows/ci.yml` | 常驻双端构建、自动化测试与标签自动发版流水线 |
| `Program.cs` | 上位机入口、命令行快照模式与唯一版本号定义 `AppInfo.Version` |
| `Protocol.cs` | `Protocol Rev 8` 距离换算、22 字段遥测帧与标定表解析校验 |
| `CanvasHost.cs` | `WS_EX_LAYERED` 无边框分层窗口宿主、`UpdateLayeredWindow` 呈现与边缘缩放命中 |
| `CanvasLogic.cs` | 串口环形流拼包、命令队列、标定草稿与失败自动 RAM 回滚、分段线性插值及离线演示 |
| `CanvasUi.cs` | `1120×680` 逻辑布局、命中测试、键鼠事件分发与平滑缩放过渡计算 |
| `CanvasPaint.cs` | 顶栏、左卡片行程仪表、Sparkline 波形、状态栏与局部缩放变换绘制 |
| `CanvasDrawers.cs` | 右侧标定表、3×3 参数矩阵、串口监视抽屉与模态确认弹窗绘制 |
| `CanvasTheme.cs` | 深浅双主题色板、字体缓存与矢量图标绘制原语 |
| `build.ps1` | 调用系统 .NET Framework 4.x `csc.exe` 编译 `bin\StrokeLink.exe` |
| `CHANGELOG.md` | 全仓唯一对外版本变更台账 |
| `tests/` | 上位机 `CanvasTests.cs`、`run-tests.ps1` 及固件宿主机测试 `tests/firmware/` |

## 说明与限制

- 本软件与固件专用于三端电位计行程控制板，不可与两线 Demo 控制板或客户端混用。
- `0.001 mm`（`1 µm`）为协议传输、插值运算与 Flash 存储的数值分辨率；实际机械定位精度取决于 12 位 ADC 有效跨度、传感器噪声与传动回差（例如 `50 mm` 行程占满 `4095` 码时每码约 `0.0122 mm`），请按实测机械重复性合理设置到位容差。
- 固件出厂默认运行 PWM 为 `35%`、接近距离与接近 PWM 为 `3 mm / 60%`（离线演示模式为便于界面观察默认采用 `90% / 75%`）。

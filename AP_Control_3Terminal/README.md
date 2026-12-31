# AP_Control_3Terminal

STM32F030F4P6（16 KB Flash / 4 KB SRAM）三端位置传感器行程控制板固件工程。

- **当前固件版本**：**`1.1.1`**（定义于 `Core/Inc/control.h` `FIRMWARE_VERSION`，与根目录 Windows 上位机 `StrokeLink 1.1.1` 同步发布）
- **串口通信协议**：**`Protocol Rev 8`**（握手应答 `A,OK,READY_3PIN_V8`，版本查询应答 `A,OK,VERSION,1.1.1,PROTOCOL_V8,FLASH_V5`）
- **Flash 参数页格式**：**`Layout Rev 5`**（位于末尾 1 KiB 页 `0x08003C00`，魔数 `"3POS"`）

本工程从早期两线 Demo 控制状态机独立派生，拥有独立的源码、参数页布局和串口协议；请勿将本工程生成的固件烧录到两线 `AP_Control` Demo 板，也不要使用两线客户端或旧版 `Protocol Rev 7`（`1.0.0`）上位机连接本板。

## 三端采样输入与闭环保护

板级连接关系：`J3.1 = POT_A`、`J3.2 = POS_RAW`、`J3.3 = POT_B`；`R1` 从 `3.3V` 激励 `POT_A`，`R2` 将 `POT_B` 下拉至 `GND`；`POS_RAW` 经 `R3` 接 `POS_ADC`，`C9` 滤波，`R12 = 1MΩ` 弱下拉，由 MCU `PA0`（`ADC_IN0`）采样位置、`PA1`（`ADC_IN1`）采样电流。

实测 FPC 的 AB 分压轨约 `10kΩ`、C 滑片引出轨约 `150Ω`；板上 `R1 = R2 = R3 = 1kΩ`、`C9 = 10nF`、`R12 = 1MΩ`。按 `3.3V` 供电估算，分压轨电流约 `0.275 mA`，AB 两端电压约 `0.275V` 至 `3.025V`；高阻 ADC 输入下 C 轨 `150Ω` 不参与分压，固件统一按实测标定点做单调分段线性插值。

- **合法采样范围**：`0..4095` 全部可作为标定点（`raw = 0` 可作为合法机械端点）。
- **断线与卡滞反馈诊断**：绝对位置闭环运动（`MOVE`）期间若连续 `1.5 s` 未观察到至少 `6` 个 ADC 码的位置变化，电流达到与限流联动的堵转门限（`clamp(currentLimitMa × 3/4, 60, 400) mA` 持续 `600 ms`）优先锁存 `STALL` 堵转故障；否则停止绝对定位并置 `SENSOR_INVALID`，可通过点动脱困或 `CLEAR_FAULT` 解除锁存。过流保护同时具备 ADC 满量程饱和兜底（`raw >= 4090` 时即使 `LIMIT > 825 mA` 仍强制触发 `OVERCURRENT`）。
- **四级抗毛刺亚码值 ADC 滤波管线（`0.01 mm` 稳态锁定 + 低行程抗波动）**：寄存器级 `16x` 快速突发超采样（剔除最高 2 个与最低 2 个极值后对中间 12 点做 `Q8` 亚码值累加，并检测 `max2 - min2 > 48` 突发展宽抑制碳膜弹跳）→ `3` 点时域中值滤波 + 分态物理斜率门限（`MOVE` 16 码 / `SETTLE` 8 码）+ `8` 拍（`80 ms`）越界连续确认消抖 → 动静双速自适应 `Q8` IIR 低通 + 施密特滞回锁 → 全 32 位 `Q4`（`1/16` LSB）亚码值分段线性插值。
- **三段式自适应混合伺服定位算法（`0.01 mm` 级防回差优化）**：采用 **接近区动静分离减速斜坡（运行期平滑降至 `22%` 动摩擦爬行，静止起步保持 `34%` 防卡死下限）+ 方向自适应 `1 ms` 亚节拍预测短接制动（`7/8` 平滑自学习 + `60 ms` H 桥双高短接制动）+ 同向小偏差温和定时微脉冲（`< 80 µm` 禁用闭环强破除，杜绝 `+40..128 µm` 反向飞冲）+ 换向确认回差自动 CNC 回退重进（后退 `0.75 mm` 消除齿轮空程后再单向精准收口）**；停稳窗口延长 `shift = 2` 快速滤波至 `180 ms`（`MICRO_SETTLE_MS = 190 ms`）并加入 `2 µm` 入容差滞回锁，彻底消除停稳后 IIR 尾漂误触发纠偏。出厂默认接近参数同步调优为 `2.00 mm @ 45%`。
- **异常安全与硬件看门狗（`IWDG`）**：上电早期由 `MX_GPIO_Init()` 主动将 `PA6`/`PA7` 拉低杜绝浮空；`Error_Handler` / `HardFault_Handler` / `NMI_Handler` 入口立即关闭 `TIM3` 并拉低 H 桥输入脚；启用寄存器级独立看门狗（`LSI / 32`，重载 `375`，标称超时约 `300 ms`），`DBGMCU_APB1_FZ_DBG_IWDG_STOP` 便于调试；若发生看门狗复位则在 `A,OK,BOOT` 后输出 `I,WATCHDOG_RESET`。
- **生产零 HAL 体积架构**：生产构建（`SERIAL_DIAGNOSTIC=0`）采用纯 CMSIS 寄存器驱动（时钟 / SysTick / NVIC / GPIO / ADC / TIM3 / USART1 / Flash 擦写）配合 `-Oz -flto`，跳过全部 HAL `.c` 编译单元以严守 STM32F030F4P6 `15 KiB` 代码 Flash 预算；`SERIAL_DIAGNOSTIC=1` 串口诊断固件保留完整 HAL 驱动。

## 工程结构与构建

- `AP_Control_3Terminal.ioc`：STM32CubeMX 外设配置。
- `Core/`：外设初始化、非阻塞串口收发、闭环控制状态机与 Flash 存储代码（`Core/Src/` 启用 `-Wall -Wextra -Werror` 零警告门禁）。
- `Drivers/`：STM32CubeF0 CMSIS 头文件与诊断构建使用的 STM32F0 HAL 驱动库。
- `Makefile`、`build.ps1`：构建正式控制固件 `build/AP_Control_3Terminal.elf/.hex/.bin`（链接脚本 `STM32F030XX_FLASH.ld` 严格限制代码区为前 `15 KiB`，保护末尾 `1 KiB` 参数页）。
- `flash.ps1`：通过 STM32CubeProgrammer CLI（ST-Link / SWD）烧录正式固件。
- `build-serial-test.ps1`、`flash-serial-test.ps1`：按 `SERIAL_DIAGNOSTIC` 条件编译并烧录串口与 ADC 联调诊断固件（禁用电机 PWM 输出）。

Windows 下默认从 `C:\ST\STM32CubeCLT_1.22.0` 查找 GNU Arm 工具链与 Make（可通过 `-ToolchainRoot` 指定其他路径）：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Rebuild
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\flash.ps1 -DryRun
```

Linux / WSL 或 CI 环境下可直接使用 `arm-none-eabi-gcc` 构建并运行宿主机单元测试：

```bash
make -C ../tests/firmware check
make -C . clean && make -C . DEBUG=0
```

首次实板上电请先断开电机负载，确认 `J3` 分压极性、原始 ADC 端点变化方向、限流保护与急停响应正常后再接入执行器联调。

## 串口协议（`Protocol Rev 8`）与非阻塞传输

UART 参数为 `115200 8N1`（`3.3V TTL`）：

- **非阻塞收发架构**：接收端采用 `64 B` `RXNEIE` 中断环形缓冲；发送端适配 `4 KB` SRAM 采用 **`256 B` `TXEIE` 中断环形缓冲**。`CAL_LIST` 读取满表（最多 249 点，约 `3.0 KB`）时通过主循环分片流式状态机异步填充发送缓冲，流式输出期间自动暂缓穿插 `T` 遥测帧避免混帧，确保 `10 ms` ADC 采样、闭环控制与过流保护零阻塞。
- **距离单位约定**：下行命令中的距离参数使用**小数毫米（`mm`）**，支持整数或 `1–3` 位小数（超出 3 位小数直接拒绝）；控制板上行返回的遥测、标定表与测点结果统一使用**整数微米（`µm`）**（如 `12345` 表示 `12.345 mm`，不可用时为 `-1`）。

| 指令示例 | 说明 |
| --- | --- |
| `PING` / `STATUS` | 返回 `A,OK,READY_3PIN_V8` |
| `VERSION` | 返回 `A,OK,VERSION,1.1.1,PROTOCOL_V8,FLASH_V5` |
| `SET SPAN 100.125` | 设置总行程 `1..500 mm`（行程改变时自动清空当前标定表） |
| `SET TOL 0.025` | 设置到位容差 `0..5 mm` |
| `SET APPROACH 2.505 55` | 设置接近减速距离 `0.001..10 mm` 与接近 PWM `25..100%` |
| `MOVE 12.345` | 闭环移动到已标定行程内的目标位置 |
| `CAL_SET 12.345 1300` | 在 `12.345 mm` 处新增或更新 ADC 原始码为 `1300` 的标定点 |
| `CAL_MEASURE 12.345` | 静止态采集 50 组样本，剔除单个最高与最低极值后返回均值与波动上下界 |

上行报文格式（含默认开启的 `M,*` 实时伺服运动轨迹帧，可通过 `SET TRACE 0|1` 开关）：

```text
T,raw,pos_um,target_um,state,status,fault,current_ma,mask,span_um,speed,tolerance_um,limit_ma,invert,8,count,dirty,capacity,near_um,near_duty,startup_delay_ms,overcurrent_confirm_ms
C,count,pos_um,raw,...
A,OK,CAL_MEASURED,pos_um,raw,low,high
M,START,elapsed_ms,start_um,target_um,err_um,raw
M,NEAR,elapsed_ms,pos_um,err_um,duty_pct,vel_um_s
M,BRAKE,elapsed_ms,attempt,pos_um,err_um,lead_um
M,SETTLE,elapsed_ms,attempt,pos_um,err_um,raw
M,CORR,elapsed_ms,attempt,P|C,dir_sign,duty_pct,pulse_ms,pos_um,err_um
M,DONE,elapsed_ms,final_pos_um,final_err_um,corr_count,reason
```

## Flash 参数结构（`Layout Rev 5`）与旧版迁移

参数页位于 `0x08003C00` 起始的 `1 KiB` Flash 页（`24 B` 头部 + `249 × 4 B` 标定点 + `2 B` 填充 + `2 B` 循环异或校验和）：

- 每个标定点打包为 1 个 `uint32_t`：`bit 0..18` 存储微米位置（`0..500000 µm`），`bit 19..30` 存储 12 位 ADC（`0..4095`），`bit 31` 预留为 `0`。
- 标定表按位置严格升序，ADC 支持正向或反向严格单调；相邻点位置差 `>= 500 µm` 且 `|Δraw| >= 8`，首尾覆盖 `0..Span` 时 `|last.Raw - first.Raw| >= 100`。
- **RAM 无损迁移**：启动时若检测到有效的旧三端 `Layout Rev 1–4` 参数页，固件会在 RAM 中将 `0.1 mm` 字段乘以 `100` 转为微米并置 `Dirty = 1`（不自动擦写 Flash；旧 `Rev 1` 满 250 点时保留首尾并略去倒数第二点）。确认参数与标定表无误后发送 `SAVE` 即可持久化为 `Layout Rev 5`。

## 验证边界

`0.001 mm` 是指令、内部插值与 Flash 存储的数值分辨率；实际物理重复定位精度受 12 位 ADC 有效跨度、电源/滑片噪声及机构回差限制（例如 `50 mm` 满行程对应 `4095` 码时每码约 `0.0122 mm`）。请根据样机实测重复性设定到位容差，过小的容差可能引发反复纠偏并触发 `POSITION_UNSTABLE` 保护。

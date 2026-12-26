# AP_Control_3Terminal

STM32F030F4P6 固件工程，面向独立三端位置传感器板。工程从 2pin Demo 的控制状态机派生，独立保存源码、构建产物、参数格式和串口协议；不要把本工程生成的 HEX 烧录到 `AP_Control` Demo 板，也不要用 2pin 上位机直接控制本板。

## 三端采样输入

板级连接关系：J3.1=`POT_A`、J3.2=`POS_RAW`、J3.3=`POT_B`；R1 从 3.3V 激励 POT_A，R2 将 POT_B 下拉到 GND；POS_RAW 经 R3 接 POS_ADC，C9 对 POS_ADC 做滤波，R12=1MΩ 为弱下拉。MCU PA0 采样 POS_ADC。

用户实测 FPC 的 AB 分压轨约 10kΩ，C 滑片引出轨约 150Ω。保存原理图中板上 R1、R2 均为 1kΩ，R3 为 1kΩ，C9 为 10nF，R12 为 1MΩ。按 3.3V 供电与 AB=10kΩ 标称值估算，分压轨电流约 0.275mA，AB 两端电压约 0.275V 至 3.025V。C 轨道的150Ω在高阻ADC输入下不会成为位置分压电阻。该阻值不会改变固件换算方式，位置仍使用端点/中间点实测 ADC raw 标定。

固件将 ADC 0..4095 全部作为可采样值，**raw=0 可以是合法的机械端点**。安装传感器后需重新采集机械缩回端和伸出端，不能继承 2pin Demo 的标定数据。端点及中间标定点可使用同一组 `CAL_MIN`、`CAL_MAX`、`CAL_POINT`、`CAL_SET`、`CAL_EDIT`、`CAL_DELETE` 命令；位置映射使用单调标定点分段线性插值。

如果已标定的绝对位置运动期间 1.5 秒没有观察到足够的 ADC 码变化，固件停止绝对运动并报告 `SENSOR_INVALID`，保留受限电流保护及有租约的 JOG 作为恢复方式。停机后只要读数在标定窗口内且相对触发故障时变化至少 6 码，就清除反馈故障并恢复位置显示；不会自动重启电机。高电流且无位置进展仍先按堵转故障处理。R12 弱下拉会使断开的 POS_RAW 靠近 GND；若机械端点本身也读到 0，静止状态下两种情况无法仅凭单次 ADC 读数区分，必须以运动中的反馈变化诊断。1.5 秒是首版软件门限，样机上仍需验证是否适合实际速度。

逻辑伸出驱动 PA7/PWM_B，逻辑回缩驱动 PA6/PWM_A。出厂默认行程为 50 mm，运行 PWM 为 35%，接近距离为 3 mm，接近 PWM 为 60%，到位容差为 0.5 mm。进入接近距离后使用固定连续 PWM，进入容差范围后复核停稳状态。点动时距已标定端点 0.2 mm 内停止，停稳复核仍保留 0.2 mm 回差。

## 工程与构建

- `AP_Control_3Terminal.ioc`：CubeMX 配置。
- `Core/`：外设初始化、控制状态机、三端传感器适配代码。
- `Drivers/`：STM32F0 HAL 和 CMSIS 依赖（仅保留构建所需文件）。
- `Makefile`、`build.ps1`：构建 `build/AP_Control_3Terminal.elf/.hex/.bin`。
- `flash.ps1`：通过 STM32CubeProgrammer CLI 使用 ST-Link/SWD 烧录三端固件。
- `build-serial-test.ps1`、`flash-serial-test.ps1`：构建并烧录串口自检诊断固件（电机输出禁用）。

默认从 `C:\ST\STM32CubeCLT_1.22.0` 查找 GNU Arm 工具链、Make 和 STM32CubeProgrammer。路径不同时使用 `-ToolchainRoot`：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Rebuild
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\flash.ps1 -DryRun
```

编译通过不代表已烧录或通过实板测试。首次上电应先断开电机，检查 J3 电压和 raw 端点，再确认串口方向、端点标定与故障行为。

## 三端协议 V8

UART 使用 115200、8N1、3.3 V TTL。`PING` 和 `STATUS` 均返回 `A,OK,READY_3PIN_V8`。请同时更新 StrokeLink 和控制板固件。V7 的距离字段按 0.1 mm 编码，V8 按 0.001 mm 编码，两者相差 100 倍。

上位机发送的距离参数仍以 **mm** 为单位，支持整数和 1 至 3 位小数。多余小数位会被拒绝。

| 指令示例 | 说明 |
| --- | --- |
| `SET SPAN 100.125` | 总行程为 1 至 500 mm。更改行程会清除当前标定表 |
| `SET TOL 0.025` | 到位容差为 0 至 5 mm |
| `SET APPROACH 2.505 55` | 接近距离为 0.001 至 10 mm，PWM 为 25% 至 100% |
| `MOVE 12.345` | 目标位置必须在已标定的行程内 |
| `CAL_SET 12.345 1300` | 在 12.345 mm 处新增或更新 ADC 为 1300 的点 |
| `CAL_MEASURE 12.345` | 采集 50 个稳定样本，去除最高值与最低值各一次后求平均。测量不会直接写入标定表 |

控制板返回的距离字段均为**整数微米**，例如 12345 表示 12.345 mm。遥测位置或目标不可用时仍为 `-1`。标定表按位置递增，ADC 可正向或反向单调变化，相邻点至少间隔 500 µm 和 8 个 ADC 码。两端 ADC 之差的绝对值至少为 100。

```text
T,raw,pos_um,target_um,state,status,fault,current_ma,mask,span_um,speed,tolerance_um,limit_ma,invert,8,count,dirty,capacity,near_um,near_duty,startup_delay_ms,overcurrent_confirm_ms
C,count,pos_um,raw,...
A,OK,CAL_MEASURED,pos_um,raw,low,high
```

## 标定和参数迁移

参数格式 V5 继续使用 `0x08003C00` 起始的 1 KiB Flash 页，最多保存 249 个标定点。每个点占 32 位，低 19 位保存位置（µm），随后 12 位保存 ADC，最高位预留。端点 ADC 从首尾标定点读取。

升级时保留原参数页。固件启动时会校验三端 V1 至 V4 参数，在 RAM 中将旧距离值乘以 100，并标记为未保存。旧 V1 表若有 250 个点，会略去倒数第二个点并保留两端。旧记录缺少的选项沿用默认值。无效数据和两线 Demo 记录无法迁移，固件会使用默认参数和空标定表。

请先核对行程、方向、标定表及电流保护设置，确认后再执行 `SAVE`。保存会将参数页写为 V5，旧版固件无法直接读取。整片擦除也会擦除参数页。

## 验证边界

0.001 mm 是指令、内部计算和存储的分辨率。实际定位能力受 12 位 ADC、可用码数、噪声和传动机构影响。例如 50 mm 行程即使占满 4095 个 ADC 间隔，每码也约为 0.0122 mm。请依据实测重复性设置到位容差，过小的容差可能导致反复修正并触发 `POSITION_UNSTABLE`。

传感器轨道阻值为实测值，当前 ADC 端点 raw、电压变化方向、全行程单调性、机械重复性仍未实测回读。总线 12V、电流 660mA 保护、0V 端点噪声、断线诊断、近端参数实际效果、停位误差和掉电保存均需样机测试。

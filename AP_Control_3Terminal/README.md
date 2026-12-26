# AP_Control_3Terminal

STM32F030F4P6 固件工程，面向独立三端位置传感器板。工程从 2pin Demo 的控制状态机派生，独立保存源码、构建产物、参数格式和串口协议；不要把本工程生成的 HEX 烧录到 `AP_Control` Demo 板，也不要用 2pin 上位机直接控制本板。

## 三端采样输入

板级连接关系：J3.1=`POT_A`、J3.2=`POS_RAW`、J3.3=`POT_B`；R1 从 3.3V 激励 POT_A，R2 将 POT_B 下拉到 GND；POS_RAW 经 R3 接 POS_ADC，C9 对 POS_ADC 做滤波，R12=1MΩ 为弱下拉。MCU PA0 采样 POS_ADC。

用户实测 FPC 的 AB 分压轨约 10kΩ，C 滑片引出轨约 150Ω。保存原理图中板上 R1、R2 均为 1kΩ，R3 为 1kΩ，C9 为 10nF，R12 为 1MΩ。按 3.3V 供电与 AB=10kΩ 标称值估算，分压轨电流约 0.275mA，AB 两端电压约 0.275V 至 3.025V。C 轨道的150Ω在高阻ADC输入下不会成为位置分压电阻。该阻值不会改变固件换算方式，位置仍使用端点/中间点实测 ADC raw 标定。

固件将 ADC 0..4095 全部作为可采样值，**raw=0 可以是合法的机械端点**。安装传感器后需重新采集机械缩回端和伸出端，不能继承 2pin Demo 的标定数据。端点及中间标定点可使用同一组 `CAL_MIN`、`CAL_MAX`、`CAL_POINT`、`CAL_SET`、`CAL_EDIT`、`CAL_DELETE` 命令；位置映射使用单调标定点分段线性插值。

如果已标定的绝对位置运动期间 1.5 秒没有观察到足够的 ADC 码变化，固件停止绝对运动并报告 `SENSOR_INVALID`，保留受限电流保护及有租约的 JOG 作为恢复方式。停机后只要读数在标定窗口内且相对触发故障时变化至少 6 码，就清除反馈故障并恢复位置显示；不会自动重启电机。高电流且无位置进展仍先按堵转故障处理。R12 弱下拉会使断开的 POS_RAW 靠近 GND；若机械端点本身也读到 0，静止状态下两种情况无法仅凭单次 ADC 读数区分，必须以运动中的反馈变化诊断。1.5 秒是首版软件门限，样机上仍需验证是否适合实际速度。

逻辑伸出驱动PA7/PWM_B，逻辑回缩驱动PA6/PWM_A；接近距离和近端PWM由设置命令配置，默认3.0mm/60%，允许0.1–10.0mm与25–100%。进入配置距离内后使用固定连续PWM，停止容差内进入停稳复核。参数版本3迁移旧三端记录时填入上述默认值；满250点的旧V1表会略去一个内部点并保留端点。RAM迁移标记为未保存，需用户执行SAVE后持久化。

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

## 三端协议

UART 为 115200、8N1、3.3V TTL。`PING` / `STATUS` 返回 `READY_3PIN_V7`；周期 T 帧协议字段为 `7`，末尾包含接近距离（0.1 mm 单位）、近端 PWM、启动过流延时与过流确认时间字段。用 `SET APPROACH <距离mm> <PWM百分比>` 配置接近参数，例如 `SET APPROACH 2.5 55`。配套上位机为仓库根目录的 StrokeLink 上位机；两线版程序会拒绝此协议。

控制命令、标定表编辑、PWM 速度、Flash SAVE、点动租约、过流/堵转保护与两线版 Demo 的控制模型相同，但协议识别与 Flash 标定数据不兼容。参数使用独立 magic/version，拒绝加载两线 Demo 的校准端点。

## 验证边界

传感器轨道阻值为实测值，当前 ADC 端点 raw、电压变化方向、全行程单调性、机械重复性仍未实测回读。总线 12V、电流 660mA 保护、0V 端点噪声、断线诊断、近端参数实际效果、停位误差和掉电保存均需样机测试。

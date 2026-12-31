/* Compile the real control loop in this translation unit, including its private
   conversion and persistence functions. The host has no access to a board. */
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>

_Alignas(4) static uint8_t flash_page[1024];
#define PARAM_FLASH_ADDRESS ((uintptr_t)flash_page)
#include "control.c"

ADC_HandleTypeDef hadc;
TIM_HandleTypeDef htim3;
UART_HandleTypeDef huart1;
IWDG_TypeDef mock_iwdg;
RCC_TypeDef mock_rcc;
DBGMCU_TypeDef mock_dbgmcu;
static uint32_t ticks;
static char wire[8192];
static int unlocked, erase_count, corrupt_write;
static size_t written;

uint32_t HAL_GetTick(void) { return ticks; }
void Error_Handler(void) { abort(); }

static void drain_tx(void)
{
    huart1.ISR |= USART_ISR_TXE;
    while ((huart1.CR1 & USART_CR1_TXEIE) != 0U) {
        uint8_t before = g_txTail;
        Control_UartTxFromIsr();
        if (g_txTail != before) {
            size_t pos = strlen(wire);
            assert(pos + 1 < sizeof(wire));
            wire[pos] = (char)(huart1.TDR & 0xFFU);
            wire[pos + 1] = '\0';
        }
    }
}

HAL_StatusTypeDef HAL_FLASH_Unlock(void) { unlocked = 1; return HAL_OK; }
HAL_StatusTypeDef HAL_FLASH_Lock(void) { unlocked = 0; return HAL_OK; }
HAL_StatusTypeDef HAL_FLASHEx_Erase(FLASH_EraseInitTypeDef *erase, uint32_t *error)
{
    assert(unlocked && erase->TypeErase == FLASH_TYPEERASE_PAGES);
    assert(erase->PageAddress == PARAM_FLASH_ADDRESS && erase->NbPages == 1);
    erase_count++;
    written = 0;
    *error = 0;
    memset(flash_page, 0xff, sizeof(flash_page));
    return HAL_OK;
}

HAL_StatusTypeDef HAL_FLASH_Program(uint32_t type, uintptr_t address, uint64_t value)
{
    assert(unlocked && type == FLASH_TYPEPROGRAM_HALFWORD);
    assert(address == PARAM_FLASH_ADDRESS + written && written + 2 <= sizeof(flash_page));
    flash_page[written++] = (uint8_t)value;
    flash_page[written++] = (uint8_t)(value >> 8);
    if (corrupt_write && written == 42) flash_page[41] ^= 1;
    return HAL_OK;
}

static void expect_wire(const char *expected)
{
    drain_tx();
    if (strcmp(wire, expected)) {
        fprintf(stderr, "Expected [%s], received [%s]\n", expected, wire);
        exit(1);
    }
    wire[0] = '\0';
}

static void command(const char *line, const char *response)
{
    while (*line) Control_UartRxByteFromIsr((uint8_t)*line++);
    Control_UartRxByteFromIsr('\r');
    Control_UartRxByteFromIsr('\n');
    while (g_rxHead != g_rxTail || g_calListActive != 0U) {
        PumpCalibrationStream();
        drain_tx();
        ProcessUart();
        drain_tx();
    }
    expect_wire(response);
}

static void test_mm(void)
{
    static const char *invalid[] = {
        "", ".", ".1", "1.", "3..1", "-1", "+1", "1.0000", "1.2e3", "1 mm",
        "500.001", "500.999", "501", "999999999999999999999"
    };
    char text[16];
    int32_t value;
    for (int um = 0; um <= 500000; ++um) {
        snprintf(text, sizeof(text), "%d.%03d", um / 1000, um % 1000);
        assert(ParseMm(text, &value) && value == um);
    }
    assert(ParseMm("500", &value) && value == 500000);
    assert(ParseMm("12.3", &value) && value == 12300);
    assert(ParseMm("12.34", &value) && value == 12340);
    for (size_t i = 0; i < sizeof(invalid) / sizeof(*invalid); ++i)
        assert(!ParseMm(invalid[i], &value));
    puts("PASS ParseMm, every micrometre from 0 to 500 mm and invalid inputs");
}

static void test_interpolation(void)
{
    SetDefaults();
    g_parameters.spanUm = 500000;
    for (int descending = 0; descending <= 1; ++descending) {
        ClearCalibration();
        assert(!ApplyCalibrationPoint(0, 0, 0, descending ? 4095 : 0));
        assert(!ApplyCalibrationPoint(0, 0, 500000, descending ? 0 : 4095));
        for (int raw = 0; raw <= 4095; ++raw) {
            int64_t scaled = (descending ? 4095 - raw : raw) * INT64_C(500000);
            g_positionRaw = (uint16_t)raw;
            RefreshPosition();
            assert(g_sensorValid && g_positionUm == (scaled + 2047) / 4095);
        }
    }
    /* Round both half-micrometre cases up, then check the sensor margins. */
    const uint16_t raw[] = { 19, 20, 1200, 2200, 3000, 3980, 3981 };
    const int32_t expected[] = { -1, 0, 50001, 100001, 300001, 500000, -1 };
    for (int descending = 0; descending <= 1; ++descending) {
        ClearCalibration();
        assert(!ApplyCalibrationPoint(0, 0, 0, descending ? 3800 : 200));
        assert(!ApplyCalibrationPoint(0, 0, 100001, descending ? 1800 : 2200));
        assert(!ApplyCalibrationPoint(0, 0, 500000, descending ? 200 : 3800));
        for (size_t i = 0; i < sizeof(raw) / sizeof(*raw); ++i) {
            g_positionRaw = descending ? 4000 - raw[i] : raw[i];
            RefreshPosition();
            assert(g_positionUm == expected[i] && g_sensorValid == (expected[i] >= 0));
        }
    }
    puts("PASS all 4096 ADC codes in both directions, interpolation, rounding and limits");
}

static void test_table(void)
{
    SetDefaults();
    g_parameters.spanUm = 500000;
    CalibrationPoint extreme = PackPoint(500000, 4095);
    assert(sizeof(extreme) == 4 && PointPosition(extreme) == 500000 && PointRaw(extreme) == 4095);
    assert(!ApplyCalibrationPoint(0, 0, 0, 0));
    assert(!ApplyCalibrationPoint(0, 0, 500000, 4095));
    assert(!ApplyCalibrationPoint(0, 0, 500, 8));
    ControlParameters before = g_parameters;
    assert(!strcmp(ApplyCalibrationPoint(0, 0, 999, 20), "CAL_SPACING"));
    assert(!strcmp(ApplyCalibrationPoint(0, 0, 1000, 15), "CAL_SPACING"));
    assert(!strcmp(ApplyCalibrationPoint(0, 0, 1000, 0), "CAL_NON_MONOTONIC"));
    assert(!strcmp(ApplyCalibrationPoint(0, 0, 500001, 0), "CAL_POINT_RANGE"));
    assert(!strcmp(ApplyCalibrationPoint(0, 0, 1000, 4096), "CAL_POINT_RANGE"));
    assert(!strcmp(ApplyCalibrationPoint(1, 500, 0, 8), "CAL_POINT_EXISTS"));
    assert(memcmp(&before, &g_parameters, sizeof(before)) == 0);
    g_parameters.points[2] |= UINT32_C(0x80000000);
    assert(!strcmp(CalibrationError(&g_parameters), "CAL_POINT_RANGE"));

    ClearCalibration();
    for (int i = 0; i < 249; ++i)
        assert(!ApplyCalibrationPoint(0, 0, i * 2000, (uint16_t)(i * 10)));
    assert(!strcmp(ApplyCalibrationPoint(0, 0, 500000, 4095), "CAL_TABLE_FULL"));
    assert(!ApplyCalibrationPoint(0, 0, 496000, 2481));
    assert(g_parameters.pointCount == 249 && PointRaw(g_parameters.points[248]) == 2481);
    /* Edit across the entire full table in each direction, preserving all other rows. */
    before = g_parameters;
    assert(!ApplyCalibrationPoint(1, 0, 500000, 4095));
    assert(g_parameters.calibrationMask == 2 && g_parameters.points[248] == extreme);
    assert(!memcmp(g_parameters.points, before.points + 1, 248 * sizeof(CalibrationPoint)));
    assert(!ApplyCalibrationPoint(1, 500000, 0, 0));
    assert(!memcmp(&g_parameters, &before, sizeof(before)));

    /* Non-blocking 256-byte ring buffer streams 249 points across multiple chunks without interleaving T frames. */
    g_txHead = g_txTail = 0;
    SendCalibration();
    assert(g_calListActive != 0U && g_calListIndex > 0U && g_calListIndex < 249U);
    int chunks = 1;
    while (g_calListActive != 0U) {
        drain_tx();
        UpdateTelemetry(ticks + 1000U); /* Must be suppressed mid-stream to prevent interleaved T frames */
        PumpCalibrationStream();
        chunks++;
    }
    drain_tx();
    assert(chunks >= 8);
    assert(strncmp(wire, "C,249,0,0,", 10) == 0);
    assert(!strstr(wire, "T,"));
    assert(strstr(wire, ",496000,2481\r\nA,OK,CAL_LIST\r\n"));
    wire[0] = '\0';
    puts("PASS packed points, 0.500 mm / 8 ADC spacing, rejected edits and non-blocking 249-point stream");
}

static void test_flash(void)
{
    /* Independent V4 little-endian page fixture. 500.0 mm, 0.3 mm tolerance,
       2.9 mm approach, descending ADC and a 123.4 mm intermediate point. */
    static const uint8_t v4[1024] = {
        0x53,0x4f,0x50,0x33, 4,0, 0xff,0x0f, 0,0, 0x88,0x13, 76,0, 3,0,
        0x76,2, 29,45, 1,3, 3,12, 9,0, 0,0, 0xff,0x0f, 0xd2,4, 0xc4,0x0b,
        0x88,0x13, 0,0, [1022] = 0xa9,0x29
    };
    memcpy(flash_page, v4, sizeof(v4));
    LoadParameters();
    assert(!erase_count && !memcmp(flash_page, v4, sizeof(v4)));
    assert(g_parametersDirty && g_parameters.version == 5 && ParametersAreValid(&g_parameters));
    assert(g_parameters.spanUm == 500000 && g_parameters.toleranceUm == 300);
    assert(g_parameters.nearTargetUm == 2900 && g_parameters.nearTargetDutyPercent == 45);
    assert(g_parameters.invertDirection == 1 && g_parameters.currentLimitMa == 630);
    assert(g_parameters.startupProtectDelay10Ms == 12 && g_parameters.overCurrentConfirm10Ms == 9);
    assert(g_parameters.speedPercent == 76 && g_parameters.calibrationMask == 3);
    command("CAL_LIST", "C,3,0,4095,123400,3012,500000,0\r\nA,OK,CAL_LIST\r\n");
    command("CAL_EDIT 123.4 123.401 3011", "A,OK,CAL_EDITED\r\n");
    command("SET TOL 0.001", "A,OK,TOL_SET\r\n");
    corrupt_write = 1;
    command("SAVE", "A,ERR,FLASH_SAVE\r\n");
    assert(!unlocked && g_parametersDirty);
    corrupt_write = 0;
    mock_iwdg.KR = 0;
    command("SAVE", "A,OK,SAVED\r\n");
    assert(mock_iwdg.KR == IWDG_KEY_RELOAD);
    assert(!unlocked && !g_parametersDirty && written == sizeof(flash_page));
    assert(flash_page[4] == 5 && flash_page[5] == 0);
    ControlParameters saved = g_parameters;
    SetDefaults();
    LoadParameters();
    assert(!g_parametersDirty && !memcmp(&saved, &g_parameters, sizeof(saved)));
    assert(g_parameters.toleranceUm == 1 && PointPosition(g_parameters.points[1]) == 123401);
    flash_page[41] ^= 1;
    LoadParameters();
    assert(g_parametersDirty && !g_parameters.pointCount);
    puts("PASS V4 migration without writes, readback failure, V5 save/reload and invalid checksum");
}

static void test_protocol(void)
{
    memset(flash_page, 0xff, sizeof(flash_page));
    memset(&mock_iwdg, 0, sizeof(mock_iwdg));
    memset(&mock_rcc, 0, sizeof(mock_rcc));
    memset(&mock_dbgmcu, 0, sizeof(mock_dbgmcu));
    memset(&hadc, 0, sizeof(hadc));
    hadc.position = 2000;
    Control_Init();
    expect_wire("A,OK,BOOT\r\n");
    assert(mock_iwdg.PR == IWDG_PRESCALER_DIV32 && mock_iwdg.RLR == IWDG_RELOAD_300MS && mock_iwdg.KR == IWDG_KEY_RELOAD);
    assert((mock_dbgmcu.APB1FZ & DBGMCU_APB1_FZ_DBG_IWDG_STOP) != 0U);
    command("PING", "A,OK,READY_3PIN_V8\r\n");
    command("VERSION", "A,OK,VERSION," FIRMWARE_VERSION ",PROTOCOL_V8,FLASH_V5\r\n");
    command("SET TRACE 2", "A,ERR,TRACE_REQUIRES_0_OR_1\r\n");
    command("SET TRACE 0", "A,OK,TRACE_SET\r\n");
    command("SET SPAN 500.001", "A,ERR,SPAN_RANGE_1_TO_500_MM\r\n");
    command("SET SPAN 499.999", "A,OK,SPAN_SET_CAL_CLEARED\r\n");
    command("SET TOL 5.001", "A,ERR,TOL_RANGE_0_TO_5_MM\r\n");
    command("SET TOL 0.001", "A,OK,TOL_SET\r\n");
    command("SET APPROACH 0.001 45", "A,OK,APPROACH_SET\r\n");
    command("SET SPEED 80", "A,OK,SPEED_SET\r\n");
    command("CAL_SET 0 0", "A,OK,CAL_SET\r\n");
    command("CAL_SET 499.999 4095", "A,OK,CAL_SET\r\n");
    command("CAL_SET 23.456 2001", "A,OK,CAL_SET\r\n");
    command("CAL_SET 23.456 2000", "A,OK,CAL_SET\r\n");
    command("CAL_LIST", "C,3,0,0,23456,2000,499999,4095\r\nA,OK,CAL_LIST\r\n");
    mock_iwdg.KR = 0;
    Control_Task();
    assert(mock_iwdg.KR == IWDG_KEY_RELOAD);
    expect_wire("T,2000,23456,-1,IDLE,OK,NONE,0,3,499999,80,1,660,0,8,3,1,249,1,45,0,80\r\n");
    command("MOVE 500.000", "A,ERR,TARGET_RANGE\r\n");
    command("MOVE 499.998", "A,OK,MOVE_ACCEPTED\r\n");
    command("SET TOL 5", "A,ERR,STOP_BEFORE_CONFIG\r\n");
    ticks += 100;
    Control_Task();
    expect_wire("T,2000,23456,499998,MOVE,OK,NONE,0,3,499999,80,1,660,0,8,3,1,249,1,45,0,80\r\n");
    command("STOP", "A,OK,STOPPED\r\n");
    assert(!htim3.pwm[0] && !htim3.pwm[1] && g_targetUm == -1);

    command("CAL_MEASURE 23.457", "");
    command("MOVE 0", "A,ERR,CAL_MEASURE_BUSY\r\n");
    g_nextTelemetryTick = ticks + 1000;
    for (int i = 0; i < 50; ++i) {
        hadc.position = i == 0 ? 1991 : i == 1 ? 2013 : 2000;
        ticks += 10;
        Control_Task();
        if (i < 49) expect_wire("");
    }
    expect_wire("A,OK,CAL_MEASURED,23457,2000,1991,2013\r\n");
    assert(!g_measurePending && g_parameters.pointCount == 3);
    command("MOVE 23.457", "A,OK,MOVE_ACCEPTED\r\n");
    ticks += 10;
    Control_Task();
    assert(g_mode == MODE_SETTLE && !g_driveOutputActive);
    ticks += 300;
    Control_Task();
    assert(g_mode == MODE_IDLE && g_targetReached);
    command("SET OVERCURRENT_CONFIRM 0", "A,OK,OVERCURRENT_CONFIRM_SET\r\n");
    command("JOG RETRACT", "A,OK,JOG_RETRACT\r\n");
    ticks += 10;
    Control_Task();
    assert(g_driveOutputActive && htim3.pwm[0] && !htim3.pwm[1]);
    hadc.current = 4095;
    ticks += 10;
    Control_Task();
    assert(g_fault == FAULT_OVERCURRENT && !htim3.pwm[0] && !htim3.pwm[1]);
    command("MOVE 100", "A,ERR,FAULT_LATCHED\r\n");
    command("CLEAR_FAULT", "A,OK,FAULT_CLEARED\r\n");
    assert(g_targetUm == -1 && g_fault == FAULT_NONE);
    /* Verify LatchFault during MOVE preserves g_targetUm for telemetry until CLEAR_FAULT. */
    hadc.current = 0;
    ticks += 10;
    Control_Task();
    drain_tx(); wire[0] = '\0';
    command("MOVE 120.000", "A,OK,MOVE_ACCEPTED\r\n");
    /* Wait past 80 ms DIRECTION_PAUSE_MS after prior JOG RETRACT so PWM output turns on. */
    ticks += 10;
    Control_Task();
    ticks += 90;
    Control_Task();
    assert(g_driveOutputActive);
    hadc.current = 4095;
    ticks += 10;
    Control_Task();
    assert(g_fault == FAULT_OVERCURRENT && g_targetUm == 120000 && g_mode == MODE_IDLE);
    drain_tx(); wire[0] = '\0';
    /* Host sends STOP + CLEAR_FAULT: both preserve g_targetUm so target/distance stay inspectable like normal arrival. */
    command("STOP", "A,OK,STOPPED\r\n");
    assert(g_targetUm == 120000 && g_fault == FAULT_OVERCURRENT);
    command("CLEAR_FAULT", "A,OK,FAULT_CLEARED\r\n");
    assert(g_targetUm == 120000 && g_fault == FAULT_NONE);
    command("STOP", "A,OK,STOPPED\r\n");
    assert(g_targetUm == -1);
    hadc.current = 0;
    command("CAL_DELETE 23.456", "A,OK,CAL_DELETED\r\n");
    command("SET SPAN 500.000", "A,OK,SPAN_SET_CAL_CLEARED\r\n");
    command("MOVE 0.001", "A,ERR,POSITION_UNCALIBRATED_OR_INVALID\r\n");

    /* Simulate recovery after an IWDG hardware reset: PWM stays zeroed, RMVF clears flag, and notice emits. */
    htim3.pwm[0] = htim3.pwm[1] = 999;
    mock_rcc.CSR = RCC_CSR_IWDGRSTF;
    Control_Init();
    assert(!htim3.pwm[0] && !htim3.pwm[1] && (mock_rcc.CSR & RCC_CSR_RMVF) != 0U);
    expect_wire("A,OK,BOOT\r\nI,WATCHDOG_RESET\r\n");
    puts("PASS V8 UART ring TX, IWDG watchdog, VERSION, telemetry, trimmed ADC measurement and motion guards");
}


/* Simulated noisy ADC callback: 16 samples per burst around a fractional ADC value,
   plus optional single-sample impulsive glitches. */
static double sim_exact_raw = 2000.0;
static int sim_dither_amp = 0;
static int sim_inject_burst_outliers = 0;
static unsigned sim_sample_idx = 0;

static uint8_t noisy_adc_pair(ADC_HandleTypeDef *adc, uint16_t *pos, uint16_t *cur)
{
    static const int8_t pattern[16] = {
        -3, +2, -1, +3, 0, -2, +1, -3, +3, -1, +2, -2, +1, 0, -1, +1
    };
    unsigned idx = sim_sample_idx++ & 15U;
    *cur = adc->current;
    if (sim_inject_burst_outliers && idx == 3U) { *pos = 0U; return 1U; }
    if (sim_inject_burst_outliers && idx == 11U) { *pos = 4095U; return 1U; }
    /* Triangular sub-LSB dither around fractional ADC code + brush noise */
    double sub = ((double)idx - 7.5) / 16.0;
    double noisy = sim_exact_raw + sub + (sim_dither_amp ? (pattern[(idx + (ticks / 10U)) & 15U] * sim_dither_amp) / 3.0 : 0.0);
    if (noisy < 0.0) noisy = 0.0;
    if (noisy > 4095.0) noisy = 4095.0;
    *pos = (uint16_t)(noisy + 0.5);
    return 1U;
}

static void test_adc_filter_and_sub_lsb(void)
{
    memset(flash_page, 0xff, sizeof(flash_page));
    memset(&hadc, 0, sizeof(hadc));
    ticks = 1000U;
    /* 50.000 mm stroke mapped across 1390..3355 (1965 codes -> ~25.45 um/code).
       Target 19.070 mm = 19070 um -> exact fractional raw = 1390 + 19070 * 1965 / 50000 = 2139.451. */
    sim_exact_raw = 1390.0 + (19070.0 * 1965.0) / 50000.0;
    sim_dither_amp = 3; /* +/- 3 codes peak (~0.15 mm raw noise!) */
    sim_inject_burst_outliers = 1; /* 2 extreme 0/4095 spikes inside every 16-sample burst! */
    hadc.read_pair = noisy_adc_pair;

    mock_rcc.CSR = 0U;
    Control_Init();
    expect_wire("A,OK,BOOT\r\n");
    command("SET TRACE 0", "A,OK,TRACE_SET\r\n");
    command("CAL_SET 0 1390", "A,OK,CAL_SET\r\n");
    command("CAL_SET 50 3355", "A,OK,CAL_SET\r\n");

    /* Run 80 ticks (800 ms) in IDLE to let Q8 IIR converge on sub-LSB 19.070 mm */
    for (int i = 0; i < 80; ++i) {
        ticks += 10U;
        Control_Task();
        drain_tx();
        wire[0] = '\0';
    }
    assert(g_sensorValid);
    /* Must resolve 19.07 mm (19065..19075 um -> rounds to 19.07 mm!) despite 25.4 um integer code step! */
    assert(g_positionUm >= 19062 && g_positionUm <= 19078);
    int32_t lockedUm = g_positionUm;

    /* Verify 0.01 mm display stays 100% locked across 100 consecutive noisy ticks (1.0 s) */
    for (int i = 0; i < 100; ++i) {
        ticks += 10U;
        Control_Task();
        drain_tx();
        wire[0] = '\0';
        assert(g_positionUm == lockedUm);
    }

    /* Mid-travel wiper glitch & spike immunity: start MOVE 40.000 mm */
    command("MOVE 40.000", "A,OK,MOVE_ACCEPTED\r\n");
    for (int i = 0; i < 15; ++i) {
        sim_exact_raw += 8.0;
        ticks += 10U;
        Control_Task();
        drain_tx();
        wire[0] = '\0';
    }
    assert(g_mode == MODE_MOVE && g_driveOutputActive);

    /* 1) 5-tick (50 ms) complete wiper open-circuit dropout (raw = 0, out of range): MUST NOT abort MOVE! */
    hadc.read_pair = 0;
    hadc.position = 0U;
    for (int i = 0; i < 5; ++i) {
        ticks += 10U;
        Control_Task();
        drain_tx();
        wire[0] = '\0';
        assert(g_mode == MODE_MOVE && g_sensorValid && g_targetUm == 40000);
    }

    /* Restore wiper contact and inject a 3-tick (30 ms) massive in-band spike past target (raw = 3150 -> ~44.8 mm):
       slew-rate gate + median + 2-tick confirm MUST reject false target crossing! */
    hadc.read_pair = noisy_adc_pair;
    for (int i = 0; i < 5; ++i) {
        sim_exact_raw += 6.0;
        ticks += 10U;
        Control_Task();
        drain_tx();
        wire[0] = '\0';
    }
    hadc.read_pair = 0;
    hadc.position = 3150U;
    for (int i = 0; i < 3; ++i) {
        ticks += 10U;
        Control_Task();
        drain_tx();
        wire[0] = '\0';
        assert(g_mode == MODE_MOVE && g_targetUm == 40000);
    }

    /* Resume normal travel, then verify sustained >= 8-tick (80 ms) disconnect DOES safely trip SENSOR_INVALID */
    hadc.read_pair = noisy_adc_pair;
    ticks += 10U;
    Control_Task();
    hadc.read_pair = 0;
    hadc.position = 0U;
    for (int i = 0; i < 8; ++i) {
        ticks += 10U;
        Control_Task();
        drain_tx();
        wire[0] = '\0';
    }
    assert(!g_sensorValid && g_mode == MODE_IDLE && g_targetUm == -1);
    puts("PASS 16x trimmed Q8/Q4 sub-LSB 0.01 mm lock, mid-travel wiper dropout immunity and slew-spike rejection");
}

static void test_servo_positioning_and_trace(void)
{
    memset(flash_page, 0xff, sizeof(flash_page));
    memset(&hadc, 0, sizeof(hadc));
    ticks = 5000U;

    /* Non-linear brushed DC push-rod plant model (1 ms physics integration):
       - 24% Coulomb static friction deadzone, 16% sliding friction
       - High coasting inertia when Hi-Z (0,0) vs 5x faster damping under H-bridge short-brake (2400,2400)
       - +/- 2 ADC codes of live sensor noise */
    double phys_pos_um = 5000.0; /* Start at 5.000 mm */
    double phys_vel_um_ms = 0.0;
    sim_exact_raw = 1390.0 + (phys_pos_um * 1965.0) / 50000.0;
    sim_dither_amp = 2;
    sim_inject_burst_outliers = 0;
    hadc.read_pair = noisy_adc_pair;

    mock_rcc.CSR = 0U;
    Control_Init();
    expect_wire("A,OK,BOOT\r\n");
    /* Motion trace is ON by default after boot! */
    command("SET SPEED 90", "A,OK,SPEED_SET\r\n");
    command("SET APPROACH 3.000 75", "A,OK,APPROACH_SET\r\n");
    command("SET TOL 0.015", "A,OK,TOL_SET\r\n");
    command("CAL_SET 0 1390", "A,OK,CAL_SET\r\n");
    command("CAL_SET 50 3355", "A,OK,CAL_SET\r\n");

    for (int i = 0; i < 10; ++i) {
        ticks += 10U;
        Control_Task();
        drain_tx();
        wire[0] = '\0';
    }

    /* Command precision move to 19.070 mm */
    while (g_rxHead != g_rxTail) { ProcessUart(); }
    wire[0] = '\0';
    {
        const char *cmd = "MOVE 19.070\r\n";
        while (*cmd) Control_UartRxByteFromIsr((uint8_t)*cmd++);
    }

    char trace_log[16384];
    trace_log[0] = '\0';
    int saw_short_brake = 0;

    for (int ms = 0; ms < 4500; ++ms) {
        ticks += 1U;
        /* Integrate 1 ms motor + screw physics */
        uint16_t ch1 = htim3.pwm[0]; /* retract */
        uint16_t ch2 = htim3.pwm[1]; /* extend */
        if (ch1 == PWM_PERIOD_COUNTS && ch2 == PWM_PERIOD_COUNTS) {
            saw_short_brake = 1;
            phys_vel_um_ms *= 0.94; /* Active armature short-brake damping (~16 ms tau) */
            if (phys_vel_um_ms > -0.05 && phys_vel_um_ms < 0.05) phys_vel_um_ms = 0.0;
        } else if (ch1 == 0U && ch2 == 0U) {
            phys_vel_um_ms *= 0.992; /* Slow freewheel coast (~125 ms tau) */
            if (phys_vel_um_ms > -0.05 && phys_vel_um_ms < 0.05) phys_vel_um_ms = 0.0;
        } else {
            int dir = (ch2 > ch1) ? 1 : -1;
            double duty = (double)(ch2 > ch1 ? ch2 : ch1) / (double)PWM_PERIOD_COUNTS * 100.0;
            int stationary = (phys_vel_um_ms > -0.08 && phys_vel_um_ms < 0.08);
            if (stationary && duty < 24.0) {
                phys_vel_um_ms = 0.0; /* Stuck in Coulomb stiction deadzone! */
            } else {
                double eff = duty - 16.0;
                if (eff < 0.0) eff = 0.0;
                double target_v = dir * (eff * 0.34); /* ~25 mm/s at 90% PWM */
                phys_vel_um_ms += (target_v - phys_vel_um_ms) * 0.08;
            }
        }
        phys_pos_um += phys_vel_um_ms;
        if (phys_pos_um < 0.0) phys_pos_um = 0.0;
        if (phys_pos_um > 50000.0) phys_pos_um = 50000.0;
        sim_exact_raw = 1390.0 + (phys_pos_um * 1965.0) / 50000.0;

        Control_Task();
        drain_tx();
        if (wire[0] != '\0') {
            assert(strlen(trace_log) + strlen(wire) + 1 < sizeof(trace_log));
            strcat(trace_log, wire);
            wire[0] = '\0';
        }
        if (g_targetReached && g_mode == MODE_IDLE) {
            break;
        }
    }

    assert(saw_short_brake);
    assert(g_targetReached && g_mode == MODE_IDLE && g_fault == FAULT_NONE);
    assert(htim3.pwm[0] == 0U && htim3.pwm[1] == 0U);
    assert(g_positionUm >= 19055 && g_positionUm <= 19085);
    assert(phys_pos_um >= 19050.0 && phys_pos_um <= 19090.0);
    assert(g_correctionCount <= 4U);
    assert(strstr(trace_log, "A,OK,MOVE_ACCEPTED\r\n") != NULL);
    assert(strstr(trace_log, "M,START,") != NULL);
    assert(strstr(trace_log, "M,NEAR,") != NULL);
    assert(strstr(trace_log, "M,BRAKE,") != NULL);
    assert(strstr(trace_log, "M,SETTLE,") != NULL);
    assert(strstr(trace_log, ",REACHED\r\n") != NULL);

    /* Force an external disturbance / overshoot perturbation to verify timed micro-pulse reversal & M,CORR trace:
       Place actuator at 19.220 mm (+0.150 mm overshoot past 19.070 mm) and command MOVE 19.070. */
    phys_pos_um = 19220.0;
    phys_vel_um_ms = 0.0;
    sim_exact_raw = 1390.0 + (phys_pos_um * 1965.0) / 50000.0;
    for (int i = 0; i < 40; ++i) {
        ticks += 10U;
        Control_Task();
        drain_tx();
        wire[0] = '\0';
    }
    trace_log[0] = '\0';
    {
        const char *cmd = "MOVE 19.070\r\n";
        while (*cmd) Control_UartRxByteFromIsr((uint8_t)*cmd++);
    }
    for (int ms = 0; ms < 3500; ++ms) {
        ticks += 1U;
        uint16_t ch1 = htim3.pwm[0];
        uint16_t ch2 = htim3.pwm[1];
        if (ch1 == PWM_PERIOD_COUNTS && ch2 == PWM_PERIOD_COUNTS) {
            phys_vel_um_ms *= 0.94;
            if (phys_vel_um_ms > -0.05 && phys_vel_um_ms < 0.05) phys_vel_um_ms = 0.0;
        } else if (ch1 == 0U && ch2 == 0U) {
            phys_vel_um_ms *= 0.992;
            if (phys_vel_um_ms > -0.05 && phys_vel_um_ms < 0.05) phys_vel_um_ms = 0.0;
        } else {
            int dir = (ch2 > ch1) ? 1 : -1;
            double duty = (double)(ch2 > ch1 ? ch2 : ch1) / (double)PWM_PERIOD_COUNTS * 100.0;
            int stationary = (phys_vel_um_ms > -0.08 && phys_vel_um_ms < 0.08);
            if (stationary && duty < 24.0) {
                phys_vel_um_ms = 0.0;
            } else {
                double eff = duty - 16.0;
                if (eff < 0.0) eff = 0.0;
                double target_v = dir * (eff * 0.34);
                phys_vel_um_ms += (target_v - phys_vel_um_ms) * 0.08;
            }
        }
        phys_pos_um += phys_vel_um_ms;
        sim_exact_raw = 1390.0 + (phys_pos_um * 1965.0) / 50000.0;
        Control_Task();
        drain_tx();
        if (wire[0] != '\0') {
            assert(strlen(trace_log) + strlen(wire) + 1 < sizeof(trace_log));
            strcat(trace_log, wire);
            wire[0] = '\0';
        }
        if (g_targetReached && g_mode == MODE_IDLE) {
            break;
        }
    }
    assert(g_targetReached && g_mode == MODE_IDLE && g_fault == FAULT_NONE);
    assert(g_positionUm >= 19055 && g_positionUm <= 19085);
    assert(g_correctionCount <= 5U);
    puts("PASS 3-stage PD+short-brake+micro-pulse servo converges within +/-0.015 mm without hunting and emits M,* trace");
}

static void test_backlash_and_fluctuation_immunity(void)
{
    /* Model real-world slow gearmotor push-rod with 320 um gearbox backlash and <10 mm wiper chatter. */
    memset(flash_page, 0xff, sizeof(flash_page));
    memset(&hadc, 0, sizeof(hadc));
    ticks = 20000U;
    double rod_pos = 24250.0, motor_pos = 24250.0, motor_vel = 0.0;
    const double half_backlash = 160.0;
    sim_exact_raw = 3482.0 - (rod_pos * 3124.0) / 48500.0;
    sim_dither_amp = 1;
    sim_inject_burst_outliers = 0;
    hadc.read_pair = noisy_adc_pair;

    mock_rcc.CSR = 0U;
    Control_Init();
    expect_wire("A,OK,BOOT\r\n");
    command("SET TRACE 0", "A,OK,TRACE_SET\r\n");
    command("SET SPAN 48.500", "A,OK,SPAN_SET_CAL_CLEARED\r\n");
    command("SET SPEED 100", "A,OK,SPEED_SET\r\n");
    command("SET APPROACH 3.000 75", "A,OK,APPROACH_SET\r\n");
    command("SET TOL 0.020", "A,OK,TOL_SET\r\n");
    command("CAL_SET 0 3482", "A,OK,CAL_SET\r\n");
    command("CAL_SET 48.500 358", "A,OK,CAL_SET\r\n");

    for (int i = 0; i < 20; ++i) {
        ticks += 10U;
        Control_Task();
        drain_tx();
        wire[0] = '\0';
    }

    static const int32_t targets[] = { 16961, 24968, 8265, 31081, 13775 };
    int single_shot = 0;
    for (size_t t = 0; t < sizeof(targets) / sizeof(*targets); ++t) {
        char cmd[32];
        snprintf(cmd, sizeof(cmd), "MOVE %d.%03d\r\n", targets[t] / 1000, targets[t] % 1000);
        for (const char *c = cmd; *c; ++c) Control_UartRxByteFromIsr((uint8_t)*c);
        for (int ms = 0; ms < 18000; ++ms) {
            ticks += 1U;
            uint16_t ch1 = htim3.pwm[0];
            uint16_t ch2 = htim3.pwm[1];
            if (ch1 == PWM_PERIOD_COUNTS && ch2 == PWM_PERIOD_COUNTS) {
                motor_vel *= 0.85;
                if (motor_vel > -0.02 && motor_vel < 0.02) motor_vel = 0.0;
            } else if (ch1 == 0U && ch2 == 0U) {
                motor_vel *= 0.96;
                if (motor_vel > -0.02 && motor_vel < 0.02) motor_vel = 0.0;
            } else {
                int dir = (ch2 > ch1) ? 1 : -1;
                double duty = (double)(ch2 > ch1 ? ch2 : ch1) / (double)PWM_PERIOD_COUNTS * 100.0;
                double v_target = dir * (2.15 + (duty - 25.0) * 0.0042);
                motor_vel += (v_target - motor_vel) * 0.14;
            }
            motor_pos += motor_vel;
            if (motor_pos - rod_pos > half_backlash) rod_pos = motor_pos - half_backlash;
            else if (rod_pos - motor_pos > half_backlash) rod_pos = motor_pos + half_backlash;
            if (rod_pos < 0.0) rod_pos = 0.0;
            if (rod_pos > 48500.0) rod_pos = 48500.0;
            sim_exact_raw = 3482.0 - (rod_pos * 3124.0) / 48500.0;
            /* Inject a 30 ms wiper glitch in the <10 mm zone during move to 8.265 mm */
            if (targets[t] == 8265 && ms >= 4000 && ms < 4030) {
                hadc.read_pair = 0;
                hadc.position = 2400U;
            } else {
                hadc.read_pair = noisy_adc_pair;
            }
            Control_Task();
            drain_tx();
            wire[0] = '\0';
            if (g_targetReached && g_mode == MODE_IDLE) break;
        }
        assert(g_targetReached && g_fault == FAULT_NONE);
        assert(g_positionUm >= targets[t] - 20 && g_positionUm <= targets[t] + 20);
        assert(g_correctionCount <= 2U);
        if (g_correctionCount == 0U) single_shot++;
    }
    assert(single_shot >= 4);
    puts("PASS 1 ms predictive brake, direction-adaptive coast, backlash breakaway and <10 mm glitch immunity");
}

static void test_safety_hardening_1_0_9(void)
{
    memset(flash_page, 0xff, sizeof(flash_page));
    memset(&hadc, 0, sizeof(hadc));
    ticks = 50000U;
    hadc.position = 2000U;
    hadc.current = 0U;
    mock_rcc.CSR = 0U;
    Control_Init();
    expect_wire("A,OK,BOOT\r\n");
    command("SET TRACE 0", "A,OK,TRACE_SET\r\n");
    command("CAL_SET 0 1000", "A,OK,CAL_SET\r\n");
    command("CAL_SET 50 3000", "A,OK,CAL_SET\r\n");
    ticks += 10U;
    Control_Task();
    drain_tx(); wire[0] = '\0';

    /* [FW-1] Idle UART noise error must NOT swallow the next STOP or PING command. */
    Control_UartRxErrorFromIsr();
    ProcessUart();
    expect_wire("A,ERR,UART_RX_OVERFLOW\r\n");
    command("STOP", "A,OK,STOPPED\r\n");
    command("PING", "A,OK,READY_3PIN_V8\r\n");

    /* [FW-7] LIMIT > 825 mA (e.g. 1000 mA) still trips FAULT_OVERCURRENT on ADC rail saturation (>=4090). */
    command("SET LIMIT 1000", "A,OK,LIMIT_SET\r\n");
    command("SET OVERCURRENT_CONFIRM 0", "A,OK,OVERCURRENT_CONFIRM_SET\r\n");
    command("JOG EXTEND", "A,OK,JOG_EXTEND\r\n");
    ticks += 10U; Control_Task();
    ticks += 90U; Control_Task();
    assert(g_driveOutputActive);
    hadc.current = 4095U;
    ticks += 10U; Control_Task();
    assert(g_fault == FAULT_OVERCURRENT && !g_driveOutputActive);
    drain_tx(); wire[0] = '\0';
    command("CLEAR_FAULT", "A,OK,FAULT_CLEARED\r\n");

    /* [FW-4] Low-current board (LIMIT 116 mA -> stall threshold 87 mA) trips FAULT_STALL at ~90 mA after 600 ms. */
    hadc.current = 0U;
    command("SET LIMIT 116", "A,OK,LIMIT_SET\r\n");
    command("SET OVERCURRENT_CONFIRM 80", "A,OK,OVERCURRENT_CONFIRM_SET\r\n");
    ticks += 10U; Control_Task();
    drain_tx(); wire[0] = '\0';
    command("MOVE 40.000", "A,OK,MOVE_ACCEPTED\r\n");
    /* 450 raw -> (450 * 3300 + 8190) / 16380 = 91 mA (>= 87 mA stall, < 116 mA limit). */
    hadc.current = 450U;
    for (int i = 0; i < 75; ++i) {
        ticks += 10U;
        Control_Task();
        drain_tx(); wire[0] = '\0';
        if (g_fault != FAULT_NONE) break;
    }
    assert(g_fault == FAULT_STALL && g_targetUm == 40000);
    command("CLEAR_FAULT", "A,OK,FAULT_CLEARED\r\n");

    /* [FW-8] CAL_MEASURE succeeds even when new sensor raw sits outside stale calibration +/-180 margin. */
    hadc.current = 0U;
    hadc.position = 500U; /* < 1000 - 180 = 820 -> !g_sensorValid under stale cal */
    for (int i = 0; i < 12; ++i) {
        ticks += 10U; Control_Task();
        drain_tx(); wire[0] = '\0';
    }
    assert(!g_sensorValid && g_adcValid);
    g_nextTelemetryTick = ticks + 2000U;
    command("CAL_MEASURE 0", "");
    for (int i = 0; i < 50; ++i) {
        ticks += 10U; Control_Task();
        if (i < 49) expect_wire("");
    }
    expect_wire("A,OK,CAL_MEASURED,0,500,500,500\r\n");
    puts("PASS 1.0.9 safety hardening: idle UART error STOP safety, ADC saturation overcurrent, adaptive stall & stale-cal measure");
}

static void test_cnc_backoff_and_001mm_tolerance(void)
{
    /* Verify 1.1.0 automatic CNC back-off & re-approach rescues tight 0.010 mm overshoot across 320 um backlash. */
    memset(flash_page, 0xff, sizeof(flash_page));
    memset(&hadc, 0, sizeof(hadc));
    ticks = 90000U;
    double rod_pos = 20000.0, motor_pos = 20160.0, motor_vel = 0.0;
    const double half_backlash = 160.0;
    sim_exact_raw = 3482.0 - (rod_pos * 3124.0) / 48500.0;
    sim_dither_amp = 1;
    sim_inject_burst_outliers = 0;
    hadc.read_pair = noisy_adc_pair;

    mock_rcc.CSR = 0U;
    Control_Init();
    expect_wire("A,OK,BOOT\r\n");
    command("SET TRACE 0", "A,OK,TRACE_SET\r\n");
    command("SET SPAN 48.500", "A,OK,SPAN_SET_CAL_CLEARED\r\n");
    command("SET SPEED 100", "A,OK,SPEED_SET\r\n");
    command("SET APPROACH 2.000 45", "A,OK,APPROACH_SET\r\n");
    command("SET TOL 0.010", "A,OK,TOL_SET\r\n");
    command("CAL_SET 0 3482", "A,OK,CAL_SET\r\n");
    command("CAL_SET 48.500 358", "A,OK,CAL_SET\r\n");

    for (int i = 0; i < 20; ++i) {
        ticks += 10U; Control_Task(); drain_tx(); wire[0] = '\0';
    }

    /* 1) Clean 20.000 -> 25.000 mm approach at 0.010 mm tolerance with 2.000 mm @ 45%. */
    {
        const char *cmd = "MOVE 25.000\r\n";
        for (const char *c = cmd; *c; ++c) Control_UartRxByteFromIsr((uint8_t)*c);
    }
    for (int ms = 0; ms < 12000; ++ms) {
        ticks += 1U;
        uint16_t ch1 = htim3.pwm[0], ch2 = htim3.pwm[1];
        if (ch1 == PWM_PERIOD_COUNTS && ch2 == PWM_PERIOD_COUNTS) {
            motor_vel *= 0.85;
            if (motor_vel > -0.02 && motor_vel < 0.02) motor_vel = 0.0;
        } else if (ch1 == 0U && ch2 == 0U) {
            motor_vel *= 0.96;
            if (motor_vel > -0.02 && motor_vel < 0.02) motor_vel = 0.0;
        } else {
            int dir = (ch2 > ch1) ? 1 : -1;
            double duty = (double)(ch2 > ch1 ? ch2 : ch1) / (double)PWM_PERIOD_COUNTS * 100.0;
            double v_target = dir * (duty <= 26.0 ? (1.50 + (duty - 20.0) * 0.10) : (2.10 + (duty - 26.0) * 0.006));
            motor_vel += (v_target - motor_vel) * 0.14;
        }
        motor_pos += motor_vel;
        if (motor_pos - rod_pos > half_backlash) rod_pos = motor_pos - half_backlash;
        else if (rod_pos - motor_pos > half_backlash) rod_pos = motor_pos + half_backlash;
        sim_exact_raw = 3482.0 - (rod_pos * 3124.0) / 48500.0;
        Control_Task(); drain_tx(); wire[0] = '\0';
        if (g_targetReached && g_mode == MODE_IDLE) break;
    }
    assert(g_targetReached && g_fault == FAULT_NONE);
    assert(g_positionUm >= 24988 && g_positionUm <= 25012);
    assert(g_correctionCount <= 3U);

    /* 2) Simulate a +35 um overshoot on a +EXT approach (motor loaded +160 um ahead in +EXT):
       reversal micro-pulse gets absorbed by 320 um backlash -> automatic CNC back-off rescues in <= 4 corrs! */
    rod_pos = 25035.0;
    motor_pos = rod_pos + half_backlash;
    motor_vel = 0.0;
    sim_exact_raw = 3482.0 - (rod_pos * 3124.0) / 48500.0;
    for (int i = 0; i < 40; ++i) {
        ticks += 10U; Control_Task(); drain_tx(); wire[0] = '\0';
    }
    /* Enter MODE_SETTLE at 25.035 as if primary +EXT approach just braked with +35 um overshoot. */
    {
        const char *cmd = "MOVE 25.000\r\n";
        for (const char *c = cmd; *c; ++c) Control_UartRxByteFromIsr((uint8_t)*c);
    }
    Control_Task(); drain_tx(); wire[0] = '\0';
    g_primaryMoveSign = 1; /* Mark original approach as +EXT so -35 um error is a reversal into backlash */
    EnterSettleMode(ticks, 0U, g_targetUm - g_positionUm);
    for (int ms = 0; ms < 12000; ++ms) {
        ticks += 1U;
        uint16_t ch1 = htim3.pwm[0], ch2 = htim3.pwm[1];
        if (ch1 == PWM_PERIOD_COUNTS && ch2 == PWM_PERIOD_COUNTS) {
            motor_vel *= 0.85;
            if (motor_vel > -0.02 && motor_vel < 0.02) motor_vel = 0.0;
        } else if (ch1 == 0U && ch2 == 0U) {
            motor_vel *= 0.96;
            if (motor_vel > -0.02 && motor_vel < 0.02) motor_vel = 0.0;
        } else {
            int dir = (ch2 > ch1) ? 1 : -1;
            double duty = (double)(ch2 > ch1 ? ch2 : ch1) / (double)PWM_PERIOD_COUNTS * 100.0;
            double v_target = dir * (duty <= 26.0 ? (1.50 + (duty - 20.0) * 0.10) : (2.10 + (duty - 26.0) * 0.006));
            motor_vel += (v_target - motor_vel) * 0.14;
        }
        motor_pos += motor_vel;
        if (motor_pos - rod_pos > half_backlash) rod_pos = motor_pos - half_backlash;
        else if (rod_pos - motor_pos > half_backlash) rod_pos = motor_pos + half_backlash;
        sim_exact_raw = 3482.0 - (rod_pos * 3124.0) / 48500.0;
        Control_Task(); drain_tx(); wire[0] = '\0';
        if (g_targetReached && g_mode == MODE_IDLE) break;
    }
    assert(g_targetReached && g_fault == FAULT_NONE);
    assert(g_backoffCount >= 1U);
    assert(g_brakeLeadQ4[1] >= 40U);
    assert(g_positionUm >= 24988 && g_positionUm <= 25012);
    assert(g_correctionCount <= 3U);
    puts("PASS 1.1.0 0.010 mm precision convergence, kinetic creep, settle hysteresis & CNC anti-backlash");
}

static int sim_idle_chatter;

static uint8_t idle_drift_adc_pair(ADC_HandleTypeDef *adc, uint16_t *pos, uint16_t *cur)
{
    unsigned idx = sim_sample_idx++ & 15U;
    *cur = adc->current;
    if (sim_idle_chatter) {
        /* Wide intra-burst wiper contact chatter (spread = 80 > ADC_BURST_MAX_SPREAD=48). */
        *pos = (uint16_t)(sim_exact_raw + ((idx & 1U) ? 40.0 : -40.0));
        return 1U;
    }
    /* Sub-LSB dither around sim_exact_raw */
    double sub = ((double)idx - 7.5) / 16.0;
    double v = sim_exact_raw + sub;
    if (v < 0.0) v = 0.0;
    if (v > 4095.0) v = 4095.0;
    *pos = (uint16_t)(v + 0.5);
    return 1U;
}

static void test_idle_adc_stability_and_zero_mm_drift(void)
{
    /* Reproduce real 0..5 mm high-slope (24.3 um/LSB, inverted raw 3461..3256) post-settle
       IDLE stability: verify thermal flicker, short 3-5 LSB excursions, 12 LSB spikes and
       intra-burst chatter never break 0.00 mm hold, while sustained real motion still tracks. */
    memset(flash_page, 0xff, sizeof(flash_page));
    memset(&hadc, 0, sizeof(hadc));
    ticks = 120000U;
    double base_raw = 3440.5; /* ~0.500 mm near 0 mm origin */
    sim_exact_raw = base_raw;
    sim_idle_chatter = 0;
    hadc.read_pair = idle_drift_adc_pair;

    mock_rcc.CSR = 0U;
    Control_Init();
    expect_wire("A,OK,BOOT\r\n");
    command("SET TRACE 0", "A,OK,TRACE_SET\r\n");
    command("SET SPAN 48.500", "A,OK,SPAN_SET_CAL_CLEARED\r\n");
    command("SET TOL 0.020", "A,OK,TOL_SET\r\n");
    command("CAL_SET 0 3461", "A,OK,CAL_SET\r\n");
    command("CAL_SET 5.000 3256", "A,OK,CAL_SET\r\n");
    command("CAL_SET 48.500 360", "A,OK,CAL_SET\r\n");

    for (int i = 0; i < 30; ++i) {
        ticks += 10U; Control_Task(); drain_tx(); wire[0] = '\0';
    }
    int32_t targetUm = g_positionUm;
    char moveCmd[32];
    snprintf(moveCmd, sizeof(moveCmd), "MOVE %d.%03d", targetUm / 1000, targetUm % 1000);
    command(moveCmd, "A,OK,MOVE_ACCEPTED\r\n");
    ticks += 10U; Control_Task(); drain_tx(); wire[0] = '\0';
    ticks += 300U; Control_Task(); drain_tx(); wire[0] = '\0';
    assert(g_mode == MODE_IDLE && g_targetReached);
    int32_t lockedUm = g_positionUm;

    /* 1) 100 ticks of +/-0.9 LSB flicker (~22 um raw noise): must stay 100% locked at 0.00 mm! */
    for (int i = 0; i < 100; ++i) {
        sim_exact_raw = base_raw + ((i % 4 < 2) ? 0.85 : -0.85);
        ticks += 10U; Control_Task(); drain_tx(); wire[0] = '\0';
        assert(g_positionUm == lockedUm && g_targetReached);
    }

    /* 2) Transient 3.5 LSB excursion for 8 ticks (80 ms < 150 ms hold confirm): must stay locked! */
    sim_exact_raw = base_raw + 3.5;
    for (int i = 0; i < 8; ++i) {
        ticks += 10U; Control_Task(); drain_tx(); wire[0] = '\0';
        assert(g_positionUm == lockedUm && g_targetReached);
    }
    sim_exact_raw = base_raw;
    for (int i = 0; i < 20; ++i) {
        ticks += 10U; Control_Task(); drain_tx(); wire[0] = '\0';
        assert(g_positionUm == lockedUm && g_targetReached);
    }

    /* 3) Sharp 12 LSB wiper spike for 5 ticks (50 ms) + intra-burst chatter for 5 ticks: must stay locked! */
    sim_exact_raw = base_raw + 12.0;
    for (int i = 0; i < 5; ++i) {
        ticks += 10U; Control_Task(); drain_tx(); wire[0] = '\0';
        assert(g_positionUm == lockedUm && g_targetReached);
    }
    sim_exact_raw = base_raw + 6.0;
    sim_idle_chatter = 1;
    for (int i = 0; i < 5; ++i) {
        ticks += 10U; Control_Task(); drain_tx(); wire[0] = '\0';
        assert(g_positionUm == lockedUm && g_targetReached);
    }
    sim_idle_chatter = 0;
    sim_exact_raw = base_raw;
    for (int i = 0; i < 20; ++i) {
        ticks += 10U; Control_Task(); drain_tx(); wire[0] = '\0';
        assert(g_positionUm == lockedUm && g_targetReached);
    }

    /* 4) Genuine sustained physical displacement of -2.5 LSB (~+61 um) for 45 ticks (450 ms):
       must cleanly unlock hold and track the real physical move. */
    sim_exact_raw = base_raw - 2.5;
    for (int i = 0; i < 45; ++i) {
        ticks += 10U; Control_Task(); drain_tx(); wire[0] = '\0';
    }
    assert(g_positionUm > lockedUm + 45);
    assert(!g_targetReached);
    puts("PASS 1.1.1 IDLE hold stability near 0 mm: flicker/spike/chatter immunity + sustained move unlock");
}

int main(void)
{
    test_mm();
    test_interpolation();
    test_table();
    test_flash();
    test_protocol();
    test_adc_filter_and_sub_lsb();
    test_servo_positioning_and_trace();
    test_backlash_and_fluctuation_immunity();
    test_safety_hardening_1_0_9();
    test_cnc_backoff_and_001mm_tolerance();
    test_idle_adc_stability_and_zero_mm_drift();
    return 0;
}

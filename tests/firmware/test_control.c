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
static uint32_t ticks;
static char wire[4096];
static int unlocked, erase_count, corrupt_write;
static size_t written;

uint32_t HAL_GetTick(void) { return ticks; }
void Error_Handler(void) { abort(); }

HAL_StatusTypeDef HAL_UART_Transmit(UART_HandleTypeDef *uart, uint8_t *data,
                                    uint16_t length, uint32_t timeout)
{
    size_t pos = strlen(wire);
    assert(uart == &huart1 && timeout && pos + length < sizeof(wire));
    memcpy(wire + pos, data, length);
    wire[pos + length] = '\0';
    return HAL_OK;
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
    while (g_rxHead != g_rxTail) ProcessUart();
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
    SendCalibration();
    assert(strncmp(wire, "C,249,0,0,", 10) == 0);
    assert(strstr(wire, ",496000,2481\r\nA,OK,CAL_LIST\r\n"));
    wire[0] = '\0';
    puts("PASS packed points, 0.500 mm / 8 ADC spacing, rejected edits and a full 249-point list");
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
    command("SAVE", "A,OK,SAVED\r\n");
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
    hadc.position = 2000;
    Control_Init();
    expect_wire("A,OK,BOOT\r\n");
    command("PING", "A,OK,READY_3PIN_V8\r\n");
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
    Control_Task();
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
    command("CAL_DELETE 23.456", "A,OK,CAL_DELETED\r\n");
    command("SET SPAN 500.000", "A,OK,SPAN_SET_CAL_CLEARED\r\n");
    command("MOVE 0.001", "A,ERR,POSITION_UNCALIBRATED_OR_INVALID\r\n");
    puts("PASS V8 UART, telemetry, trimmed ADC measurement, 1 um target tolerance and motion guards");
}

int main(void)
{
    test_mm();
    test_interpolation();
    test_table();
    test_flash();
    test_protocol();
    return 0;
}

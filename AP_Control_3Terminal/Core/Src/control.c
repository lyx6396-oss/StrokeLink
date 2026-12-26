#include "main.h"
#include "adc.h"
#include "tim.h"
#include "usart.h"
#include "control.h"
#include <stddef.h>
#include <stdint.h>
#include <string.h>

#define PARAM_MAGIC          0x33504F53UL
#define PARAM_VERSION        5U
#ifndef PARAM_FLASH_ADDRESS
#define PARAM_FLASH_ADDRESS  0x08003C00UL
#endif
#define PARAM_PAGE_SIZE      0x400U
#define CONTROL_TICK_MS      10U
#define TELEMETRY_PERIOD_MS  100U
#define JOG_LEASE_MS         350U
#define ADC_SAMPLE_COUNT     4U
#define PWM_PERIOD_COUNTS    2400U
#define UART_RX_BUFFER_SIZE  64U
#define UART_RX_BUFFER_MASK  (UART_RX_BUFFER_SIZE - 1U)
/* Position comes from measured ADC calibration points. User measured the FPC
   AB track at about 10 kΩ and collector track at about 150 Ω. These ohmic
   values affect the analog loading, not the ADC-raw-to-mm mapping. */
#define SENSOR_RAW_MIN       0U
#define SENSOR_RAW_MAX       4095U
#define SENSOR_CAL_MARGIN    180
/* All V8 distances use integer micrometres (um), including telemetry.
   The 24-byte V5 header and 4-byte trailer leave 249 point slots. */
#define UM_PER_MM            1000
#define UM_PER_LEGACY_TENTH  100
#define SPAN_MIN_UM          1000
#define SPAN_MAX_UM          500000
#define TOLERANCE_MAX_UM     5000
#define JOG_END_MARGIN_UM    200
#define SETTLE_HYSTERESIS_UM 200U
#define CAL_MAX_POINTS       ((PARAM_PAGE_SIZE - 28U) / 4U)
#define CAL_MIN_RAW_GAP      8
#define CAL_MIN_POSITION_GAP_UM 500
#define CAPTURE_SAMPLE_COUNT 50U
#define CAPTURE_MAX_SPREAD   24U
#define DIRECTION_PAUSE_MS   80U
#define SETTLE_MS            300U
#define MOVE_TIMEOUT_MS      60000U
#define MAX_CORRECTIONS      8U
#define POSITION_NO_PROGRESS_MS 1500U
#define DEFAULT_NEAR_TARGET_UM    3000U
#define DEFAULT_NEAR_TARGET_DUTY  60U
#define NEAR_TARGET_MIN_UM        1
#define NEAR_TARGET_MAX_UM        10000
#define DEFAULT_OVERCURRENT_CONFIRM_10MS 8U

/* Explicit packing avoids compiler-dependent bit-field order. Bits 0..18
   hold 0..500000 um, 19..30 hold 0..4095 ADC and bit 31 must stay zero. */
typedef uint32_t CalibrationPoint;

static CalibrationPoint PackPoint(int32_t positionUm, uint16_t raw)
{
  return ((uint32_t)raw << 19) | (uint32_t)positionUm;
}

static int32_t PointPosition(CalibrationPoint point)
{
  return (int32_t)(point & 0x7FFFFU);
}

static uint16_t PointRaw(CalibrationPoint point)
{
  /* Keep the reserved bit in the result so validation detects it. */
  return (uint16_t)(point >> 19);
}

typedef struct
{
  uint32_t magic;
  uint16_t version;
  uint16_t toleranceUm;
  int32_t spanUm;
  uint16_t currentLimitMa;
  uint16_t nearTargetUm;
  uint8_t speedPercent;
  uint8_t nearTargetDutyPercent;
  uint8_t invertDirection;
  uint8_t calibrationMask;
  uint8_t pointCount;
  uint8_t startupProtectDelay10Ms;
  uint8_t overCurrentConfirm10Ms;
  uint8_t reserved;
  CalibrationPoint points[CAL_MAX_POINTS];
  uint16_t padding;
  uint16_t checksum;
} ControlParameters;

/* On-flash layouts for the previous three-terminal firmware. */
typedef struct
{
  uint16_t positionTenth;
  uint16_t raw;
} LegacyCalibrationPoint;

typedef struct
{
  uint32_t magic;
  uint16_t version;
  int16_t rawMin;
  int16_t rawMax;
  uint16_t spanTenth;
  uint16_t speedPercent;
  uint16_t toleranceTenth;
  uint16_t currentLimitMa;
  uint8_t nearTargetTenth;
  uint8_t nearTargetDutyPercent;
  uint8_t invertDirection;
  uint8_t calibrationMask;
  uint8_t pointCount;
  uint8_t startupProtectDelay10Ms;
  uint8_t overCurrentConfirm10Ms;
  LegacyCalibrationPoint points[249];
  uint16_t checksum;
} LegacyV4ControlParameters;
typedef struct
{
  uint32_t magic;
  uint16_t version;
  int16_t rawMin;
  int16_t rawMax;
  uint16_t spanTenth;
  uint16_t speedPercent;
  uint16_t toleranceTenth;
  uint16_t currentLimitMa;
  uint16_t nearTargetTenth;
  uint16_t nearTargetDutyPercent;
  uint8_t invertDirection;
  uint8_t calibrationMask;
  uint8_t pointCount;
  uint8_t startupProtectDelay10Ms;
  LegacyCalibrationPoint points[249];
  uint16_t checksum;
} LegacyV3ControlParameters;
typedef struct
{
  uint32_t magic;
  uint16_t version;
  int16_t rawMin;
  int16_t rawMax;
  uint16_t spanTenth;
  uint16_t speedPercent;
  uint16_t toleranceTenth;
  uint16_t currentLimitMa;
  uint8_t invertDirection;
  uint8_t calibrationMask;
  uint8_t pointCount;
  uint8_t reserved;
  LegacyCalibrationPoint points[250];
  uint16_t checksum;
} LegacyV1ControlParameters;

/* Retained only as guarded legacy layouts; their original magic is rejected. */
typedef struct
{
  uint32_t magic;
  uint16_t version;
  int16_t rawMin;
  int16_t rawMax;
  uint16_t spanTenth;
  uint16_t speedPercent;
  uint16_t toleranceTenth;
  uint16_t currentLimitMa;
  uint8_t invertDirection;
  uint8_t calibrationMask;
  uint16_t checksum;
} LegacyParameters;

typedef struct
{
  uint32_t magic;
  uint16_t version;
  int16_t rawMin;
  int16_t rawMax;
  uint16_t spanTenth;
  uint16_t speedPercent;
  uint16_t toleranceTenth;
  uint16_t currentLimitMa;
  uint8_t invertDirection;
  uint8_t calibrationMask;
  uint8_t pointCount;
  uint8_t reserved;
  LegacyCalibrationPoint points[11];
  uint16_t checksum;
} LegacyV2Parameters;

typedef char ParametersFitFlashPage[(sizeof(ControlParameters) == PARAM_PAGE_SIZE &&
                                     offsetof(ControlParameters, points) == 24U &&
                                     offsetof(ControlParameters, checksum) == 1022U &&
                                     CAL_MAX_POINTS == 249U) ? 1 : -1];
typedef char LegacyV4ParametersFitFlashPage[(sizeof(LegacyV4ControlParameters) == PARAM_PAGE_SIZE &&
                                             offsetof(LegacyV4ControlParameters, checksum) == 1022U) ? 1 : -1];
typedef char LegacyV3ParametersFitFlashPage[(sizeof(LegacyV3ControlParameters) == PARAM_PAGE_SIZE) ? 1 : -1];
typedef char LegacyV1ParametersFitFlashPage[(sizeof(LegacyV1ControlParameters) == PARAM_PAGE_SIZE) ? 1 : -1];

typedef enum
{
  MODE_IDLE = 0,
  MODE_MOVE,
  MODE_SETTLE,
  MODE_JOG_EXTEND,
  MODE_JOG_RETRACT
} MotionMode;

typedef enum
{
  FAULT_NONE = 0,
  FAULT_OVERCURRENT,
  FAULT_STALL,
  FAULT_MOVE_TIMEOUT,
  FAULT_POSITION_UNSTABLE
} MotionFault;

static ControlParameters g_parameters;
static char g_rxLine[64];
static uint8_t g_rxLength;
static uint8_t g_rxBuffer[UART_RX_BUFFER_SIZE];
static volatile uint8_t g_rxHead;
static volatile uint8_t g_rxTail;
static volatile uint8_t g_rxOverflow;
static uint8_t g_rxLastWasCr;
static uint8_t g_discardRxLine;
static uint16_t g_positionRaw;
static uint16_t g_currentRaw;
static uint16_t g_currentEstimateMa;
static int32_t g_positionUm = -1;
static int32_t g_targetUm = -1;
static uint8_t g_sensorValid;
static uint8_t g_adcValid;
static uint8_t g_targetReached;
static MotionMode g_mode;
static MotionFault g_fault;
static uint32_t g_nextControlTick;
static uint32_t g_nextTelemetryTick;
static uint32_t g_lastJogCommandTick;
static uint32_t g_driveStartTick;
static uint32_t g_driveOutputStartTick;
static uint8_t g_driveOutputActive;
static uint32_t g_lastProgressTick;
static uint16_t g_lastProgressRaw;
static uint8_t g_feedbackFaultLatched;
static uint16_t g_feedbackFaultRaw;
static uint8_t g_driveDirection;
static uint8_t g_pendingDirection;
static uint8_t g_directionPending;
static uint8_t g_overcurrentCount;
static uint8_t g_pwmStarted;
static uint8_t g_parametersDirty;
static uint32_t g_moveStartTick;
static uint32_t g_settleStartTick;
static uint32_t g_stableStartTick;
static uint8_t g_correctionCount;
static uint16_t g_captureSamples[CAPTURE_SAMPLE_COUNT];
static uint8_t g_captureCount;
static uint8_t g_captureIndex;
static uint8_t g_measurePending;
static int32_t g_measurePosition;
static uint32_t g_lastSampleTick;
static int8_t g_lastMoveSign;

static void SendText(const char *text);
static void SendNumber(int32_t value);
static void StopDrive(void);
static void ProcessCommand(char *line);
static void ProcessUart(void);
static void UpdateMotion(uint32_t now);
static void UpdateTelemetry(uint32_t now);
static uint8_t ReadAdcAverage(uint16_t *position, uint16_t *current, uint8_t *positionValid);
static void RefreshPosition(void);
static uint8_t IsRawPositionPlausible(uint16_t raw);
static const char *ApplyCalibrationPoint(uint8_t oldPositionValid, int32_t oldPosition,
                                         int32_t position, uint16_t raw);

static uint16_t BytesChecksum(const void *data, size_t length)
{
  const uint8_t *bytes = (const uint8_t *)data;
  uint16_t checksum = 0x5A3CU;
  size_t i;

  for (i = 0U; i < length; i++)
  {
    checksum = (uint16_t)((checksum << 5) | (checksum >> 11));
    checksum ^= bytes[i];
  }
  return checksum;
}

static uint16_t ParametersChecksum(const ControlParameters *parameters)
{
  return BytesChecksum(parameters, offsetof(ControlParameters, checksum));
}

static uint8_t SettingsAreValid(int32_t span, uint16_t speed, uint16_t tolerance,
                                uint16_t limit, uint16_t nearTargetUm,
                                uint16_t nearTargetDutyPercent, uint8_t invert)
{
  return (uint8_t)(span >= SPAN_MIN_UM && span <= SPAN_MAX_UM &&
                   speed >= 25U && speed <= 100U &&
                   tolerance <= TOLERANCE_MAX_UM && limit <= 1200U &&
                   nearTargetUm >= NEAR_TARGET_MIN_UM && nearTargetUm <= NEAR_TARGET_MAX_UM &&
                   nearTargetDutyPercent >= 25U && nearTargetDutyPercent <= 100U &&
                   invert <= 1U);
}

static uint8_t LegacySpeedIsValid(uint16_t speed)
{
  return (uint8_t)(speed >= 20U && speed <= 60U);
}

static uint8_t CalibrationMask(const ControlParameters *parameters)
{
  uint8_t mask = 0U;
  if (parameters->pointCount != 0U)
  {
    if (PointPosition(parameters->points[0]) == 0) { mask |= 1U; }
    if (PointPosition(parameters->points[parameters->pointCount - 1U]) == parameters->spanUm)
    { mask |= 2U; }
  }
  return mask;
}

/* Validate edits before modifying the table. With both indexes 0xFF,
   the same validator checks an existing table in place. */
static CalibrationPoint EditedCalibrationPoint(const ControlParameters *parameters,
                                                uint8_t removeIndex, uint8_t insertIndex,
                                                CalibrationPoint replacement, uint8_t outputIndex)
{
  uint8_t sourceIndex;
  if (outputIndex == insertIndex) { return replacement; }
  sourceIndex = outputIndex;
  if (outputIndex > insertIndex) { sourceIndex--; }
  if (removeIndex != 0xFFU && sourceIndex >= removeIndex) { sourceIndex++; }
  return parameters->points[sourceIndex];
}

static const char *CalibrationEditError(const ControlParameters *parameters,
                                        uint8_t removeIndex, uint8_t insertIndex,
                                        CalibrationPoint replacement, uint8_t outputCount)
{
  uint8_t i;
  int32_t direction = 0;
  CalibrationPoint previous = 0U;
  CalibrationPoint first = 0U;
  CalibrationPoint last = 0U;
  if (outputCount > CAL_MAX_POINTS) { return "CAL_TABLE_FULL"; }
  for (i = 0U; i < outputCount; i++)
  {
    CalibrationPoint point = EditedCalibrationPoint(parameters, removeIndex, insertIndex,
                                                    replacement, i);
    if (PointPosition(point) > parameters->spanUm || PointRaw(point) > SENSOR_RAW_MAX)
    { return "CAL_POINT_RANGE"; }
    if (i != 0U)
    {
      int32_t gap = (int32_t)PointRaw(point) - PointRaw(previous);
      if (PointPosition(point) < PointPosition(previous) + CAL_MIN_POSITION_GAP_UM ||
          (gap > -CAL_MIN_RAW_GAP && gap < CAL_MIN_RAW_GAP))
      { return "CAL_SPACING"; }
      if (direction != 0 && ((direction > 0) != (gap > 0)))
      { return "CAL_NON_MONOTONIC"; }
      direction = gap;
    }
    if (i == 0U) { first = point; }
    previous = point;
    last = point;
  }
  if (outputCount >= 2U && PointPosition(first) == 0 &&
      PointPosition(last) == parameters->spanUm)
  {
    int32_t gap = (int32_t)PointRaw(last) - PointRaw(first);
    if (gap > -100 && gap < 100) { return "ENDPOINT_SPAN_TOO_SMALL"; }
  }
  return NULL;
}

static const char *CalibrationError(const ControlParameters *parameters)
{
  return CalibrationEditError(parameters, 0xFFU, 0xFFU, 0U, parameters->pointCount);
}

static void SyncEndpoints(ControlParameters *parameters)
{
  parameters->calibrationMask = CalibrationMask(parameters);
}

static void SetDefaults(void)
{
  memset(&g_parameters, 0, sizeof(g_parameters));
  g_parameters.magic = PARAM_MAGIC;
  g_parameters.version = PARAM_VERSION;
  g_parameters.spanUm = 50000;
  g_parameters.speedPercent = 35U;
  g_parameters.toleranceUm = 500U;
  g_parameters.currentLimitMa = 660U;
  g_parameters.nearTargetUm = DEFAULT_NEAR_TARGET_UM;
  g_parameters.nearTargetDutyPercent = DEFAULT_NEAR_TARGET_DUTY;
  g_parameters.startupProtectDelay10Ms = 0U;
  g_parameters.overCurrentConfirm10Ms = DEFAULT_OVERCURRENT_CONFIRM_10MS;
  g_parametersDirty = 1U;
}

static uint8_t ParametersAreValid(const ControlParameters *parameters)
{
  return (uint8_t)(parameters->magic == PARAM_MAGIC &&
                   parameters->version == PARAM_VERSION &&
                   parameters->checksum == ParametersChecksum(parameters) &&
                   SettingsAreValid(parameters->spanUm, parameters->speedPercent,
                     parameters->toleranceUm, parameters->currentLimitMa,
                     parameters->nearTargetUm, parameters->nearTargetDutyPercent,
                     parameters->invertDirection) &&
                   CalibrationError(parameters) == NULL &&
                   parameters->calibrationMask == CalibrationMask(parameters));
}

/* V1..V4 share their first 18 bytes. Read old-format data directly from
   flash; conversion never needs a second 1 KiB buffer or writes the page. */
static uint8_t LoadLegacyParameters(void)
{
  const LegacyV4ControlParameters *v4 = (const LegacyV4ControlParameters *)PARAM_FLASH_ADDRESS;
  const LegacyV3ControlParameters *v3 = (const LegacyV3ControlParameters *)PARAM_FLASH_ADDRESS;
  const LegacyV2Parameters *v2 = (const LegacyV2Parameters *)PARAM_FLASH_ADDRESS;
  const LegacyV1ControlParameters *v1 = (const LegacyV1ControlParameters *)PARAM_FLASH_ADDRESS;
  const LegacyParameters *compact = (const LegacyParameters *)PARAM_FLASH_ADDRESS;
  const LegacyCalibrationPoint *points = NULL;
  uint8_t count = 0U;
  uint8_t mask;
  uint8_t i;
  uint16_t speed = v4->speedPercent;

  if (v4->magic != PARAM_MAGIC || v4->spanTenth < 10U || v4->spanTenth > 5000U ||
      v4->toleranceTenth > 50U || v4->currentLimitMa > 1200U)
  { return 0U; }

  if (v4->version <= 3U)
  {
    if (!LegacySpeedIsValid(speed) ||
        (v4->version <= 2U && (v4->toleranceTenth < 2U || v4->currentLimitMa < 200U)))
    { return 0U; }
    if (speed < 25U) { speed = 25U; }
  }
  if (speed < 25U || speed > 100U) { return 0U; }
  g_parameters.spanUm = v4->spanTenth * UM_PER_LEGACY_TENTH;
  g_parameters.speedPercent = (uint8_t)speed;
  g_parameters.toleranceUm = (uint16_t)(v4->toleranceTenth * UM_PER_LEGACY_TENTH);
  g_parameters.currentLimitMa = v4->currentLimitMa;

  if (v4->version == 4U &&
      v4->checksum == BytesChecksum(v4, offsetof(LegacyV4ControlParameters, checksum)))
  {
    if (v4->pointCount > CAL_MAX_POINTS || v4->nearTargetTenth < 1U || v4->nearTargetTenth > 100U)
    { return 0U; }
    g_parameters.nearTargetUm = (uint16_t)(v4->nearTargetTenth * UM_PER_LEGACY_TENTH);
    g_parameters.nearTargetDutyPercent = v4->nearTargetDutyPercent;
    g_parameters.startupProtectDelay10Ms = v4->startupProtectDelay10Ms;
    g_parameters.overCurrentConfirm10Ms = v4->overCurrentConfirm10Ms;
    g_parameters.invertDirection = v4->invertDirection;
    mask = v4->calibrationMask;
    count = v4->pointCount;
    points = v4->points;
  }
  else if (v3->version == 3U &&
           v3->checksum == BytesChecksum(v3, offsetof(LegacyV3ControlParameters, checksum)))
  {
    if (v3->pointCount > CAL_MAX_POINTS || v3->nearTargetTenth < 1U || v3->nearTargetTenth > 100U ||
        v3->nearTargetDutyPercent > 100U)
    { return 0U; }
    g_parameters.nearTargetUm = (uint16_t)(v3->nearTargetTenth * UM_PER_LEGACY_TENTH);
    g_parameters.nearTargetDutyPercent = (uint8_t)v3->nearTargetDutyPercent;
    g_parameters.startupProtectDelay10Ms = v3->startupProtectDelay10Ms;
    g_parameters.invertDirection = v3->invertDirection;
    mask = v3->calibrationMask;
    count = v3->pointCount;
    points = v3->points;
  }
  else if (v2->version == 2U &&
           v2->checksum == BytesChecksum(v2, offsetof(LegacyV2Parameters, checksum)))
  {
    if (v2->pointCount > 11U) { return 0U; }
    /* V1/V2 tables used the previous bridge-channel mapping. */
    g_parameters.invertDirection = (uint8_t)(v2->invertDirection ^ 1U);
    mask = v2->calibrationMask;
    count = v2->pointCount;
    points = v2->points;
  }
  else if (v1->version == 1U &&
           v1->checksum == BytesChecksum(v1, offsetof(LegacyV1ControlParameters, checksum)))
  {
    if (v1->pointCount > 250U) { return 0U; }
    g_parameters.invertDirection = (uint8_t)(v1->invertDirection ^ 1U);
    mask = v1->calibrationMask;
    count = v1->pointCount;
    points = v1->points;
  }
  else if (compact->version == 1U &&
           compact->checksum == BytesChecksum(compact, offsetof(LegacyParameters, checksum)))
  {
    g_parameters.invertDirection = compact->invertDirection;
    mask = compact->calibrationMask;
    if (mask & 1U)
    {
      if ((uint16_t)compact->rawMin > SENSOR_RAW_MAX) { return 0U; }
      g_parameters.points[count++] = PackPoint(0, (uint16_t)compact->rawMin);
    }
    if (mask & 2U)
    {
      if ((uint16_t)compact->rawMax > SENSOR_RAW_MAX) { return 0U; }
      g_parameters.points[count++] = PackPoint(g_parameters.spanUm, (uint16_t)compact->rawMax);
    }
  }
  else { return 0U; }

  g_parameters.pointCount = count > CAL_MAX_POINTS ? CAL_MAX_POINTS : count;
  if (points != NULL)
  {
    for (i = 0U; i < g_parameters.pointCount; i++)
    {
      /* A full V1 table had 250 points. Keep both endpoints. */
      uint8_t source = (count > CAL_MAX_POINTS && i == CAL_MAX_POINTS - 1U) ?
                       (uint8_t)(count - 1U) : i;
      if (points[source].positionTenth > v4->spanTenth || points[source].raw > SENSOR_RAW_MAX)
      { return 0U; }
      g_parameters.points[i] = PackPoint(points[source].positionTenth * UM_PER_LEGACY_TENTH,
                                        points[source].raw);
    }
  }
  g_parameters.calibrationMask = mask;
  g_parameters.checksum = ParametersChecksum(&g_parameters);
  return (uint8_t)(ParametersAreValid(&g_parameters) &&
                   (!(mask & 1U) || PointRaw(g_parameters.points[0]) == v4->rawMin) &&
                   (!(mask & 2U) ||
                     PointRaw(g_parameters.points[g_parameters.pointCount - 1U]) == v4->rawMax));
}

static void LoadParameters(void)
{
  const ControlParameters *saved = (const ControlParameters *)PARAM_FLASH_ADDRESS;
  if (ParametersAreValid(saved))
  {
    memcpy(&g_parameters, saved, sizeof(g_parameters));
    g_parametersDirty = 0U;
    return;
  }
  SetDefaults();
  if (!LoadLegacyParameters()) { SetDefaults(); }
}

static HAL_StatusTypeDef SaveParameters(void)
{
  FLASH_EraseInitTypeDef erase;
  uint32_t pageError = 0U;
  const uint8_t *bytes;
  size_t offset;
  HAL_StatusTypeDef result;

  g_parameters.magic = PARAM_MAGIC;
  g_parameters.version = PARAM_VERSION;
  g_parameters.checksum = ParametersChecksum(&g_parameters);
  if (!ParametersAreValid(&g_parameters)) { return HAL_ERROR; }
  bytes = (const uint8_t *)&g_parameters;

  result = HAL_FLASH_Unlock();
  if (result != HAL_OK)
  {
    return result;
  }

  erase.TypeErase = FLASH_TYPEERASE_PAGES;
  erase.PageAddress = PARAM_FLASH_ADDRESS;
  erase.NbPages = 1U;
  result = HAL_FLASHEx_Erase(&erase, &pageError);
  if (result == HAL_OK)
  {
    for (offset = 0U; offset < sizeof(g_parameters); offset += 2U)
    {
      uint16_t value = (uint16_t)bytes[offset] |
                       ((uint16_t)bytes[offset + 1U] << 8);
      result = HAL_FLASH_Program(FLASH_TYPEPROGRAM_HALFWORD,
                                 PARAM_FLASH_ADDRESS + (uint32_t)offset, value);
      if (result != HAL_OK)
      {
        break;
      }
    }
  }

  (void)HAL_FLASH_Lock();
  if (result == HAL_OK && (!ParametersAreValid((const ControlParameters *)PARAM_FLASH_ADDRESS) ||
      memcmp((const void *)PARAM_FLASH_ADDRESS, &g_parameters, sizeof(g_parameters)) != 0))
  {
    result = HAL_ERROR;
  }
  if (result == HAL_OK) { g_parametersDirty = 0U; }
  return result;
}

static void SetPwm(uint16_t inputA, uint16_t inputB)
{
  uint8_t outputActive = (uint8_t)(inputA != 0U || inputB != 0U);
  if (!g_pwmStarted)
  {
    return;
  }
  if (outputActive && !g_driveOutputActive)
  {
    g_driveOutputStartTick = HAL_GetTick();
  }
  g_driveOutputActive = outputActive;
  __HAL_TIM_SET_COMPARE(&htim3, TIM_CHANNEL_1, inputA);
  __HAL_TIM_SET_COMPARE(&htim3, TIM_CHANNEL_2, inputB);
}

static void StopDrive(void)
{
  SetPwm(0U, 0U);
  g_directionPending = 0U;
  g_targetReached = 0U;
  g_overcurrentCount = 0U;
  g_captureCount = 0U;
  if (g_mode != MODE_IDLE)
  {
    g_mode = MODE_IDLE;
  }
}

static void LatchFault(MotionFault fault)
{
  StopDrive();
  g_fault = fault;
  g_targetUm = -1;
}

static void SendText(const char *text)
{
  uint16_t length = 0U;
  const char *cursor = text;
  while (*cursor++ != '\0')
  {
    length++;
  }
  if (length != 0U)
  {
    (void)HAL_UART_Transmit(&huart1, (uint8_t *)text, length, 20U);
  }
}

static void SendNumber(int32_t value)
{
  /* One UART write per number keeps full 249-point lists responsive. */
  char digits[12];
  char *cursor = digits + sizeof(digits);
  uint32_t magnitude = value < 0 ? 0U - (uint32_t)value : (uint32_t)value;
  *--cursor = '\0';
  do
  {
    *--cursor = (char)('0' + magnitude % 10U);
    magnitude /= 10U;
  } while (magnitude != 0U);
  if (value < 0) { *--cursor = '-'; }
  SendText(cursor);
}

static void SendField(int32_t value)
{
  SendNumber(value);
  SendText(",");
}

static void SendOk(const char *detail)
{
  SendText("A,OK,");
  SendText(detail);
  SendText("\r\n");
}

static void SendError(const char *detail)
{
  SendText("A,ERR,");
  SendText(detail);
  SendText("\r\n");
}

static uint8_t ReadAdcAverage(uint16_t *position, uint16_t *current, uint8_t *positionValid)
{
  uint32_t positionSum = 0U;
  uint32_t currentSum = 0U;
  uint8_t sample;
  uint8_t rawInvalid = 0U;

  for (sample = 0U; sample < ADC_SAMPLE_COUNT; sample++)
  {
    if (HAL_ADC_Start(&hadc) != HAL_OK ||
        HAL_ADC_PollForConversion(&hadc, 5U) != HAL_OK)
    {
      (void)HAL_ADC_Stop(&hadc);
      return 0U;
    }
    {
      uint32_t raw = HAL_ADC_GetValue(&hadc);
      if (raw > SENSOR_RAW_MAX ||
          !IsRawPositionPlausible((uint16_t)raw))
      { rawInvalid = 1U; }
      positionSum += raw;
    }

    if (HAL_ADC_PollForConversion(&hadc, 5U) != HAL_OK)
    {
      (void)HAL_ADC_Stop(&hadc);
      return 0U;
    }
    currentSum += HAL_ADC_GetValue(&hadc);
    if (HAL_ADC_Stop(&hadc) != HAL_OK)
    {
      return 0U;
    }
  }

  *position = (uint16_t)((positionSum + ADC_SAMPLE_COUNT / 2U) / ADC_SAMPLE_COUNT);
  *positionValid = (uint8_t)!rawInvalid;
  *current = (uint16_t)((currentSum + ADC_SAMPLE_COUNT / 2U) / ADC_SAMPLE_COUNT);
  return 1U;
}

static uint8_t IsRawPositionPlausible(uint16_t raw)
{
  int32_t low = SENSOR_RAW_MIN;
  int32_t high = SENSOR_RAW_MAX;

  if (g_parameters.calibrationMask == 3U)
  {
    int32_t start = PointRaw(g_parameters.points[0]);
    int32_t end = PointRaw(g_parameters.points[g_parameters.pointCount - 1U]);
    int32_t endpointLow = start < end ? start : end;
    int32_t endpointHigh = start > end ? start : end;
    low = endpointLow - SENSOR_CAL_MARGIN;
    high = endpointHigh + SENSOR_CAL_MARGIN;
  }

  return (uint8_t)(raw <= SENSOR_RAW_MAX &&
                   raw >= low && raw <= high);
}

static void RefreshPosition(void)
{
  uint8_t i;
  CalibrationPoint left, right;
  uint8_t ascending;
  int32_t rawOffset;
  uint32_t rawGap, distance;

  g_sensorValid = (uint8_t)(!g_feedbackFaultLatched &&
                             IsRawPositionPlausible(g_positionRaw));
  if (!g_sensorValid || g_parameters.calibrationMask != 3U)
  {
    g_positionUm = -1;
    g_targetReached = 0U;
    return;
  }

  /* Locate the bracketing pair for either direction of ADC travel. */
  ascending = (uint8_t)(PointRaw(g_parameters.points[0]) <
                        PointRaw(g_parameters.points[g_parameters.pointCount - 1U]));
  i = 1U;
  while (i < g_parameters.pointCount - 1U &&
         (ascending ? g_positionRaw > PointRaw(g_parameters.points[i]) :
                      g_positionRaw < PointRaw(g_parameters.points[i])))
  { i++; }
  left = g_parameters.points[i - 1U];
  right = g_parameters.points[i];
  rawOffset = ascending ? (int32_t)g_positionRaw - PointRaw(left) :
                         (int32_t)PointRaw(left) - g_positionRaw;
  rawGap = ascending ? (uint32_t)PointRaw(right) - PointRaw(left) :
                       (uint32_t)PointRaw(left) - PointRaw(right);
  /* Clamp beyond the endpoints before interpolating. All products fit:
     4095 * 500000 + 2047 < INT32_MAX. Use only unsigned division on M0. */
  if (rawOffset <= 0) { g_positionUm = PointPosition(left); }
  else if ((uint32_t)rawOffset >= rawGap) { g_positionUm = PointPosition(right); }
  else
  {
    distance = (uint32_t)(PointPosition(right) - PointPosition(left));
    g_positionUm = PointPosition(left) +
        (int32_t)(((uint32_t)rawOffset * distance + rawGap / 2U) / rawGap);
  }
  if (g_targetReached && (g_targetUm < 0 ||
      g_positionUm > g_targetUm + g_parameters.toleranceUm ||
      g_positionUm < g_targetUm - g_parameters.toleranceUm))
  { g_targetReached = 0U; }
}

/* Commands use decimal millimetres. Reject excess digits rather than rounding. */
static uint8_t ParseMm(const char *text, int32_t *value)
{
  int32_t number = 0;
  uint8_t remaining = 3U;
  if (*text < '0' || *text > '9') { return 0U; }
  while (*text >= '0' && *text <= '9')
  {
    number = number * 10 + (*text++ - '0');
    if (number > SPAN_MAX_UM / UM_PER_MM) { return 0U; }
  }
  if (*text == '.')
  {
    text++;
    if (*text < '0' || *text > '9') { return 0U; }
    while (remaining != 0U && *text >= '0' && *text <= '9')
    {
      number = number * 10 + (*text++ - '0');
      remaining--;
    }
  }
  if (*text != '\0') { return 0U; }
  while (remaining != 0U) { number *= 10; remaining--; }
  if (number > SPAN_MAX_UM) { return 0U; }
  *value = number;
  return 1U;
}

static uint8_t ParseUnsigned(const char *text, uint16_t *value)
{
  uint32_t result = 0U;
  const char *cursor = text;

  if (*cursor == '\0')
  {
    return 0U;
  }
  while (*cursor >= '0' && *cursor <= '9')
  {
    result = result * 10U + (uint32_t)(*cursor - '0');
    if (result > 65535U)
    {
      return 0U;
    }
    cursor++;
  }
  if (*cursor != '\0')
  {
    return 0U;
  }
  *value = (uint16_t)result;
  return 1U;
}

static void MarkConfigurationChanged(void)
{
  g_parametersDirty = 1U;
  g_targetReached = 0U;
  g_targetUm = -1;
  SyncEndpoints(&g_parameters);
  RefreshPosition();
}

static uint8_t CaptureRaw(uint16_t *raw, uint16_t *lowOut, uint16_t *highOut)
{
  uint16_t low = SENSOR_RAW_MAX;
  uint16_t high = 0U;
  uint32_t sum = 0U;
  uint8_t i;
  if (g_mode != MODE_IDLE || !g_adcValid || g_fault != FAULT_NONE ||
      g_positionRaw > SENSOR_RAW_MAX ||
      (uint32_t)(HAL_GetTick() - g_lastSampleTick) > 100U)
  {
    SendError("SENSOR_OR_MOTION");
    return 0U;
  }
  if (g_captureCount < CAPTURE_SAMPLE_COUNT)
  {
    SendError("SENSOR_UNSTABLE");
    return 0U;
  }
  for (i = 0U; i < CAPTURE_SAMPLE_COUNT; i++)
  {
    uint16_t value = g_captureSamples[i];
    if (value < low) { low = value; }
    if (value > high) { high = value; }
    sum += value;
  }
  if ((uint16_t)(high - low) > CAPTURE_MAX_SPREAD)
  {
    SendError("SENSOR_UNSTABLE");
    return 0U;
  }
  /* Drop the single low and high outlier before averaging the stable window. */
  *raw = (uint16_t)((sum - low - high + (CAPTURE_SAMPLE_COUNT - 2U) / 2U) /
                    (CAPTURE_SAMPLE_COUNT - 2U));
  if (lowOut != NULL) { *lowOut = low; }
  if (highOut != NULL) { *highOut = high; }
  return 1U;
}

static void CommandCalibration(int32_t position, const char *ack)
{
  uint16_t raw;
  const char *error;
  if (!CaptureRaw(&raw, NULL, NULL)) { return; }
  error = ApplyCalibrationPoint(0U, 0U, position, raw);
  if (error != NULL)
  {
    SendError(error);
    return;
  }
  SendOk(ack);
}

static void StartMeasureCalibrationPoint(int32_t position)
{
  if (position < 0 || position > g_parameters.spanUm)
  {
    SendError("CAL_POINT_RANGE");
    return;
  }
  if (g_mode != MODE_IDLE || g_fault != FAULT_NONE || !g_sensorValid ||
      g_positionRaw > SENSOR_RAW_MAX)
  {
    SendError("SENSOR_OR_MOTION");
    return;
  }
  if (!g_adcValid || (uint32_t)(HAL_GetTick() - g_lastSampleTick) > 100U)
  {
    SendError("ADC_ERROR");
    return;
  }
  g_measurePosition = position;
  g_measurePending = 1U;
  g_captureCount = 0U;
  g_captureIndex = 0U;
}

static void CompleteMeasureCalibrationPoint(void)
{
  uint16_t raw, low, high;
  if (!CaptureRaw(&raw, &low, &high)) { return; }
  SendText("A,OK,CAL_MEASURED,");
  SendField(g_measurePosition);
  SendField(raw);
  SendField(low);
  SendNumber(high); SendText("\r\n");
}

/* Keep table moves aligned. Each calibration point is one 32-bit word. */
static void RemoveCalibrationAt(uint8_t index)
{
  g_parameters.pointCount--;
  for (; index < g_parameters.pointCount; index++)
  {
    g_parameters.points[index] = g_parameters.points[index + 1U];
  }
  g_parameters.points[index] = 0U;
}

static const char *ApplyCalibrationPoint(uint8_t oldPositionValid, int32_t oldPosition,
                                         int32_t position, uint16_t raw)
{
  uint8_t removeIndex = 0xFFU;
  uint8_t insertIndex = 0U;
  uint8_t remainingCount;
  uint8_t outputCount;
  uint8_t i;
  CalibrationPoint replacement;
  const char *error;

  if (position < 0 || position > g_parameters.spanUm || raw > SENSOR_RAW_MAX)
  { return "CAL_POINT_RANGE"; }
  if (oldPositionValid)
  {
    for (i = 0U; i < g_parameters.pointCount; i++)
    {
      if (PointPosition(g_parameters.points[i]) == oldPosition) { removeIndex = i; break; }
    }
    if (removeIndex == 0xFFU) { return "CAL_POINT_NOT_FOUND"; }
  }
  else
  {
    for (i = 0U; i < g_parameters.pointCount; i++)
    {
      if (PointPosition(g_parameters.points[i]) == position) { removeIndex = i; break; }
    }
  }

  remainingCount = (uint8_t)(g_parameters.pointCount - (removeIndex == 0xFFU ? 0U : 1U));
  for (i = 0U; i < g_parameters.pointCount; i++)
  {
    if (i == removeIndex) { continue; }
    if (PointPosition(g_parameters.points[i]) == position) { return "CAL_POINT_EXISTS"; }
    if (PointPosition(g_parameters.points[i]) < position) { insertIndex++; }
  }
  outputCount = (uint8_t)(remainingCount + 1U);
  if (outputCount > CAL_MAX_POINTS) { return "CAL_TABLE_FULL"; }
  replacement = PackPoint(position, raw);
  error = CalibrationEditError(&g_parameters, removeIndex, insertIndex, replacement, outputCount);
  if (error != NULL) { return error; }

  if (removeIndex != 0xFFU) { RemoveCalibrationAt(removeIndex); }
  for (i = g_parameters.pointCount; i > insertIndex; i--)
  {
    g_parameters.points[i] = g_parameters.points[i - 1U];
  }
  g_parameters.points[insertIndex] = replacement;
  g_parameters.pointCount++;
  MarkConfigurationChanged();
  return NULL;
}

static void DeleteCalibration(int32_t position)
{
  uint8_t i;
  for (i = 0U; i < g_parameters.pointCount; i++)
  {
    if (PointPosition(g_parameters.points[i]) == position)
    {
      RemoveCalibrationAt(i);
      MarkConfigurationChanged();
      SendOk("CAL_DELETED");
      return;
    }
  }
  SendError("CAL_POINT_NOT_FOUND");
}

static void SendCalibration(void)
{
  uint8_t i;
  SendText("C,"); SendNumber(g_parameters.pointCount);
  for (i = 0U; i < g_parameters.pointCount; i++)
  {
    SendText(","); SendNumber(PointPosition(g_parameters.points[i]));
    SendText(","); SendNumber(PointRaw(g_parameters.points[i]));
  }
  SendText("\r\n");
  SendOk("CAL_LIST");
}

static void ClearCalibration(void)
{
  g_parameters.pointCount = 0U;
  memset(g_parameters.points, 0, sizeof(g_parameters.points));
  MarkConfigurationChanged();
}

static void BeginProgressWatch(uint32_t now)
{
  g_lastProgressTick = now;
  g_lastProgressRaw = g_positionRaw;
  g_captureCount = 0U;
}

static uint8_t PositionRawChanged(uint16_t raw, uint16_t reference)
{
  int32_t delta = (int32_t)raw - reference;
  return (uint8_t)(delta >= 6 || delta <= -6);
}

static void StartJog(uint8_t extend)
{
  MotionMode requested = extend ? MODE_JOG_EXTEND : MODE_JOG_RETRACT;
  uint32_t now = HAL_GetTick();
  if (g_fault != FAULT_NONE)
  {
    SendError("FAULT_LATCHED");
    return;
  }
  if (!g_adcValid || (uint32_t)(now - g_lastSampleTick) > 100U)
  {
    SendError("ADC_ERROR");
    return;
  }
  /* Same-direction lease renewal must not reset the stall observation. */
  if (g_mode != requested)
  {
    SetPwm(0U, 0U);
    BeginProgressWatch(now);
  }
  g_mode = requested;
  g_targetReached = 0U;
  g_lastJogCommandTick = now;
  g_targetUm = -1;
  SendOk(extend ? "JOG_EXTEND" : "JOG_RETRACT");
}

static uint8_t SplitArguments(char *text, char **tokens, uint8_t count)
{
  uint8_t i;
  char *cursor = text;
  for (i = 0U; i < count; i++)
  {
    while (*cursor == ' ' || *cursor == '\t') { cursor++; }
    if (*cursor == '\0') { return 0U; }
    tokens[i] = cursor;
    while (*cursor != '\0' && *cursor != ' ' && *cursor != '\t') { cursor++; }
    if (*cursor != '\0') { *cursor++ = '\0'; }
  }
  while (*cursor == ' ' || *cursor == '\t') { cursor++; }
  return (uint8_t)(*cursor == '\0');
}

static void ProcessCommand(char *line)
{
  char *argument;
  char *tokens[3];
  int32_t valueUm;
  int32_t oldPositionUm;
  int32_t newPositionUm;
  uint16_t unsignedValue;
  uint16_t rawValue;
  const char *calibrationError;

  while (*line == ' ' || *line == '\t')
  {
    line++;
  }
  if (*line == '\0')
  {
    return;
  }
  argument = line + strlen(line);
  while (argument > line && (argument[-1] == ' ' || argument[-1] == '\t')) { *--argument = '\0'; }
  if (g_measurePending && strcmp(line, "STOP") != 0 &&
      strcmp(line, "PING") != 0 && strcmp(line, "STATUS") != 0 &&
      strcmp(line, "CLEAR_FAULT") != 0)
  {
    SendError("CAL_MEASURE_BUSY");
    return;
  }
  if (g_mode != MODE_IDLE && (strncmp(line, "SET ", 4U) == 0 || strncmp(line, "CAL_", 4U) == 0))
  {
    SendError("STOP_BEFORE_CONFIG");
    return;
  }

  if (strcmp(line, "PING") == 0 || strcmp(line, "STATUS") == 0)
  {
    SendOk("READY_3PIN_V8");
  }
  else if (strcmp(line, "STOP") == 0)
  {
    StopDrive();
    g_measurePending = 0U;
    g_captureCount = 0U;
    g_targetUm = -1;
    SendOk("STOPPED");
  }
  else if (strcmp(line, "CAL_MIN") == 0)
  {
    CommandCalibration(0U, "CAL_MIN");
  }
  else if (strcmp(line, "CAL_MAX") == 0)
  {
    CommandCalibration(g_parameters.spanUm, "CAL_MAX");
  }
  else if (strcmp(line, "CAL_LIST") == 0)
  {
    SendCalibration();
  }
  else if (strncmp(line, "CAL_MEASURE ", 12U) == 0)
  {
    if (!ParseMm(line + 12U, &valueUm) || valueUm > g_parameters.spanUm)
    { SendError("CAL_POINT_RANGE"); }
    else { StartMeasureCalibrationPoint(valueUm); }
  }
  else if (strncmp(line, "CAL_POINT ", 10U) == 0 || strncmp(line, "CAL_DELETE ", 11U) == 0)
  {
    uint8_t deleting = (uint8_t)(line[4] == 'D');
    if (!ParseMm(line + (deleting ? 11U : 10U), &valueUm) || valueUm > g_parameters.spanUm)
    { SendError("CAL_POINT_RANGE"); }
    else if (deleting) { DeleteCalibration(valueUm); }
    else { CommandCalibration(valueUm, "CAL_POINT"); }
  }
  else if (strncmp(line, "CAL_SET ", 8U) == 0)
  {
    if (!SplitArguments(line + 8U, tokens, 2U) ||
        !ParseMm(tokens[0], &valueUm) ||
        !ParseUnsigned(tokens[1], &rawValue) || valueUm > g_parameters.spanUm)
    { SendError("CAL_POINT_RANGE"); }
    else
    {
      calibrationError = ApplyCalibrationPoint(0U, 0U, valueUm, rawValue);
      if (calibrationError == NULL) { SendOk("CAL_SET"); }
      else { SendError(calibrationError); }
    }
  }
  else if (strncmp(line, "CAL_EDIT ", 9U) == 0)
  {
    if (!SplitArguments(line + 9U, tokens, 3U) ||
        !ParseMm(tokens[0], &oldPositionUm) ||
        !ParseMm(tokens[1], &newPositionUm) ||
        !ParseUnsigned(tokens[2], &rawValue) ||
        oldPositionUm > g_parameters.spanUm || newPositionUm > g_parameters.spanUm)
    { SendError("CAL_POINT_RANGE"); }
    else
    {
      calibrationError = ApplyCalibrationPoint(1U, oldPositionUm,
                                               newPositionUm, rawValue);
      if (calibrationError == NULL) { SendOk("CAL_EDITED"); }
      else { SendError(calibrationError); }
    }
  }
  else if (strcmp(line, "CAL_CLEAR") == 0)
  {
    ClearCalibration();
    SendOk("CAL_CLEARED");
  }
  else if (strcmp(line, "SAVE") == 0)
  {
    if (g_mode != MODE_IDLE)
    {
      SendError("STOP_BEFORE_SAVE");
    }
    else if (SaveParameters() == HAL_OK)
    {
      SendOk("SAVED");
    }
    else
    {
      SendError("FLASH_SAVE");
    }
  }
  else if (strncmp(line, "MOVE ", 5U) == 0)
  {
    if (!ParseMm(line + 5U, &valueUm) ||
        valueUm < 0 || valueUm > g_parameters.spanUm)
    {
      SendError("TARGET_RANGE");
    }
    else if (g_parameters.calibrationMask != 3U || !g_adcValid || !g_sensorValid ||
             (uint32_t)(HAL_GetTick() - g_lastSampleTick) > 100U)
    {
      SendError("POSITION_UNCALIBRATED_OR_INVALID");
    }
    else if (g_fault != FAULT_NONE)
    {
      SendError("FAULT_LATCHED");
    }
    else
    {
      g_targetUm = valueUm;
      g_mode = MODE_MOVE;
      g_targetReached = 0U;
      SetPwm(0U, 0U);
      g_moveStartTick = HAL_GetTick();
      g_correctionCount = 0U;
      g_lastMoveSign = 0;
      BeginProgressWatch(g_moveStartTick);
      SendOk("MOVE_ACCEPTED");
    }
  }
  else if (strcmp(line, "JOG EXTEND") == 0)
  {
    StartJog(1U);
  }
  else if (strcmp(line, "JOG RETRACT") == 0)
  {
    StartJog(0U);
  }
  else if (strncmp(line, "SET SPAN ", 9U) == 0)
  {
    if (!ParseMm(line + 9U, &valueUm) || valueUm < SPAN_MIN_UM || valueUm > SPAN_MAX_UM)
    {
      SendError("SPAN_RANGE_1_TO_500_MM");
    }
    else
    {
      if (g_parameters.spanUm != valueUm)
      {
        g_parameters.spanUm = valueUm;
        ClearCalibration();
        SendOk("SPAN_SET_CAL_CLEARED");
      }
      else { SendOk("SPAN_SET"); }
    }
  }
  else if (strncmp(line, "SET SPEED ", 10U) == 0)
  {
    if (!ParseUnsigned(line + 10U, &unsignedValue) || unsignedValue < 25U || unsignedValue > 100U)
    {
      SendError("SPEED_RANGE_25_TO_100");
    }
    else
    {
      g_parameters.speedPercent = (uint8_t)unsignedValue;
      MarkConfigurationChanged();
      SendOk("SPEED_SET");
    }
  }
  else if (strncmp(line, "SET TOL ", 8U) == 0)
  {
    if (!ParseMm(line + 8U, &valueUm) || valueUm > TOLERANCE_MAX_UM)
    {
      SendError("TOL_RANGE_0_TO_5_MM");
    }
    else
    {
      g_parameters.toleranceUm = (uint16_t)valueUm;
      MarkConfigurationChanged();
      SendOk("TOL_SET");
    }
  }
  else if (strncmp(line, "SET LIMIT ", 10U) == 0)
  {
    if (!ParseUnsigned(line + 10U, &unsignedValue) || unsignedValue > 1200U)
    {
      SendError("LIMIT_RANGE_0_TO_1200_MA");
    }
    else
    {
      g_parameters.currentLimitMa = unsignedValue;
      g_overcurrentCount = 0U;
      MarkConfigurationChanged();
      SendOk("LIMIT_SET");
    }
  }
  else if (strncmp(line, "SET STARTUP_DELAY ", 18U) == 0)
  {
    if (!ParseUnsigned(line + 18U, &unsignedValue) || unsignedValue > 2550U ||
        (unsignedValue % 10U) != 0U)
    {
      SendError("STARTUP_DELAY_RANGE_0_TO_2550_STEP_10_MS");
    }
    else
    {
      g_parameters.startupProtectDelay10Ms = (uint8_t)(unsignedValue / 10U);
      g_overcurrentCount = 0U;
      MarkConfigurationChanged();
      SendOk("STARTUP_DELAY_SET");
    }
  }
  else if (strncmp(line, "SET OVERCURRENT_CONFIRM ", 24U) == 0)
  {
    if (!ParseUnsigned(line + 24U, &unsignedValue) || unsignedValue > 2550U ||
        (unsignedValue % 10U) != 0U)
    {
      SendError("OVERCURRENT_CONFIRM_RANGE_0_TO_2550_STEP_10_MS");
    }
    else
    {
      g_parameters.overCurrentConfirm10Ms = (uint8_t)(unsignedValue / 10U);
      g_overcurrentCount = 0U;
      MarkConfigurationChanged();
      SendOk("OVERCURRENT_CONFIRM_SET");
    }
  }
  else if (strncmp(line, "SET APPROACH ", 13U) == 0)
  {
    if (!SplitArguments(line + 13U, tokens, 2U) ||
        !ParseMm(tokens[0], &valueUm) ||
        !ParseUnsigned(tokens[1], &unsignedValue) ||
        valueUm < NEAR_TARGET_MIN_UM || valueUm > NEAR_TARGET_MAX_UM ||
        unsignedValue < 25U || unsignedValue > 100U)
    {
      SendError("APPROACH_RANGE_0_001_TO_10_MM_PWM_25_TO_100");
    }
    else
    {
      g_parameters.nearTargetUm = (uint16_t)valueUm;
      g_parameters.nearTargetDutyPercent = (uint8_t)unsignedValue;
      MarkConfigurationChanged();
      SendOk("APPROACH_SET");
    }
  }
  else if (strncmp(line, "SET INVERT ", 11U) == 0)
  {
    if (!ParseUnsigned(line + 11U, &unsignedValue) || unsignedValue > 1U)
    {
      SendError("INVERT_REQUIRES_0_OR_1");
    }
    else
    {
      g_parameters.invertDirection = (uint8_t)unsignedValue;
      MarkConfigurationChanged();
      SendOk("INVERT_SET");
    }
  }
  else if (strcmp(line, "CLEAR_FAULT") == 0)
  {
    StopDrive();
    g_measurePending = 0U;
    g_captureCount = 0U;
    g_targetUm = -1;
    g_fault = FAULT_NONE;
    g_overcurrentCount = 0U;
    SendOk("FAULT_CLEARED");
  }
  else
  {
    argument = line;
    while (*argument != '\0' && *argument != ' ')
    {
      argument++;
    }
    *argument = '\0';
    SendError("UNKNOWN_COMMAND");
  }
}

static void ProcessReceivedByte(uint8_t received)
{
  char value = (char)received;

  if (value == '\r')
  {
    if (!g_discardRxLine)
    {
      g_rxLine[g_rxLength] = '\0';
      ProcessCommand(g_rxLine);
    }
    g_rxLength = 0U;
    g_discardRxLine = 0U;
    g_rxLastWasCr = 1U;
    return;
  }
  if (value == '\n')
  {
    if (g_rxLastWasCr)
    {
      g_rxLastWasCr = 0U;
      return;
    }
    if (!g_discardRxLine)
    {
      g_rxLine[g_rxLength] = '\0';
      ProcessCommand(g_rxLine);
    }
    g_rxLength = 0U;
    g_discardRxLine = 0U;
    return;
  }
  g_rxLastWasCr = 0U;

  if (g_discardRxLine)
  {
    return;
  }
  if (g_rxLength < sizeof(g_rxLine) - 1U)
  {
    g_rxLine[g_rxLength++] = value;
  }
  else
  {
    g_rxLength = 0U;
    g_discardRxLine = 1U;
    SendError("LINE_TOO_LONG");
  }
}

static void ProcessUart(void)
{
  uint8_t overflow;
  uint8_t budget = 32U;

  __disable_irq();
  overflow = g_rxOverflow;
  g_rxOverflow = 0U;
  if (overflow)
  {
    g_rxTail = g_rxHead;
  }
  __enable_irq();

  if (overflow)
  {
    g_rxLength = 0U;
    g_rxLastWasCr = 0U;
    g_discardRxLine = 1U;
    SendError("UART_RX_OVERFLOW");
  }

  /* Bound parser/ACK work so continuous RX cannot starve ADC and protection. */
  while (g_rxTail != g_rxHead && budget-- != 0U)
  {
    uint8_t received = g_rxBuffer[g_rxTail];
    g_rxTail = (uint8_t)((g_rxTail + 1U) & UART_RX_BUFFER_MASK);
    ProcessReceivedByte(received);
    if (received == '\r' || received == '\n') { break; }
  }
}

void Control_UartRxByteFromIsr(uint8_t received)
{
  uint8_t next = (uint8_t)((g_rxHead + 1U) & UART_RX_BUFFER_MASK);
  if (next == g_rxTail)
  {
    g_rxOverflow = 1U;
  }
  else
  {
    g_rxBuffer[g_rxHead] = received;
    g_rxHead = next;
  }
}

void Control_UartRxErrorFromIsr(void)
{
  g_rxOverflow = 1U;
}

static void SetDriveDirection(uint8_t extend, uint16_t dutyPercent, uint32_t now)
{
  uint8_t direction = (uint8_t)(extend ^ g_parameters.invertDirection);
  uint16_t compare = (uint16_t)((PWM_PERIOD_COUNTS * dutyPercent) / 100U);

  if (!g_directionPending && direction != g_driveDirection)
  {
    SetPwm(0U, 0U);
    g_pendingDirection = direction;
    g_directionPending = 1U;
    g_driveStartTick = now;
    return;
  }
  if (g_directionPending)
  {
    if (direction != g_pendingDirection)
    {
      SetPwm(0U, 0U);
      g_pendingDirection = direction;
      g_driveStartTick = now;
      return;
    }
    if ((uint32_t)(now - g_driveStartTick) < DIRECTION_PAUSE_MS)
    {
      return;
    }
    g_driveDirection = direction;
    g_directionPending = 0U;
  }

  if (direction == 0U)
  {
    SetPwm(compare, 0U);
  }
  else
  {
    SetPwm(0U, compare);
  }
}

static void UpdateMotion(uint32_t now)
{
  uint8_t extend = 0U;
  uint16_t duty = g_parameters.speedPercent;
  int32_t error;
  uint32_t absoluteError;

  if (g_fault != FAULT_NONE)
  {
    StopDrive();
    return;
  }
  if (g_mode == MODE_IDLE) { return; }
  if (!g_adcValid)
  {
    StopDrive();
    g_targetUm = -1;
    return;
  }

  /* Ignore startup inrush only after PWM actually turns on; the delay is
     configurable and defaults to zero so the existing protection is retained. */
  if (g_driveOutputActive &&
      (uint32_t)(now - g_driveOutputStartTick) >=
        (uint32_t)g_parameters.startupProtectDelay10Ms * 10U)
  {
    if (g_currentEstimateMa >= g_parameters.currentLimitMa)
    {
      if (++g_overcurrentCount >=
          (g_parameters.overCurrentConfirm10Ms == 0U ? 1U : g_parameters.overCurrentConfirm10Ms))
      {
        LatchFault(FAULT_OVERCURRENT);
        return;
      }
    }
    else { g_overcurrentCount = 0U; }
  }
  else { g_overcurrentCount = 0U; }

  if (g_mode == MODE_JOG_EXTEND || g_mode == MODE_JOG_RETRACT)
  {
    if ((uint32_t)(now - g_lastJogCommandTick) >= JOG_LEASE_MS)
    {
      StopDrive();
      return;
    }
    extend = (uint8_t)(g_mode == MODE_JOG_EXTEND);
    if (g_parameters.calibrationMask == 3U && g_sensorValid &&
        ((extend && g_positionUm >= g_parameters.spanUm - JOG_END_MARGIN_UM) ||
         (!extend && g_positionUm <= JOG_END_MARGIN_UM)))
    {
      StopDrive();
      return;
    }
    duty = g_parameters.speedPercent;
  }
  else
  {
    if (g_parameters.calibrationMask != 3U || !g_sensorValid || g_positionUm < 0)
    {
      StopDrive();
      g_targetUm = -1;
      return;
    }
    if ((uint32_t)(now - g_moveStartTick) >= MOVE_TIMEOUT_MS)
    {
      LatchFault(FAULT_MOVE_TIMEOUT);
      return;
    }
    error = g_targetUm - g_positionUm;
    absoluteError = (uint32_t)(error < 0 ? -error : error);
    if (g_mode == MODE_SETTLE)
    {
      SetPwm(0U, 0U);
      if (absoluteError <= g_parameters.toleranceUm)
      {
        if ((uint32_t)(now - g_stableStartTick) >= SETTLE_MS)
        {
          StopDrive();
          g_targetReached = 1U;
        }
        return;
      }
      g_stableStartTick = now;
      /* Extra 0.2 mm hysteresis avoids reacting immediately to ADC noise.
         A persistent error in that band is still corrected after 600 ms. */
      if ((uint32_t)(now - g_settleStartTick) < SETTLE_MS ||
          (absoluteError <= (uint32_t)g_parameters.toleranceUm + SETTLE_HYSTERESIS_UM &&
           (uint32_t)(now - g_settleStartTick) < 2U * SETTLE_MS))
      { return; }
      if (++g_correctionCount > MAX_CORRECTIONS)
      {
        LatchFault(FAULT_POSITION_UNSTABLE);
        return;
      }
      g_mode = MODE_MOVE;
      g_lastMoveSign = 0;
      BeginProgressWatch(now);
    }
    if (absoluteError <= g_parameters.toleranceUm)
    {
      SetPwm(0U, 0U);
      g_directionPending = 0U;
      g_mode = MODE_SETTLE;
      g_settleStartTick = now;
      g_stableStartTick = now;
      return;
    }
    extend = (uint8_t)(error > 0);
    /* A sample can jump across the whole tolerance band. Coast before correcting
       that overshoot too, and count it against the same bounded correction run. */
    if (g_lastMoveSign != 0 && ((g_lastMoveSign > 0) != (error > 0)))
    {
      SetPwm(0U, 0U);
      g_directionPending = 0U;
      g_mode = MODE_SETTLE;
      g_settleStartTick = now;
      g_stableStartTick = now;
      return;
    }
    g_lastMoveSign = error > 0 ? 1 : -1;
    if (absoluteError <= g_parameters.nearTargetUm)
    {
      duty = g_parameters.nearTargetDutyPercent;
    }
  }

  SetDriveDirection(extend, duty, now);
  if (g_sensorValid)
  {
    if (PositionRawChanged(g_positionRaw, g_lastProgressRaw))
    {
      g_lastProgressRaw = g_positionRaw;
      g_lastProgressTick = now;
    }
    else if (g_currentEstimateMa >= 400U && (uint32_t)(now - g_lastProgressTick) >= 600U)
    {
      LatchFault(FAULT_STALL);
    }
    else if (g_mode == MODE_MOVE &&
             (uint32_t)(now - g_lastProgressTick) >= POSITION_NO_PROGRESS_MS)
    {
      /* A calibrated endpoint may legitimately be raw=0, the same value that
         the board's weak pull-down produces when the wiper output is open.
         Detect that ambiguous case while motion is expected: stop absolute
         positioning and allow only the existing protected, leased JOG mode. */
      g_feedbackFaultLatched = 1U;
      g_feedbackFaultRaw = g_positionRaw;
      g_sensorValid = 0U;
      g_positionUm = -1;
      g_targetUm = -1;
      StopDrive();
    }
  }
}

static const char *StateName(void)
{
  switch (g_mode)
  {
    case MODE_MOVE: return "MOVE";
    case MODE_SETTLE: return "SETTLE";
    case MODE_JOG_EXTEND: return "JOG_EXT";
    case MODE_JOG_RETRACT: return "JOG_RET";
    default: return "IDLE";
  }
}

static const char *StatusName(void)
{
  if (!g_adcValid)
  {
    return "ADC_ERROR";
  }
  if (!g_sensorValid)
  {
    return "SENSOR_INVALID";
  }
  if (g_parameters.calibrationMask != 3U)
  {
    return "UNCALIBRATED";
  }
  if (g_targetReached)
  {
    return "TARGET_REACHED";
  }
  return "OK";
}

static const char *FaultName(void)
{
  if (g_fault == FAULT_OVERCURRENT)
  {
    return "OVERCURRENT";
  }
  if (g_fault == FAULT_STALL)
  {
    return "STALL";
  }
  if (g_fault == FAULT_MOVE_TIMEOUT) { return "MOVE_TIMEOUT"; }
  if (g_fault == FAULT_POSITION_UNSTABLE) { return "POSITION_UNSTABLE"; }
  return "NONE";
}

static void UpdateTelemetry(uint32_t now)
{
  if ((int32_t)(now - g_nextTelemetryTick) < 0)
  {
    return;
  }
  g_nextTelemetryTick = now + TELEMETRY_PERIOD_MS;

  SendText("T,");
  SendField(g_adcValid ? g_positionRaw : -1);
  SendField(g_positionUm);
  SendField(g_targetUm);
  SendText(StateName()); SendText(","); SendText(StatusName()); SendText(",");
  SendText(FaultName()); SendText(",");
  SendField(g_currentEstimateMa);
  SendField(g_parameters.calibrationMask);
  SendField(g_parameters.spanUm);
  SendField(g_parameters.speedPercent);
  SendField(g_parameters.toleranceUm);
  SendField(g_parameters.currentLimitMa);
  SendField(g_parameters.invertDirection);
  SendText("8,");
  SendField(g_parameters.pointCount);
  SendField(g_parametersDirty);
  SendField(CAL_MAX_POINTS);
  SendField(g_parameters.nearTargetUm);
  SendField(g_parameters.nearTargetDutyPercent);
  SendField((uint16_t)g_parameters.startupProtectDelay10Ms * 10U);
  SendNumber((uint16_t)g_parameters.overCurrentConfirm10Ms * 10U); SendText("\r\n");
}

void Control_Init(void)
{
  if (HAL_ADCEx_Calibration_Start(&hadc) != HAL_OK)
  {
    Error_Handler();
  }
  LoadParameters();
  g_mode = MODE_IDLE;
  g_fault = FAULT_NONE;
  g_targetUm = -1;
  g_adcValid = 0U;
  g_sensorValid = 0U;
  g_feedbackFaultLatched = 0U;
  g_targetReached = 0U;
  g_captureCount = 0U;
  g_captureIndex = 0U;
  g_measurePending = 0U;
  g_measurePosition = 0U;
  g_directionPending = 0U;
  g_overcurrentCount = 0U;
  g_rxLength = 0U;
  g_rxHead = 0U;
  g_rxTail = 0U;
  g_rxOverflow = 0U;
  g_rxLastWasCr = 0U;
  g_discardRxLine = 0U;
  g_nextControlTick = HAL_GetTick();
  g_nextTelemetryTick = HAL_GetTick();
  SetPwm(0U, 0U);
  if (HAL_TIM_PWM_Start(&htim3, TIM_CHANNEL_1) != HAL_OK ||
      HAL_TIM_PWM_Start(&htim3, TIM_CHANNEL_2) != HAL_OK)
  {
    Error_Handler();
  }
  g_pwmStarted = 1U;
  SetPwm(0U, 0U);
  USART1->CR1 |= USART_CR1_RXNEIE;
  USART1->CR3 |= USART_CR3_EIE;
  SendOk("BOOT");
}

void Control_Task(void)
{
  uint32_t now;
  ProcessUart();
  now = HAL_GetTick();
  if ((int32_t)(now - g_nextControlTick) >= 0)
  {
    g_nextControlTick = now + CONTROL_TICK_MS;
    uint8_t positionSampleValid = 0U;
    g_adcValid = ReadAdcAverage(&g_positionRaw, &g_currentRaw, &positionSampleValid);
    now = HAL_GetTick();
    g_lastSampleTick = now;
    if (g_adcValid)
    {
      g_currentEstimateMa = (uint16_t)(((uint32_t)g_currentRaw * 3300U + 8190U) / 16380U);
      if (positionSampleValid)
      {
        /* A valid change from the stuck reading proves the feedback is live,
           including after manual displacement while stopped. Never resume MOVE. */
        if (g_feedbackFaultLatched && PositionRawChanged(g_positionRaw, g_feedbackFaultRaw))
        {
          g_feedbackFaultLatched = 0U;
          BeginProgressWatch(now);
        }
        RefreshPosition();
      }
      else
      {
        g_sensorValid = 0U;
        g_positionUm = -1;
        g_targetReached = 0U;
        g_captureCount = 0U;
      }
      if (positionSampleValid && g_mode == MODE_IDLE && g_positionRaw <= SENSOR_RAW_MAX)
      {
        g_captureSamples[g_captureIndex++] = g_positionRaw;
        if (g_captureIndex >= CAPTURE_SAMPLE_COUNT) { g_captureIndex = 0U; }
        if (g_captureCount < CAPTURE_SAMPLE_COUNT) { g_captureCount++; }
        if (g_measurePending && g_captureCount >= CAPTURE_SAMPLE_COUNT)
        {
          g_measurePending = 0U;
          CompleteMeasureCalibrationPoint();
        }
      }
      else
      {
        g_captureCount = 0U;
        if (g_measurePending)
        {
          g_measurePending = 0U;
          SendError("SENSOR_OR_MOTION");
        }
      }
    }
    else
    {
      g_sensorValid = 0U;
      g_positionUm = -1;
      g_targetReached = 0U;
      g_captureCount = 0U;
      if (g_measurePending)
      {
        g_measurePending = 0U;
        SendError("ADC_ERROR");
      }
    }
    UpdateMotion(now);
  }
  UpdateTelemetry(now);
}

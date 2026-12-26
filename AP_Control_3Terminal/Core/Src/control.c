#include "main.h"
#include "adc.h"
#include "tim.h"
#include "usart.h"
#include "control.h"
#include <stddef.h>
#include <stdint.h>
#include <string.h>

#define PARAM_MAGIC          0x33504F53UL
#define PARAM_VERSION        4U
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
#define SENSOR_CAL_MARGIN    180U
/* Header + checksum + alignment consume 24 bytes of the parameter page. */
#define CAL_MAX_POINTS       ((PARAM_PAGE_SIZE - 28U) / 4U)
#define CAL_MIN_RAW_GAP      8
#define CAL_MIN_POSITION_GAP 5U
#define CAPTURE_SAMPLE_COUNT 50U
#define CAPTURE_MAX_SPREAD   24U
#define DIRECTION_PAUSE_MS   80U
#define SETTLE_MS            300U
#define MOVE_TIMEOUT_MS      60000U
#define MAX_CORRECTIONS      8U
#define POSITION_NO_PROGRESS_MS 1500U
#define DEFAULT_NEAR_TARGET_TENTH 30U
#define DEFAULT_NEAR_TARGET_DUTY  60U
#define NEAR_TARGET_MIN_TENTH     1U
#define NEAR_TARGET_MAX_TENTH     100U
#define DEFAULT_OVERCURRENT_CONFIRM_10MS 8U

typedef struct
{
  uint16_t positionTenth;
  uint16_t raw;
} CalibrationPoint;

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
  CalibrationPoint points[CAL_MAX_POINTS];
  uint16_t checksum;
} ControlParameters;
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
  CalibrationPoint points[249];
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
  CalibrationPoint points[250];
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
  CalibrationPoint points[11];
  uint16_t checksum;
} LegacyV2Parameters;

typedef char ParametersFitFlashPage[(sizeof(ControlParameters) == PARAM_PAGE_SIZE &&
                                     CAL_MAX_POINTS < 255U) ? 1 : -1];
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
static int32_t g_positionTenth = -1;
static int32_t g_targetTenth = -1;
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
static uint16_t g_measurePosition;
static uint32_t g_lastSampleTick;
static int8_t g_lastMoveSign;

static void SendText(const char *text);
static void SendNumber(int32_t value);
static void SendAck(const char *result, const char *detail);
static void StopDrive(void);
static void ProcessCommand(char *line);
static void ProcessUart(void);
static void UpdateMotion(uint32_t now);
static void UpdateTelemetry(uint32_t now);
static uint8_t ReadAdcAverage(uint16_t *position, uint16_t *current, uint8_t *positionValid);
static void RefreshPosition(void);
static uint8_t IsRawPositionPlausible(uint16_t raw);
static const char *ApplyCalibrationPoint(uint8_t oldPositionValid, uint16_t oldPosition,
                                         uint16_t position, uint16_t raw);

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

static uint8_t SettingsAreValid(uint16_t span, uint16_t speed, uint16_t tolerance,
                                uint16_t limit, uint16_t nearTargetTenth,
                                uint16_t nearTargetDutyPercent, uint8_t invert)
{
  return (uint8_t)(span >= 10U && span <= 5000U && speed >= 25U && speed <= 100U &&
                   tolerance <= 50U &&
                   limit <= 1200U &&
                   nearTargetTenth >= NEAR_TARGET_MIN_TENTH &&
                   nearTargetTenth <= NEAR_TARGET_MAX_TENTH &&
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
    if (parameters->points[0].positionTenth == 0U) { mask |= 1U; }
    if (parameters->points[parameters->pointCount - 1U].positionTenth == parameters->spanTenth)
    { mask |= 2U; }
  }
  return mask;
}

/* Returns a protocol error, or NULL. All edits validate a candidate first. */
static const char *CalibrationError(const ControlParameters *parameters)
{
  uint8_t i;
  int32_t direction = 0;
  if (parameters->pointCount > CAL_MAX_POINTS) { return "CAL_TABLE_FULL"; }
  for (i = 0U; i < parameters->pointCount; i++)
  {
    const CalibrationPoint *point = &parameters->points[i];
    if (point->positionTenth > parameters->spanTenth ||
        point->raw < SENSOR_RAW_MIN || point->raw > SENSOR_RAW_MAX)
    { return "CAL_POINT_RANGE"; }
    if (i != 0U)
    {
      int32_t gap = (int32_t)point->raw - parameters->points[i - 1U].raw;
      if (point->positionTenth < parameters->points[i - 1U].positionTenth + CAL_MIN_POSITION_GAP ||
          (gap > -CAL_MIN_RAW_GAP && gap < CAL_MIN_RAW_GAP))
      { return "CAL_SPACING"; }
      if (direction != 0 && ((direction > 0) != (gap > 0)))
      { return "CAL_NON_MONOTONIC"; }
      direction = gap;
    }
  }
  if (CalibrationMask(parameters) == 3U)
  {
    int32_t gap = (int32_t)parameters->points[parameters->pointCount - 1U].raw - parameters->points[0].raw;
    if (gap > -100 && gap < 100) { return "ENDPOINT_SPAN_TOO_SMALL"; }
  }
  return NULL;
}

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
  CalibrationPoint previous = {0U, 0U};
  CalibrationPoint first = {0U, 0U};
  CalibrationPoint last = {0U, 0U};
  if (outputCount > CAL_MAX_POINTS) { return "CAL_TABLE_FULL"; }
  for (i = 0U; i < outputCount; i++)
  {
    CalibrationPoint point = EditedCalibrationPoint(parameters, removeIndex, insertIndex,
                                                    replacement, i);
    if (point.positionTenth > parameters->spanTenth ||
        point.raw < SENSOR_RAW_MIN || point.raw > SENSOR_RAW_MAX)
    { return "CAL_POINT_RANGE"; }
    if (i != 0U)
    {
      int32_t gap = (int32_t)point.raw - previous.raw;
      if (point.positionTenth < previous.positionTenth + CAL_MIN_POSITION_GAP ||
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
  if (outputCount >= 2U && first.positionTenth == 0U &&
      last.positionTenth == parameters->spanTenth)
  {
    int32_t gap = (int32_t)last.raw - first.raw;
    if (gap > -100 && gap < 100) { return "ENDPOINT_SPAN_TOO_SMALL"; }
  }
  return NULL;
}

static void SyncEndpoints(ControlParameters *parameters)
{
  parameters->calibrationMask = CalibrationMask(parameters);
  parameters->rawMin = (parameters->calibrationMask & 1U) ? (int16_t)parameters->points[0].raw : 0;
  parameters->rawMax = (parameters->calibrationMask & 2U) ?
      (int16_t)parameters->points[parameters->pointCount - 1U].raw : 0;
}

static void SetDefaults(void)
{
  memset(&g_parameters, 0, sizeof(g_parameters));
  g_parameters.magic = PARAM_MAGIC;
  g_parameters.version = PARAM_VERSION;
  g_parameters.spanTenth = 500U;
  g_parameters.speedPercent = 35U;
  g_parameters.toleranceTenth = 5U;
  g_parameters.currentLimitMa = 660U;
  g_parameters.nearTargetTenth = DEFAULT_NEAR_TARGET_TENTH;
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
                   SettingsAreValid(parameters->spanTenth, parameters->speedPercent,
                     parameters->toleranceTenth, parameters->currentLimitMa,
                      (uint16_t)parameters->nearTargetTenth, (uint16_t)parameters->nearTargetDutyPercent,
                     parameters->invertDirection) &&
                   parameters->startupProtectDelay10Ms <= 255U &&
                   parameters->overCurrentConfirm10Ms <= 255U &&
                   CalibrationError(parameters) == NULL &&
                   parameters->calibrationMask == CalibrationMask(parameters) &&
                   (!(parameters->calibrationMask & 1U) || parameters->rawMin == parameters->points[0].raw) &&
                   (!(parameters->calibrationMask & 2U) ||
                     parameters->rawMax == parameters->points[parameters->pointCount - 1U].raw));
}

static uint8_t LoadVersion2Parameters(const LegacyV2Parameters *legacy)
{
  if (legacy->magic != PARAM_MAGIC || legacy->version != 2U ||
      legacy->checksum != BytesChecksum(legacy, offsetof(LegacyV2Parameters, checksum)) ||
      legacy->spanTenth < 10U || legacy->spanTenth > 5000U ||
      !LegacySpeedIsValid(legacy->speedPercent) ||
      legacy->toleranceTenth < 2U || legacy->toleranceTenth > 50U ||
      legacy->currentLimitMa < 200U || legacy->currentLimitMa > 1200U ||
      legacy->invertDirection > 1U || legacy->calibrationMask > 3U ||
      legacy->pointCount > 11U)
  { return 0U; }

  g_parameters.spanTenth = legacy->spanTenth;
  g_parameters.speedPercent = legacy->speedPercent < 25U ? 25U : legacy->speedPercent;
  g_parameters.toleranceTenth = legacy->toleranceTenth;
  g_parameters.currentLimitMa = legacy->currentLimitMa;
  g_parameters.nearTargetTenth = DEFAULT_NEAR_TARGET_TENTH;
  g_parameters.nearTargetDutyPercent = DEFAULT_NEAR_TARGET_DUTY;
  g_parameters.startupProtectDelay10Ms = 0U;
  /* V2 used the previous bridge-channel mapping. */
  g_parameters.invertDirection = (uint8_t)(legacy->invertDirection ^ 1U);
  g_parameters.pointCount = legacy->pointCount;
  memcpy(g_parameters.points, legacy->points,
         (size_t)legacy->pointCount * sizeof(CalibrationPoint));
  if (CalibrationError(&g_parameters) != NULL ||
      CalibrationMask(&g_parameters) != legacy->calibrationMask ||
      ((legacy->calibrationMask & 1U) && g_parameters.points[0].raw != (uint16_t)legacy->rawMin) ||
      ((legacy->calibrationMask & 2U) &&
       g_parameters.points[g_parameters.pointCount - 1U].raw != (uint16_t)legacy->rawMax))
  {
    return 0U;
  }
  SyncEndpoints(&g_parameters);
  return 1U;
}

static void LoadParameters(void)
{
  const ControlParameters *saved = (const ControlParameters *)PARAM_FLASH_ADDRESS;
  const LegacyV3ControlParameters *legacyV3 =
      (const LegacyV3ControlParameters *)PARAM_FLASH_ADDRESS;
  const LegacyV1ControlParameters *legacyV1 =
      (const LegacyV1ControlParameters *)PARAM_FLASH_ADDRESS;
  uint8_t i;

  if (ParametersAreValid(saved))
  {
    memcpy(&g_parameters, saved, sizeof(g_parameters));
    g_parametersDirty = 0U;
  }
  else if (legacyV3->magic == PARAM_MAGIC && legacyV3->version == 3U &&
           legacyV3->checksum == BytesChecksum(legacyV3, offsetof(LegacyV3ControlParameters, checksum)) &&
           legacyV3->pointCount <= 249U &&
           legacyV3->spanTenth >= 10U && legacyV3->spanTenth <= 5000U &&
           LegacySpeedIsValid(legacyV3->speedPercent) &&
           legacyV3->toleranceTenth <= 50U && legacyV3->currentLimitMa <= 1200U &&
           legacyV3->nearTargetTenth >= NEAR_TARGET_MIN_TENTH &&
           legacyV3->nearTargetTenth <= NEAR_TARGET_MAX_TENTH &&
           legacyV3->nearTargetDutyPercent >= 25U && legacyV3->nearTargetDutyPercent <= 100U &&
           legacyV3->invertDirection <= 1U && legacyV3->startupProtectDelay10Ms <= 255U &&
           legacyV3->calibrationMask <= 3U)
  {
    g_parameters.spanTenth = legacyV3->spanTenth;
    g_parameters.speedPercent = legacyV3->speedPercent < 25U ? 25U : legacyV3->speedPercent;
    g_parameters.toleranceTenth = legacyV3->toleranceTenth;
    g_parameters.currentLimitMa = legacyV3->currentLimitMa;
    g_parameters.nearTargetTenth = (uint8_t)legacyV3->nearTargetTenth;
    g_parameters.nearTargetDutyPercent = (uint8_t)legacyV3->nearTargetDutyPercent;
    g_parameters.invertDirection = legacyV3->invertDirection;
    g_parameters.calibrationMask = legacyV3->calibrationMask;
    g_parameters.pointCount = legacyV3->pointCount;
    g_parameters.startupProtectDelay10Ms = legacyV3->startupProtectDelay10Ms;
    g_parameters.overCurrentConfirm10Ms = DEFAULT_OVERCURRENT_CONFIRM_10MS;
    memcpy(g_parameters.points, legacyV3->points,
           (size_t)legacyV3->pointCount * sizeof(CalibrationPoint));
    SyncEndpoints(&g_parameters);
    g_parameters.checksum = ParametersChecksum(&g_parameters);
    if (ParametersAreValid(&g_parameters)) { g_parametersDirty = 1U; }
    else { SetDefaults(); }
  }
  else if (legacyV1->magic == PARAM_MAGIC && legacyV1->version == 1U &&
           legacyV1->checksum == BytesChecksum(legacyV1, offsetof(LegacyV1ControlParameters, checksum)))
  {
    /* V1 used 250 points and did not store approach settings. V3 reserves
       four bytes for those settings; if all 250 slots were used, retain the
       two endpoints and omit the penultimate interior point. */
    if (legacyV1->pointCount > 250U ||
        legacyV1->spanTenth < 10U || legacyV1->spanTenth > 5000U ||
        !LegacySpeedIsValid(legacyV1->speedPercent) ||
        legacyV1->toleranceTenth < 2U || legacyV1->toleranceTenth > 50U ||
        legacyV1->currentLimitMa < 200U || legacyV1->currentLimitMa > 1200U ||
        legacyV1->invertDirection > 1U)
    {
      SetDefaults();
      return;
    }
    g_parameters.spanTenth = legacyV1->spanTenth;
    g_parameters.speedPercent = legacyV1->speedPercent < 25U ? 25U : legacyV1->speedPercent;
    g_parameters.toleranceTenth = legacyV1->toleranceTenth;
    g_parameters.currentLimitMa = legacyV1->currentLimitMa;
    g_parameters.nearTargetTenth = DEFAULT_NEAR_TARGET_TENTH;
    g_parameters.nearTargetDutyPercent = DEFAULT_NEAR_TARGET_DUTY;
    g_parameters.startupProtectDelay10Ms = 0U;
    g_parameters.invertDirection = legacyV1->invertDirection;
    g_parameters.rawMin = legacyV1->rawMin;
    g_parameters.rawMax = legacyV1->rawMax;
    g_parameters.calibrationMask = legacyV1->calibrationMask;
    g_parameters.pointCount = legacyV1->pointCount > CAL_MAX_POINTS ?
                               CAL_MAX_POINTS : legacyV1->pointCount;
    for (i = 0U; i < g_parameters.pointCount; i++)
    {
      uint8_t source = (uint8_t)(legacyV1->pointCount > CAL_MAX_POINTS && i == CAL_MAX_POINTS - 1U ?
                                 legacyV1->pointCount - 1U : i);
      g_parameters.points[i] = legacyV1->points[source];
    }
    g_parameters.version = PARAM_VERSION;
    /* V1 had the previous bridge-channel mapping. Preserve its physical direction. */
    g_parameters.invertDirection ^= 1U;
    g_parameters.checksum = ParametersChecksum(&g_parameters);
    if (ParametersAreValid(&g_parameters))
    {
      g_parametersDirty = 1U;
    }
    else
    {
      SetDefaults();
    }
  }
  else
  {
    const LegacyV2Parameters *legacyV2 = (const LegacyV2Parameters *)PARAM_FLASH_ADDRESS;
    const LegacyParameters *legacy = (const LegacyParameters *)PARAM_FLASH_ADDRESS;
    SetDefaults();
    if (LoadVersion2Parameters(legacyV2))
    {
      return;
    }
    SetDefaults();
    if (legacy->magic == PARAM_MAGIC && legacy->version == 1U &&
        legacy->checksum == BytesChecksum(legacy, offsetof(LegacyParameters, checksum)) &&
        legacy->spanTenth >= 10U && legacy->spanTenth <= 5000U &&
        LegacySpeedIsValid(legacy->speedPercent) &&
        legacy->toleranceTenth >= 2U && legacy->toleranceTenth <= 50U &&
        legacy->currentLimitMa >= 200U && legacy->currentLimitMa <= 1200U &&
        legacy->invertDirection <= 1U && legacy->calibrationMask <= 3U)
    {
      g_parameters.spanTenth = legacy->spanTenth;
      g_parameters.speedPercent = legacy->speedPercent < 25U ? 25U : legacy->speedPercent;
      g_parameters.toleranceTenth = legacy->toleranceTenth;
      g_parameters.currentLimitMa = legacy->currentLimitMa;
      g_parameters.nearTargetTenth = DEFAULT_NEAR_TARGET_TENTH;
      g_parameters.nearTargetDutyPercent = DEFAULT_NEAR_TARGET_DUTY;
      g_parameters.startupProtectDelay10Ms = 0U;
      g_parameters.invertDirection = legacy->invertDirection;
      if (legacy->calibrationMask & 1U)
      {
        g_parameters.points[0].raw = (uint16_t)legacy->rawMin;
        g_parameters.pointCount = 1U;
      }
      if (legacy->calibrationMask & 2U)
      {
        CalibrationPoint *point = &g_parameters.points[g_parameters.pointCount++];
        point->raw = (uint16_t)legacy->rawMax;
        point->positionTenth = legacy->spanTenth;
      }
      if (CalibrationError(&g_parameters) != NULL) { SetDefaults(); }
      else { SyncEndpoints(&g_parameters); }
    }
  }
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
  g_targetTenth = -1;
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
  char digits[11];
  uint8_t count = 0U;
  uint32_t magnitude;

  if (value < 0)
  {
    SendText("-");
    magnitude = (uint32_t)(-(value + 1)) + 1U;
  }
  else
  {
    magnitude = (uint32_t)value;
  }
  do
  {
    digits[count++] = (char)('0' + magnitude % 10U);
    magnitude /= 10U;
  } while (magnitude != 0U && count < sizeof(digits));
  while (count > 0U)
  {
    char digit = digits[--count];
    (void)HAL_UART_Transmit(&huart1, (uint8_t *)&digit, 1U, 5U);
  }
}

static void SendAck(const char *result, const char *detail)
{
  SendText("A,");
  SendText(result);
  if (detail != NULL && detail[0] != '\0')
  {
    SendText(",");
    SendText(detail);
  }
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
      if (raw < SENSOR_RAW_MIN || raw > SENSOR_RAW_MAX ||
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
    int32_t endpointLow = g_parameters.rawMin < g_parameters.rawMax ?
                          g_parameters.rawMin : g_parameters.rawMax;
    int32_t endpointHigh = g_parameters.rawMin > g_parameters.rawMax ?
                           g_parameters.rawMin : g_parameters.rawMax;
    low = endpointLow - SENSOR_CAL_MARGIN;
    high = endpointHigh + SENSOR_CAL_MARGIN;
  }

  return (uint8_t)(raw >= SENSOR_RAW_MIN && raw <= SENSOR_RAW_MAX &&
                   raw >= low && raw <= high);
}

static void RefreshPosition(void)
{
  uint8_t i;
  const CalibrationPoint *left;
  const CalibrationPoint *right;
  int32_t numerator;
  int32_t denominator;

  g_sensorValid = (uint8_t)(!g_feedbackFaultLatched &&
                             IsRawPositionPlausible(g_positionRaw));
  if (!g_sensorValid || g_parameters.calibrationMask != 3U)
  {
    g_positionTenth = -1;
    g_targetReached = 0U;
    return;
  }

  /* Extrapolate only within the plausibility margin, then clamp mechanical ends. */
  i = 1U;
  while (i < g_parameters.pointCount - 1U &&
         ((g_parameters.rawMax > g_parameters.rawMin && g_positionRaw > g_parameters.points[i].raw) ||
          (g_parameters.rawMax < g_parameters.rawMin && g_positionRaw < g_parameters.points[i].raw)))
  { i++; }
  left = &g_parameters.points[i - 1U];
  right = &g_parameters.points[i];
  numerator = ((int32_t)g_positionRaw - left->raw) * (right->positionTenth - left->positionTenth);
  denominator = (int32_t)right->raw - left->raw;
  if (denominator < 0) { numerator = -numerator; denominator = -denominator; }
  g_positionTenth = left->positionTenth +
      (numerator >= 0 ? (numerator + denominator / 2) / denominator :
                        (numerator - denominator / 2) / denominator);
  if (g_positionTenth < 0)
  {
    g_positionTenth = 0;
  }
  else if (g_positionTenth > g_parameters.spanTenth)
  {
    g_positionTenth = g_parameters.spanTenth;
  }
  if (g_targetReached && (g_targetTenth < 0 ||
      g_positionTenth > g_targetTenth + g_parameters.toleranceTenth ||
      g_positionTenth < g_targetTenth - g_parameters.toleranceTenth))
  { g_targetReached = 0U; }
}

static uint8_t ParseTenth(const char *text, int32_t *value)
{
  uint32_t whole = 0U;
  uint8_t decimals = 0U;
  const char *cursor = text;

  if (*cursor < '0' || *cursor > '9')
  {
    return 0U;
  }
  while (*cursor >= '0' && *cursor <= '9')
  {
    whole = whole * 10U + (uint32_t)(*cursor - '0');
    if (whole > 10000U)
    {
      return 0U;
    }
    cursor++;
  }
  if (*cursor == '.')
  {
    cursor++;
    if (*cursor < '0' || *cursor > '9') { return 0U; }
    decimals = (uint8_t)(*cursor++ - '0');
  }
  if (*cursor != '\0' || (cursor == text))
  {
    return 0U;
  }
  *value = (int32_t)(whole * 10U + decimals);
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
  g_targetTenth = -1;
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
      g_positionRaw < SENSOR_RAW_MIN || g_positionRaw > SENSOR_RAW_MAX ||
      (uint32_t)(HAL_GetTick() - g_lastSampleTick) > 100U)
  {
    SendAck("ERR", "SENSOR_OR_MOTION");
    return 0U;
  }
  if (g_captureCount < CAPTURE_SAMPLE_COUNT)
  {
    SendAck("ERR", "SENSOR_UNSTABLE");
    return 0U;
  }
  for (i = 0U; i < CAPTURE_SAMPLE_COUNT; i++)
  {
    uint16_t value = g_captureSamples[i];
    if (value < low) { low = value; }
    if (value > high) { high = value; }
    sum += value;
  }
  if (high - low > CAPTURE_MAX_SPREAD)
  {
    SendAck("ERR", "SENSOR_UNSTABLE");
    return 0U;
  }
  /* Drop the single low and high outlier before averaging the stable window. */
  *raw = (uint16_t)((sum - low - high + (CAPTURE_SAMPLE_COUNT - 2U) / 2U) /
                    (CAPTURE_SAMPLE_COUNT - 2U));
  if (lowOut != NULL) { *lowOut = low; }
  if (highOut != NULL) { *highOut = high; }
  return 1U;
}

static void CommandCalibration(uint16_t position, const char *ack)
{
  uint16_t raw;
  const char *error;
  if (!CaptureRaw(&raw, NULL, NULL)) { return; }
  error = ApplyCalibrationPoint(0U, 0U, position, raw);
  if (error != NULL)
  {
    SendAck("ERR", error);
    return;
  }
  SendAck("OK", ack);
}

static void StartMeasureCalibrationPoint(uint16_t position)
{
  if (position > g_parameters.spanTenth)
  {
    SendAck("ERR", "CAL_POINT_RANGE");
    return;
  }
  if (g_mode != MODE_IDLE || g_fault != FAULT_NONE || !g_sensorValid ||
      g_positionRaw < SENSOR_RAW_MIN || g_positionRaw > SENSOR_RAW_MAX)
  {
    SendAck("ERR", "SENSOR_OR_MOTION");
    return;
  }
  if (!g_adcValid || (uint32_t)(HAL_GetTick() - g_lastSampleTick) > 100U)
  {
    SendAck("ERR", "ADC_ERROR");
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
  SendNumber(g_measurePosition); SendText(",");
  SendNumber(raw); SendText(",");
  SendNumber(low); SendText(",");
  SendNumber(high); SendText("\r\n");
}

static const char *ApplyCalibrationPoint(uint8_t oldPositionValid, uint16_t oldPosition,
                                         uint16_t position, uint16_t raw)
{
  uint8_t removeIndex = 0xFFU;
  uint8_t insertIndex = 0U;
  uint8_t remainingCount;
  uint8_t outputCount;
  uint8_t i;
  CalibrationPoint replacement;
  const char *error;

  if (position > g_parameters.spanTenth || raw < SENSOR_RAW_MIN || raw > SENSOR_RAW_MAX)
  { return "CAL_POINT_RANGE"; }
  if (oldPositionValid)
  {
    for (i = 0U; i < g_parameters.pointCount; i++)
    {
      if (g_parameters.points[i].positionTenth == oldPosition) { removeIndex = i; break; }
    }
    if (removeIndex == 0xFFU) { return "CAL_POINT_NOT_FOUND"; }
  }
  else
  {
    for (i = 0U; i < g_parameters.pointCount; i++)
    {
      if (g_parameters.points[i].positionTenth == position) { removeIndex = i; break; }
    }
  }

  remainingCount = (uint8_t)(g_parameters.pointCount - (removeIndex == 0xFFU ? 0U : 1U));
  for (i = 0U; i < g_parameters.pointCount; i++)
  {
    if (i == removeIndex) { continue; }
    if (g_parameters.points[i].positionTenth == position) { return "CAL_POINT_EXISTS"; }
    if (g_parameters.points[i].positionTenth < position) { insertIndex++; }
  }
  outputCount = (uint8_t)(remainingCount + 1U);
  if (outputCount > CAL_MAX_POINTS) { return "CAL_TABLE_FULL"; }
  replacement.positionTenth = position;
  replacement.raw = raw;
  error = CalibrationEditError(&g_parameters, removeIndex, insertIndex, replacement, outputCount);
  if (error != NULL) { return error; }

  if (removeIndex != 0xFFU)
  {
    memmove(&g_parameters.points[removeIndex], &g_parameters.points[removeIndex + 1U],
            (size_t)(g_parameters.pointCount - removeIndex - 1U) * sizeof(CalibrationPoint));
    g_parameters.pointCount--;
  }
  memmove(&g_parameters.points[insertIndex + 1U], &g_parameters.points[insertIndex],
          (size_t)(g_parameters.pointCount - insertIndex) * sizeof(CalibrationPoint));
  g_parameters.points[insertIndex] = replacement;
  g_parameters.pointCount++;
  MarkConfigurationChanged();
  return NULL;
}

static void DeleteCalibration(uint16_t position)
{
  uint8_t i;
  for (i = 0U; i < g_parameters.pointCount; i++)
  {
    if (g_parameters.points[i].positionTenth == position)
    {
      g_parameters.pointCount--;
      for (; i < g_parameters.pointCount; i++) { g_parameters.points[i] = g_parameters.points[i + 1U]; }
      memset(&g_parameters.points[g_parameters.pointCount], 0, sizeof(CalibrationPoint));
      MarkConfigurationChanged();
      SendAck("OK", "CAL_DELETED");
      return;
    }
  }
  SendAck("ERR", "CAL_POINT_NOT_FOUND");
}

static void SendCalibration(void)
{
  uint8_t i;
  SendText("C,"); SendNumber(g_parameters.pointCount);
  for (i = 0U; i < g_parameters.pointCount; i++)
  {
    SendText(","); SendNumber(g_parameters.points[i].positionTenth);
    SendText(","); SendNumber(g_parameters.points[i].raw);
  }
  SendText("\r\n");
  SendAck("OK", "CAL_LIST");
}

static void ClearCalibration(void)
{
  g_parameters.pointCount = 0U;
  memset(g_parameters.points, 0, sizeof(g_parameters.points));
  SyncEndpoints(&g_parameters);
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
    SendAck("ERR", "FAULT_LATCHED");
    return;
  }
  if (!g_adcValid || (uint32_t)(now - g_lastSampleTick) > 100U)
  {
    SendAck("ERR", "ADC_ERROR");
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
  g_targetTenth = -1;
  SendAck("OK", extend ? "JOG_EXTEND" : "JOG_RETRACT");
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
  int32_t valueTenth;
  int32_t oldPositionTenth;
  int32_t newPositionTenth;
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
    SendAck("ERR", "CAL_MEASURE_BUSY");
    return;
  }
  if (g_mode != MODE_IDLE && (strncmp(line, "SET ", 4U) == 0 || strncmp(line, "CAL_", 4U) == 0))
  {
    SendAck("ERR", "STOP_BEFORE_CONFIG");
    return;
  }

  if (strcmp(line, "PING") == 0 || strcmp(line, "STATUS") == 0)
  {
    SendAck("OK", "READY_3PIN_V7");
  }
  else if (strcmp(line, "STOP") == 0)
  {
    StopDrive();
    g_measurePending = 0U;
    g_captureCount = 0U;
    g_targetTenth = -1;
    SendAck("OK", "STOPPED");
  }
  else if (strcmp(line, "CAL_MIN") == 0)
  {
    CommandCalibration(0U, "CAL_MIN");
  }
  else if (strcmp(line, "CAL_MAX") == 0)
  {
    CommandCalibration(g_parameters.spanTenth, "CAL_MAX");
  }
  else if (strcmp(line, "CAL_LIST") == 0)
  {
    SendCalibration();
  }
  else if (strncmp(line, "CAL_MEASURE ", 12U) == 0)
  {
    if (!ParseTenth(line + 12U, &valueTenth) || valueTenth > g_parameters.spanTenth)
    { SendAck("ERR", "CAL_POINT_RANGE"); }
    else { StartMeasureCalibrationPoint((uint16_t)valueTenth); }
  }
  else if (strncmp(line, "CAL_POINT ", 10U) == 0 || strncmp(line, "CAL_DELETE ", 11U) == 0)
  {
    uint8_t deleting = (uint8_t)(line[4] == 'D');
    if (!ParseTenth(line + (deleting ? 11U : 10U), &valueTenth) || valueTenth > g_parameters.spanTenth)
    { SendAck("ERR", "CAL_POINT_RANGE"); }
    else if (deleting) { DeleteCalibration((uint16_t)valueTenth); }
    else { CommandCalibration((uint16_t)valueTenth, "CAL_POINT"); }
  }
  else if (strncmp(line, "CAL_SET ", 8U) == 0)
  {
    if (!SplitArguments(line + 8U, tokens, 2U) ||
        !ParseTenth(tokens[0], &valueTenth) ||
        !ParseUnsigned(tokens[1], &rawValue) || valueTenth > g_parameters.spanTenth)
    { SendAck("ERR", "CAL_POINT_RANGE"); }
    else
    {
      calibrationError = ApplyCalibrationPoint(0U, 0U, (uint16_t)valueTenth, rawValue);
      SendAck(calibrationError == NULL ? "OK" : "ERR",
              calibrationError == NULL ? "CAL_SET" : calibrationError);
    }
  }
  else if (strncmp(line, "CAL_EDIT ", 9U) == 0)
  {
    if (!SplitArguments(line + 9U, tokens, 3U) ||
        !ParseTenth(tokens[0], &oldPositionTenth) ||
        !ParseTenth(tokens[1], &newPositionTenth) ||
        !ParseUnsigned(tokens[2], &rawValue) ||
        oldPositionTenth > g_parameters.spanTenth || newPositionTenth > g_parameters.spanTenth)
    { SendAck("ERR", "CAL_POINT_RANGE"); }
    else
    {
      calibrationError = ApplyCalibrationPoint(1U, (uint16_t)oldPositionTenth,
                                               (uint16_t)newPositionTenth, rawValue);
      SendAck(calibrationError == NULL ? "OK" : "ERR",
              calibrationError == NULL ? "CAL_EDITED" : calibrationError);
    }
  }
  else if (strcmp(line, "CAL_CLEAR") == 0)
  {
    ClearCalibration();
    SendAck("OK", "CAL_CLEARED");
  }
  else if (strcmp(line, "SAVE") == 0)
  {
    if (g_mode != MODE_IDLE)
    {
      SendAck("ERR", "STOP_BEFORE_SAVE");
    }
    else if (SaveParameters() == HAL_OK)
    {
      SendAck("OK", "SAVED");
    }
    else
    {
      SendAck("ERR", "FLASH_SAVE");
    }
  }
  else if (strncmp(line, "MOVE ", 5U) == 0)
  {
    if (!ParseTenth(line + 5U, &valueTenth) ||
        valueTenth < 0 || valueTenth > g_parameters.spanTenth)
    {
      SendAck("ERR", "TARGET_RANGE");
    }
    else if (g_parameters.calibrationMask != 3U || !g_adcValid || !g_sensorValid ||
             (uint32_t)(HAL_GetTick() - g_lastSampleTick) > 100U)
    {
      SendAck("ERR", "POSITION_UNCALIBRATED_OR_INVALID");
    }
    else if (g_fault != FAULT_NONE)
    {
      SendAck("ERR", "FAULT_LATCHED");
    }
    else
    {
      g_targetTenth = valueTenth;
      g_mode = MODE_MOVE;
      g_targetReached = 0U;
      SetPwm(0U, 0U);
      g_moveStartTick = HAL_GetTick();
      g_correctionCount = 0U;
      g_lastMoveSign = 0;
      BeginProgressWatch(g_moveStartTick);
      SendAck("OK", "MOVE_ACCEPTED");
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
    if (!ParseTenth(line + 9U, &valueTenth) || valueTenth < 10 || valueTenth > 5000)
    {
      SendAck("ERR", "SPAN_RANGE_1_TO_500_MM");
    }
    else
    {
      if (g_parameters.spanTenth != (uint16_t)valueTenth)
      {
        g_parameters.spanTenth = (uint16_t)valueTenth;
        ClearCalibration();
        SendAck("OK", "SPAN_SET_CAL_CLEARED");
      }
      else { SendAck("OK", "SPAN_SET"); }
    }
  }
  else if (strncmp(line, "SET SPEED ", 10U) == 0)
  {
    if (!ParseUnsigned(line + 10U, &unsignedValue) || unsignedValue < 25U || unsignedValue > 100U)
    {
      SendAck("ERR", "SPEED_RANGE_25_TO_100");
    }
    else
    {
      g_parameters.speedPercent = unsignedValue;
      MarkConfigurationChanged();
      SendAck("OK", "SPEED_SET");
    }
  }
  else if (strncmp(line, "SET TOL ", 8U) == 0)
  {
    if (!ParseTenth(line + 8U, &valueTenth) || valueTenth > 50)
    {
      SendAck("ERR", "TOL_RANGE_0_TO_5_MM");
    }
    else
    {
      g_parameters.toleranceTenth = (uint16_t)valueTenth;
      MarkConfigurationChanged();
      SendAck("OK", "TOL_SET");
    }
  }
  else if (strncmp(line, "SET LIMIT ", 10U) == 0)
  {
    if (!ParseUnsigned(line + 10U, &unsignedValue) || unsignedValue > 1200U)
    {
      SendAck("ERR", "LIMIT_RANGE_0_TO_1200_MA");
    }
    else
    {
      g_parameters.currentLimitMa = unsignedValue;
      g_overcurrentCount = 0U;
      MarkConfigurationChanged();
      SendAck("OK", "LIMIT_SET");
    }
  }
  else if (strncmp(line, "SET STARTUP_DELAY ", 18U) == 0)
  {
    if (!ParseUnsigned(line + 18U, &unsignedValue) || unsignedValue > 2550U ||
        (unsignedValue % 10U) != 0U)
    {
      SendAck("ERR", "STARTUP_DELAY_RANGE_0_TO_2550_STEP_10_MS");
    }
    else
    {
      g_parameters.startupProtectDelay10Ms = (uint8_t)(unsignedValue / 10U);
      g_overcurrentCount = 0U;
      MarkConfigurationChanged();
      SendAck("OK", "STARTUP_DELAY_SET");
    }
  }
  else if (strncmp(line, "SET OVERCURRENT_CONFIRM ", 24U) == 0)
  {
    if (!ParseUnsigned(line + 24U, &unsignedValue) || unsignedValue > 2550U ||
        (unsignedValue % 10U) != 0U)
    {
      SendAck("ERR", "OVERCURRENT_CONFIRM_RANGE_0_TO_2550_STEP_10_MS");
    }
    else
    {
      g_parameters.overCurrentConfirm10Ms = (uint8_t)(unsignedValue / 10U);
      g_overcurrentCount = 0U;
      MarkConfigurationChanged();
      SendAck("OK", "OVERCURRENT_CONFIRM_SET");
    }
  }
  else if (strncmp(line, "SET APPROACH ", 13U) == 0)
  {
    if (!SplitArguments(line + 13U, tokens, 2U) ||
        !ParseTenth(tokens[0], &valueTenth) ||
        !ParseUnsigned(tokens[1], &unsignedValue) ||
        valueTenth < NEAR_TARGET_MIN_TENTH || valueTenth > NEAR_TARGET_MAX_TENTH ||
        unsignedValue < 25U || unsignedValue > 100U)
    {
      SendAck("ERR", "APPROACH_RANGE_0_1_TO_10_MM_PWM_25_TO_100");
    }
    else
    {
      g_parameters.nearTargetTenth = (uint16_t)valueTenth;
      g_parameters.nearTargetDutyPercent = unsignedValue;
      MarkConfigurationChanged();
      SendAck("OK", "APPROACH_SET");
    }
  }
  else if (strncmp(line, "SET INVERT ", 11U) == 0)
  {
    if (!ParseUnsigned(line + 11U, &unsignedValue) || unsignedValue > 1U)
    {
      SendAck("ERR", "INVERT_REQUIRES_0_OR_1");
    }
    else
    {
      g_parameters.invertDirection = (uint8_t)unsignedValue;
      MarkConfigurationChanged();
      SendAck("OK", "INVERT_SET");
    }
  }
  else if (strcmp(line, "CLEAR_FAULT") == 0)
  {
    StopDrive();
    g_measurePending = 0U;
    g_captureCount = 0U;
    g_targetTenth = -1;
    g_fault = FAULT_NONE;
    g_overcurrentCount = 0U;
    SendAck("OK", "FAULT_CLEARED");
  }
  else
  {
    argument = line;
    while (*argument != '\0' && *argument != ' ')
    {
      argument++;
    }
    *argument = '\0';
    SendAck("ERR", "UNKNOWN_COMMAND");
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
    SendAck("ERR", "LINE_TOO_LONG");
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
    SendAck("ERR", "UART_RX_OVERFLOW");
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
    g_targetTenth = -1;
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
        ((extend && g_positionTenth >= (int32_t)g_parameters.spanTenth - 2) ||
         (!extend && g_positionTenth <= 2)))
    {
      StopDrive();
      return;
    }
    duty = g_parameters.speedPercent;
  }
  else
  {
    if (g_parameters.calibrationMask != 3U || !g_sensorValid || g_positionTenth < 0)
    {
      StopDrive();
      g_targetTenth = -1;
      return;
    }
    if ((uint32_t)(now - g_moveStartTick) >= MOVE_TIMEOUT_MS)
    {
      LatchFault(FAULT_MOVE_TIMEOUT);
      return;
    }
    error = g_targetTenth - g_positionTenth;
    absoluteError = (uint32_t)(error < 0 ? -error : error);
    if (g_mode == MODE_SETTLE)
    {
      SetPwm(0U, 0U);
      if (absoluteError <= g_parameters.toleranceTenth)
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
          (absoluteError <= (uint32_t)g_parameters.toleranceTenth + 2U &&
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
    if (absoluteError <= g_parameters.toleranceTenth)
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
    if (absoluteError <= g_parameters.nearTargetTenth)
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
      g_positionTenth = -1;
      g_targetTenth = -1;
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

  SendText("T,"); SendNumber(g_adcValid ? g_positionRaw : -1); SendText(",");
  SendNumber(g_positionTenth); SendText(","); SendNumber(g_targetTenth); SendText(",");
  SendText(StateName()); SendText(","); SendText(StatusName()); SendText(",");
  SendText(FaultName()); SendText(",");
  SendNumber(g_currentEstimateMa); SendText(",");
  SendNumber(g_parameters.calibrationMask); SendText(",");
  SendNumber(g_parameters.spanTenth); SendText(",");
  SendNumber(g_parameters.speedPercent); SendText(",");
  SendNumber(g_parameters.toleranceTenth); SendText(",");
  SendNumber(g_parameters.currentLimitMa); SendText(",");
  SendNumber(g_parameters.invertDirection); SendText(",7,");
  SendNumber(g_parameters.pointCount); SendText(",");
  SendNumber(g_parametersDirty); SendText(",");
  SendNumber(CAL_MAX_POINTS); SendText(",");
  SendNumber(g_parameters.nearTargetTenth); SendText(",");
  SendNumber(g_parameters.nearTargetDutyPercent); SendText(",");
  SendNumber((uint16_t)g_parameters.startupProtectDelay10Ms * 10U); SendText(",");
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
  g_targetTenth = -1;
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
  SendAck("OK", "BOOT");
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
        g_positionTenth = -1;
        g_targetReached = 0U;
        g_captureCount = 0U;
      }
      if (positionSampleValid && g_mode == MODE_IDLE &&
          g_positionRaw >= SENSOR_RAW_MIN && g_positionRaw <= SENSOR_RAW_MAX)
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
          SendAck("ERR", "SENSOR_OR_MOTION");
        }
      }
    }
    else
    {
      g_sensorValid = 0U;
      g_positionTenth = -1;
      g_targetReached = 0U;
      g_captureCount = 0U;
      if (g_measurePending)
      {
        g_measurePending = 0U;
        SendAck("ERR", "ADC_ERROR");
      }
    }
    UpdateMotion(now);
  }
  UpdateTelemetry(now);
}

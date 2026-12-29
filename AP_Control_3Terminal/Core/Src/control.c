#include "main.h"
#include "adc.h"
#include "tim.h"
#include "usart.h"
#include "control.h"
#include <stddef.h>
#include <stdint.h>
#include <string.h>

#define PARAM_MAGIC          0x33504F53UL
#define PARAM_VERSION        PARAM_LAYOUT_REVISION
#ifndef PARAM_FLASH_ADDRESS
#define PARAM_FLASH_ADDRESS  0x08003C00UL
#endif
#define PARAM_PAGE_SIZE      0x400U
#define CONTROL_TICK_MS      10U
#define TELEMETRY_PERIOD_MS  100U
#define JOG_LEASE_MS         350U
#define ADC_BURST_COUNT      16U
#define ADC_BURST_MAX_SPREAD 48U
#define ADC_FAIL_CONFIRM_TICKS 3U
#define SENSOR_INVALID_CONFIRM_TICKS 8U
#define SPIKE_CONFIRM_TICKS  8U
#define MOVE_MAX_STEP_Q8     (16UL << 8)
#define SETTLE_MAX_STEP_Q8   (8UL << 8)
#define STATIC_HYST_IDLE_Q8  90U
#define STATIC_HYST_SETTLE_Q8 44U
#define BRAKE_HOLD_MS        60U
/* Set to 0 for coast-stop drivers (e.g. L9110S); keep 1 for IN1=1/IN2=1 active brake (e.g. DRV8833/RZ7889). */
#ifndef MOTOR_BRAKE_HIGH_HIGH
#define MOTOR_BRAKE_HIGH_HIGH 1
#endif
#define MICRO_SETTLE_MS      190U
#define SETTLE_OUT_CONFIRM_TICKS 3U
#define MICRO_BREAKAWAY_UM   4
#define MAX_BREAKAWAY_MS     220U
#define BACKOFF_RUNWAY_UM    750
#define MIN_CREEP_DUTY       22U
#define MIN_LAUNCH_DUTY      34U
#define PWM_PERIOD_COUNTS    2400U
#define UART_RX_BUFFER_SIZE  64U
#define UART_RX_BUFFER_MASK  (UART_RX_BUFFER_SIZE - 1U)
#define UART_TX_BUFFER_SIZE  256U
#define IWDG_KEY_RELOAD      0xAAAAU
#define IWDG_KEY_ENABLE      0xCCCCU
#define IWDG_KEY_ACCESS      0x5555U
#define IWDG_PRESCALER_DIV32 3U
#define IWDG_RELOAD_300MS    375U

#ifdef __GNUC__
#define CONTROL_NOINLINE __attribute__((noinline))
#define CONTROL_BARRIER() __asm__ __volatile__("" ::: "memory")
#else
#define CONTROL_NOINLINE
#define CONTROL_BARRIER() ((void)0)
#endif

#ifdef TEST_STM32F0XX_HAL_H
#define SET_PWM_CH1(v) __HAL_TIM_SET_COMPARE(&htim3, TIM_CHANNEL_1, (v))
#define SET_PWM_CH2(v) __HAL_TIM_SET_COMPARE(&htim3, TIM_CHANNEL_2, (v))
#else
#define SET_PWM_CH1(v) (TIM3->CCR1 = (v))
#define SET_PWM_CH2(v) (TIM3->CCR2 = (v))
#endif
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
#define CAL_MAX_POINTS       ((PARAM_PAGE_SIZE - 28U) / 4U)
#define CAL_MIN_RAW_GAP      8
#define CAL_MIN_POSITION_GAP_UM 500
#define CAPTURE_SAMPLE_COUNT 50U
#define CAPTURE_MAX_SPREAD   24U
#define DIRECTION_PAUSE_MS   80U
#define SETTLE_MS            260U
#define MOVE_TIMEOUT_MS      60000U
#define MAX_CORRECTIONS      12U
#define POSITION_NO_PROGRESS_MS 1500U
#define DEFAULT_NEAR_TARGET_UM    2000U
#define DEFAULT_NEAR_TARGET_DUTY  45U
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
static uint8_t g_rxOverflowReportPending;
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
static uint8_t g_txBuffer[UART_TX_BUFFER_SIZE];
static volatile uint8_t g_txHead;
static volatile uint8_t g_txTail;
static uint8_t g_calListActive;
static uint8_t g_calListIndex;

/* Sub-LSB Q8/Q4 ADC filtering & spike immunity state (grouped so Cortex-M0 uses 1 base ptr) */
typedef struct
{
  uint8_t medianIndex;
  uint8_t filterInitialized;
  uint8_t subLsbActive;
  uint8_t adcFailCount;
  uint8_t sensorInvalidCount;
  uint8_t spikeRejectCount;
  uint32_t medianBufQ8[3];
  uint32_t iirRawQ8;
  uint32_t stableRawQ8;
} FilterState;
static FilterState g_flt;
#define g_medianIndex        g_flt.medianIndex
#define g_filterInitialized  g_flt.filterInitialized
#define g_subLsbActive       g_flt.subLsbActive
#define g_adcFailCount       g_flt.adcFailCount
#define g_sensorInvalidCount g_flt.sensorInvalidCount
#define g_spikeRejectCount   g_flt.spikeRejectCount
#define g_medianBufQ8        g_flt.medianBufQ8
#define g_iirRawQ8           g_flt.iirRawQ8
#define g_stableRawQ8        g_flt.stableRawQ8

/* 3-stage adaptive servo positioning, 1 ms predictive short-brake & CNC anti-backlash state
   (8-bit fields first [0..22 <= 31], 16-bit [24 <= 62], 32-bit [28..76 <= 124] for 16-bit Thumb-1 loads) */
typedef struct
{
  uint8_t brakeLeadQ4[2];
  uint8_t velocityValid;
  uint8_t brakingActive;
  uint8_t predBrakeArmed;
  uint8_t brakeTrackActive;
  uint8_t brakeTrackDir;
  uint8_t pulseArmed;
  uint8_t pulseActive;
  uint8_t pulseBreakaway;
  uint8_t pulseDurationMs;
  uint8_t pulseDuty;
  uint8_t lastPulseMs;
  uint8_t umPerPulseMs;
  int8_t pulseDutyTrim;
  int8_t primaryMoveSign;
  uint8_t backoffActive;
  uint8_t backoffCount;
  uint8_t settledInTol;
  uint8_t stopConfirmCount;
  uint8_t nearLogged;
  uint8_t settleLogged;
  uint8_t motionTraceEnabled;
  uint16_t predBrakeLeadUm;
  int32_t prevPositionUm;
  int32_t velocityUmPerTick;
  int32_t prePulsePosUm;
  int32_t prePulseError;
  int32_t brakeTrackPosUm;
  int32_t brakeTrackVel;
  int32_t backoffTargetUm;
  uint32_t lastBurstQ8;
  uint32_t preBreakawayBurstQ8;
  uint32_t brakeUntilTick;
  uint32_t predBrakeTick;
  uint32_t pulseStartTick;
  uint32_t pulseEndTick;
} ServoState;
static ServoState g_sv;
#define g_brakeLeadQ4         g_sv.brakeLeadQ4
#define g_velocityValid       g_sv.velocityValid
#define g_brakingActive       g_sv.brakingActive
#define g_predBrakeArmed      g_sv.predBrakeArmed
#define g_brakeTrackActive    g_sv.brakeTrackActive
#define g_brakeTrackDir       g_sv.brakeTrackDir
#define g_pulseArmed          g_sv.pulseArmed
#define g_pulseActive         g_sv.pulseActive
#define g_pulseBreakaway      g_sv.pulseBreakaway
#define g_pulseDurationMs     g_sv.pulseDurationMs
#define g_pulseDuty           g_sv.pulseDuty
#define g_lastPulseMs         g_sv.lastPulseMs
#define g_umPerPulseMs        g_sv.umPerPulseMs
#define g_pulseDutyTrim       g_sv.pulseDutyTrim
#define g_primaryMoveSign     g_sv.primaryMoveSign
#define g_backoffActive       g_sv.backoffActive
#define g_backoffCount        g_sv.backoffCount
#define g_settledInTol        g_sv.settledInTol
#define g_stopConfirmCount    g_sv.stopConfirmCount
#define g_nearLogged          g_sv.nearLogged
#define g_settleLogged        g_sv.settleLogged
#define g_motionTraceEnabled  g_sv.motionTraceEnabled
#define g_predBrakeLeadUm     g_sv.predBrakeLeadUm
#define g_prevPositionUm      g_sv.prevPositionUm
#define g_velocityUmPerTick   g_sv.velocityUmPerTick
#define g_prePulsePosUm       g_sv.prePulsePosUm
#define g_prePulseError       g_sv.prePulseError
#define g_brakeTrackPosUm     g_sv.brakeTrackPosUm
#define g_brakeTrackVel       g_sv.brakeTrackVel
#define g_backoffTargetUm     g_sv.backoffTargetUm
#define g_lastBurstQ8         g_sv.lastBurstQ8
#define g_preBreakawayBurstQ8 g_sv.preBreakawayBurstQ8
#define g_brakeUntilTick      g_sv.brakeUntilTick
#define g_predBrakeTick       g_sv.predBrakeTick
#define g_pulseStartTick      g_sv.pulseStartTick
#define g_pulseEndTick        g_sv.pulseEndTick

static void WatchdogInit(void);
static void WatchdogRefresh(void);
CONTROL_NOINLINE static void SendText(const char *text);
CONTROL_NOINLINE static void SendNumber(int32_t value);
static void PumpCalibrationStream(void);
CONTROL_NOINLINE static void StopDrive(void);
CONTROL_NOINLINE static void EngageShortBrake(uint32_t now);
static const char *FaultCodeName(MotionFault fault);
CONTROL_NOINLINE static void EmitMotionDone(uint32_t now, const char *reason);
CONTROL_NOINLINE static void ProcessCommand(char *line);
static void ProcessUart(void);
CONTROL_NOINLINE static void UpdateMotion(uint32_t now);
CONTROL_NOINLINE static void UpdateTelemetry(uint32_t now);
CONTROL_NOINLINE static void RefreshPosition(void);
static void BeginProgressWatch(uint32_t now);
static uint8_t PositionRawChanged(uint16_t raw, uint16_t reference);
static uint8_t IsRawPositionPlausible(uint16_t raw);
static const char *ApplyCalibrationPoint(uint8_t oldPositionValid, int32_t oldPosition,
                                         int32_t position, uint16_t raw);

CONTROL_NOINLINE static uint32_t DivRoundClamp(uint32_t num, uint32_t den, uint32_t lo, uint32_t hi)
{
  uint32_t val = (num + (den >> 1)) / den;
  if (val < lo) { val = lo; }
  if (val > hi) { val = hi; }
  return val;
}

CONTROL_NOINLINE static char *MatchPrefix(char *text, const char *prefix)
{
  while (*prefix != '\0')
  {
    if (*text++ != *prefix++) { return NULL; }
  }
  return text;
}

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
CONTROL_NOINLINE static uint8_t LoadLegacyParameters(void)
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
    g_parameters.nearTargetDutyPercent = (uint8_t)(v3->nearTargetDutyPercent < 25U ? 25U : v3->nearTargetDutyPercent);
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

static void WatchdogInit(void)
{
  uint32_t spin = 48000U;
  RCC->APB2ENR |= RCC_APB2ENR_DBGMCUEN;
  DBGMCU->APB1FZ |= DBGMCU_APB1_FZ_DBG_IWDG_STOP;
  IWDG->KR = IWDG_KEY_ENABLE;
  IWDG->KR = IWDG_KEY_ACCESS;
  IWDG->PR = IWDG_PRESCALER_DIV32;
  IWDG->RLR = IWDG_RELOAD_300MS;
  while (IWDG->SR != 0U && spin-- != 0U)
  {
  }
  IWDG->KR = IWDG_KEY_RELOAD;
}

static void WatchdogRefresh(void)
{
  IWDG->KR = IWDG_KEY_RELOAD;
}

#ifndef TEST_STM32F0XX_HAL_H
CONTROL_NOINLINE static uint8_t FlashWaitReady(void)
{
  uint32_t spin = 200000U;
  WatchdogRefresh();
  while ((FLASH->SR & FLASH_SR_BSY) != 0U)
  {
    WatchdogRefresh();
    if (--spin == 0U) { return 0U; }
  }
  if ((FLASH->SR & FLASH_SR_EOP) != 0U)
  {
    FLASH->SR = FLASH_SR_EOP;
  }
  return (uint8_t)((FLASH->SR & (FLASH_SR_PGERR | FLASH_SR_WRPRTERR)) == 0U);
}
#endif

CONTROL_NOINLINE static HAL_StatusTypeDef SaveParameters(void)
{
  const uint8_t *bytes;
  size_t offset;
  HAL_StatusTypeDef result = HAL_OK;

  g_parameters.magic = PARAM_MAGIC;
  g_parameters.version = PARAM_VERSION;
  g_parameters.checksum = ParametersChecksum(&g_parameters);
  if (!ParametersAreValid(&g_parameters)) { return HAL_ERROR; }
  bytes = (const uint8_t *)&g_parameters;

  WatchdogRefresh();
#ifdef TEST_STM32F0XX_HAL_H
  {
    FLASH_EraseInitTypeDef erase;
    uint32_t pageError = 0U;
    result = HAL_FLASH_Unlock();
    if (result != HAL_OK)
    {
      return result;
    }

    erase.TypeErase = FLASH_TYPEERASE_PAGES;
    erase.PageAddress = PARAM_FLASH_ADDRESS;
    erase.NbPages = 1U;
    result = HAL_FLASHEx_Erase(&erase, &pageError);
    WatchdogRefresh();
    if (result == HAL_OK)
    {
      for (offset = 0U; offset < sizeof(g_parameters); offset += 2U)
      {
        uint16_t value = (uint16_t)bytes[offset] |
                         ((uint16_t)bytes[offset + 1U] << 8);
        if ((offset & 0x3EU) == 0U)
        {
          WatchdogRefresh();
        }
        result = HAL_FLASH_Program(FLASH_TYPEPROGRAM_HALFWORD,
                                   PARAM_FLASH_ADDRESS + (uint32_t)offset, value);
        if (result != HAL_OK)
        {
          break;
        }
      }
    }
    (void)HAL_FLASH_Lock();
  }
#else
  if ((FLASH->CR & FLASH_CR_LOCK) != 0U)
  {
    FLASH->KEYR = FLASH_KEY1;
    FLASH->KEYR = FLASH_KEY2;
  }
  if ((FLASH->CR & FLASH_CR_LOCK) != 0U)
  {
    return HAL_ERROR;
  }
  /* Wait until any prior operation finishes, then clear sticky PGERR/WRPRTERR before erasing. */
  (void)FlashWaitReady();
  if ((FLASH->SR & FLASH_SR_BSY) != 0U)
  {
    FLASH->CR |= FLASH_CR_LOCK;
    return HAL_ERROR;
  }
  FLASH->SR = FLASH_SR_EOP | FLASH_SR_WRPRTERR | FLASH_SR_PGERR;
  FLASH->CR |= FLASH_CR_PER;
  FLASH->AR = PARAM_FLASH_ADDRESS;
  FLASH->CR |= FLASH_CR_STRT;
  if (!FlashWaitReady())
  {
    result = HAL_ERROR;
  }
  FLASH->CR &= ~FLASH_CR_PER;
  if (result == HAL_OK)
  {
    FLASH->CR |= FLASH_CR_PG;
    for (offset = 0U; offset < sizeof(g_parameters); offset += 2U)
    {
      uint16_t value = (uint16_t)bytes[offset] |
                       ((uint16_t)bytes[offset + 1U] << 8);
      *(volatile uint16_t *)(PARAM_FLASH_ADDRESS + (uint32_t)offset) = value;
      if (!FlashWaitReady())
      {
        result = HAL_ERROR;
        break;
      }
    }
    FLASH->CR &= ~FLASH_CR_PG;
  }
  FLASH->CR |= FLASH_CR_LOCK;
#endif
  WatchdogRefresh();
  if (result == HAL_OK && (!ParametersAreValid((const ControlParameters *)PARAM_FLASH_ADDRESS) ||
      memcmp((const void *)PARAM_FLASH_ADDRESS, &g_parameters, sizeof(g_parameters)) != 0))
  {
    result = HAL_ERROR;
  }
  if (result == HAL_OK) { g_parametersDirty = 0U; }
  return result;
}

CONTROL_NOINLINE static void SetPwm(uint16_t inputA, uint16_t inputB)
{
  uint8_t outputActive = (uint8_t)(inputA != 0U || inputB != 0U);
  if (!g_pwmStarted)
  {
    return;
  }
  g_brakingActive = 0U;
  if (outputActive && !g_driveOutputActive)
  {
    g_driveOutputStartTick = HAL_GetTick();
  }
  g_driveOutputActive = outputActive;
  SET_PWM_CH1(inputA);
  SET_PWM_CH2(inputB);
}

CONTROL_NOINLINE static void EngageShortBrake(uint32_t now)
{
  g_directionPending = 0U;
  g_predBrakeArmed = 0U;
  g_pulseArmed = 0U;
  g_pulseActive = 0U;
  g_pulseBreakaway = 0U;
  if (g_pwmStarted && g_driveOutputActive)
  {
#if MOTOR_BRAKE_HIGH_HIGH
    /* Active H-bridge armature short-brake (IN1=1, IN2=1) damps rotor inertia quickly. */
    SET_PWM_CH1(PWM_PERIOD_COUNTS);
    SET_PWM_CH2(PWM_PERIOD_COUNTS);
#else
    /* Coast-stop fallback (IN1=0, IN2=0) for drivers where 1/1 is not active brake. */
    SET_PWM_CH1(0U);
    SET_PWM_CH2(0U);
#endif
    g_driveOutputActive = 0U;
    g_brakingActive = 1U;
    g_brakeUntilTick = now + BRAKE_HOLD_MS;
  }
  else
  {
    SetPwm(0U, 0U);
  }
}

CONTROL_NOINLINE static void StopDrive(void)
{
  g_brakingActive = 0U;
  g_predBrakeArmed = 0U;
  g_brakeTrackActive = 0U;
  g_pulseArmed = 0U;
  g_pulseActive = 0U;
  g_pulseBreakaway = 0U;
  g_backoffActive = 0U;
  g_settledInTol = 0U;
  g_stopConfirmCount = 0U;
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
  if (g_targetUm >= 0 && !g_targetReached)
  {
    EmitMotionDone(HAL_GetTick(), FaultCodeName(fault));
  }
  StopDrive();
  g_fault = fault;
  /* Preserve g_targetUm while fault is latched so telemetry retains target & distance until CLEAR_FAULT/STOP. */
}

static uint8_t TxFreeSpace(void)
{
  return (uint8_t)(255U - (uint8_t)(g_txHead - g_txTail));
}

void Control_UartTxFromIsr(void)
{
  uint8_t tail = g_txTail;
  if (tail == g_txHead)
  {
    USART1->CR1 &= ~USART_CR1_TXEIE;
    return;
  }
  USART1->TDR = g_txBuffer[tail];
  tail = (uint8_t)(tail + 1U);
  CONTROL_BARRIER();
  g_txTail = tail;
  if (tail == g_txHead)
  {
    USART1->CR1 &= ~USART_CR1_TXEIE;
  }
}

static void SendText(const char *text)
{
  uint8_t wrote = 0U;
  while (*text != '\0')
  {
    uint8_t head = g_txHead;
    uint8_t next = (uint8_t)(head + 1U);
    if (next == g_txTail)
    {
      uint32_t spin = 24000U;
      __disable_irq();
      USART1->CR1 |= USART_CR1_TXEIE;
      __enable_irq();
      while (next == g_txTail && spin-- != 0U)
      {
        __disable_irq();
        if (next == g_txTail && (USART1->ISR & USART_ISR_TXE) != 0U)
        {
          Control_UartTxFromIsr();
        }
        __enable_irq();
      }
      if (next == g_txTail)
      {
        break;
      }
    }
    g_txBuffer[head] = (uint8_t)*text++;
    CONTROL_BARRIER();
    g_txHead = next;
    wrote = 1U;
  }
  if (wrote)
  {
    __disable_irq();
    if (g_txHead != g_txTail)
    {
      USART1->CR1 |= USART_CR1_TXEIE;
    }
    __enable_irq();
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

CONTROL_NOINLINE static void SendField(int32_t value)
{
  SendNumber(value);
  SendText(",");
}

CONTROL_NOINLINE static void SendTextField(const char *text)
{
  SendText(text);
  SendText(",");
}

CONTROL_NOINLINE static void SendLineEnd(void)
{
  SendText("\r\n");
}

CONTROL_NOINLINE static void SendOk(const char *detail)
{
  SendText("A,OK,");
  SendText(detail);
  SendLineEnd();
}

CONTROL_NOINLINE static void SendError(const char *detail)
{
  SendText("A,ERR,");
  SendText(detail);
  SendLineEnd();
}

static uint8_t CanEmitMotionTrace(void)
{
  return (uint8_t)(g_motionTraceEnabled != 0U && g_calListActive == 0U && TxFreeSpace() >= 76U);
}

CONTROL_NOINLINE static void EmitMotionPrefix(const char *tag, uint32_t now)
{
  SendText("M,");
  SendTextField(tag);
  SendField((int32_t)(uint32_t)(now - g_moveStartTick));
}

CONTROL_NOINLINE static void EmitMotion4(const char *tag, uint32_t now,
                                         int32_t a, int32_t b, int32_t c, int32_t d)
{
  if (!CanEmitMotionTrace()) { return; }
  EmitMotionPrefix(tag, now);
  SendField(a);
  SendField(b);
  SendField(c);
  SendNumber(d);
  SendLineEnd();
}

CONTROL_NOINLINE static void EmitMotionDone(uint32_t now, const char *reason)
{
  int32_t err = (g_targetUm >= 0 && g_positionUm >= 0) ? (g_targetUm - g_positionUm) : 0;
  if (!CanEmitMotionTrace()) { return; }
  EmitMotionPrefix("DONE", now);
  SendField(g_positionUm);
  SendField(err);
  SendField(g_correctionCount);
  SendText(reason);
  SendLineEnd();
}

static uint8_t ReadAdcPair(uint16_t *posRaw, uint16_t *curRaw)
{
#ifdef TEST_STM32F0XX_HAL_H
  return MockReadAdcPair(&hadc, posRaw, curRaw);
#else
  uint32_t spin;
  if ((ADC1->CR & ADC_CR_ADEN) == 0U)
  {
    ADC1->ISR = ADC_ISR_ADRDY;
    spin = 16000U;
    do
    {
      ADC1->CR |= ADC_CR_ADEN;
    } while ((ADC1->ISR & ADC_ISR_ADRDY) == 0U && --spin != 0U);
    if (spin == 0U) { return 0U; }
  }
  ADC1->ISR = ADC_ISR_EOC | ADC_ISR_EOS | ADC_ISR_OVR;
  ADC1->CR |= ADC_CR_ADSTART;
  spin = 8000U;
  while ((ADC1->ISR & ADC_ISR_EOC) == 0U)
  {
    if (--spin == 0U) { ADC1->CR |= ADC_CR_ADSTP; return 0U; }
  }
  *posRaw = (uint16_t)ADC1->DR;
  spin = 8000U;
  while ((ADC1->ISR & ADC_ISR_EOC) == 0U)
  {
    if (--spin == 0U) { ADC1->CR |= ADC_CR_ADSTP; return 0U; }
  }
  *curRaw = (uint16_t)ADC1->DR;
  ADC1->ISR = ADC_ISR_EOS | ADC_ISR_OVR;
  return 1U;
#endif
}

/* 16x rapid burst oversampling: drop the 2 lowest and 2 highest position outliers,
   then scale the middle 12 samples into Q8 fixed-point (raw * 256) for sub-LSB precision.
   Also flags excessive intra-burst wiper contact chatter (max2 - min2 > ADC_BURST_MAX_SPREAD). */
CONTROL_NOINLINE static uint8_t ReadAdcBurst(uint32_t *posQ8Out, uint16_t *burstRawOut,
                            uint16_t *currentOut, uint8_t *plausibleOut,
                            uint8_t *chatterOut)
{
  uint32_t posSum = 0U;
  uint32_t curSum = 0U;
  uint16_t min1 = 0xFFFFU, min2 = 0xFFFFU;
  uint16_t max1 = 0U, max2 = 0U;
  uint8_t invalidCount = 0U;
  uint8_t sample;

  for (sample = 0U; sample < ADC_BURST_COUNT; sample++)
  {
    uint16_t pRaw = 0U;
    uint16_t cRaw = 0U;
    if (!ReadAdcPair(&pRaw, &cRaw))
    {
      return 0U;
    }
    if (pRaw > SENSOR_RAW_MAX || !IsRawPositionPlausible(pRaw))
    {
      invalidCount++;
    }
    posSum += pRaw;
    curSum += cRaw;
    if (pRaw <= min1) { min2 = min1; min1 = pRaw; }
    else if (pRaw < min2) { min2 = pRaw; }
    if (pRaw >= max1) { max2 = max1; max1 = pRaw; }
    else if (pRaw > max2) { max2 = pRaw; }
  }

  {
    uint32_t sum12 = posSum - min1 - min2 - max1 - max2;
    uint32_t posQ8 = (sum12 * 64U + 1U) / 3U;
    uint16_t burstRaw = (uint16_t)((posQ8 + 128U) >> 8);
    *posQ8Out = posQ8;
    *burstRawOut = burstRaw;
    *currentOut = (uint16_t)((curSum + (ADC_BURST_COUNT / 2U)) / ADC_BURST_COUNT);
    *plausibleOut = (uint8_t)(invalidCount <= 2U && IsRawPositionPlausible(burstRaw));
    *chatterOut = (uint8_t)(max2 > min2 && (uint16_t)(max2 - min2) > ADC_BURST_MAX_SPREAD);
  }
  return 1U;
}

static uint32_t Median3U32(uint32_t a, uint32_t b, uint32_t c)
{
  if (a > b) { uint32_t t = a; a = b; b = t; }
  if (b > c) { b = c; }
  return a > b ? a : b;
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

CONTROL_NOINLINE static void RefreshPosition(void)
{
  uint8_t i;
  CalibrationPoint left, right;
  uint8_t ascending;
  uint32_t rawQ4;
  int32_t rawOffsetQ4;
  uint32_t rawGap, distance;

  g_sensorValid = (uint8_t)(!g_feedbackFaultLatched &&
                             IsRawPositionPlausible(g_positionRaw));
  if (!g_sensorValid || g_parameters.calibrationMask != 3U)
  {
    g_positionUm = -1;
    g_targetReached = 0U;
    return;
  }

  if (g_subLsbActive && (uint16_t)((g_stableRawQ8 + 128U) >> 8) == g_positionRaw)
  {
    rawQ4 = (g_stableRawQ8 + 8U) >> 4;
  }
  else
  {
    rawQ4 = (uint32_t)g_positionRaw << 4;
  }

  /* Locate the bracketing pair using Q4 sub-LSB raw (raw * 16). */
  ascending = (uint8_t)(PointRaw(g_parameters.points[0]) <
                        PointRaw(g_parameters.points[g_parameters.pointCount - 1U]));
  i = 1U;
  while (i < g_parameters.pointCount - 1U &&
         (ascending ? rawQ4 > ((uint32_t)PointRaw(g_parameters.points[i]) << 4) :
                      rawQ4 < ((uint32_t)PointRaw(g_parameters.points[i]) << 4)))
  { i++; }
  left = g_parameters.points[i - 1U];
  right = g_parameters.points[i];
  rawOffsetQ4 = ascending ? (int32_t)rawQ4 - (int32_t)((uint32_t)PointRaw(left) << 4) :
                            (int32_t)((uint32_t)PointRaw(left) << 4) - (int32_t)rawQ4;
  rawGap = ascending ? (uint32_t)PointRaw(right) - PointRaw(left) :
                       (uint32_t)PointRaw(left) - PointRaw(right);

  /* 100% 32-bit exact Q4 sub-LSB interpolation without 64-bit Cortex-M0 division bloat. */
  if (rawOffsetQ4 <= 0) { g_positionUm = PointPosition(left); }
  else if ((uint32_t)rawOffsetQ4 >= (rawGap << 4)) { g_positionUm = PointPosition(right); }
  else
  {
    uint32_t rawInt = (uint32_t)rawOffsetQ4 >> 4;
    uint32_t rawFrac = (uint32_t)rawOffsetQ4 & 15U;
    uint32_t numInt, qInt, rInt, fracNum, fracDen;
    distance = (uint32_t)(PointPosition(right) - PointPosition(left));
    numInt = rawInt * distance;
    qInt = numInt / rawGap;
    rInt = numInt - qInt * rawGap;
    fracDen = rawGap << 4;
    fracNum = (rInt << 4) + rawFrac * distance + (rawGap << 3);
    g_positionUm = PointPosition(left) + (int32_t)(qInt + (fracNum / fracDen));
  }
  if (g_targetReached && (g_targetUm < 0 ||
      g_positionUm > g_targetUm + g_parameters.toleranceUm ||
      g_positionUm < g_targetUm - g_parameters.toleranceUm))
  { g_targetReached = 0U; }
}

CONTROL_NOINLINE static void UpdateFilteredPosition(uint32_t burstQ8, uint8_t burstPlausible,
                                   uint8_t burstChatter, uint32_t now)
{
  if (!burstPlausible)
  {
    g_predBrakeArmed = 0U;
    g_brakeTrackActive = 0U;
    if (!g_filterInitialized || ++g_sensorInvalidCount >= SENSOR_INVALID_CONFIRM_TICKS)
    {
      g_sensorValid = 0U;
      g_positionUm = -1;
      g_targetReached = 0U;
    }
    return;
  }

  g_sensorInvalidCount = 0U;
  g_lastBurstQ8 = burstQ8;
  if (!g_filterInitialized)
  {
    g_medianBufQ8[0] = burstQ8;
    g_medianBufQ8[1] = burstQ8;
    g_medianBufQ8[2] = burstQ8;
    g_medianIndex = 0U;
    g_iirRawQ8 = burstQ8;
    g_stableRawQ8 = burstQ8;
    g_filterInitialized = 1U;
    g_subLsbActive = 1U;
    g_spikeRejectCount = 0U;
  }
  else
  {
    uint32_t medianQ8;
    int32_t diff;
    uint32_t absDiff;
    uint8_t shift;

    g_medianBufQ8[g_medianIndex++] = burstQ8;
    if (g_medianIndex >= 3U) { g_medianIndex = 0U; }
    medianQ8 = Median3U32(g_medianBufQ8[0], g_medianBufQ8[1], g_medianBufQ8[2]);

    /* Tight state-aware slew-rate + wiper-chatter gate during MOVE / SETTLE. */
    if (g_mode == MODE_MOVE || g_mode == MODE_SETTLE)
    {
      uint32_t maxStepQ8 = (g_mode == MODE_SETTLE) ? SETTLE_MAX_STEP_Q8 : MOVE_MAX_STEP_Q8;
      diff = (int32_t)medianQ8 - (int32_t)g_iirRawQ8;
      absDiff = (uint32_t)(diff < 0 ? -diff : diff);
      if ((burstChatter || absDiff > maxStepQ8) && g_spikeRejectCount < SPIKE_CONFIRM_TICKS)
      {
        g_spikeRejectCount++;
        g_predBrakeArmed = 0U;
        g_brakeTrackActive = 0U;
        medianQ8 = g_iirRawQ8;
      }
      else
      {
        if (g_spikeRejectCount >= SPIKE_CONFIRM_TICKS)
        {
          g_iirRawQ8 = medianQ8;
          g_velocityValid = 0U;
          g_velocityUmPerTick = 0;
        }
        g_spikeRejectCount = 0U;
      }
    }
    else
    {
      g_spikeRejectCount = 0U;
    }

    diff = (int32_t)medianQ8 - (int32_t)g_iirRawQ8;
    absDiff = (uint32_t)(diff < 0 ? -diff : diff);
    if (g_mode == MODE_MOVE || g_mode == MODE_JOG_EXTEND || g_mode == MODE_JOG_RETRACT ||
        (g_mode == MODE_IDLE && absDiff >= (3UL << 8)))
    {
      shift = 1U;
    }
    else if (g_brakingActive || (g_mode == MODE_SETTLE && (uint32_t)(now - g_settleStartTick) < 180U))
    {
      shift = 2U;
    }
    else
    {
      shift = 3U;
    }

    {
      int32_t half = 1 << (shift - 1U);
      int32_t step = (diff >= 0) ? ((diff + half) >> shift) : -(((-diff) + half) >> shift);
      g_iirRawQ8 = (uint32_t)((int32_t)g_iirRawQ8 + step);
    }

    if (g_mode == MODE_MOVE || g_mode == MODE_JOG_EXTEND || g_mode == MODE_JOG_RETRACT)
    {
      g_stableRawQ8 = g_iirRawQ8;
    }
    else
    {
      uint32_t hystQ8 = (g_mode == MODE_SETTLE) ? STATIC_HYST_SETTLE_Q8 : STATIC_HYST_IDLE_Q8;
      int32_t hDiff = (int32_t)g_iirRawQ8 - (int32_t)g_stableRawQ8;
      if ((uint32_t)(hDiff < 0 ? -hDiff : hDiff) >= hystQ8)
      {
        g_stableRawQ8 = g_iirRawQ8;
      }
    }
  }

  g_subLsbActive = 1U;
  g_positionRaw = (uint16_t)((g_stableRawQ8 + 128U) >> 8);
  if (g_feedbackFaultLatched && PositionRawChanged(g_positionRaw, g_feedbackFaultRaw))
  {
    g_feedbackFaultLatched = 0U;
    BeginProgressWatch(now);
  }
  RefreshPosition();
  if (g_sensorValid && g_positionUm >= 0)
  {
    if (g_velocityValid)
    {
      if (g_spikeRejectCount == 0U)
      {
        int32_t instVel = g_positionUm - g_prevPositionUm;
        if (instVel > 400) { instVel = 400; }
        else if (instVel < -400) { instVel = -400; }
        g_velocityUmPerTick = (g_velocityUmPerTick * 3 + instVel) / 4;
      }
    }
    else
    {
      g_velocityUmPerTick = 0;
      g_velocityValid = 1U;
    }
    g_prevPositionUm = g_positionUm;
  }
  else
  {
    g_velocityValid = 0U;
    g_velocityUmPerTick = 0;
  }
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
  if (g_mode != MODE_IDLE || g_fault != FAULT_NONE ||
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
  SendNumber(high); SendLineEnd();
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

static void PumpCalibrationStream(void)
{
  if (g_calListActive == 1U)
  {
    while (g_calListIndex < g_parameters.pointCount)
    {
      if (TxFreeSpace() < 20U)
      {
        return;
      }
      SendText(",");
      SendNumber(PointPosition(g_parameters.points[g_calListIndex]));
      SendText(",");
      SendNumber(PointRaw(g_parameters.points[g_calListIndex]));
      g_calListIndex++;
    }
    g_calListActive = 2U;
  }
  if (g_calListActive == 2U && TxFreeSpace() >= 18U)
  {
    SendLineEnd();
    SendOk("CAL_LIST");
    g_calListActive = 0U;
  }
}

static void SendCalibration(void)
{
  SendText("C,");
  SendNumber(g_parameters.pointCount);
  g_calListIndex = 0U;
  g_calListActive = 1U;
  PumpCalibrationStream();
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

CONTROL_NOINLINE static void ProcessCommand(char *line)
{
  char *argument;
  char *sub;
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
  if (g_mode != MODE_IDLE && (MatchPrefix(line, "SET ") != NULL || MatchPrefix(line, "CAL_") != NULL))
  {
    SendError("STOP_BEFORE_CONFIG");
    return;
  }

  if (strcmp(line, "PING") == 0 || strcmp(line, "STATUS") == 0)
  {
    SendOk("READY_3PIN_V8");
  }
  else if (strcmp(line, "VERSION") == 0)
  {
    SendOk("VERSION," FIRMWARE_VERSION ",PROTOCOL_V8,FLASH_V5");
  }
  else if (strcmp(line, "STOP") == 0)
  {
    if (g_targetUm >= 0 && !g_targetReached && (g_mode == MODE_MOVE || g_mode == MODE_SETTLE))
    {
      EmitMotionDone(HAL_GetTick(), "STOPPED");
    }
    StopDrive();
    g_measurePending = 0U;
    g_captureCount = 0U;
    /* Preserve g_targetUm if STOP is sent as part of STOP+CLEAR_FAULT while a fault is latched;
       once FAULT_NONE, an explicit STOP clears the retained target back to -1. */
    if (g_fault == FAULT_NONE)
    {
      g_targetUm = -1;
    }
    SendOk("STOPPED");
  }
  else if ((argument = MatchPrefix(line, "CAL_")) != NULL)
  {
    if (strcmp(argument, "MIN") == 0)
    {
      CommandCalibration(0, "CAL_MIN");
    }
    else if (strcmp(argument, "MAX") == 0)
    {
      CommandCalibration(g_parameters.spanUm, "CAL_MAX");
    }
    else if (strcmp(argument, "LIST") == 0)
    {
      SendCalibration();
    }
    else if (strcmp(argument, "CLEAR") == 0)
    {
      ClearCalibration();
      SendOk("CAL_CLEARED");
    }
    else if ((sub = MatchPrefix(argument, "MEASURE ")) != NULL)
    {
      if (!ParseMm(sub, &valueUm) || valueUm > g_parameters.spanUm)
      { SendError("CAL_POINT_RANGE"); }
      else { StartMeasureCalibrationPoint(valueUm); }
    }
    else if ((sub = MatchPrefix(argument, "POINT ")) != NULL ||
             (sub = MatchPrefix(argument, "DELETE ")) != NULL)
    {
      uint8_t deleting = (uint8_t)(argument[0] == 'D');
      if (!ParseMm(sub, &valueUm) || valueUm > g_parameters.spanUm)
      { SendError("CAL_POINT_RANGE"); }
      else if (deleting) { DeleteCalibration(valueUm); }
      else { CommandCalibration(valueUm, "CAL_POINT"); }
    }
    else if ((sub = MatchPrefix(argument, "SET ")) != NULL)
    {
      if (!SplitArguments(sub, tokens, 2U) ||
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
    else if ((sub = MatchPrefix(argument, "EDIT ")) != NULL)
    {
      if (!SplitArguments(sub, tokens, 3U) ||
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
    else
    {
      SendError("UNKNOWN_COMMAND");
    }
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
  else if ((sub = MatchPrefix(line, "MOVE ")) != NULL)
  {
    if (!ParseMm(sub, &valueUm) ||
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
      g_predBrakeArmed = 0U;
      g_brakeTrackActive = 0U;
      g_pulseArmed = 0U;
      g_pulseActive = 0U;
      g_pulseBreakaway = 0U;
      g_backoffActive = 0U;
      g_backoffCount = 0U;
      g_settledInTol = 0U;
      g_lastPulseMs = 0U;
      g_umPerPulseMs = 3U;
      g_pulseDutyTrim = 0;
      g_primaryMoveSign = (valueUm >= g_positionUm) ? 1 : -1;
      g_stopConfirmCount = 0U;
      g_nearLogged = 0U;
      g_settleLogged = 0U;
      g_prePulsePosUm = g_positionUm;
      g_prePulseError = valueUm - g_positionUm;
      SetPwm(0U, 0U);
      g_moveStartTick = HAL_GetTick();
      g_correctionCount = 0U;
      g_lastMoveSign = 0;
      BeginProgressWatch(g_moveStartTick);
      SendOk("MOVE_ACCEPTED");
      EmitMotion4("START", g_moveStartTick, g_positionUm, g_targetUm,
                  g_targetUm - g_positionUm, g_positionRaw);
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
  else if ((argument = MatchPrefix(line, "SET ")) != NULL)
  {
    if ((sub = MatchPrefix(argument, "SPAN ")) != NULL)
    {
      if (!ParseMm(sub, &valueUm) || valueUm < SPAN_MIN_UM || valueUm > SPAN_MAX_UM)
      {
        SendError("SPAN_RANGE_1_TO_500_MM");
      }
      else if (g_parameters.spanUm != valueUm)
      {
        g_parameters.spanUm = valueUm;
        ClearCalibration();
        SendOk("SPAN_SET_CAL_CLEARED");
      }
      else { SendOk("SPAN_SET"); }
    }
    else if ((sub = MatchPrefix(argument, "SPEED ")) != NULL)
    {
      if (!ParseUnsigned(sub, &unsignedValue) || unsignedValue < 25U || unsignedValue > 100U)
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
    else if ((sub = MatchPrefix(argument, "TOL ")) != NULL)
    {
      if (!ParseMm(sub, &valueUm) || valueUm > TOLERANCE_MAX_UM)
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
    else if ((sub = MatchPrefix(argument, "LIMIT ")) != NULL)
    {
      if (!ParseUnsigned(sub, &unsignedValue) || unsignedValue > 1200U)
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
    else if ((sub = MatchPrefix(argument, "STARTUP_DELAY ")) != NULL ||
             (sub = MatchPrefix(argument, "OVERCURRENT_CONFIRM ")) != NULL)
    {
      uint8_t isStartup = (uint8_t)(argument[0] == 'S');
      if (!ParseUnsigned(sub, &unsignedValue) || unsignedValue > 2550U ||
          (unsignedValue % 10U) != 0U)
      {
        SendError(isStartup ? "STARTUP_DELAY_RANGE_0_TO_2550_STEP_10_MS"
                            : "OVERCURRENT_CONFIRM_RANGE_0_TO_2550_STEP_10_MS");
      }
      else
      {
        uint8_t ticks10 = (uint8_t)(unsignedValue / 10U);
        if (isStartup) { g_parameters.startupProtectDelay10Ms = ticks10; }
        else { g_parameters.overCurrentConfirm10Ms = ticks10; }
        g_overcurrentCount = 0U;
        MarkConfigurationChanged();
        SendOk(isStartup ? "STARTUP_DELAY_SET" : "OVERCURRENT_CONFIRM_SET");
      }
    }
    else if ((sub = MatchPrefix(argument, "APPROACH ")) != NULL)
    {
      if (!SplitArguments(sub, tokens, 2U) ||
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
    else if ((sub = MatchPrefix(argument, "INVERT ")) != NULL)
    {
      if (!ParseUnsigned(sub, &unsignedValue) || unsignedValue > 1U)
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
    else if ((sub = MatchPrefix(argument, "TRACE ")) != NULL)
    {
      if (!ParseUnsigned(sub, &unsignedValue) || unsignedValue > 1U)
      {
        SendError("TRACE_REQUIRES_0_OR_1");
      }
      else
      {
        g_motionTraceEnabled = (uint8_t)unsignedValue;
        SendOk("TRACE_SET");
      }
    }
    else
    {
      SendError("UNKNOWN_COMMAND");
    }
  }
  else if (strcmp(line, "CLEAR_FAULT") == 0)
  {
    StopDrive();
    g_measurePending = 0U;
    g_captureCount = 0U;
    g_fault = FAULT_NONE;
    g_overcurrentCount = 0U;
    if (g_feedbackFaultLatched)
    {
      g_feedbackFaultLatched = 0U;
      RefreshPosition();
    }
    /* Keep g_targetUm intact on CLEAR_FAULT (same as normal arrival) until next MOVE/JOG/STOP. */
    SendOk("FAULT_CLEARED");
  }
  else
  {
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
    /* Only discard remainder of an already-started partial line; never swallow the next idle command (e.g. STOP). */
    g_discardRxLine = (uint8_t)(g_rxLength > 0U ? 1U : 0U);
    g_rxLength = 0U;
    g_rxLastWasCr = 0U;
    g_rxOverflowReportPending = 1U;
  }

  if (g_calListActive != 0U)
  {
    return;
  }

  if (g_rxOverflowReportPending)
  {
    g_rxOverflowReportPending = 0U;
    SendError("UART_RX_OVERFLOW");
  }

  /* Bound parser/ACK work so continuous RX cannot starve ADC and protection. */
  while (g_rxTail != g_rxHead && budget-- != 0U)
  {
    uint8_t received = g_rxBuffer[g_rxTail];
    CONTROL_BARRIER();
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
    CONTROL_BARRIER();
    g_rxHead = next;
  }
}

void Control_UartRxErrorFromIsr(void)
{
  g_rxOverflow = 1U;
}

CONTROL_NOINLINE static void SetDriveDirection(uint8_t extend, uint16_t dutyPercent, uint32_t now)
{
  uint8_t direction = (uint8_t)(extend ^ g_parameters.invertDirection);
  uint16_t compare = (uint16_t)(dutyPercent * (PWM_PERIOD_COUNTS / 100U));

  if (g_brakingActive)
  {
    SetPwm(0U, 0U);
  }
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

CONTROL_NOINLINE static void EnterSettleMode(uint32_t now, uint32_t brakeLeadUm, int32_t error)
{
  if (g_driveOutputActive)
  {
    EmitMotion4("BRAKE", now, g_correctionCount, g_positionUm, error,
                (int32_t)brakeLeadUm);
  }
  EngageShortBrake(now);
  g_mode = MODE_SETTLE;
  g_settleStartTick = now;
  g_stableStartTick = now;
  g_settleLogged = 0U;
  g_settledInTol = 0U;
  g_backoffActive = 0U;
  g_stopConfirmCount = 0U;
}

static void EmitCorrectionTrace(uint32_t now, uint8_t isPulse, uint8_t extend,
                                uint16_t duty, uint8_t pulseMs, int32_t error)
{
  if (!CanEmitMotionTrace()) { return; }
  EmitMotionPrefix("CORR", now);
  SendField(g_correctionCount);
  SendText(isPulse ? "P," : "C,");
  SendField(extend ? 1 : -1);
  SendField(duty);
  SendField(pulseMs);
  SendField(g_positionUm);
  SendNumber(error);
  SendLineEnd();
}

CONTROL_NOINLINE static void UpdateMotion(uint32_t now)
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
    if (g_targetUm >= 0 && !g_targetReached) { EmitMotionDone(now, "SENSOR_LOST"); }
    StopDrive();
    g_targetUm = -1;
    return;
  }

  /* Ignore startup inrush only after PWM actually turns on.
     Treat ADC current-sense saturation (>=4090) as overcurrent even if LIMIT exceeds the ~825 mA ADC ceiling. */
  if (g_driveOutputActive &&
      (uint32_t)(now - g_driveOutputStartTick) >=
        (uint32_t)g_parameters.startupProtectDelay10Ms * 10U)
  {
    if (g_currentEstimateMa >= g_parameters.currentLimitMa ||
        (g_parameters.currentLimitMa > 0U && g_currentRaw >= 4090U))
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
      if (g_targetUm >= 0 && !g_targetReached) { EmitMotionDone(now, "SENSOR_LOST"); }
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
      int32_t absVel = g_velocityUmPerTick < 0 ? -g_velocityUmPerTick : g_velocityUmPerTick;
      uint32_t settleElapsed = (uint32_t)(now - g_settleStartTick);
      if (!g_brakingActive)
      {
        SetPwm(0U, 0U);
      }
      /* Wait for active short-brake + mechanical inertia & filter rest before evaluating. */
      if (g_brakingActive || settleElapsed < MICRO_SETTLE_MS ||
          (absVel > 3 && settleElapsed < SETTLE_MS))
      {
        if (absoluteError > g_parameters.toleranceUm)
        {
          g_stableStartTick = now;
        }
        return;
      }
      if (!g_settleLogged)
      {
        g_settleLogged = 1U;
        /* Online per-direction brake-lead self-calibration after clean first continuous stop. */
        if (g_brakeTrackActive && g_correctionCount == 0U && g_brakeTrackVel >= 8 &&
            g_spikeRejectCount == 0U)
        {
          int32_t coast = (g_brakeTrackDir != 0U) ? (g_positionUm - g_brakeTrackPosUm)
                                                  : (g_brakeTrackPosUm - g_positionUm);
          if (coast > 5 && coast < 500)
          {
            uint32_t measQ4 = DivRoundClamp((uint32_t)coast * 16U, (uint32_t)g_brakeTrackVel, 12U, 72U);
            g_brakeLeadQ4[g_brakeTrackDir] = (uint8_t)(((uint16_t)g_brakeLeadQ4[g_brakeTrackDir] * 7U +
                                                        measQ4 + 4U) / 8U);
          }
        }
        g_brakeTrackActive = 0U;
        EmitMotion4("SETTLE", now, g_correctionCount, g_positionUm, error, g_positionRaw);
      }
      if (absoluteError <= g_parameters.toleranceUm) { g_settledInTol = 1U; }
      if (absoluteError <= (uint32_t)g_parameters.toleranceUm +
          ((g_settledInTol && g_parameters.toleranceUm >= 5U) ? 2U : 0U))
      {
        g_stopConfirmCount = 0U;
        if ((uint32_t)(now - g_stableStartTick) >= SETTLE_MS)
        {
          EmitMotionDone(now, "REACHED");
          StopDrive();
          g_targetReached = 1U;
        }
        return;
      }
      /* 3-tick out-of-tolerance confirmation filters transient wiper contact noise in SETTLE. */
      if (++g_stopConfirmCount < SETTLE_OUT_CONFIRM_TICKS)
      {
        return;
      }
      g_stableStartTick = now;
      g_stopConfirmCount = 0U;
      g_settledInTol = 0U;
      if (++g_correctionCount > MAX_CORRECTIONS)
      {
        LatchFault(FAULT_POSITION_UNSTABLE);
        return;
      }

      /* Gentle timed micro-pulse + automatic CNC back-off on confirmed reversal backlash. */
      {
        uint8_t needBreakaway = 0U;
        uint8_t isReversal = (uint8_t)(((error > 0) ? 1 : -1) != g_primaryMoveSign);
        if (g_lastPulseMs != 0U)
        {
          int32_t dirSignPrev = (g_prePulseError > 0) ? 1 : -1;
          int32_t movedDir = (g_positionUm - g_prePulsePosUm) * dirSignPrev;
          if ((g_prePulseError > 0) != (error > 0))
          {
            uint16_t doubled = (uint16_t)g_umPerPulseMs * 2U;
            g_umPerPulseMs = (uint8_t)(doubled > 96U ? 96U : doubled);
            if (g_pulseDutyTrim > -12) { g_pulseDutyTrim = (int8_t)(g_pulseDutyTrim - 4); }
          }
          else if (movedDir < MICRO_BREAKAWAY_UM)
          {
            if (isReversal && g_parameters.toleranceUm <= 50U && absoluteError <= 250U &&
                g_backoffCount < 2U)
            {
              int32_t boTarget = g_targetUm - (int32_t)g_primaryMoveSign * BACKOFF_RUNWAY_UM;
              if (boTarget >= 300 && boTarget <= g_parameters.spanUm - 300)
              {
                g_backoffActive = 1U;
                g_backoffTargetUm = boTarget;
                g_backoffCount++;
                g_pulseArmed = 0U;
                g_pulseActive = 0U;
                g_pulseBreakaway = 0U;
                g_lastPulseMs = 0U;
                g_umPerPulseMs = 3U;
                g_pulseDutyTrim = 0;
                EmitCorrectionTrace(now, 0U, (uint8_t)(g_primaryMoveSign < 0), 40U, 0U, error);
                g_mode = MODE_MOVE;
                g_lastMoveSign = 0;
                g_stopConfirmCount = 0U;
                BeginProgressWatch(now);
                return;
              }
            }
            {
              uint8_t reduced = (uint8_t)(((uint16_t)g_umPerPulseMs * 3U) / 4U);
              if (absoluteError >= 80U && (g_lastPulseMs >= 8U || g_umPerPulseMs <= 2U))
              {
                needBreakaway = 1U;
              }
              g_umPerPulseMs = reduced < 1U ? 1U : reduced;
              if (g_pulseDutyTrim < 14) { g_pulseDutyTrim = (int8_t)(g_pulseDutyTrim + 4); }
            }
          }
          else
          {
            uint32_t measured = DivRoundClamp((uint32_t)movedDir, g_lastPulseMs, 1U, 48U);
            g_umPerPulseMs = (uint8_t)(((uint32_t)g_umPerPulseMs + measured) / 2U);
          }
        }

        {
          uint32_t microZoneUm = (uint32_t)g_parameters.nearTargetUm / 2U;
          if (microZoneUm < 800U) { microZoneUm = 800U; }
          extend = (uint8_t)(error > 0);
          g_prePulsePosUm = g_positionUm;
          g_prePulseError = error;
          if (absoluteError <= microZoneUm)
          {
            int32_t baseDuty = g_parameters.nearTargetDutyPercent < g_parameters.speedPercent ?
                               g_parameters.nearTargetDutyPercent : g_parameters.speedPercent;
            uint32_t aimUm = (absoluteError * 3U + 2U) / 4U;
            uint32_t minAim = (uint32_t)g_parameters.toleranceUm / 2U + 6U;
            uint32_t minMs = absoluteError < 50U ? 5U : 4U;
            uint32_t maxMs = absoluteError < 50U ? 16U : 35U;
            uint32_t pulseMs;
            if (baseDuty > 38) { baseDuty = 38; }
            if (baseDuty < 32) { baseDuty = 32; }
            baseDuty += g_pulseDutyTrim;
            if (baseDuty < 26) { baseDuty = 26; }
            if (baseDuty > 50) { baseDuty = 50; }
            if (aimUm < minAim) { aimUm = minAim; }
            pulseMs = DivRoundClamp(aimUm, g_umPerPulseMs, minMs, maxMs);
            g_pulseArmed = 1U;
            g_pulseActive = 0U;
            g_pulseBreakaway = needBreakaway;
            g_pulseDurationMs = (uint8_t)pulseMs;
            g_lastPulseMs = (uint8_t)pulseMs;
            g_pulseDuty = (uint8_t)baseDuty;
            EmitCorrectionTrace(now, 1U, extend, g_pulseDuty, g_pulseDurationMs, error);
          }
          else
          {
            g_pulseArmed = 0U;
            g_pulseActive = 0U;
            g_pulseBreakaway = 0U;
            g_lastPulseMs = 0U;
            EmitCorrectionTrace(now, 0U, extend, g_parameters.nearTargetDutyPercent, 0U, error);
          }
        }
      }
      g_mode = MODE_MOVE;
      g_lastMoveSign = 0;
      g_stopConfirmCount = 0U;
      BeginProgressWatch(now);
    }

    /* Active MOVE: CNC back-off runway, gentle 1 ms micro-pulse, or 1 ms predictive approach. */
    if (g_backoffActive)
    {
      int32_t bRem = (g_backoffTargetUm - g_positionUm) * (-(int32_t)g_primaryMoveSign);
      if (bRem <= 80)
      {
        g_backoffActive = 0U;
        g_lastMoveSign = 0;
        g_stopConfirmCount = 0U;
        g_predBrakeArmed = 0U;
        g_brakeTrackActive = 0U;
        SetPwm(0U, 0U);
        return;
      }
      extend = (uint8_t)(g_primaryMoveSign < 0);
      duty = g_parameters.nearTargetDutyPercent < 45U ? g_parameters.nearTargetDutyPercent : 45U;
      if (duty < 36U) { duty = 36U; }
      if (duty > g_parameters.speedPercent) { duty = g_parameters.speedPercent; }
    }
    else if (g_pulseArmed || g_pulseActive)
    {
      int32_t dirSign = (g_prePulseError > 0) ? 1 : -1;
      int32_t rem = (g_targetUm - g_positionUm) * dirSign;
      if (absoluteError <= g_parameters.toleranceUm || rem <= 0 ||
          (g_pulseActive && (int32_t)(now - g_pulseEndTick) >= 0))
      {
        EnterSettleMode(now, 0U, error);
        return;
      }
      extend = (uint8_t)(dirSign > 0);
      duty = g_pulseDuty;
      if (g_pulseActive && g_pulseBreakaway && g_spikeRejectCount == 0U)
      {
        uint8_t dirIdx = (uint8_t)(dirSign > 0 ? 1U : 0U);
        int32_t approachVel = g_velocityUmPerTick * dirSign;
        uint32_t coastVel = (uint32_t)(approachVel > 10 ? approachVel : 10);
        uint32_t microCoastUm = (coastVel * g_brakeLeadQ4[dirIdx] + 8U) >> 4;
        uint32_t waitMs = (uint32_t)(now - g_pulseStartTick);
        uint16_t ramped = (uint16_t)(30U + ((waitMs >> 6) * 4U));
        int32_t moved = (g_positionUm - g_prePulsePosUm) * dirSign;
        uint8_t asc = (uint8_t)(PointRaw(g_parameters.points[0]) <
                                PointRaw(g_parameters.points[g_parameters.pointCount - 1U]));
        int32_t rawDeltaQ8 = asc ? ((int32_t)g_lastBurstQ8 - (int32_t)g_preBreakawayBurstQ8)
                                 : ((int32_t)g_preBreakawayBurstQ8 - (int32_t)g_lastBurstQ8);
        int32_t dirRawQ8 = rawDeltaQ8 * dirSign;
        if (ramped > 44U) { ramped = 44U; }
        duty = ramped;
        if (moved < 0)
        {
          /* Track mechanical relaxation backwards so real gear engagement triggers immediately. */
          g_prePulsePosUm = g_positionUm;
        }
        if (moved >= MICRO_BREAKAWAY_UM || (dirRawQ8 >= 128 && dirRawQ8 < 2048))
        {
          /* Preserve ramped duty through the remaining follow-through ms and avoid biasing timed-pulse gain. */
          g_pulseBreakaway = 0U;
          g_pulseDuty = (uint8_t)ramped;
          g_lastPulseMs = 0U;
          if (rem <= (int32_t)microCoastUm)
          {
            EnterSettleMode(now, microCoastUm, error);
            return;
          }
          {
            uint32_t extraUm = (uint32_t)(rem - (int32_t)microCoastUm);
            uint32_t stepVel = (uint32_t)(approachVel > 15 ? approachVel : 15);
            g_pulseEndTick = now + DivRoundClamp(extraUm * CONTROL_TICK_MS, stepVel, 2U, 45U);
          }
        }
      }
    }
    else
    {
      int32_t approachVel = (error > 0) ? g_velocityUmPerTick : -g_velocityUmPerTick;
      uint8_t dirIdx = (uint8_t)(error > 0 ? 1U : 0U);
      uint32_t brakeLeadUm;
      uint32_t aimBiasUm;
      uint8_t inTolerance, inBrakeLead, crossedTarget;

      if (approachVel < 0) { approachVel = 0; }
      brakeLeadUm = ((uint32_t)approachVel * g_brakeLeadQ4[dirIdx] + 8U) >> 4;
      if (brakeLeadUm > (uint32_t)g_parameters.nearTargetUm / 2U)
      {
        brakeLeadUm = (uint32_t)g_parameters.nearTargetUm / 2U;
      }
      aimBiasUm = (uint32_t)g_parameters.toleranceUm >> 2;
      if (aimBiasUm > 4U) { aimBiasUm = 4U; }

      inTolerance = (uint8_t)(absoluteError <= g_parameters.toleranceUm);
      inBrakeLead = (uint8_t)(g_driveOutputActive && g_spikeRejectCount == 0U &&
                              approachVel >= 6 &&
                              absoluteError <= brakeLeadUm + aimBiasUm);
      crossedTarget = (uint8_t)(g_lastMoveSign != 0 && ((g_lastMoveSign > 0) != (error > 0)));

      if (inBrakeLead || (inTolerance && (!g_driveOutputActive || (approachVel < 6 && g_spikeRejectCount == 0U))))
      {
        g_predBrakeArmed = 0U;
        g_brakeTrackActive = 0U;
        if (g_driveOutputActive && g_correctionCount == 0U && approachVel >= 8)
        {
          g_brakeTrackActive = 1U;
          g_brakeTrackDir = dirIdx;
          g_brakeTrackPosUm = g_positionUm;
          g_brakeTrackVel = approachVel;
        }
        EnterSettleMode(now, brakeLeadUm, error);
        return;
      }
      if (crossedTarget)
      {
        uint8_t confirmNeeded = (uint8_t)((g_spikeRejectCount == 0U &&
                                           absoluteError <= (uint32_t)approachVel * 3U + 150U) ? 1U : 2U);
        if (++g_stopConfirmCount >= confirmNeeded)
        {
          g_predBrakeArmed = 0U;
          g_brakeTrackActive = 0U;
          EnterSettleMode(now, brakeLeadUm, error);
          return;
        }
      }
      else
      {
        g_stopConfirmCount = 0U;
        g_lastMoveSign = error > 0 ? 1 : -1;
        /* Sub-tick 1 ms predictive brake arming eliminates 10 ms tick phase quantization jitter. */
        if (g_driveOutputActive && g_spikeRejectCount == 0U && approachVel >= 6 &&
            absoluteError > brakeLeadUm + aimBiasUm &&
            absoluteError < brakeLeadUm + aimBiasUm + (uint32_t)approachVel)
        {
          uint32_t remToBrake = absoluteError - (brakeLeadUm + aimBiasUm);
          uint32_t delayMs = DivRoundClamp(remToBrake * CONTROL_TICK_MS, (uint32_t)approachVel,
                                           1U, CONTROL_TICK_MS - 1U);
          g_predBrakeArmed = 1U;
          g_predBrakeTick = now + delayMs;
          g_predBrakeLeadUm = (uint16_t)(brakeLeadUm > 65535U ? 65535U : brakeLeadUm);
          g_brakeTrackActive = 0U;
          if (g_correctionCount == 0U && approachVel >= 8)
          {
            g_brakeTrackActive = 1U;
            g_brakeTrackDir = dirIdx;
            g_brakeTrackPosUm = g_positionUm + ((error > 0 ? 1 : -1) * (int32_t)remToBrake);
            g_brakeTrackVel = approachVel;
          }
        }
        else
        {
          g_predBrakeArmed = 0U;
          g_brakeTrackActive = 0U;
        }
      }

      extend = (uint8_t)(error > 0);
      if (absoluteError <= g_parameters.nearTargetUm)
      {
        uint16_t entryDuty = g_parameters.nearTargetDutyPercent;
        uint16_t floorDuty = (g_driveOutputActive && approachVel >= 10) ? MIN_CREEP_DUTY : MIN_LAUNCH_DUTY;
        uint16_t minCreep;
        if (entryDuty > g_parameters.speedPercent) { entryDuty = g_parameters.speedPercent; }
        minCreep = entryDuty < floorDuty ? entryDuty : floorDuty;
        if (g_driveOutputActive && (uint32_t)(now - g_lastProgressTick) >= 250U && minCreep < entryDuty)
        {
          minCreep = (uint16_t)(minCreep + 10U);
          if (minCreep > entryDuty) { minCreep = entryDuty; }
        }
        duty = (uint16_t)(minCreep + ((uint32_t)(entryDuty - minCreep) * absoluteError) /
                          g_parameters.nearTargetUm);
        if (!g_nearLogged)
        {
          g_nearLogged = 1U;
          EmitMotion4("NEAR", now, g_positionUm, error, duty, approachVel * 100);
        }
      }
    }
  }

  SetDriveDirection(extend, duty, now);
  if (g_pulseArmed && !g_directionPending && g_driveOutputActive)
  {
    g_pulseArmed = 0U;
    g_pulseActive = 1U;
    g_pulseStartTick = now;
    g_pulseEndTick = now + (g_pulseBreakaway ? MAX_BREAKAWAY_MS : (uint32_t)g_pulseDurationMs);
    g_preBreakawayBurstQ8 = g_lastBurstQ8;
  }
  if (g_sensorValid)
  {
    uint16_t stallCurrentMa = (uint16_t)((g_parameters.currentLimitMa * 3U) / 4U);
    if (stallCurrentMa < 60U) { stallCurrentMa = 60U; }
    if (stallCurrentMa > 400U) { stallCurrentMa = 400U; }
    if (PositionRawChanged(g_positionRaw, g_lastProgressRaw))
    {
      g_lastProgressRaw = g_positionRaw;
      g_lastProgressTick = now;
    }
    else if (g_currentEstimateMa >= stallCurrentMa && (uint32_t)(now - g_lastProgressTick) >= 600U)
    {
      LatchFault(FAULT_STALL);
    }
    else if (g_mode == MODE_MOVE &&
             (uint32_t)(now - g_lastProgressTick) >= POSITION_NO_PROGRESS_MS)
    {
      if (g_targetUm >= 0 && !g_targetReached) { EmitMotionDone(now, "SENSOR_LOST"); }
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

static const char *FaultCodeName(MotionFault fault)
{
  if (fault == FAULT_OVERCURRENT) { return "OVERCURRENT"; }
  if (fault == FAULT_STALL) { return "STALL"; }
  if (fault == FAULT_MOVE_TIMEOUT) { return "MOVE_TIMEOUT"; }
  if (fault == FAULT_POSITION_UNSTABLE) { return "POSITION_UNSTABLE"; }
  return "NONE";
}

static const char *FaultName(void)
{
  return FaultCodeName(g_fault);
}

CONTROL_NOINLINE static void UpdateTelemetry(uint32_t now)
{
  if (g_calListActive != 0U || (int32_t)(now - g_nextTelemetryTick) < 0 || TxFreeSpace() < 140U)
  {
    return;
  }
  g_nextTelemetryTick = now + TELEMETRY_PERIOD_MS;

  SendText("T,");
  SendField(g_adcValid ? g_positionRaw : -1);
  SendField(g_positionUm);
  SendField(g_targetUm);
  SendTextField(StateName()); SendTextField(StatusName()); SendTextField(FaultName());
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
  SendNumber((uint16_t)g_parameters.overCurrentConfirm10Ms * 10U); SendLineEnd();
}

void Control_Init(void)
{
  uint8_t watchdogReset = (uint8_t)((RCC->CSR & RCC_CSR_IWDGRSTF) != 0U);
  SET_PWM_CH1(0U);
  SET_PWM_CH2(0U);
#ifdef TEST_STM32F0XX_HAL_H
  if (HAL_ADCEx_Calibration_Start(&hadc) != HAL_OK) { Error_Handler(); }
#else
  {
    uint32_t calSpin = 48000U;
    if ((ADC1->CR & ADC_CR_ADEN) != 0U)
    {
      ADC1->CR |= ADC_CR_ADDIS;
      while ((ADC1->CR & ADC_CR_ADEN) != 0U && --calSpin != 0U) {}
    }
    ADC1->CFGR1 &= ~ADC_CFGR1_DMAEN;
    ADC1->CR |= ADC_CR_ADCAL;
    calSpin = 48000U;
    while ((ADC1->CR & ADC_CR_ADCAL) != 0U && --calSpin != 0U) {}
    if (calSpin == 0U) { Error_Handler(); }
  }
#endif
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
  memset(&g_flt, 0, sizeof(g_flt));
  memset(&g_sv, 0, sizeof(g_sv));
  g_brakeLeadQ4[0] = 42U;
  g_brakeLeadQ4[1] = 38U;
  g_umPerPulseMs = 3U;
  g_motionTraceEnabled = 1U;
  g_rxLength = 0U;
  g_rxHead = 0U;
  g_rxTail = 0U;
  g_rxOverflow = 0U;
  g_rxOverflowReportPending = 0U;
  g_rxLastWasCr = 0U;
  g_discardRxLine = 0U;
  g_txHead = 0U;
  g_txTail = 0U;
  g_calListActive = 0U;
  g_calListIndex = 0U;
  g_nextControlTick = HAL_GetTick();
  g_nextTelemetryTick = HAL_GetTick();
#ifdef TEST_STM32F0XX_HAL_H
  if (HAL_TIM_PWM_Start(&htim3, TIM_CHANNEL_1) != HAL_OK ||
      HAL_TIM_PWM_Start(&htim3, TIM_CHANNEL_2) != HAL_OK)
  {
    Error_Handler();
  }
#else
  TIM3->CCER |= TIM_CCER_CC1E | TIM_CCER_CC2E;
  TIM3->CR1 |= TIM_CR1_CEN;
#endif
  g_pwmStarted = 1U;
  SetPwm(0U, 0U);
  if (watchdogReset)
  {
    RCC->CSR |= RCC_CSR_RMVF;
  }
  WatchdogInit();
  USART1->CR1 |= USART_CR1_RXNEIE;
  USART1->CR3 |= USART_CR3_EIE;
  SendOk("BOOT");
  if (watchdogReset)
  {
    SendText("I,WATCHDOG_RESET\r\n");
  }
}

void Control_Task(void)
{
  uint32_t now;
  WatchdogRefresh();
  PumpCalibrationStream();
  ProcessUart();
  now = HAL_GetTick();

  /* 1 ms high-resolution active short-brake, predictive brake & micro-step cutoff */
  if (g_brakingActive && (int32_t)(now - g_brakeUntilTick) >= 0)
  {
    g_brakingActive = 0U;
    SetPwm(0U, 0U);
  }
  if (g_predBrakeArmed && g_mode == MODE_MOVE && (int32_t)(now - g_predBrakeTick) >= 0)
  {
    g_predBrakeArmed = 0U;
    EnterSettleMode(now, g_predBrakeLeadUm, g_targetUm - g_positionUm);
  }
  if (g_pulseActive && g_mode == MODE_MOVE && (int32_t)(now - g_pulseEndTick) >= 0)
  {
    EnterSettleMode(now, 0U, g_targetUm - g_positionUm);
  }

  if ((int32_t)(now - g_nextControlTick) >= 0)
  {
    uint32_t burstQ8 = 0U;
    uint16_t burstRaw = 0U;
    uint8_t burstPlausible = 0U;
    uint8_t burstChatter = 0U;
    uint8_t adcOk;

    g_nextControlTick = now + CONTROL_TICK_MS;
    adcOk = ReadAdcBurst(&burstQ8, &burstRaw, &g_currentRaw, &burstPlausible, &burstChatter);
    now = HAL_GetTick();
    g_lastSampleTick = now;
    if (adcOk)
    {
      g_adcFailCount = 0U;
      g_adcValid = 1U;
      g_currentEstimateMa = (uint16_t)(((uint32_t)g_currentRaw * 3300U + 8190U) / 16380U);
      UpdateFilteredPosition(burstQ8, burstPlausible, burstChatter, now);
      if (g_mode == MODE_IDLE && burstRaw <= SENSOR_RAW_MAX)
      {
        g_captureSamples[g_captureIndex++] = burstRaw;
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
    else if (!g_adcValid || ++g_adcFailCount >= ADC_FAIL_CONFIRM_TICKS)
    {
      g_adcValid = 0U;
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

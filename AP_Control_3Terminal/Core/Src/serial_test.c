#include "main.h"
#include "adc.h"
#include "usart.h"
#include "serial_test.h"
#include <stddef.h>
#include <stdint.h>
#include <string.h>

#define TEST_LINE_CAPACITY 32U
#define TEST_STREAM_PERIOD_MS 100U
#define TEST_BOOT_PERIOD_MS 1000U
#define TEST_RAW_MIN 200U
#define TEST_RAW_MAX 3895U
#define TEST_RX_BUFFER_SIZE 64U
#define TEST_RX_BUFFER_MASK (TEST_RX_BUFFER_SIZE - 1U)

static char g_line[TEST_LINE_CAPACITY];
static uint8_t g_lineLength;
static uint8_t g_rxByte;
static uint8_t g_rxBuffer[TEST_RX_BUFFER_SIZE];
static volatile uint8_t g_rxHead;
static volatile uint8_t g_rxTail;
static volatile uint8_t g_rxOverflow;
static uint8_t g_streamEnabled;
static uint8_t g_commandSeen;
static uint8_t g_lastWasCr;
static uint32_t g_nextStreamTick;
static uint32_t g_nextBootTick;

static void SendText(const char *text)
{
  size_t length = 0U;
  while (text[length] != '\0')
  {
    length++;
  }
  if (length > 0U)
  {
    (void)HAL_UART_Transmit(&huart1, (uint8_t *)text, (uint16_t)length, 50U);
  }
}

static void SendNumber(uint32_t value)
{
  char digits[10];
  uint8_t count = 0U;
  do
  {
    digits[count++] = (char)('0' + (value % 10U));
    value /= 10U;
  } while (value > 0U && count < sizeof(digits));

  while (count > 0U)
  {
    char digit = digits[--count];
    (void)HAL_UART_Transmit(&huart1, (uint8_t *)&digit, 1U, 10U);
  }
}

static uint8_t ReadPosition(uint16_t *raw)
{
  if (HAL_ADC_Start(&hadc) != HAL_OK)
  {
    return 0U;
  }
  if (HAL_ADC_PollForConversion(&hadc, 10U) != HAL_OK)
  {
    (void)HAL_ADC_Stop(&hadc);
    return 0U;
  }
  *raw = (uint16_t)HAL_ADC_GetValue(&hadc);
  if (HAL_ADC_Stop(&hadc) != HAL_OK)
  {
    return 0U;
  }
  return 1U;
}

static void SendPosition(void)
{
  uint16_t raw = 0U;
  uint32_t millivolts;

  SendText("P,");
  if (!ReadPosition(&raw))
  {
    SendText("-1,-1,ADC_ERROR\r\n");
    return;
  }

  millivolts = ((uint32_t)raw * 3300U + 2047U) / 4095U;
  SendNumber(raw);
  SendText(",");
  SendNumber(millivolts);
  SendText(",");
  SendText((raw >= TEST_RAW_MIN && raw <= TEST_RAW_MAX) ? "VALID\r\n" : "SENSOR_INVALID\r\n");
}

static void ProcessLine(const char *line)
{
  if (line[0] != '\0')
  {
    g_commandSeen = 1U;
  }

  if (strcmp(line, "PING") == 0)
  {
    SendText("A,OK,PONG\r\n");
  }
  else if (strcmp(line, "STATUS") == 0)
  {
    SendText("A,OK,UART_RX_OK\r\n");
    SendPosition();
  }
  else if (strcmp(line, "POS") == 0)
  {
    SendPosition();
  }
  else if (strcmp(line, "STREAM ON") == 0)
  {
    g_streamEnabled = 1U;
    g_nextStreamTick = HAL_GetTick();
    SendText("A,OK,STREAM_ON\r\n");
  }
  else if (strcmp(line, "STREAM OFF") == 0)
  {
    g_streamEnabled = 0U;
    SendText("A,OK,STREAM_OFF\r\n");
  }
  else if (strcmp(line, "HELP") == 0)
  {
    SendText("A,OK,CMD=PING|STATUS|POS|STREAM ON|STREAM OFF|HELP\r\n");
  }
  else if (strncmp(line, "MOVE", 4U) == 0 || strncmp(line, "JOG", 3U) == 0 ||
           strncmp(line, "CAL_", 4U) == 0)
  {
    SendText("A,ERR,DIAGNOSTIC_ONLY_MOTOR_DISABLED\r\n");
  }
  else if (line[0] != '\0')
  {
    SendText("A,ERR,UNKNOWN_COMMAND_SEND_HELP\r\n");
  }
}

static void ProcessReceivedByte(uint8_t received)
{
  char value = (char)received;

  if (value == '\r')
  {
    g_line[g_lineLength] = '\0';
    ProcessLine(g_line);
    g_lineLength = 0U;
    g_lastWasCr = 1U;
    return;
  }
  if (value == '\n')
  {
    if (g_lastWasCr)
    {
      g_lastWasCr = 0U;
      return;
    }
    g_line[g_lineLength] = '\0';
    ProcessLine(g_line);
    g_lineLength = 0U;
    return;
  }
  g_lastWasCr = 0U;
  if (g_lineLength < sizeof(g_line) - 1U)
  {
    g_line[g_lineLength++] = value;
  }
  else
  {
    g_lineLength = 0U;
    SendText("A,ERR,LINE_TOO_LONG\r\n");
  }
}

static void ReceiveCommands(void)
{
  uint8_t overflow;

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
    g_lineLength = 0U;
    g_lastWasCr = 0U;
    SendText("A,ERR,RX_BUFFER_OVERFLOW\r\n");
  }

  while (g_rxTail != g_rxHead)
  {
    uint8_t received = g_rxBuffer[g_rxTail];
    g_rxTail = (uint8_t)((g_rxTail + 1U) & TEST_RX_BUFFER_MASK);
    ProcessReceivedByte(received);
  }
}

#ifdef SERIAL_DIAGNOSTIC
void HAL_UART_RxCpltCallback(UART_HandleTypeDef *huart)
{
  if (huart->Instance == USART1)
  {
    uint8_t next = (uint8_t)((g_rxHead + 1U) & TEST_RX_BUFFER_MASK);
    if (next == g_rxTail)
    {
      g_rxOverflow = 1U;
    }
    else
    {
      g_rxBuffer[g_rxHead] = g_rxByte;
      g_rxHead = next;
    }

    if (HAL_UART_Receive_IT(&huart1, &g_rxByte, 1U) != HAL_OK)
    {
      g_rxOverflow = 1U;
    }
  }
}

void HAL_UART_ErrorCallback(UART_HandleTypeDef *huart)
{
  if (huart->Instance == USART1)
  {
    g_rxOverflow = 1U;
    if (HAL_UART_Receive_IT(&huart1, &g_rxByte, 1U) != HAL_OK)
    {
      g_rxOverflow = 1U;
    }
  }
}
#endif

void SerialTest_Init(void)
{
  if (HAL_ADCEx_Calibration_Start(&hadc) != HAL_OK)
  {
    Error_Handler();
  }
  g_lineLength = 0U;
  g_streamEnabled = 0U;
  g_commandSeen = 0U;
  g_lastWasCr = 0U;
  g_rxHead = 0U;
  g_rxTail = 0U;
  g_rxOverflow = 0U;
  g_nextStreamTick = HAL_GetTick();
  g_nextBootTick = HAL_GetTick() + TEST_BOOT_PERIOD_MS;
  if (HAL_UART_Receive_IT(&huart1, &g_rxByte, 1U) != HAL_OK)
  {
    Error_Handler();
  }
  SendText("BOOT,SERIAL_TEST,3PIN_V4,MOTOR_DISABLED\r\n");
}

void SerialTest_Task(void)
{
  uint32_t now;
  ReceiveCommands();
  now = HAL_GetTick();
  if (!g_commandSeen && (int32_t)(now - g_nextBootTick) >= 0)
  {
    g_nextBootTick = now + TEST_BOOT_PERIOD_MS;
    SendText("BOOT,SERIAL_TEST,3PIN_V4,MOTOR_DISABLED\r\n");
  }
  if (g_streamEnabled && (int32_t)(now - g_nextStreamTick) >= 0)
  {
    g_nextStreamTick = now + TEST_STREAM_PERIOD_MS;
    SendPosition();
  }
}

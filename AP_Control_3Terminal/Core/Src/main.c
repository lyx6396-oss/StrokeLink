/* USER CODE BEGIN Header */
/**
  ******************************************************************************
  * @file           : main.c
  * @brief          : Main program body
  ******************************************************************************
  * @attention
  *
  * Copyright (c) 2026 STMicroelectronics.
  * All rights reserved.
  *
  * This software is licensed under terms that can be found in the LICENSE file
  * in the root directory of this software component.
  * If no LICENSE file comes with this software, it is provided AS-IS.
  *
  ******************************************************************************
  */
/* USER CODE END Header */
/* Includes ------------------------------------------------------------------*/
#include "main.h"
#include "adc.h"
#include "tim.h"
#include "usart.h"
#include "gpio.h"
#ifdef SERIAL_DIAGNOSTIC
#include "serial_test.h"
#else
#include "control.h"
#endif

/* Private includes ----------------------------------------------------------*/
/* USER CODE BEGIN Includes */

/* USER CODE END Includes */

/* Private typedef -----------------------------------------------------------*/
/* USER CODE BEGIN PTD */

/* USER CODE END PTD */

/* Private define ------------------------------------------------------------*/
/* USER CODE BEGIN PD */

/* USER CODE END PD */

/* Private macro -------------------------------------------------------------*/
/* USER CODE BEGIN PM */

/* USER CODE END PM */

/* Private variables ---------------------------------------------------------*/

/* USER CODE BEGIN PV */

/* USER CODE END PV */

/* Private function prototypes -----------------------------------------------*/
void SystemClock_Config(void);
/* USER CODE BEGIN PFP */
/* USER CODE END PFP */

/* Private user code ---------------------------------------------------------*/
/* USER CODE BEGIN 0 */

/* USER CODE END 0 */

/**
  * @brief  The application entry point.
  * @retval int
  */
int main(void)
{

  /* USER CODE BEGIN 1 */

  /* USER CODE END 1 */

  /* MCU Configuration--------------------------------------------------------*/

  /* Reset of all peripherals, Initializes the Flash interface and the Systick. */
#ifdef SERIAL_DIAGNOSTIC
  HAL_Init();
#else
  FLASH->ACR |= FLASH_ACR_PRFTBE;
  __HAL_RCC_SYSCFG_CLK_ENABLE();
  __HAL_RCC_PWR_CLK_ENABLE();
#endif

  /* USER CODE BEGIN Init */

  /* USER CODE END Init */

  /* Configure the system clock */
  SystemClock_Config();

  /* USER CODE BEGIN SysInit */

  /* USER CODE END SysInit */

  /* Initialize all configured peripherals */
  MX_GPIO_Init();
  MX_ADC_Init();
  MX_USART1_UART_Init();
#ifndef SERIAL_DIAGNOSTIC
  MX_TIM3_Init();
#endif
  /* USER CODE BEGIN 2 */
#ifdef SERIAL_DIAGNOSTIC
  SerialTest_Init();
#else
  Control_Init();
#endif
  /* USER CODE END 2 */

  /* Infinite loop */
  /* USER CODE BEGIN WHILE */
  while (1)
  {
    /* USER CODE END WHILE */

    /* USER CODE BEGIN 3 */
#ifdef SERIAL_DIAGNOSTIC
    SerialTest_Task();
    HAL_Delay(1U);
#else
    Control_Task();
#endif
  }
  /* USER CODE END 3 */
}

/**
  * @brief System Clock Configuration
  * @retval None
  */
#ifndef SERIAL_DIAGNOSTIC
#ifdef __GNUC__
__attribute__((noinline))
#endif
static void WaitRegFlag(volatile uint32_t *reg, uint32_t mask, uint32_t expected)
{
  uint32_t timeout = 200000U;
  while ((*reg & mask) != expected)
  {
    if (--timeout == 0U) { Error_Handler(); }
  }
}
#endif

void SystemClock_Config(void)
{
#ifndef SERIAL_DIAGNOSTIC
  RCC->CR |= RCC_CR_HSION;
  WaitRegFlag(&RCC->CR, RCC_CR_HSIRDY, RCC_CR_HSIRDY);
  __HAL_RCC_HSI_CALIBRATIONVALUE_ADJUST(RCC_HSICALIBRATION_DEFAULT);
  RCC->CR2 &= ~RCC_CR2_HSI14DIS;
  __HAL_RCC_HSI14_CALIBRATIONVALUE_ADJUST(16U);
  RCC->CR2 |= RCC_CR2_HSI14ON;
  WaitRegFlag(&RCC->CR2, RCC_CR2_HSI14RDY, RCC_CR2_HSI14RDY);
  if ((RCC->CFGR & RCC_CFGR_SWS) == RCC_CFGR_SWS_PLL)
  {
    RCC->CFGR &= ~RCC_CFGR_SW;
    WaitRegFlag(&RCC->CFGR, RCC_CFGR_SWS, RCC_CFGR_SWS_HSI);
  }
  RCC->CR &= ~RCC_CR_PLLON;
  WaitRegFlag(&RCC->CR, RCC_CR_PLLRDY, 0U);
  __HAL_FLASH_SET_LATENCY(FLASH_LATENCY_1);
  RCC->CFGR = RCC_CFGR_PLLSRC_HSI_DIV2 | RCC_CFGR_PLLMUL12;
  RCC->CFGR3 &= ~RCC_CFGR3_USART1SW;
  RCC->CR |= RCC_CR_PLLON;
  WaitRegFlag(&RCC->CR, RCC_CR_PLLRDY, RCC_CR_PLLRDY);
  RCC->CFGR = (RCC->CFGR & ~RCC_CFGR_SW) | RCC_CFGR_SW_PLL;
  WaitRegFlag(&RCC->CFGR, RCC_CFGR_SWS, RCC_CFGR_SWS_PLL);
  (void)SysTick_Config(48000U);
  return;
#else
  RCC_OscInitTypeDef RCC_OscInitStruct = {0};
  RCC_ClkInitTypeDef RCC_ClkInitStruct = {0};
  RCC_PeriphCLKInitTypeDef PeriphClkInit = {0};

  /** Initializes the RCC Oscillators according to the specified parameters
  * in the RCC_OscInitTypeDef structure.
  */
  RCC_OscInitStruct.OscillatorType = RCC_OSCILLATORTYPE_HSI|RCC_OSCILLATORTYPE_HSI14;
  RCC_OscInitStruct.HSIState = RCC_HSI_ON;
  RCC_OscInitStruct.HSI14State = RCC_HSI14_ON;
  RCC_OscInitStruct.HSICalibrationValue = RCC_HSICALIBRATION_DEFAULT;
  RCC_OscInitStruct.HSI14CalibrationValue = 16;
  RCC_OscInitStruct.PLL.PLLState = RCC_PLL_ON;
  RCC_OscInitStruct.PLL.PLLSource = RCC_PLLSOURCE_HSI;
  RCC_OscInitStruct.PLL.PLLMUL = RCC_PLL_MUL12;
  RCC_OscInitStruct.PLL.PREDIV = RCC_PREDIV_DIV1;
  if (HAL_RCC_OscConfig(&RCC_OscInitStruct) != HAL_OK)
  {
    Error_Handler();
  }

   /** Initializes the CPU, AHB and APB buses clocks
  */
  RCC_ClkInitStruct.ClockType = RCC_CLOCKTYPE_HCLK|RCC_CLOCKTYPE_SYSCLK
                              |RCC_CLOCKTYPE_PCLK1;
  RCC_ClkInitStruct.SYSCLKSource = RCC_SYSCLKSOURCE_PLLCLK;
  RCC_ClkInitStruct.AHBCLKDivider = RCC_SYSCLK_DIV1;
  RCC_ClkInitStruct.APB1CLKDivider = RCC_HCLK_DIV1;

  if (HAL_RCC_ClockConfig(&RCC_ClkInitStruct, FLASH_LATENCY_1) != HAL_OK)
  {
    Error_Handler();
  }
  PeriphClkInit.PeriphClockSelection = RCC_PERIPHCLK_USART1;
  PeriphClkInit.Usart1ClockSelection = RCC_USART1CLKSOURCE_PCLK1;
  if (HAL_RCCEx_PeriphCLKConfig(&PeriphClkInit) != HAL_OK)
  {
    Error_Handler();
  }
#endif
}

/* USER CODE BEGIN 4 */
/* USER CODE END 4 */

/**
  * @brief  This function is executed in case of error occurrence.
  * @retval None
  */
void SafeDisableMotorOutputs(void)
{
  if ((RCC->APB1ENR & RCC_APB1ENR_TIM3EN) != 0U)
  {
    TIM3->CCR1 = 0U;
    TIM3->CCR2 = 0U;
    TIM3->CCER &= ~(TIM_CCER_CC1E | TIM_CCER_CC2E);
  }
  if ((RCC->AHBENR & RCC_AHBENR_GPIOAEN) != 0U)
  {
    GPIOA->BSRR = (GPIO_PIN_6 | GPIO_PIN_7) << 16U;
    GPIOA->MODER = (GPIOA->MODER & ~0x0000F000UL) | 0x00005000UL;
  }
}

void Error_Handler(void)
{
  /* USER CODE BEGIN Error_Handler_Debug */
  /* User can add his own implementation to report the HAL error return state */
  __disable_irq();
  SafeDisableMotorOutputs();
  while (1)
  {
  }
  /* USER CODE END Error_Handler_Debug */
}
#ifdef USE_FULL_ASSERT
/**
  * @brief  Reports the name of the source file and the source line number
  *         where the assert_param error has occurred.
  * @param  file: pointer to the source file name
  * @param  line: assert_param error line source number
  * @retval None
  */
void assert_failed(uint8_t *file, uint32_t line)
{
  /* USER CODE BEGIN 6 */
  /* User can add his own implementation to report the file name and line number,
     ex: printf("Wrong parameters value: file %s on line %d\r\n", file, line) */
  /* USER CODE END 6 */
}
#endif /* USE_FULL_ASSERT */

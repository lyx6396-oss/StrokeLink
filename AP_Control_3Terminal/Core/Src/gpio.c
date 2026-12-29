/* USER CODE BEGIN Header */
/**
  ******************************************************************************
  * @file    gpio.c
  * @brief   This file provides code for the configuration
  *          of all used GPIO pins.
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
#include "gpio.h"

/* USER CODE BEGIN 0 */

/* USER CODE END 0 */

/*----------------------------------------------------------------------------*/
/* Configure GPIO                                                             */
/*----------------------------------------------------------------------------*/
/* USER CODE BEGIN 1 */

/* USER CODE END 1 */

/** Configure pins as
        * Analog
        * Input
        * Output
        * EVENT_OUT
        * EXTI
*/
void MX_GPIO_Init(void)
{

  /* GPIO Ports Clock Enable */
  __HAL_RCC_GPIOA_CLK_ENABLE();

  /* Drive H-bridge inputs PA6/PA7 LOW early so outputs never float on boot or SERIAL_DIAGNOSTIC. */
  GPIOA->BSRR = (GPIO_PIN_6 | GPIO_PIN_7) << 16U;
  GPIOA->MODER = (GPIOA->MODER & ~0x0000F000UL) | 0x00005000UL;
  GPIOA->OTYPER &= ~0x000000C0UL;
  GPIOA->PUPDR &= ~0x0000F000UL;

}

/* USER CODE BEGIN 2 */

/* USER CODE END 2 */

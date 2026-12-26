/* Host-only HAL subset. Use the production Core/Inc headers, never the MCU drivers. */
#ifndef TEST_STM32F0XX_HAL_H
#define TEST_STM32F0XX_HAL_H
#include <stdint.h>

typedef enum { HAL_OK, HAL_ERROR } HAL_StatusTypeDef;
typedef struct { uintptr_t PageAddress; uint32_t NbPages, TypeErase; } FLASH_EraseInitTypeDef;
typedef struct { uint16_t position, current; unsigned channel; } ADC_HandleTypeDef;
typedef struct { uint16_t pwm[2]; } TIM_HandleTypeDef;
typedef struct { uint32_t CR1, CR3; } UART_HandleTypeDef;

#define USART1 (&huart1)
#define USART_CR1_RXNEIE 1
#define USART_CR3_EIE 1
#define TIM_CHANNEL_1 0
#define TIM_CHANNEL_2 1
#define FLASH_TYPEERASE_PAGES 1
#define FLASH_TYPEPROGRAM_HALFWORD 2
#define __disable_irq() ((void)0)
#define __enable_irq() ((void)0)
#define __HAL_TIM_SET_COMPARE(timer, channel, value) ((timer)->pwm[channel] = (value))
#define HAL_TIM_PWM_Start(timer, channel) HAL_OK
#define HAL_ADCEx_Calibration_Start(adc) HAL_OK
#define HAL_ADC_Start(adc) ((adc)->channel = 0, HAL_OK)
#define HAL_ADC_PollForConversion(adc, timeout) HAL_OK
#define HAL_ADC_Stop(adc) HAL_OK

static inline uint32_t HAL_ADC_GetValue(ADC_HandleTypeDef *adc)
{
    return adc->channel++ == 0 ? adc->position : adc->current;
}

uint32_t HAL_GetTick(void);
HAL_StatusTypeDef HAL_UART_Transmit(UART_HandleTypeDef *, uint8_t *, uint16_t, uint32_t);
HAL_StatusTypeDef HAL_FLASH_Unlock(void);
HAL_StatusTypeDef HAL_FLASH_Lock(void);
HAL_StatusTypeDef HAL_FLASHEx_Erase(FLASH_EraseInitTypeDef *, uint32_t *);
HAL_StatusTypeDef HAL_FLASH_Program(uint32_t, uintptr_t, uint64_t);
#endif

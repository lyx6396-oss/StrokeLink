/* Host-only HAL subset. Use the production Core/Inc headers, never the MCU drivers. */
#ifndef TEST_STM32F0XX_HAL_H
#define TEST_STM32F0XX_HAL_H
#include <stdint.h>

typedef enum { HAL_OK, HAL_ERROR } HAL_StatusTypeDef;
typedef struct { uintptr_t PageAddress; uint32_t NbPages, TypeErase; } FLASH_EraseInitTypeDef;
typedef struct ADC_HandleTypeDef {
    uint16_t position, current;
    uint8_t fail;
    uint8_t (*read_pair)(struct ADC_HandleTypeDef *adc, uint16_t *pos, uint16_t *cur);
} ADC_HandleTypeDef;
typedef struct { uint16_t pwm[2]; } TIM_HandleTypeDef;
typedef struct { uint32_t CR1, CR3, ISR, TDR, RDR, ICR; } UART_HandleTypeDef;
typedef struct { uint32_t KR, PR, RLR, SR, WINR; } IWDG_TypeDef;
typedef struct { uint32_t CSR, APB2ENR; } RCC_TypeDef;
typedef struct { uint32_t IDCODE, CR, APB1FZ, APB2FZ; } DBGMCU_TypeDef;

extern IWDG_TypeDef mock_iwdg;
extern RCC_TypeDef mock_rcc;
extern DBGMCU_TypeDef mock_dbgmcu;

#define USART1 (&huart1)
#define IWDG (&mock_iwdg)
#define RCC (&mock_rcc)
#define DBGMCU (&mock_dbgmcu)

#define USART_CR1_RXNEIE 1U
#define USART_CR1_TXEIE  2U
#define USART_CR3_EIE    1U
#define USART_ISR_TXE    1U

#define RCC_CSR_RMVF                 0x01000000UL
#define RCC_CSR_IWDGRSTF             0x20000000UL
#define RCC_APB2ENR_DBGMCUEN         0x00400000UL
#define DBGMCU_APB1_FZ_DBG_IWDG_STOP 0x00001000UL

#define TIM_CHANNEL_1 0
#define TIM_CHANNEL_2 1
#define FLASH_TYPEERASE_PAGES 1
#define FLASH_TYPEPROGRAM_HALFWORD 2
#define __disable_irq() ((void)0)
#define __enable_irq() ((void)0)
#define __HAL_TIM_SET_COMPARE(timer, channel, value) ((timer)->pwm[channel] = (value))
#define HAL_TIM_PWM_Start(timer, channel) HAL_OK
#define HAL_ADCEx_Calibration_Start(adc) HAL_OK

static inline uint8_t MockReadAdcPair(ADC_HandleTypeDef *adc, uint16_t *pos, uint16_t *cur)
{
    if (adc->read_pair != 0) {
        return adc->read_pair(adc, pos, cur);
    }
    if (adc->fail) {
        return 0U;
    }
    *pos = adc->position;
    *cur = adc->current;
    return 1U;
}

uint32_t HAL_GetTick(void);
HAL_StatusTypeDef HAL_FLASH_Unlock(void);
HAL_StatusTypeDef HAL_FLASH_Lock(void);
HAL_StatusTypeDef HAL_FLASHEx_Erase(FLASH_EraseInitTypeDef *, uint32_t *);
HAL_StatusTypeDef HAL_FLASH_Program(uint32_t, uintptr_t, uint64_t);
#endif

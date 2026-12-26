#ifndef CONTROL_H
#define CONTROL_H

#include <stdint.h>

void Control_Init(void);
void Control_Task(void);
void Control_UartRxByteFromIsr(uint8_t received);
void Control_UartRxErrorFromIsr(void);

#endif

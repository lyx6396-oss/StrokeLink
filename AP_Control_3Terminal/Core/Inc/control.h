#ifndef CONTROL_H
#define CONTROL_H

#include <stdint.h>

#define FIRMWARE_VERSION      "1.0.7"
#define PROTOCOL_REVISION     8U
#define PARAM_LAYOUT_REVISION 5U

void Control_Init(void);
void Control_Task(void);
void Control_UartRxByteFromIsr(uint8_t received);
void Control_UartRxErrorFromIsr(void);
void Control_UartTxFromIsr(void);

#endif

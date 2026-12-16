#pragma once

#include <tusb.h>

namespace AndroidMouse {
void begin();
bool send(const hid_mouse_report_t &report);
bool sendHover(uint16_t x, uint16_t y, bool visible, bool barrel);
bool supportsStylus();
bool sendStylus(uint16_t x, uint16_t y, bool visible, bool barrel, bool tip);
bool ready();
}

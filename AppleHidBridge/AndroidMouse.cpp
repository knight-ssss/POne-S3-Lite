#include "AndroidMouse.h"
#include "HidDescriptor.h"
#include <device/usbd_pvt.h>
#include <esp32-hal-tinyusb.h>
#include <atomic>
#include <cstring>

namespace {
constexpr uint8_t mouseId = 1, tabletId = 2;
constexpr auto mouseDescriptor = maskHidDescriptor<0xC241F073u>({
    TUD_HID_REPORT_DESC_MOUSE(HID_REPORT_ID(mouseId)),
    // 在鼠标旁公开绝对坐标绘图板，使其独立于多点触控 HID。
    0x05,0x0D,0x09,0x01,0xA1,0x01,0x85,tabletId,0x09,0x20,0xA1,0x00,
    0x09,0x42,0x09,0x32,0x09,0x44,0x15,0x00,0x25,0x01,0x75,0x01,0x95,0x03,0x81,0x02,
    0x75,0x05,0x95,0x01,0x81,0x03,
    0x05,0x01,0x09,0x30,0x09,0x31,0x15,0x00,0x26,0xFF,0x7F,0x75,0x10,0x95,0x02,0x81,0x02,
    0x05,0x0D,0x09,0x30,0x15,0x00,0x26,0xFF,0x03,0x75,0x10,0x95,0x01,0x81,0x02,
    0x05,0x01,0x09,0x32,0x15,0x00,0x25,0x64,0x75,0x08,0x95,0x01,0x81,0x02,
    0xC0,0xC0
});
constexpr uint8_t bootReportLength = 3;
std::atomic<uint8_t> endpoint{0}, rootPort{0}, protocol{HID_PROTOCOL_REPORT}, buttons{0};
uint8_t idleRate = 0;
const uint8_t *hidDescriptor = nullptr;
constexpr size_t tabletReportLength = 9;
// USB 控制器使用 DMA 时，TinyUSB 会预留整条缓存行。
static TUD_EPBUF_DEF(transfer, tabletReportLength);
alignas(4) uint8_t controlData[tabletReportLength]{};
alignas(4) uint8_t mouseReportDescriptor[mouseDescriptor.size()];

uint16_t loadDescriptor(uint8_t *out, uint8_t *interfaceNumber) {
  const uint8_t in = tinyusb_get_free_in_endpoint();
  if (!in) return 0;
  const uint8_t stringIndex = tinyusb_add_string_descriptor("POne USB Mouse");
  const uint8_t descriptor[] = {TUD_HID_DESCRIPTOR(*interfaceNumber, stringIndex, HID_ITF_PROTOCOL_MOUSE,
      mouseDescriptor.size(), static_cast<uint8_t>(0x80 | in), 16, 1)};
  ++*interfaceNumber;
  std::memcpy(out, descriptor, sizeof(descriptor));
  return sizeof(descriptor);
}

void reset(uint8_t) {
  endpoint.store(0, std::memory_order_release);
  protocol.store(HID_PROTOCOL_REPORT, std::memory_order_relaxed);
  buttons.store(0, std::memory_order_relaxed);
  idleRate = 0;
  hidDescriptor = nullptr;
}

void initialize() { reset(0); }

uint16_t open(uint8_t port, const tusb_desc_interface_t *interface, uint16_t remaining) {
  if (remaining < TUD_HID_DESC_LEN || interface->bInterfaceClass != TUSB_CLASS_HID ||
      interface->bInterfaceSubClass != HID_SUBCLASS_BOOT || interface->bInterfaceProtocol != HID_ITF_PROTOCOL_MOUSE)
    return 0;
  const auto *hid = reinterpret_cast<const uint8_t *>(interface) + interface->bLength;
  const auto *in = reinterpret_cast<const tusb_desc_endpoint_t *>(hid + hid[0]);
  if (!usbd_edpt_open(port, in)) return 0;
  hidDescriptor = hid;
  rootPort.store(port, std::memory_order_relaxed);
  endpoint.store(in->bEndpointAddress, std::memory_order_release);
  return TUD_HID_DESC_LEN;
}

bool control(uint8_t port, uint8_t stage, const tusb_control_request_t *request) {
  if (stage != CONTROL_STAGE_SETUP) return true;
  if (request->bmRequestType_bit.type == TUSB_REQ_TYPE_STANDARD && request->bRequest == TUSB_REQ_GET_DESCRIPTOR) {
    const uint8_t type = request->wValue >> 8;
    if (type == HID_DESC_TYPE_REPORT)
      return tud_control_xfer(port, request, mouseReportDescriptor, mouseDescriptor.size());
    if (type == HID_DESC_TYPE_HID && hidDescriptor)
      return tud_control_xfer(port, request, const_cast<uint8_t *>(hidDescriptor), hidDescriptor[0]);
    return false;
  }
  if (request->bmRequestType_bit.type != TUSB_REQ_TYPE_CLASS) return false;
  const uint8_t currentProtocol = protocol.load(std::memory_order_relaxed);
  switch (request->bRequest) {
    case HID_REQ_CONTROL_GET_PROTOCOL:
      controlData[0] = currentProtocol;
      return tud_control_xfer(port, request, controlData, 1);
    case HID_REQ_CONTROL_SET_PROTOCOL:
      if (request->wValue > HID_PROTOCOL_REPORT) return false;
      protocol.store(static_cast<uint8_t>(request->wValue), std::memory_order_relaxed);
      return tud_control_status(port, request);
    case HID_REQ_CONTROL_GET_IDLE:
      controlData[0] = idleRate;
      return tud_control_xfer(port, request, controlData, 1);
    case HID_REQ_CONTROL_SET_IDLE:
      idleRate = request->wValue >> 8;
      return tud_control_status(port, request);
    case HID_REQ_CONTROL_GET_REPORT: {
      if (request->wValue >> 8 != HID_REPORT_TYPE_INPUT) return false;
      const uint8_t id = request->wValue & 255;
      const bool boot = currentProtocol == HID_PROTOCOL_BOOT;
      std::memset(controlData, 0, sizeof(controlData));
      if (boot) {
        controlData[0] = buttons.load(std::memory_order_relaxed) & 7;
        return tud_control_xfer(port, request, controlData, bootReportLength);
      }
      if (id != 0 && id != mouseId && id != tabletId) return false;
      controlData[0] = id == tabletId ? tabletId : mouseId;
      if (id != tabletId) controlData[1] = buttons.load(std::memory_order_relaxed);
      return tud_control_xfer(port, request, controlData, id == tabletId ? tabletReportLength : 1 + sizeof(hid_mouse_report_t));
    }
    default:
      return false;
  }
}

bool transferred(uint8_t, uint8_t, xfer_result_t, uint32_t) { return true; }

const usbd_class_driver_t driver = {"POne USB Mouse", initialize, nullptr, reset, open,
    control, transferred, nullptr, nullptr};
}

extern "C" const usbd_class_driver_t *usbd_app_driver_get_cb(uint8_t *count) {
  *count = 1;
  return &driver;
}

void AndroidMouse::begin() {
  mouseDescriptor.copyTo(mouseReportDescriptor);
  ESP_ERROR_CHECK(tinyusb_enable_interface(USB_INTERFACE_CUSTOM, TUD_HID_DESC_LEN, loadDescriptor));
}

bool AndroidMouse::send(const hid_mouse_report_t &report) {
  const uint8_t in = endpoint.load(std::memory_order_acquire);
  const uint8_t port = rootPort.load(std::memory_order_relaxed);
  if (!in || !tud_ready() || !usbd_edpt_claim(port, in)) return false;
  const bool boot = protocol.load(std::memory_order_relaxed) == HID_PROTOCOL_BOOT;
  if (boot) {
    std::memcpy(transfer, &report, bootReportLength);
    transfer[0] &= 7;
  } else {
    transfer[0] = mouseId;
    std::memcpy(transfer + 1, &report, sizeof(report));
  }
  if (!usbd_edpt_xfer(port, in, transfer, boot ? bootReportLength : 1 + sizeof(report), false)) return false;
  buttons.store(report.buttons, std::memory_order_relaxed);
  return true;
}

bool AndroidMouse::supportsStylus() {
  return endpoint.load(std::memory_order_acquire) && tud_ready() &&
         protocol.load(std::memory_order_relaxed) == HID_PROTOCOL_REPORT;
}

bool AndroidMouse::sendHover(uint16_t x, uint16_t y, bool visible, bool barrel) {
  return sendStylus(x, y, visible, barrel, false);
}

bool AndroidMouse::sendStylus(uint16_t x, uint16_t y, bool visible, bool barrel, bool tip) {
  const uint8_t in = endpoint.load(std::memory_order_acquire);
  const uint8_t port = rootPort.load(std::memory_order_relaxed);
  if (!in || !tud_ready() || protocol.load(std::memory_order_relaxed) == HID_PROTOCOL_BOOT ||
      !usbd_edpt_claim(port, in)) return false;
  // 绘图板报告的低三位分别为笔尖、进入感应范围和侧键。落笔时压力非零、离面距离为零。
  const uint8_t flags = visible ? static_cast<uint8_t>(2 | (barrel ? 4 : 0) | (tip ? 1 : 0)) : 0;
  const uint16_t pressure = visible && tip ? 512 : 0;
  const uint8_t report[] = {tabletId, flags, static_cast<uint8_t>(x), static_cast<uint8_t>(x >> 8),
    static_cast<uint8_t>(y), static_cast<uint8_t>(y >> 8), static_cast<uint8_t>(pressure),
    static_cast<uint8_t>(pressure >> 8), static_cast<uint8_t>(visible && !tip ? 20 : 0)};
  std::memcpy(transfer, report, sizeof(report));
  return usbd_edpt_xfer(port, in, transfer, sizeof(report), false);
}

bool AndroidMouse::ready() {
  const uint8_t in = endpoint.load(std::memory_order_acquire);
  return in && tud_ready() && !usbd_edpt_busy(rootPort.load(std::memory_order_relaxed), in);
}

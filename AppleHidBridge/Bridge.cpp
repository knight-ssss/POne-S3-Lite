#include <Arduino.h>
#if !CONFIG_IDF_TARGET_ESP32S3 || ARDUINO_USB_MODE || ARDUINO_USB_CDC_ON_BOOT
#error "Use ESP32-S3 with USB-OTG (TinyUSB) and CDC on boot disabled."
#endif
#include <USB.h>
#include <USBHID.h>
#include <tusb.h>
#include "AndroidMouse.h"
#include "HidDescriptor.h"
#include <esp_timer.h>
#include <esp_mac.h>
#include <esp32-hal-rgb-led.h>
#include <soc/usb_dwc_struct.h>
#include "S3UsbRecovery.h"
#include <algorithm>
#include <atomic>
#include <cmath>
#include <stdio.h>
#include <string.h>

constexpr size_t slots = 10;
constexpr size_t scanTimeOffset = slots * 5, contactCountOffset = scanTimeOffset + 2;
constexpr size_t reportBytes = contactCountOffset + 1;
constexpr uint8_t touchReport = 2, pointerReport = 3;
constexpr uint8_t paddingId = 15;
constexpr uint16_t viewChannel = 0, joystickChannel = 1, scrollUpChannel = 328, scrollDownChannel = 329;
constexpr uint16_t androidPointerTapChannel = 257;
constexpr uint16_t channelCount = scrollDownChannel + 1, noChannel = UINT16_MAX;
constexpr uint16_t auxiliaryChannel = channelCount;
constexpr uint16_t directionChannels[] = {'A' + 2, 'D' + 2, 'S' + 2, 'W' + 2};

// 固定数量的并行触点。每个触点含按压状态、范围状态、ID、X 和 Y。
#define FINGER \
  0x05,0x0D,0x09,0x22,0xA1,0x02, \
  0x09,0x42,0x15,0x00,0x25,0x01,0x75,0x01,0x95,0x01,0x81,0x02, \
  0x09,0x32,0x81,0x02,0x75,0x02,0x81,0x03, \
  0x75,0x04,0x25,0x0F,0x09,0x51,0x81,0x02, \
  0x05,0x01,0x26,0xFF,0x7F,0x75,0x10,0x55,0x00,0x65,0x00, \
  0x09,0x30,0x35,0x00,0x46,0x00,0x00,0x81,0x02, \
  0x26,0xFF,0x7F,0x09,0x31,0x81,0x02,0xC0

constexpr auto descriptor = maskHidDescriptor<0x3508AE49u>({
  0x05,0x0D,0x09,0x04,0xA1,0x01,0x85,touchReport,
  FINGER,FINGER,FINGER,FINGER,FINGER,FINGER,FINGER,FINGER,FINGER,FINGER,
  0x05,0x0D,0xA4,0x55,0x0C,0x66,0x01,0x10,
  0x47,0xFF,0xFF,0x00,0x00,0x27,0xFF,0xFF,0x00,0x00,
  0x75,0x10,0x95,0x01,0x09,0x56,0x81,0x02,0xB4,
  0x15,0x00,0x25,slots,0x75,0x08,0x95,0x01,0x09,0x54,0x81,0x02,
  0x09,0x55,0xB1,0x02,0xC0,
  TUD_HID_REPORT_DESC_MOUSE(HID_REPORT_ID(pointerReport)),
  // 只声明标准键盘，不转发实体键。映射按键仅产生触屏报告。
  TUD_HID_REPORT_DESC_KEYBOARD(HID_REPORT_ID(4))
});
#undef FINGER

class TouchDevice : public USBHIDDevice {
  USBHID hid;
public:
  TouchDevice() { USBHID::addDevice(this, descriptor.size()); }
  uint16_t _onGetDescriptor(uint8_t *out) override {
    descriptor.copyTo(out);
    return descriptor.size();
  }
  uint16_t _onGetFeature(uint8_t id, uint8_t *out, uint16_t len) override {
    if (id != touchReport || !len) return 0;
    out[0] = slots;
    return 1;
  }
  void begin() { hid.begin(); }
  bool ready() { return hid.ready(); }
  bool submit(const uint8_t *frame) { return tud_hid_report(touchReport, frame, reportBytes); }
  bool finish(const uint8_t *frame) { return hid.SendReport(touchReport, frame, reportBytes, 24); }
};

TouchDevice touch;
constexpr uint8_t protocolVersion = 74;
constexpr uint8_t stylusCommand = 0x19;
constexpr uint8_t frameSync = 0xA5, frameTag = 0x5A;
constexpr uint8_t silentBit = 0x80, responseType = 0x40;
constexpr uint8_t contactCommand = 0x0E, viewCommand = 0x0F, pointerCommand = 0x14, pointerStatusCommand = 0x15;
constexpr uint8_t deviceStatusCommand = 0x16;
constexpr uint8_t penCommand = 0x17, deviceCodeCommand = 0x18;
constexpr uint8_t pointerStop = 0, pointerStart = 1, pointerInput = 2;
constexpr uint8_t directTouchViewFlag = 0x40;
constexpr size_t contactPayload = 14, viewPayload = 23, bodyMax = viewPayload + 2;
constexpr uint32_t periodUs = 1000, channelTimeoutMs = 250, viewIdleMs = 200;
constexpr uint32_t pcLinkTimeoutMs = 650;
constexpr int32_t reportClockToleranceUs = 150;
constexpr uint32_t usbServiceIntervalUs = 250;
constexpr uint16_t concurrentTapFloorMs = 17;
constexpr uint32_t maxViewStartWaitMs = 24;
constexpr int32_t viewUnit = 256, maxViewTravel = 4096 * viewUnit * 2;
constexpr uint16_t reportAxisMax = 32767;

struct Requested {
  uint16_t channel;
  uint16_t generation, x, y, lease, startX, startY;
  bool active, direction, finish;
  uint32_t receivedAt;
  bool precise = false;
};

struct Contact {
  uint16_t generation, x, y;
  uint32_t expires;
  bool active;
  uint8_t hidId;
  uint16_t channel = noChannel;
  bool timedTap = false;
  uint16_t reportX = 0, reportY = 0;
  bool precise = false;
};

struct ViewInput {
  uint16_t session, left, top, right, bottom;
  uint32_t totalX, totalY, receivedAt;
  bool enabled, separateTap, fourthPoint;
  uint16_t auxiliaryX, auxiliaryY;
  bool auxiliaryRelative, startRegionOnly, adaptiveMotion, directTouch;
};

// 第一帧发送上次余量和本次的一半，奇数多出的一单位随第一帧发出。
// 剩下的一半留在 pending 中，下一帧即使停手也能发完。
struct ViewFilter {
  uint8_t remaining;
};

struct ViewMotion {
  uint16_t session;
  uint32_t seenX, seenY, movedAt, deferredAt;
  int32_t x, y, pendingX, pendingY, landingX, landingY;
  int32_t leftLimit, rightLimit, topLimit, bottomLimit;
  bool atEdge, startDeferred;
  ViewFilter filter;
};

struct PenInput {
  uint16_t x, y;
  uint32_t updatedAt;
  bool visible, barrel;
  bool tip = false;
};

struct InputState {
  Requested contacts[channelCount];
  ViewInput view;
  PenInput pen;
  uint32_t lastRx, clearSerial, linkSerial;
  bool enabled;
};

struct InputSnapshot {
  Requested contacts[slots * 2];
  ViewInput view;
  PenInput pen;
  uint32_t lastRx, clearSerial, linkSerial;
  bool enabled;
  uint8_t count;
};

struct UsbStatus {
  bool attached, mounted;
  uint16_t active, failures, stalls, stoppedDesired, stoppedReported, stops, tripleReports, tripleMoves;
  uint16_t viewRecenters, viewMoves;
  uint16_t tapDowns, tapUps, concurrentTaps, maxTapStartMs;
  uint16_t orderedViewStarts, tripleViewStarts, maxViewStartWait;
  uint16_t compatibilityLifts;
  uint16_t auxiliaryDowns, auxiliaryUps, fourPointFrames, threePointFrames;
  uint16_t viewGaps[4];
  uint8_t stopCause, lastFault, stoppedMounted;
  uint32_t reports;
  uint32_t pointerReports;
};

portMUX_TYPE sharedLock = portMUX_INITIALIZER_UNLOCKED;
InputState incoming = {};
UsbStatus readback = {}, stats = {};
uint16_t crcErrors = 0;

Contact reported[slots] = {};
PenInput reportedPen{};
bool penExitPending = false;
uint16_t completedGesture[channelCount] = {};
ViewMotion viewMotion = {};
bool attached = false, mounting = false, forceNeutral = false, usbStalled = false;
S3UsbRecovery usbRecovery;
std::atomic<uint32_t> mountCount{0};
uint32_t mountBaseline = 0, reportedMount = 0, mountAt = 0, nextReport = 0, waitingAt = 0;
uint32_t lastViewMoveUs = 0;
TaskHandle_t serialTask = nullptr;
uint32_t clearSerial = 0, linkSerial = 0;
uint8_t nextHidId = 0;
uint8_t wire[bodyMax + 5] = {};
size_t wireUsed = 0;
uint32_t lastByte = 0;

struct PointerBuffer {
  static constexpr uint8_t capacity = 64;
  hid_mouse_report_t frames[capacity];
  uint32_t lastRx, epoch;
  uint8_t head, count, buttons;
  bool enabled;

  void reset(bool enable) {
    enabled = enable;
    head = count = buttons = 0;
    ++epoch;
  }

  bool add(hid_mouse_report_t report) {
    if (count == capacity) return false;
    frames[(head + count) % capacity] = report;
    ++count;
    buttons = report.buttons;
    return true;
  }

  void pop() {
    head = (head + 1) % capacity;
    --count;
  }

  bool update(const uint8_t *data, uint32_t now) {
    switch (data[0]) {
      case pointerStop:
      case pointerStart:
        reset(data[0] == pointerStart);
        add({0, static_cast<int8_t>(enabled ? 1 : 0), 0, 0, 0});
        break;
      case pointerInput: {
        if (!enabled) return false;
        const hid_mouse_report_t frame = {data[1], static_cast<int8_t>(data[2]),
          static_cast<int8_t>(data[3]), static_cast<int8_t>(data[4]), 0};
        if ((frame.buttons != buttons || frame.x || frame.y || frame.wheel) && !add(frame)) return false;
        break;
      }
      default: return false;
    }
    lastRx = now;
    return true;
  }
};

PointerBuffer pointer = {};
std::atomic<bool> pointerWork{false};
uint8_t pointerReportedButtons = 0;
bool pointerUsesAndroidMouse = false;

bool submitPointer(bool android, const hid_mouse_report_t &frame) {
  return android ? AndroidMouse::send(frame) : touch.ready() && tud_hid_report(pointerReport, &frame, sizeof(frame));
}

bool sendPen(PenInput state, bool visible) {
  if (!AndroidMouse::sendHover(state.x, state.y, visible, state.barrel)) return false;
  reportedPen = state;
  reportedPen.visible = visible;
  reportedPen.tip = false;
  penExitPending = !visible;
  return true;
}

template<class T> uint16_t mask(const T *state);

#include "HarmonyStylus.h"

void servicePen(const InputSnapshot &input) {
  if (!attached || mounting || !tud_mounted()) return;
  if (!input.enabled || input.linkSerial != linkSerial || millis() - input.lastRx >= pcLinkTimeoutMs) return;
  if (serviceStylus(input)) return;
  const auto &state = input.pen;
  const bool visible = input.view.directTouch && state.visible && millis() - state.updatedAt < 400 &&
                       !input.count && !input.view.enabled && !mask(reported);
  if (reportedPen.visible == visible && (!visible ||
      (reportedPen.x == state.x && reportedPen.y == state.y && reportedPen.barrel == state.barrel))) return;
  sendPen(visible ? state : reportedPen, visible);
}

void servicePointer(bool android) {
  if (!attached || mounting) return;
  if (android != pointerUsesAndroidMouse) {
    if (pointerReportedButtons && !submitPointer(pointerUsesAndroidMouse, {})) return;
    pointerReportedButtons = 0;
    pointerUsesAndroidMouse = android;
  }
  if (!pointerWork.load(std::memory_order_acquire)) return;
  const uint32_t now = millis();
  hid_mouse_report_t frame{};
  uint32_t epoch;
  portENTER_CRITICAL(&sharedLock);
  if (pointer.enabled && now - pointer.lastRx >= 300 && (pointer.count || pointerReportedButtons)) {
    pointer.reset(true);
    pointer.add({});
    pointer.lastRx = now;
  }
  const bool pending = pointer.count != 0;
  epoch = pointer.epoch;
  if (pending) frame = pointer.frames[pointer.head];
  else if (!pointerReportedButtons) pointerWork.store(false, std::memory_order_release);
  portEXIT_CRITICAL(&sharedLock);
  if (!pending || !submitPointer(pointerUsesAndroidMouse, frame)) return;
  pointerReportedButtons = frame.buttons;
  ++stats.pointerReports;
  portENTER_CRITICAL(&sharedLock);
  if (epoch == pointer.epoch && pointer.count) pointer.pop();
  portEXIT_CRITICAL(&sharedLock);
}

void usbEvent(void *, esp_event_base_t, int32_t id, void *) {
  if (id == ARDUINO_USB_STARTED_EVENT) mountCount.fetch_add(1, std::memory_order_relaxed);
}

uint16_t word(const uint8_t *p) { return p[0] | (static_cast<uint16_t>(p[1]) << 8); }

uint32_t dword(const uint8_t *p) { return word(p) | (static_cast<uint32_t>(word(p + 2)) << 16); }

void wordOut(uint8_t *p, uint16_t value) {
  p[0] = value & 255;
  p[1] = value >> 8;
}

uint16_t crc(const uint8_t *p, size_t count) {
  uint16_t value = 0xFFFF;
  while (count--) {
    value ^= static_cast<uint16_t>(*p++) << 8;
    for (uint8_t bit = 0; bit < 8; ++bit)
      value = static_cast<uint16_t>((value << 1) ^ ((value & 0x8000) ? 0x1021 : 0));
  }
  return value;
}

void reply(uint8_t seq, uint8_t status, const uint8_t *extra = nullptr, uint8_t count = 0) {
  uint8_t packet[24] = {frameSync, frameTag, static_cast<uint8_t>(count + 3), seq, responseType, status};
  if (count) memcpy(packet + 6, extra, count);
  wordOut(packet + 6 + count, crc(packet + 2, 4 + count));
  Serial0.write(packet, 8 + count);
}

template<class T> uint16_t mask(const T *state) {
  uint16_t bits = 0;
  for (uint8_t i = 0; i < slots; ++i) if (state[i].active) bits |= 1U << i;
  return bits;
}

uint8_t takeId(uint16_t &used, uint8_t &cursor) {
  while (used & (1U << cursor)) cursor = (cursor + 1) % paddingId;
  const uint8_t id = cursor;
  used |= 1U << id;
  cursor = (cursor + 1) % paddingId;
  return id;
}

uint16_t reportAxis(uint32_t axis, uint32_t scale = 4096) {
  return static_cast<uint16_t>((static_cast<uint64_t>(axis) * reportAxisMax + scale / 2) / scale);
}

void encode(const Contact *previous, Contact *next, uint8_t &cursor,
            uint8_t *packet, uint16_t scanTime) {
  // 旧 ID 保留到报告相应的抬起事件为止。
  uint16_t used = 0;
  for (uint8_t i = 0; i < slots; ++i)
    if (previous[i].active) used |= 1U << previous[i].hidId;
  for (uint8_t i = 0; i < slots; ++i) {
    if (next[i].active)
      next[i].hidId = previous[i].active ? previous[i].hidId : takeId(used, cursor);
  }

  const uint16_t before = mask(previous), after = mask(next);
  bool handoff = false;
  if (__builtin_popcount(before) >= 4 && __builtin_popcount(after) >= 4) {
    for (uint8_t i = 0; i < slots; ++i) {
      if (previous[i].active != next[i].active &&
          (previous[i].active ? previous[i].channel : next[i].channel) == auxiliaryChannel) handoff = true;
    }
  }
  // 替换辅助触点时，先报告继续按下的触点，再报告新落点与抬起事件。
  const uint16_t first = handoff ? before & after : before | after;
  const uint16_t newTips = after & ~first;
  const uint16_t lifts = before & ~after & ~first;
  uint8_t count = 0;
  for (const uint16_t records : {first, newTips, lifts}) {
    for (uint8_t i = 0; i < slots; ++i) {
      if (!(records & (1U << i))) continue;
      uint8_t *record = packet + count++ * 5;
      const auto &contact = next[i].active ? next[i] : previous[i];
      record[0] = (contact.hidId << 4) | (next[i].active ? 3 : 0);
      wordOut(record + 1, contact.precise ? contact.reportX : reportAxis(contact.x));
      wordOut(record + 3, contact.precise ? contact.reportY : reportAxis(contact.y));
    }
  }
  for (uint8_t i = count; i < slots; ++i) {
    uint8_t *record = packet + i * 5;
    record[0] = paddingId << 4;
    memset(record + 1, 0, 4);
  }
  wordOut(packet + scanTimeOffset, scanTime);
  packet[contactCountOffset] = count;
}

uint16_t scanStamp() { return static_cast<uint16_t>(esp_timer_get_time() / 100); }

int findChannel(const InputSnapshot &state, uint16_t channel) {
  for (uint8_t i = 0; i < state.count; ++i)
    if (state.contacts[i].channel == channel) return i;
  return -1;
}

bool fresh(const Requested &request, uint32_t now) {
  return request.active && static_cast<int32_t>(now - request.receivedAt) < static_cast<int32_t>(channelTimeoutMs);
}

bool isDirection(uint16_t channel) {
  return std::find(std::begin(directionChannels), std::end(directionChannels), channel) != std::end(directionChannels);
}

bool reportable(const Requested &request, uint32_t now, bool joystickActive) {
  return fresh(request, now) && !request.direction && (request.channel != joystickChannel || joystickActive);
}

bool decodeContact(Requested &request, const uint8_t *data, size_t size, uint32_t now) {
  if (size != contactPayload) return false;
  const uint16_t channel = word(data), flags = word(data + 8);
  if (channel == viewChannel || channel >= channelCount) return false;
  request = {channel, word(data + 2), word(data + 4), word(data + 6),
             static_cast<uint16_t>(flags & 0x0FFF), word(data + 10), word(data + 12),
             (flags & 0x8000) != 0, (flags & 0x4000) != 0, (flags & 0x2000) != 0, now, (flags & 0x1000) != 0};
  if (request.finish && (!request.active || request.direction || request.lease)) return false;
  if (request.precise && (!request.active || request.direction ||
      (request.lease && channel != androidPointerTapChannel))) return false;
  if (request.direction) return isDirection(channel) && request.generation && !request.lease;
  const uint16_t limit = request.precise ? reportAxisMax : 4096;
  return !request.active || (request.generation && request.x <= limit && request.y <= limit &&
                            request.startX <= limit && request.startY <= limit && request.lease <= 1000);
}

void updateContact(Requested &existing, const Requested &request) {
  if (existing.active && existing.lease && request.lease && existing.generation == request.generation) return;
  if (request.active || (existing.generation == request.generation && !existing.lease)) existing = request;
}

bool updateViewInput(ViewInput *state, const uint8_t *data, size_t size, uint32_t now) {
  if (size != viewPayload || (data[2] & 0x80) || (data[2] & 6) == 6 ||
      ((data[2] & directTouchViewFlag) && (data[2] & 6)) ||
      ((data[2] & 8) && !(data[2] & 4))) return false;
  const ViewInput input{word(data), word(data + 11), word(data + 13), word(data + 15), word(data + 17),
                        dword(data + 3), dword(data + 7), now, (data[2] & 1) != 0, (data[2] & 2) != 0,
                        (data[2] & 4) != 0, word(data + 19), word(data + 21), (data[2] & 8) != 0,
                        (data[2] & 16) != 0, (data[2] & 32) != 0, (data[2] & directTouchViewFlag) != 0};
  if (input.enabled && (!input.session || input.left >= input.right || input.top >= input.bottom ||
                        input.right > 4096 || input.bottom > 4096)) return false;
  if (input.fourthPoint && (input.auxiliaryX > 4096 || input.auxiliaryY > 4096)) return false;
  if (input.auxiliaryRelative &&
      (input.auxiliaryX + input.auxiliaryY == 0 || input.auxiliaryX + input.auxiliaryY > 8)) return false;
  if (state) *state = input;
  return true;
}

void centerView(ViewMotion &motion, const ViewInput &view) {
  motion.x = (view.left + view.right) * viewUnit / 2;
  motion.y = (view.top + view.bottom) * viewUnit / 2;
}

// 起点靠近屏幕边缘时，在可用距离的一半处续滑。
int32_t reachableInset(int32_t inset, int32_t centerDistance) {
  return centerDistance <= inset ? centerDistance / 2 : inset;
}

void chooseViewStart(ViewMotion &motion, const ViewInput &view) {
  centerView(motion, view);
  constexpr int32_t extent = 4096 * viewUnit, inset = (extent + 5) / 10;
  motion.leftLimit = reachableInset(inset, motion.x);
  motion.rightLimit = extent - reachableInset(inset, extent - motion.x);
  motion.topLimit = reachableInset(inset, motion.y);
  motion.bottomLimit = extent - reachableInset(inset, extent - motion.y);
}

int32_t addTravel(int32_t pending, uint32_t total, uint32_t seen) {
  const int64_t travel = static_cast<int64_t>(pending) + static_cast<int32_t>(total - seen);
  return std::clamp<int64_t>(travel, -maxViewTravel, maxViewTravel);
}

double insideFraction(int32_t current, int32_t travel, int32_t low, int32_t high) {
  const int32_t target = current + travel;
  if (target < low) return static_cast<double>(low - current) / travel;
  if (target > high) return static_cast<double>(high - current) / travel;
  return 1.0;
}

Contact viewAt(const Contact &old, const ViewMotion &motion, bool precise) {
  return {motion.session, static_cast<uint16_t>((motion.x + viewUnit / 2) / viewUnit),
          static_cast<uint16_t>((motion.y + viewUnit / 2) / viewUnit), 0, true, old.hidId, viewChannel,
          false, reportAxis(motion.x, 4096 * viewUnit), reportAxis(motion.y, 4096 * viewUnit), precise};
}

Contact advanceView(const Contact &old, ViewMotion &motion, const ViewInput &view,
                    uint32_t now, bool pauseForTap) {
  const bool newSession = motion.session != view.session;
  if (newSession) {
    motion = {};
    motion.session = view.session;
    centerView(motion, view);
  }
  const auto beforeX = motion.pendingX, beforeY = motion.pendingY;
  if (motion.seenX != view.totalX || motion.seenY != view.totalY) {
    motion.pendingX = addTravel(motion.pendingX, view.totalX, motion.seenX);
    motion.pendingY = addTravel(motion.pendingY, view.totalY, motion.seenY);
    motion.seenX = view.totalX;
    motion.seenY = view.totalY;
    motion.movedAt = now;
  }

  // 首次落点及换触点的帧只能落下，已到期的位移留在 pending 中接续。
  int32_t travelX = motion.pendingX, travelY = motion.pendingY;
  auto &filter = motion.filter;
  const int32_t dx = travelX - beforeX, dy = travelY - beforeY;
  if (view.adaptiveMotion && (dx || dy || filter.remaining)) {
    travelX -= dx / 2;
    travelY -= dy / 2;
    filter.remaining = (dx / 2 || dy / 2) ? 1 : 0;
  }
  Contact up = old;
  up.active = false;
  if (newSession && old.active) return up;
  if (now - motion.movedAt >= viewIdleMs) {
    motion.pendingX = motion.pendingY = 0;
    motion.filter = {};
    motion.atEdge = false;
    motion.startDeferred = false;
    centerView(motion, view);
    return up;
  }
  if (motion.atEdge) {
    if (!view.startRegionOnly) {
      motion.x = motion.landingX;
      motion.y = motion.landingY;
    }
    motion.atEdge = false;
    return up;
  }
  if (pauseForTap) return up;
  if (!old.active) {
    const int32_t movement = std::max(std::abs(motion.pendingX), std::abs(motion.pendingY));
    const int32_t threshold = view.adaptiveMotion ? viewUnit / 16 : viewUnit / 2;
    if (movement < threshold) return up;
    if (view.startRegionOnly) chooseViewStart(motion, view);
    return viewAt(old, motion, view.adaptiveMotion);
  }

  const int32_t left = view.startRegionOnly ? motion.leftLimit : view.left * viewUnit;
  const int32_t top = view.startRegionOnly ? motion.topLimit : view.top * viewUnit;
  const int32_t right = view.startRegionOnly ? motion.rightLimit : view.right * viewUnit;
  const int32_t bottom = view.startRegionOnly ? motion.bottomLimit : view.bottom * viewUnit;
  // 屏内移动精确到原始定点单位。只有触边时才需要计算交点比例。
  const auto targetX = motion.x + travelX, targetY = motion.y + travelY;
  if (left < targetX && targetX < right && top < targetY && targetY < bottom) {
    motion.x = targetX;
    motion.y = targetY;
    motion.pendingX -= travelX;
    motion.pendingY -= travelY;
    return viewAt(old, motion, view.adaptiveMotion);
  }
  const double crossX = insideFraction(motion.x, travelX, left, right);
  const double crossY = insideFraction(motion.y, travelY, top, bottom);
  double fraction = std::min(crossX, crossY);
  const int32_t usedX = std::lround(travelX * fraction);
  const int32_t usedY = std::lround(travelY * fraction);
  motion.x += usedX;
  motion.y += usedY;
  motion.pendingX -= usedX;
  motion.pendingY -= usedY;
  const bool reachedInset = view.startRegionOnly &&
      ((travelX < 0 && motion.x == left) || (travelX > 0 && motion.x == right) ||
       (travelY < 0 && motion.y == top) || (travelY > 0 && motion.y == bottom));
  if (fraction < 1.0 || reachedInset) {
    motion.atEdge = true;
    if (!view.startRegionOnly) {
      motion.landingX = crossX != fraction ? motion.x : left + (right - left) * (motion.pendingX > 0 ? 1 : 3) / 4;
      motion.landingY = crossY != fraction ? motion.y : top + (bottom - top) * (motion.pendingY > 0 ? 1 : 3) / 4;
    }
  }
  return viewAt(old, motion, view.adaptiveMotion);
}

void positionContact(Contact &contact, uint16_t x, uint16_t y, bool precise) {
  contact.precise = precise;
  contact.reportX = x;
  contact.reportY = y;
  contact.x = precise ? (static_cast<uint32_t>(x) * 4096 + reportAxisMax / 2) / reportAxisMax : x;
  contact.y = precise ? (static_cast<uint32_t>(y) * 4096 + reportAxisMax / 2) / reportAxisMax : y;
}

Contact advance(const Contact &old, const Requested &want, uint32_t now) {
  Contact next = old;
  if (!fresh(want, now) || (old.active && old.generation != want.generation)) {
    next.active = false;
  } else if (old.generation != want.generation) {
    next = {want.generation, 0, 0, 0, true, 0, want.channel, want.lease != 0};
    positionContact(next, want.startX, want.startY, want.precise);
  } else if (old.active) {
    positionContact(next, want.x, want.y, want.precise);
  } else if (!want.lease) {
    next = {want.generation, 0, 0, 0, true, 0, want.channel};
    positionContact(next, want.x, want.y, want.precise);
  }
  return next;
}

bool differs(const Contact &a, const Contact &b) {
  return a.active != b.active || (a.active && b.active &&
      (a.x != b.x || a.y != b.y || a.precise != b.precise || (a.precise && b.precise &&
      (a.reportX != b.reportX || a.reportY != b.reportY))));
}

int freeReportSlot(const Contact *previous, const Contact *next) {
  for (uint8_t i = 0; i < slots; ++i)
    if (!previous[i].active && next[i].channel == noChannel) return i;
  return -1;
}

int activeSlot(const Contact *contacts, uint16_t channel) {
  for (uint8_t i = 0; i < slots; ++i)
    if (contacts[i].active && contacts[i].channel == channel) return i;
  return -1;
}

int32_t squaredDistance(const Contact &a, const Contact &b) {
  const int32_t dx = static_cast<int32_t>(a.x) - b.x, dy = static_cast<int32_t>(a.y) - b.y;
  return dx * dx + dy * dy;
}

int findAuxiliaryAnchor(const Contact *previous, const Contact *next) {
  const int wheel = activeSlot(next, joystickChannel), view = activeSlot(next, viewChannel);
  if (wheel >= 0 && view >= 0) {
    for (uint8_t i = 0; i < slots; ++i) {
      if (i == wheel || i == view || !next[i].active || next[i].timedTap) continue;
      // 辅助触点在按住动作的命中区域内抬起时，应用可能会释放该动作。
      return squaredDistance(next[wheel], next[i]) >= squaredDistance(next[view], next[i]) ? wheel : view;
    }
  }
  int selected = -1, priority = -1;
  for (uint8_t i = 0; i < slots; ++i) {
    if (!next[i].active) continue;
    const int rank = (previous[i].active ? 0 : 2) + (next[i].timedTap ? 1 : 0);
    if (rank <= priority) continue;
    selected = i;
    priority = rank;
  }
  return selected;
}

uint16_t nearbyAxis(uint16_t axis, uint16_t offset) {
  return axis + offset <= 4096 ? axis + offset : axis - offset;
}

bool addFourthPoint(const Contact *previous, Contact *next,
                    uint16_t x, uint16_t y, bool relative) {
  if (__builtin_popcount(mask(next)) != 3) return false;
  int slot = -1;
  for (uint8_t i = 0; i < slots; ++i) {
    if (!previous[i].active || previous[i].channel != auxiliaryChannel) continue;
    if (next[i].active) return false;
    slot = i;
    break;
  }
  if (slot >= 0) {
    // 实际触点数量变化之前保持辅助触点静止。
    next[slot] = previous[slot];
    return true;
  }
  slot = freeReportSlot(previous, next);
  if (slot < 0) {
    // 本次扫描的所有槽位可能都被抬起记录占用。先安排一个抬起事件，
    // 使下次扫描能容纳辅助触点，避免单独报告第三个触点。
    for (uint8_t i = 0; i < slots; ++i) {
      if (previous[i].active && !next[i].active &&
          previous[i].channel != viewChannel) {
        next[i] = previous[i];
        return false;
      }
    }
    return false;
  }
  Contact auxiliary{1, x, y, 0, true, 0, auxiliaryChannel};
  if (relative) {
    const int anchor = findAuxiliaryAnchor(previous, next);
    if (anchor < 0) return false;
    auxiliary.x = nearbyAxis(next[anchor].x, x);
    auxiliary.y = nearbyAxis(next[anchor].y, y);
  }
  next[slot] = auxiliary;
  return true;
}

bool sharesTapStart(const Contact *previous, const Contact *next, int viewIndex) {
  bool tap = false;
  uint8_t included = 0;
  for (uint8_t i = 0; i < slots; ++i) {
    if (next[i].active || previous[i].active) ++included;
    if (i != viewIndex && ((previous[i].active && previous[i].timedTap) ||
                           (next[i].active && next[i].timedTap))) tap = true;
  }
  return tap && included >= 3;
}

bool pauseViewForTap(const InputSnapshot &input, const Contact *previous, bool viewEnabled) {
  if (!viewEnabled || !input.view.separateTap || findChannel(input, joystickChannel) < 0) return false;
  for (uint8_t i = 0; i < slots; ++i)
    if (previous[i].active && previous[i].timedTap) return true;
  for (uint8_t i = 0; i < input.count; ++i)
    if (input.contacts[i].lease) return true;
  return false;
}

int planContacts(const InputSnapshot &input, const Contact *previous, Contact *next,
                 ViewMotion &motion, bool viewEnabled, uint32_t now,
                 bool cancelTap, bool pauseForTap) {
  int viewIndex = -1;
  uint32_t used = 0;
  for (uint8_t i = 0; i < slots; ++i) {
    const auto &old = previous[i];
    next[i] = old;
    if (old.channel == viewChannel && viewEnabled) {
      viewIndex = i;
      continue;
    }
    const int index = old.channel == noChannel || old.channel == viewChannel
        ? -1 : findChannel(input, old.channel);
    if (old.active && old.timedTap) {
      if (index >= 0) used |= 1U << index;
      if (cancelTap || static_cast<int32_t>(now - old.expires) >= 0) {
        next[i].active = false;
        next[i].channel = noChannel;
      }
    } else if (index >= 0 && fresh(input.contacts[index], now)) {
      used |= 1U << index;
      next[i] = advance(old, input.contacts[index], now);
    } else {
      next[i].active = false;
      next[i].channel = noChannel;
    }
  }

  if (viewEnabled) {
    if (viewIndex < 0) viewIndex = freeReportSlot(previous, next);
    if (viewIndex >= 0) {
      const auto &old = previous[viewIndex];
      next[viewIndex] = advanceView(old.channel == viewChannel ? old : Contact{}, motion, input.view, now,
                                   pauseForTap);
      next[viewIndex].channel = viewChannel;
    }
  } else {
    motion = {};
  }

  for (uint8_t i = 0; i < input.count; ++i) {
    if ((used & (1U << i)) || !fresh(input.contacts[i], now)) continue;
    if (pauseForTap && viewIndex >= 0 && previous[viewIndex].active && input.contacts[i].lease) continue;
    const int freeSlot = freeReportSlot(previous, next);
    if (freeSlot < 0) break;
    next[freeSlot] = advance(Contact{}, input.contacts[i], now);
  }
  if (!input.view.directTouch && !(input.view.adaptiveMotion && input.view.fourthPoint) && viewIndex >= 0 &&
      !previous[viewIndex].active && next[viewIndex].active &&
      sharesTapStart(previous, next, viewIndex)) {
    if (!motion.startDeferred) {
      motion.startDeferred = true;
      motion.deferredAt = now;
    }
    // 保留累积位移，先让点按的抬起报告到达设备。
    if (now - motion.deferredAt < maxViewStartWaitMs) next[viewIndex].active = false;
  }
  return viewIndex;
}

void preserveViewOnKeyDown(const Contact *previous, Contact *next, int viewIndex) {
  if (viewIndex < 0 || !previous[viewIndex].active || !next[viewIndex].active ||
      !differs(previous[viewIndex], next[viewIndex])) return;
  const int wheel = activeSlot(previous, joystickChannel);
  if (wheel < 0 || !next[wheel].active || !differs(previous[wheel], next[wheel])) return;
  for (uint8_t i = 0; i < slots; ++i) {
    if (previous[i].active || !next[i].active || next[i].channel <= joystickChannel ||
        next[i].channel >= channelCount) continue;
    // 保持两个触点 ID 均为按下状态，在下一份报告中发送最新的轮盘位置。
    next[wheel].x = previous[wheel].x;
    next[wheel].y = previous[wheel].y;
    return;
  }
}

uint16_t finishedSwipes(const InputSnapshot &input, const Contact *previous, const Contact *next) {
  uint16_t finished = 0;
  for (uint8_t i = 0; i < slots; ++i) {
    if (!previous[i].active || !next[i].active || next[i].timedTap || next[i].channel == viewChannel)
      continue;
    const int index = findChannel(input, next[i].channel);
    if (index < 0) continue;
    const auto &want = input.contacts[index];
    const auto &contact = next[i];
    if (want.finish && previous[i].generation == want.generation &&
        (contact.precise ? contact.reportX : contact.x) == want.x &&
        (contact.precise ? contact.reportY : contact.y) == want.y) finished |= 1U << i;
  }
  return finished;
}

void commitGestures(const InputSnapshot &input, const Contact *previous, Contact *next,
                    uint16_t finished, uint16_t *completed, uint32_t sentAt, UsbStatus &counters) {
  const bool simultaneous = __builtin_popcount(mask(next)) > 1;
  for (uint8_t i = 0; i < slots; ++i) {
    if (finished & (1U << i)) completed[next[i].channel] = next[i].generation;
    if (previous[i].active && previous[i].timedTap && !next[i].active) ++counters.tapUps;
    if (!next[i].active || previous[i].active || !next[i].timedTap) continue;
    const int index = findChannel(input, next[i].channel);
    if (index < 0) continue;
    const auto &tap = input.contacts[index];
    const uint16_t duration = simultaneous ? std::max(tap.lease, concurrentTapFloorMs) : tap.lease;
    next[i].expires = sentAt + duration;
    completed[next[i].channel] = next[i].generation;
    ++counters.tapDowns;
    if (simultaneous) ++counters.concurrentTaps;
    counters.maxTapStartMs = std::max<uint16_t>(counters.maxTapStartMs, sentAt - tap.receivedAt);
  }
}

bool tapCanStart(const InputSnapshot &input, bool viewEnabled) {
  uint8_t occupied = 0;
  for (const auto &contact : reported)
    occupied += contact.active || (viewEnabled && contact.channel == viewChannel);
  if (occupied >= slots) return false;
  for (uint8_t i = 0; i < input.count; ++i) {
    const auto &tap = input.contacts[i];
    if (!tap.lease) continue;
    if (std::none_of(std::cbegin(reported), std::cend(reported), [&](const Contact &contact) {
          return contact.active && contact.channel == tap.channel;
        })) return true;
  }
  return false;
}

void clearState() {
  std::fill(reported, reported + slots, Contact{});
  viewMotion = {};
  forceNeutral = false;
  usbStalled = false;
  nextHidId = 0;
  nextReport = waitingAt = 0;
}

bool detach(uint8_t reason, uint16_t wanted) {
  if (attached) {
    stats.stopCause = reason;
    if (reason != 1) stats.lastFault = reason;
    stats.stoppedDesired = wanted;
    stats.stoppedReported = mask(reported);
    stats.stoppedMounted = tud_mounted();
    ++stats.stops;
    if (stats.stoppedReported && touch.ready()) {
      Contact up[slots] = {};
      uint8_t packet[reportBytes];
      encode(reported, up, nextHidId, packet, scanStamp());
      touch.finish(packet);
    }
  }
  const bool off = tud_disconnect();
  if (off) {
    usbRecovery.disconnected(millis(), reason == 5);
    attached = mounting = false;
    reportedPen = {};
    penExitPending = false;
    clearState();
    portENTER_CRITICAL(&sharedLock);
    pointer.reset(false);
    stylus.reset();
    pointerWork.store(false, std::memory_order_release);
    portEXIT_CRITICAL(&sharedLock);
    pointerReportedButtons = 0;
    pointerUsesAndroidMouse = false;
    if (reason != 5) memset(completedGesture, 0, sizeof(completedGesture));
  }
  return off;
}

void service(const InputSnapshot &input) {
  const uint32_t now = millis();
  const uint16_t wanted = (1U << std::min<size_t>(slots, input.count)) - 1;
  // 电脑侧断连时先提交离开报告，等待设备端接收。USB 已拔出时不阻塞断开。
  static uint32_t leaveStarted = 0;
  const bool disconnecting = !input.enabled || input.linkSerial != linkSerial || now - input.lastRx >= pcLinkTimeoutMs;
  if (attached && disconnecting && (reportedPen.visible || penExitPending) && AndroidMouse::supportsStylus()) {
    if (!leaveStarted) leaveStarted = now;
    if (now - leaveStarted < 8) {
      if (reportedPen.visible) { sendPen(reportedPen, false); return; }
      if (!AndroidMouse::ready()) return;
    }
  }
  leaveStarted = 0;
  if (input.linkSerial != linkSerial) {
    if (attached) detach(1, wanted);
    else memset(completedGesture, 0, sizeof(completedGesture));
  }
  linkSerial = input.linkSerial;
  if (!input.enabled || now - input.lastRx >= pcLinkTimeoutMs) {
    if (attached) detach(input.enabled ? 2 : 1, wanted);
    return;
  }
  if (!attached) {
    if (!usbRecovery.canAttach(now)) return;
    usbRecovery.started(now, tud_mounted());
    mountBaseline = mountCount.load(std::memory_order_relaxed);
    attached = tud_connect();
    if (!attached) {
      usbRecovery.disconnected(now, true);
      return;
    }
    mounting = true;
    mountAt = now;
  }
  const uint32_t mounted = mountCount.load(std::memory_order_relaxed);
  // 主机重新配置时先等它自行恢复。正常挂起仍保留配置，不主动重连。
  const auto link = usbRecovery.sample(now, tud_mounted(), mounted != mountBaseline);
  mounting = link == S3UsbRecovery::Result::wait || link == S3UsbRecovery::Result::retry;
  if (mounting) {
    if (link == S3UsbRecovery::Result::retry) detach(5, wanted);
    return;
  }
  mountBaseline = mounted;
  const bool remounted = link == S3UsbRecovery::Result::remounted;
  if (remounted || reportedMount != mounted) {
    reportedMount = mounted;
    std::fill(reported, reported + slots, Contact{});
    reportedPen = {};
    penExitPending = false;
    viewMotion = {};
    if (input.view.enabled) {
      viewMotion.session = input.view.session;
      viewMotion.seenX = input.view.totalX;
      viewMotion.seenY = input.view.totalY;
      centerView(viewMotion, input.view);
    }
    nextReport = waitingAt = 0;
    forceNeutral = true;
  }
  const uint32_t tick = micros();
  if (!nextReport) nextReport = tick;
  const int32_t lateness = static_cast<int32_t>(tick - nextReport);
  const bool periodic = lateness >= -reportClockToleranceUs;
  const bool viewEnabled = input.view.enabled && now - input.view.receivedAt < channelTimeoutMs;
  const bool viewPending = viewEnabled && (input.view.totalX != viewMotion.seenX ||
      input.view.totalY != viewMotion.seenY || viewMotion.pendingX || viewMotion.pendingY
      || viewMotion.filter.remaining
      );
  if (!periodic && (viewPending || !tapCanStart(input, viewEnabled))) return;
  const uint32_t followingReport = periodic ? nextReport + (std::max<int32_t>(0, lateness) / periodUs + 1) * periodUs
                                           : nextReport;
  const bool clearing = clearSerial != input.clearSerial;
  Contact next[slots];
  ViewMotion nextView = viewMotion;
  const bool pauseForTap = pauseViewForTap(input, reported, viewEnabled);
  const int viewIndex = planContacts(input, reported, next, nextView,
                                     viewEnabled, now, clearing, pauseForTap);
  preserveViewOnKeyDown(reported, next, viewIndex);
  if (input.view.fourthPoint)
    addFourthPoint(reported, next, input.view.auxiliaryX, input.view.auxiliaryY, input.view.auxiliaryRelative);
  const uint16_t finished = finishedSwipes(input, reported, next);
  bool changed = forceNeutral || clearing || finished;
  for (uint8_t id = 0; id < slots; ++id) changed |= differs(reported[id], next[id]) ||
      (periodic && next[id].active && next[id].timedTap);
  if (!changed) {
    nextReport = followingReport;
    memcpy(reported, next, sizeof(reported));
    viewMotion = nextView;
    waitingAt = 0;
    usbStalled = false;
    return;
  }
  if (reportedPen.visible && mask(next)) {
    // 发送新的触屏手势前，先结束悬停。
    sendPen(reportedPen, false);
    return;
  }
  if (penExitPending) {
    if (!AndroidMouse::ready()) return;
    penExitPending = false;
  }
  if (!waitingAt) waitingAt = now;
  if (!touch.ready()) {
    if (!usbStalled && now - waitingAt >= 300) {
      usbStalled = true;
      ++stats.stalls;
    }
    return;
  }
  const bool viewWasDown = viewIndex >= 0 && reported[viewIndex].active;
  const bool viewStarted = viewIndex >= 0 && !viewWasDown && next[viewIndex].active;
  const bool viewMoved = viewWasDown && next[viewIndex].active && differs(reported[viewIndex], next[viewIndex]);
  const bool recentered = viewWasDown && viewMotion.atEdge && !nextView.atEdge && !next[viewIndex].active;
  uint8_t packet[reportBytes];
  uint8_t cursor = nextHidId;
  encode(reported, next, cursor, packet, scanStamp());
  if (!touch.submit(packet)) { ++stats.failures; return; }
  nextReport = followingReport;
  for (uint8_t i = 0; i < slots; ++i) {
    if (next[i].active && next[i].channel == auxiliaryChannel && !reported[i].active) ++stats.auxiliaryDowns;
    if (reported[i].active && reported[i].channel == auxiliaryChannel && !next[i].active) ++stats.auxiliaryUps;
  }
  const int activeCount = __builtin_popcount(mask(next));
  if (activeCount == 3) ++stats.threePointFrames;
  if (activeCount == 4) ++stats.fourPointFrames;
  if (pauseForTap && viewWasDown && !next[viewIndex].active) ++stats.compatibilityLifts;
  if (viewStarted) {
    if (sharesTapStart(reported, next, viewIndex)) ++stats.tripleViewStarts;
    if (nextView.startDeferred) {
      ++stats.orderedViewStarts;
      stats.maxViewStartWait = std::max<uint16_t>(stats.maxViewStartWait, millis() - nextView.deferredAt);
      nextView.startDeferred = false;
    }
  }
  if (viewEnabled && viewMoved) {
    ++stats.viewMoves;
    const uint32_t gap = tick - lastViewMoveUs;
    if (lastViewMoveUs && gap < 30000) {
      const uint8_t band = gap < 1500 ? 0 : gap < 2500 ? 1 : gap < 4000 ? 2 : 3;
      ++stats.viewGaps[band];
    }
    lastViewMoveUs = tick;
  } else if (!viewEnabled || viewIndex < 0 || !next[viewIndex].active) {
    lastViewMoveUs = 0;
  }
  if (recentered) ++stats.viewRecenters;
  nextHidId = cursor;
  viewMotion = nextView;
  clearSerial = input.clearSerial;
  commitGestures(input, reported, next, finished, completedGesture, millis(), stats);
  memcpy(reported, next, sizeof(reported));
  if (__builtin_popcount(mask(reported)) >= 3) {
    ++stats.tripleReports;
    if (viewMoved) ++stats.tripleMoves;
  }
  forceNeutral = false;
  waitingAt = 0;
  usbStalled = false;
  ++stats.reports;
}

bool pending(const Requested &request, uint32_t now, bool joystickActive) {
  return reportable(request, now, joystickActive) &&
         (!(request.lease || request.finish) || completedGesture[request.channel] != request.generation);
}

InputSnapshot sampleInput() {
  InputSnapshot sample{};
  portENTER_CRITICAL(&sharedLock);
  const uint32_t now = millis();
  sample.view = incoming.view;
  sample.pen = incoming.pen;
  sample.lastRx = incoming.lastRx;
  sample.clearSerial = incoming.clearSerial;
  sample.linkSerial = incoming.linkSerial;
  sample.enabled = incoming.enabled;
  if (sample.enabled) {
    bool joystickActive = false;
    for (const auto direction : directionChannels) {
      const auto &key = incoming.contacts[direction];
      joystickActive |= key.direction && fresh(key, now);
    }
    for (const auto &contact : reported) {
      if (contact.channel > viewChannel && contact.channel < channelCount &&
          pending(incoming.contacts[contact.channel], now, joystickActive))
        sample.contacts[sample.count++] = incoming.contacts[contact.channel];
    }
    const uint8_t present = sample.count;
    for (uint16_t channel = 1; channel < channelCount && sample.count < present + slots; ++channel) {
      const auto &request = incoming.contacts[channel];
      if (pending(request, now, joystickActive) && findChannel(sample, channel) < 0)
        sample.contacts[sample.count++] = request;
    }
  }
  portEXIT_CRITICAL(&sharedLock);
  return sample;
}

void usbWorker(void *) {
  for (;;) {
    ulTaskNotifyTake(pdTRUE, portMAX_DELAY);
    const InputSnapshot input = sampleInput();
    service(input);
    servicePen(input);
    const bool androidPointerDragging = input.view.directTouch &&
        std::any_of(std::cbegin(reported), std::cend(reported), [](const auto &contact) {
          return contact.active && contact.channel == androidPointerTapChannel;
        });
    if (!androidPointerDragging) servicePointer(input.view.directTouch);
    stats.attached = attached;
    stats.mounted = attached && !mounting && tud_mounted();
    stats.active = mask(reported);

    portENTER_CRITICAL(&sharedLock);
    readback = stats;
    portEXIT_CRITICAL(&sharedLock);
  }
}

void wakeUsbWorker(void *task) {
  xTaskNotifyGive(static_cast<TaskHandle_t>(task));
}

UsbStatus readStatus() {
  portENTER_CRITICAL(&sharedLock);
  const auto copy = readback;
  portEXIT_CRITICAL(&sharedLock);
  return copy;
}

enum : uint8_t { usbDisconnected, usbConnected, usbInactive, usbChecking };

uint8_t deviceUsbState(bool mounted, bool suspended, uint16_t frame, uint32_t now) {
  static bool sampled = false, active = false;
  static uint16_t previousFrame = 0;
  static uint32_t frameChangedAt = 0;
  if (!mounted || suspended) {
    sampled = active = false;
    return mounted ? usbInactive : usbDisconnected;
  }
  if (!sampled || frame != previousFrame) {
    active = sampled;
    sampled = true;
    previousFrame = frame;
    frameChangedAt = now;
  }
  if (now - frameChangedAt >= 900) return usbInactive;
  return active ? usbConnected : usbChecking;
}

uint8_t sampleDeviceUsb(uint32_t now) {
  // 独立供电的板卡拔掉设备线后，USB 可能仍保持已配置状态。
  const bool mounted = readStatus().mounted && tud_mounted();
  const uint16_t frame = mounted ? USB_DWC.dsts_reg.soffn : 0;
  return deviceUsbState(mounted, mounted && tud_suspended(), frame, now);
}

#ifndef PONE_STATUS_RGB_PIN
#define PONE_STATUS_RGB_PIN RGB_BUILTIN
#endif

enum class LinkLight : uint8_t { red, yellow, green };
LinkLight connectionLight(bool pcAttached, uint32_t lastRx, uint32_t now, uint8_t deviceState);
void showConnectionLight(LinkLight light);

LinkLight connectionLight(bool pcAttached, uint32_t lastRx, uint32_t now, uint8_t deviceState) {
  if (!pcAttached || now - lastRx >= pcLinkTimeoutMs) return LinkLight::red;
  return deviceState == usbConnected ? LinkLight::green : LinkLight::yellow;
}

void showConnectionLight(LinkLight light) {
  constexpr uint8_t brightness = 48;
  rgbLedWrite(PONE_STATUS_RGB_PIN, light == LinkLight::green ? 0 : brightness,
              light == LinkLight::red ? 0 : brightness, 0);
}

void updateConnectionLight(uint32_t now) {
  static uint32_t lastSample = 0;
  static LinkLight shown = LinkLight::red;
  if (now - lastSample < 40) return;
  lastSample = now;
  const auto desired = connectionLight(incoming.enabled, incoming.lastRx, now, sampleDeviceUsb(now));
  if (desired == shown) return;
  showConnectionLight(desired);
  shown = desired;
}

void command(uint8_t seq, uint8_t type, const uint8_t *data, size_t size) {
  const bool silent = type & silentBit;
  type &= ~silentBit;
  uint8_t status = 0;
  if (type == contactCommand || type == viewCommand) {
    const uint32_t now = millis();
    Requested request{};
    ViewInput view{};
    const bool valid = type == contactCommand
        ? decodeContact(request, data, size, now) : updateViewInput(&view, data, size, now);
    portENTER_CRITICAL(&sharedLock);
    const bool accept = incoming.enabled && now - incoming.lastRx < pcLinkTimeoutMs;
    if (valid && accept) {
      if (type == contactCommand) {
        updateContact(incoming.contacts[request.channel], request);
      } else {
        incoming.view = view;
      }
      incoming.lastRx = now;
    }
    portEXIT_CRITICAL(&sharedLock);
    status = !valid ? 1 : accept ? 0 : 2;
  } else if (type == pointerCommand) {
    if (size != 5 || data[0] > pointerInput || (data[1] & ~0x1F)) status = 1;
    else {
      const uint32_t now = millis();
      portENTER_CRITICAL(&sharedLock);
      const bool accept = incoming.enabled && now - incoming.lastRx < pcLinkTimeoutMs;
      status = accept && pointer.update(data, now) ? 0 : 2;
      if (!status && pointer.count) pointerWork.store(true, std::memory_order_release);
      portEXIT_CRITICAL(&sharedLock);
    }
  } else if (type == pointerStatusCommand && !size) {
    const auto stats = readStatus();
    uint8_t info[5] = {static_cast<uint8_t>(stats.mounted)};
    for (uint8_t i = 0; i < 4; ++i) info[i + 1] = stats.pointerReports >> (8 * i);
    if (!silent) reply(seq, 0, info, sizeof(info));
    return;
  } else if (type == deviceStatusCommand && size == 2 && data[0] == 0x50 && data[1] == 0x31) {
    uint8_t info = sampleDeviceUsb(millis());
    if (info == 1 && AndroidMouse::supportsStylus()) info = 0xA1;
    if (!silent) reply(seq, 0, &info, 1);
    return;
  } else if (type == stylusCommand) {
    if (size != 5 || data[0] > 7 || (!(data[0] & 1) && data[0]) ||
        word(data + 1) > reportAxisMax || word(data + 3) > reportAxisMax) status = 1;
    else {
      const uint32_t now = millis();
      portENTER_CRITICAL(&sharedLock);
      if (incoming.enabled && now - incoming.lastRx < pcLinkTimeoutMs) {
        incoming.pen = {};
        stylus.receive({word(data + 1), word(data + 3), now,
            bool(data[0] & 1), bool(data[0] & 2), bool(data[0] & 4)});
      } else status = 2;
      portEXIT_CRITICAL(&sharedLock);
    }
  } else if (type == deviceStatusCommand && !size) {
    const uint8_t info = sampleDeviceUsb(millis());
    if (!silent) reply(seq, 0, &info, 1);
    return;
  } else if (type == deviceCodeCommand && !size) {
    if (!silent) {
      uint8_t deviceCode[6];
      if (esp_efuse_mac_get_default(deviceCode) == ESP_OK) reply(seq, 0, deviceCode, sizeof(deviceCode));
      else reply(seq, 1);
    }
    return;
  } else if (type == penCommand) {
    if (size != 5 || data[0] > 3 || word(data + 1) > reportAxisMax || word(data + 3) > reportAxisMax) status = 1;
    else {
      const uint32_t now = millis();
      portENTER_CRITICAL(&sharedLock);
      const bool accept = incoming.enabled && now - incoming.lastRx < pcLinkTimeoutMs;
      if (accept) incoming.pen = {word(data + 1), word(data + 3), now, (data[0] & 1) != 0, (data[0] & 2) != 0};
      portEXIT_CRITICAL(&sharedLock);
      status = accept ? 0 : 2;
    }
  } else if (size) {
    status = 1;
  } else if (type == 1) {
    const uint8_t info[] = {protocolVersion, slots, periodUs & 255, periodUs >> 8};
    if (!silent) reply(seq, 0, info, sizeof(info));
    return;
  } else if (type >= 2 && type <= 5) {
    const uint32_t now = millis();
    portENTER_CRITICAL(&sharedLock);
    if (type == 2) incoming.enabled = true;
    if (type == 3) {
      incoming.enabled = false;
      ++incoming.linkSerial;
    }
    if (type == 3 || type == 4) {
      for (auto &contact : incoming.contacts) contact = Requested{};
      incoming.pen = {};
      stylus.reset();
      const bool android = type == 4 && incoming.view.directTouch;
      incoming.view = {};
      incoming.view.directTouch = android;
      ++incoming.clearSerial;
    }
    incoming.lastRx = now;
    portEXIT_CRITICAL(&sharedLock);
  } else if (type == 8) {
    const auto stats = readStatus();
    uint8_t info[8] = {static_cast<uint8_t>(stats.attached), static_cast<uint8_t>(stats.mounted)};
    wordOut(info + 2, stats.active);
    for (uint8_t i = 0; i < 4; ++i) info[4+i] = stats.reports >> (8*i);
    if (!silent) reply(seq, 0, info, sizeof(info));
    return;
  } else if (type == 11) {
    const auto stats = readStatus();
    uint8_t info[16] = {stats.stopCause,stats.lastFault,0,stats.stoppedMounted};
    wordOut(info + 4, stats.stoppedDesired); wordOut(info + 6, stats.stoppedReported);
    wordOut(info + 8, stats.failures); wordOut(info + 10, crcErrors);
    wordOut(info + 12, stats.stalls); wordOut(info + 14, stats.stops);
    if (!silent) reply(seq, 0, info, sizeof(info));
    return;
  } else if (type == 12) {
    const auto stats = readStatus();
    uint8_t info[8] = {};
    wordOut(info, stats.tripleReports); wordOut(info + 2, stats.tripleMoves);
    wordOut(info + 4, stats.viewRecenters); wordOut(info + 6, stats.viewMoves);
    if (!silent) reply(seq, 0, info, sizeof(info));
    return;
  } else if (type == 16) {
    const auto stats = readStatus();
    uint8_t info[8] = {};
    wordOut(info, stats.tapDowns); wordOut(info + 2, stats.tapUps);
    wordOut(info + 4, stats.concurrentTaps); wordOut(info + 6, stats.maxTapStartMs);
    if (!silent) reply(seq, 0, info, sizeof(info));
    return;
  } else if (type == 17) {
    const auto stats = readStatus();
    uint8_t info[8] = {};
    wordOut(info, stats.orderedViewStarts); wordOut(info + 2, stats.tripleViewStarts);
    wordOut(info + 4, stats.maxViewStartWait);
    wordOut(info + 6, stats.compatibilityLifts);
    if (!silent) reply(seq, 0, info, sizeof(info));
    return;
  } else if (type == 18) {
    const auto stats = readStatus();
    uint8_t info[8] = {};
    wordOut(info, stats.auxiliaryDowns); wordOut(info + 2, stats.auxiliaryUps);
    wordOut(info + 4, stats.fourPointFrames); wordOut(info + 6, stats.threePointFrames);
    if (!silent) reply(seq, 0, info, sizeof(info));
    return;
  } else if (type == 19) {
    const auto stats = readStatus();
    uint8_t info[8] = {};
    for (uint8_t i = 0; i < 4; ++i) wordOut(info + i * 2, stats.viewGaps[i]);
    if (!silent) reply(seq, 0, info, sizeof(info));
    return;
  } else status = 1;
  if (!silent) reply(seq, status);
}

void receive(uint8_t byte) {
  const uint32_t now = millis();
  if (now - lastByte > 20) wireUsed = 0;
  lastByte = now;
  if (!wireUsed) {
    if (byte == frameSync) wire[wireUsed++] = byte;
    return;
  }
  if (wireUsed == 1 && byte != frameTag) {
    wireUsed = byte == frameSync ? 1 : 0;
    return;
  }
  if (wireUsed == 2 && (byte < 2 || byte > bodyMax)) { wireUsed = 0; return; }
  wire[wireUsed++] = byte;
  if (wireUsed >= 3 && wireUsed == static_cast<size_t>(wire[2]) + 5) {
    const size_t tail = wireUsed - 2;
    if (crc(wire + 2, tail - 2) == word(wire + tail)) command(wire[3], wire[4], wire + 5, wire[2] - 2);
    else ++crcErrors;
    wireUsed = 0;
  }
}

void readSerial() {
  uint8_t bytes[128];
  ulTaskNotifyTake(pdTRUE, pdMS_TO_TICKS(40));
  size_t size;
  while ((size = Serial0.read(bytes, sizeof(bytes))) != 0) {
    for (size_t i = 0; i < size; ++i) receive(bytes[i]);
  }
}

void wakeSerialReader() {
  xTaskNotifyGive(serialTask);
}

static void setupTouchBridge(const char* productName) {
  showConnectionLight(LinkLight::red);
  serialTask = xTaskGetCurrentTaskHandle();
  Serial0.setRxBufferSize(4096);
  Serial0.begin(921600);
  USB.productName(productName);
  USB.firmwareVersion(0x0304);
  USB.onEvent(ARDUINO_USB_STARTED_EVENT, usbEvent);
  touch.begin();
  AndroidMouse::begin();
  USB.begin();
  tud_disconnect();
  usbRecovery.disconnected(millis(), false);
  const BaseType_t usbCore = xPortGetCoreID() == 0 ? 1 : 0;
  TaskHandle_t task = nullptr;
  const BaseType_t worker = xTaskCreatePinnedToCore(usbWorker, "Touch USB", 4096, nullptr, 2, &task, usbCore);
  if (worker != pdPASS) abort();
  esp_timer_create_args_t timerConfig = {};
  timerConfig.callback = wakeUsbWorker;
  timerConfig.arg = task;
  timerConfig.name = "Touch cadence";
  esp_timer_handle_t timer = nullptr;
  ESP_ERROR_CHECK(esp_timer_create(&timerConfig, &timer));
  ESP_ERROR_CHECK(esp_timer_start_periodic(timer, usbServiceIntervalUs));
  Serial0.setRxTimeout(2);
  Serial0.onReceive(wakeSerialReader);
}

void setup() {
  uint8_t mac[6];
  static char product[13];
  if (esp_efuse_mac_get_default(mac) != ESP_OK) return;
  for (size_t i = 0; i < sizeof(mac); ++i)
    snprintf(product + 2 * i, 3, "%02X", static_cast<unsigned>(mac[i]));
  setupTouchBridge(product);
}

void loop() {
  readSerial();
  updateConnectionLight(millis());
}

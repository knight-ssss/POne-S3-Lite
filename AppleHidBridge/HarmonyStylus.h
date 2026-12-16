#pragma once

// 串口可能在同一个 USB 轮询周期内送到按下、移动和抬起。保留边沿，仅合并同向移动。
// 主线程与 USB 任务通过 sharedLock 交接，发送 USB 报告时不持锁。
struct StylusBuffer {
  static constexpr uint8_t capacity = 48;
  PenInput frames[capacity];
  uint8_t head = 0, count = 0;
  uint32_t lastRx = 0, epoch = 0;
  bool active = false;

  void reset() {
    head = count = 0;
    active = false;
    ++epoch;
  }

  void receive(PenInput sample) {
    if (!sample.visible) { reset(); return; }
    lastRx = sample.updatedAt;
    active = true;
    if (count >= 3) {
      auto &last = frames[(head + count - 1) % capacity];
      const auto &previous = frames[(head + count - 2) % capacity];
      if (last.tip == sample.tip && previous.tip == sample.tip && last.barrel == sample.barrel &&
          previous.barrel == sample.barrel &&
          (last.x - previous.x) * (sample.x - last.x) >= 0 &&
          (last.y - previous.y) * (sample.y - last.y) >= 0) {
        last = sample;
        return;
      }
    }
    if (count == capacity) { reset(); return; }
    frames[(head + count++) % capacity] = sample;
  }
};

StylusBuffer stylus;
uint32_t stylusDownAt = 0;

bool serviceStylus(const InputSnapshot &input) {
  const uint32_t now = millis();
  portENTER_CRITICAL(&sharedLock);
  if (stylus.active && now - stylus.lastRx >= 400) stylus.reset();
  const bool active = stylus.active, pending = stylus.count != 0;
  const uint32_t epoch = stylus.epoch;
  const PenInput sample = pending ? stylus.frames[stylus.head] : PenInput{};
  portEXIT_CRITICAL(&sharedLock);
  if (!active) return false;
  if (!pending || !input.view.directTouch || input.count || input.view.enabled || mask(reported)) return true;
  // 仅极短的完整点击需要保持到下一个显示帧，明确收起或断连不等待。
  if (reportedPen.tip && !sample.tip && now - stylusDownAt < concurrentTapFloorMs) return true;
  if (!AndroidMouse::sendStylus(sample.x, sample.y, true, sample.barrel, sample.tip)) return true;
  if (sample.tip && !reportedPen.tip) stylusDownAt = now;
  reportedPen = sample;
  penExitPending = false;
  portENTER_CRITICAL(&sharedLock);
  if (epoch == stylus.epoch && stylus.count) {
    stylus.head = (stylus.head + 1) % StylusBuffer::capacity;
    --stylus.count;
  }
  portEXIT_CRITICAL(&sharedLock);
  return true;
}

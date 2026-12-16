#pragma once
#include <stdint.h>

// 只在 USB 工作线程中使用。USB 插拔与 Windows 串口会话互相独立。
class S3UsbRecovery {
 public:
  enum class Result { wait, ready, remounted, retry };

  void disconnected(uint32_t now, bool retry) {
    cooling = true;
    since = now;
    pauseMs = retry ? 2000 : 250;
  }

  bool canAttach(uint32_t now) {
    if (cooling && now - since < pauseMs) return false;
    cooling = false;
    return true;
  }

  void started(uint32_t now, bool configured) {
    since = now;
    waiting = true;
    sawReset = !configured;
    wasReady = false;
  }

  Result sample(uint32_t now, bool configured, bool newEvent) {
    if (!configured) {
      if (!waiting) {
        waiting = true;
        since = now;
      }
      sawReset = true;
    }
    if (!waiting) return Result::ready;
    // 缺少异步启动事件时，必须实际见到从未配置到已配置的变化。
    // 仅收到事件、仅有上一次残留的已配置标志均不能判定连接成功。
    if (configured && (sawReset || newEvent)) {
      waiting = false;
      wasReady = true;
      return Result::remounted;
    }
    return now - since >= (wasReady ? 1500U : 5000U) ? Result::retry : Result::wait;
  }

 private:
  uint32_t since = 0, pauseMs = 0;
  bool cooling = false, waiting = false, sawReset = false, wasReady = false;
};

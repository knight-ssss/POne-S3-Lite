#pragma once

#include <stddef.h>
#include <stdint.h>

template<uint32_t Salt, size_t Size>
class HidDescriptor {
  uint8_t bytes[Size]{};

  static constexpr uint8_t mask(size_t index) {
    uint32_t value = Salt + static_cast<uint32_t>(index) * 0x9E3779B9u;
    value ^= value >> 16;
    value *= 0x85EBCA6Bu;
    return static_cast<uint8_t>(value >> 24);
  }

public:
  constexpr explicit HidDescriptor(const uint8_t (&descriptor)[Size]) {
    for (size_t i = 0; i < Size; ++i) bytes[i] = descriptor[i] ^ mask(i);
  }

  static constexpr uint16_t size() { return Size; }

  void copyTo(uint8_t *out) const {
    // 把编码后的字节保存在闪存中，仅在 USB 枚举时还原。
    const volatile uint8_t *encoded = bytes;
    for (size_t i = 0; i < Size; ++i) out[i] = encoded[i] ^ mask(i);
  }
};

template<uint32_t Salt, size_t Size>
consteval auto maskHidDescriptor(const uint8_t (&descriptor)[Size]) {
  return HidDescriptor<Salt, Size>(descriptor);
}

"""Check the 8 MB merged image directly, including both USB report descriptors."""
from hashlib import sha256
from pathlib import Path
import struct
import sys


def image(data, offset):
    assert data[offset] == 0xe9 and data[offset + 12:offset + 14] == b'\x09\x00'
    assert data[offset + 3] >> 4 == 3
    pos = offset + 24
    checksum = 0xef
    for _ in range(data[offset + 1]):
        _, size = struct.unpack_from("<II", data, pos)
        pos += 8
        for byte in data[pos:pos + size]:
            checksum ^= byte
        pos += size
    pos |= 15
    assert checksum == data[pos]
    pos += 1
    assert data[offset + 23] and sha256(data[offset:pos]).digest() == data[pos:pos + 32]
    return data[offset:pos + 32]


def reports(app, salt, prefix):
    def mask(n):
        v = (salt + n * 0x9E3779B9) & 0xffffffff
        return (((v ^ (v >> 16)) * 0x85EBCA6B) >> 24) & 255

    start = app.index(bytes(value ^ mask(i) for i, value in enumerate(prefix)))
    payload = bytes(app[start + n] ^ mask(n) for n in range(1024))
    ids, bits, stack = [], {}, []
    pos = 0
    size = count = depth = report = 0
    while pos < len(payload):
        code = payload[pos]
        n = (0, 1, 2, 4)[code & 3]
        value = int.from_bytes(payload[pos + 1:pos + n + 1], "little")
        pos += n + 1
        if code == 0xa1:
            depth += 1
        elif code == 0xc0:
            depth -= 1
            if depth == 0 and len(ids) == (3 if salt == 0x3508AE49 else 2):
                return payload[:pos], ids, bits
        elif code == 0x85:
            report = value
            ids.append(report)
        elif code == 0x75:
            size = value
        elif code == 0x95:
            count = value
        elif code == 0xa4:
            stack.append((size, count, report))
        elif code == 0xb4:
            size, count, report = stack.pop()
        elif code == 0x81:
            bits[report] = bits.get(report, 0) + size * count
    raise AssertionError("incomplete report")


def verify(path):
    data = Path(path).read_bytes()
    assert len(data) == 8 * 1024 * 1024
    image(data, 0)
    app = image(data, 0x10000)
    main, ids, bits = reports(app, 0x3508AE49, bytes.fromhex("05 0d 09 04 a1 01 85 02"))
    assert ids == [2, 3, 4] and bits == {2: 424, 3: 40, 4: 64}, (ids, bits)
    assert bytes.fromhex("05 01 09 06 a1 01 85 04") in main
    assert bytes.fromhex("05 01 09 02 a1 01 85 03") in main
    _, ids, bits = reports(app, 0xC241F073, bytes.fromhex("05 01 09 02 a1 01 85 01"))
    assert ids == [1, 2] and bits == {1: 40, 2: 64}, (ids, bits)
    print("PASS ESP32-S3 8 MB boot and application hashes, 10 contacts, mouse, keyboard, tablet")
    print(sha256(data).hexdigest().upper())


if __name__ == "__main__":
    verify(sys.argv[1])

#!/usr/bin/env python3
"""Add a permission to the staged APK's binary AndroidManifest.xml.

    python3 scripts/patch_manifest.py work/stage-neutral android.permission.VIBRATE

Why this exists: the manifest in the stage comes from the game's own APK and is compiled
binary XML, and the port needs a permission the original never asked for -- VIBRATE, so
GamepadSupport's rumble can drive the phone's motor. Regenerating the manifest is not an
option: its label and icon are resource IDs into the stage's resources.arsc, and a manifest
from a fresh player build points at different IDs.

So the element is appended to the compiled tree: one new string in the pool, then a
`<uses-permission android:name="..."/>` start/end pair inserted as the last child of
<manifest>. Appending a string at the end of the pool leaves every existing index alone,
which is what makes the patch safe; the checks below refuse anything unexpected instead of
producing a manifest that only looks right.

Idempotent: a permission already present is left alone.
"""
import struct
import sys

RES_XML_TYPE = 0x0003
RES_STRING_POOL_TYPE = 0x0001
RES_XML_START_ELEMENT_TYPE = 0x0102
RES_XML_END_ELEMENT_TYPE = 0x0103
TYPE_STRING = 0x03

ANDROID_NS = "http://schemas.android.com/apk/res/android"


def u16(data, off):
    return struct.unpack_from("<H", data, off)[0]


def u32(data, off):
    return struct.unpack_from("<I", data, off)[0]


class Pool:
    """A parsed ResStringPool, enough to read strings and append to the pool."""

    def __init__(self, data, off):
        if u16(data, off) != RES_STRING_POOL_TYPE:
            raise ValueError("expected a string pool chunk")
        self.off = off
        self.header_size = u16(data, off + 2)
        self.size = u32(data, off + 4)
        self.count = u32(data, off + 8)
        self.style_count = u32(data, off + 12)
        self.flags = u32(data, off + 16)
        self.strings_start = u32(data, off + 20)
        self.styles_start = u32(data, off + 24)
        self.utf8 = bool(self.flags & 0x100)
        self.offsets = [u32(data, off + self.header_size + 4 * i) for i in range(self.count)]
        base = off + self.strings_start
        self.strings = [self._read(data, base + o) for o in self.offsets]

    def _read(self, data, pos):
        if self.utf8:
            length = data[pos]
            pos += 1
            if length & 0x80:
                length = ((length & 0x7F) << 8) | data[pos]
                pos += 1
            byte_length = data[pos]
            pos += 1
            if byte_length & 0x80:
                byte_length = ((byte_length & 0x7F) << 8) | data[pos]
                pos += 1
            return data[pos:pos + byte_length].decode("utf-8", "replace")
        length = u16(data, pos)
        pos += 2
        if length & 0x8000:
            length = ((length & 0x7FFF) << 16) | u16(data, pos)
            pos += 2
        return data[pos:pos + 2 * length].decode("utf-16-le", "replace")

    def index(self, text):
        try:
            return self.strings.index(text)
        except ValueError:
            return -1

    def encode(self, text):
        """One string in this pool's encoding, with its length prefix."""
        if self.utf8:
            raw = text.encode("utf-8")
            chars = len(text.encode("utf-16-le")) // 2
            out = bytearray()
            out += bytes([chars]) if chars < 0x80 else bytes([0x80 | (chars >> 8), chars & 0xFF])
            out += bytes([len(raw)]) if len(raw) < 0x80 else bytes([0x80 | (len(raw) >> 8), len(raw) & 0xFF])
            out += raw
            return bytes(out)
        raw = text.encode("utf-16-le")
        length = len(raw) // 2
        if length < 0x8000:
            return struct.pack("<H", length) + raw
        return struct.pack("<HH", 0x8000 | (length >> 16), length & 0xFFFF) + raw


def walk(data, start, end):
    """Yield (type, offset, size) for every chunk in the XML node stream."""
    off = start
    while off + 8 <= end:
        ctype = u16(data, off)
        size = u32(data, off + 4)
        if size < 8 or off + size > end:
            raise ValueError(f"corrupt chunk at {off}: type {ctype:#06x} size {size}")
        yield ctype, off, size
        off += size


def attributes(data, off):
    """(namespace_index, name_index, value_index) for a start element's attributes."""
    ext = off + u16(data, off + 2)
    count = u16(data, ext + 12)
    attr_size = u16(data, ext + 10)
    first = ext + u16(data, ext + 8)
    for i in range(count):
        a = first + i * attr_size
        yield u32(data, a), u32(data, a + 4), u32(data, a + 8)


def has_permission(data, pool, permission):
    for ctype, off, _ in walk(data, 8 + pool.size, len(data)):
        if ctype != RES_XML_START_ELEMENT_TYPE:
            continue
        ext = off + u16(data, off + 2)
        if pool.strings[u32(data, ext + 4)] != "uses-permission":
            continue
        for _, name, value in attributes(data, off):
            if name == pool.index("name") and pool.strings[value] == permission:
                return True
    return False


def append_pool(data, pool, extra):
    """Rebuild the pool chunk with extra strings appended; returns (chunk, indices)."""
    if pool.style_count or pool.styles_start:
        raise ValueError("styled string pools are not supported")
    header = bytearray(data[pool.off:pool.off + pool.header_size])
    blob = bytearray(data[pool.off + pool.strings_start:pool.off + pool.size])
    if len(blob) % 4:
        raise ValueError("string data is not 4-byte aligned; pool layout is not what we assume")

    new_offsets = []
    indices = []
    for text in extra:
        new_offsets.append(len(blob))
        indices.append(pool.count + len(indices))
        blob += pool.encode(text)
    while len(blob) % 4:
        blob.append(0)

    count = pool.count + len(extra)
    strings_start = pool.header_size + 4 * count
    size = strings_start + len(blob)
    struct.pack_into("<I", header, 4, size)
    struct.pack_into("<I", header, 8, count)
    struct.pack_into("<I", header, 20, strings_start)

    offsets = b"".join(struct.pack("<I", o) for o in pool.offsets + new_offsets)
    chunk = bytes(header) + offsets + bytes(blob)
    if len(chunk) != size:
        raise ValueError("pool rebuild size mismatch")
    return chunk, indices


def uses_permission_chunks(pool, permission_index, android_index, tag_index, name_index):
    line = 0
    comment = 0xFFFFFFFF
    start = struct.pack("<HHI", RES_XML_START_ELEMENT_TYPE, 16, 56)
    start += struct.pack("<II", line, comment)
    start += struct.pack("<I", 0xFFFFFFFF)          # element namespace
    start += struct.pack("<I", tag_index)          # "uses-permission"
    start += struct.pack("<HHHHHH", 20, 20, 1, 0, 0, 0)
    start += struct.pack("<III", android_index, name_index, permission_index)
    start += struct.pack("<HBBI", 8, 0, TYPE_STRING, permission_index)

    end = struct.pack("<HHI", RES_XML_END_ELEMENT_TYPE, 16, 24)
    end += struct.pack("<II", line, comment)
    end += struct.pack("<II", 0xFFFFFFFF, tag_index)
    return start + end


def add_permission(path, permission):
    data = bytearray(open(path, "rb").read())
    if u16(data, 0) != RES_XML_TYPE:
        raise ValueError("not a binary AndroidManifest.xml")
    pool = Pool(data, u16(data, 2))

    if has_permission(data, pool, permission):
        print(f"{path}: {permission} already present")
        return 0

    for text in ("uses-permission", "name", ANDROID_NS):
        if pool.index(text) < 0:
            raise ValueError(f"manifest has no {text!r} string to reuse")

    # The pool is the first chunk; everything after it moves by the growth.
    chunk, (permission_index,) = append_pool(data, pool, [permission])
    delta = len(chunk) - pool.size
    out = bytearray(data[:pool.off]) + chunk + data[pool.off + pool.size:]

    # Insert the new element as a child of <manifest>, right before <application>: that is
    # where the other uses-permission entries sit, and Android's parser does not care, but
    # keeping the shape conventional avoids surprises in tools that do.
    pool_start = 8 + len(chunk)
    target = None
    fallback = None
    for ctype, off, _ in walk(out, pool_start, len(out)):
        if ctype == RES_XML_START_ELEMENT_TYPE:
            ext = off + u16(out, off + 2)
            if pool.strings[u32(out, ext + 4)] == "application":
                target = off
                break
        elif ctype == RES_XML_END_ELEMENT_TYPE:
            ext = off + u16(out, off + 2)
            if pool.strings[u32(out, ext + 4)] == "manifest":
                fallback = off
    if target is None:
        target = fallback
    if target is None:
        raise ValueError("manifest has neither <application> nor </manifest>")

    node = uses_permission_chunks(pool, permission_index, pool.index(ANDROID_NS),
                                 pool.index("uses-permission"), pool.index("name"))
    out = out[:target] + node + out[target:]

    struct.pack_into("<I", out, 4, len(out))
    open(path, "wb").write(out)
    print(f"{path}: added {permission} (+{delta} pool bytes, +{len(node)} node bytes)")
    return 1


def main() -> int:
    if len(sys.argv) < 3:
        print(__doc__.strip().splitlines()[2], file=sys.stderr)
        return 2
    stage = sys.argv[1]
    added = 0
    for permission in sys.argv[2:]:
        added += add_permission(f"{stage}/AndroidManifest.xml", permission)
    return 0


if __name__ == "__main__":
    sys.exit(main())

"""Losslessly optimize ANI files and compare playback with the Windows renderer.

Install Pillow, then run on Windows:
    python tools/optimize_cursors.py ORIGINAL_CURSORS OUTPUT_CURSORS
    python tools/optimize_cursors.py ORIGINAL_CURSORS OUTPUT_CURSORS --verify
"""

import argparse
import ctypes as c
from ctypes import wintypes as w
from functools import lru_cache
from io import BytesIO
from pathlib import Path
import struct
from tempfile import TemporaryDirectory

from PIL import Image

PNG = b"\x89PNG\r\n\x1a\n"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def chunks(data):
    offset = 0
    while offset < len(data):
        kind, size = struct.unpack_from("<4sI", data, offset)
        end = offset + 8 + size
        require(end + (size & 1) <= len(data), "Truncated RIFF chunk")
        yield kind, data[offset + 8:end]
        offset = end + (size & 1)


def chunk(kind, data):
    return struct.pack("<4sI", kind, len(data)) + data + bytes(len(data) & 1)


class Animation:
    def __init__(self, data):
        # Some source editors wrote the total file size, including the RIFF header.
        require(data[:4] == b"RIFF" and data[8:12] == b"ACON"
                and struct.unpack_from("<I", data, 4)[0] in (len(data) - 8, len(data)),
                "Expected a RIFF ACON file")
        self.chunks = list(chunks(data[12:]))
        headers = dict(self.chunks)
        self.header = struct.unpack("<9I", headers[b"anih"])
        _, count, steps, _, _, _, _, rate, flags = self.header
        require(self.header[0] == 36 and flags in (1, 3), "Unsupported ANI header")
        [frame_list] = [body[4:] for kind, body in self.chunks
                        if kind == b"LIST" and body[:4] == b"fram"]
        frames = list(chunks(frame_list))
        require(len(frames) == count and all(kind == b"icon" for kind, _ in frames),
                "Invalid ANI frame list")
        self.frames = [body for _, body in frames]
        self.sequence = (struct.unpack(f"<{steps}I", headers[b"seq "])
                         if flags & 2 else tuple(range(count)))
        self.rates = (struct.unpack(f"<{steps}I", headers[b"rate"])
                      if b"rate" in headers else (rate,) * steps)
        require(len(self.sequence) == steps and all(i < count for i in self.sequence),
                "Invalid ANI sequence")

    def optimize(self):
        frames = [compress_frame(frame) for frame in self.frames]
        unique = list(dict.fromkeys(frames))
        indexes = {frame: i for i, frame in enumerate(unique)}
        sequence = tuple(indexes[frames[i]] for i in self.sequence)
        header = list(self.header)
        header[1] = len(unique)
        header[8] = 1 if sequence == tuple(range(len(unique))) else 3
        new_chunks = []
        for kind, body in self.chunks:
            if kind == b"seq ":
                continue
            if kind == b"anih":
                body = struct.pack("<9I", *header)
            if kind == b"LIST" and body[:4] == b"fram":
                if header[8] & 2:
                    new_chunks.append(chunk(b"seq ", struct.pack(f"<{len(sequence)}I", *sequence)))
                body = b"fram" + b"".join(chunk(b"icon", frame) for frame in unique)
            new_chunks.append(chunk(kind, body))
        return chunk(b"RIFF", b"ACON" + b"".join(new_chunks))


def images(frame):
    reserved, kind, count = struct.unpack_from("<HHH", frame)
    require(reserved == 0 and kind in (1, 2) and count > 0, "Invalid cursor directory")
    for i in range(count):
        entry = frame[6 + i * 16:22 + i * 16]
        size, offset = struct.unpack_from("<II", entry, 8)
        require(offset >= 6 + 16 * count and offset + size <= len(frame),
                "Invalid cursor image range")
        yield entry[:8], frame[offset:offset + size]


def dimensions(entry):
    return entry[0] or 256, entry[1] or 256


def dib_pixels(entry, data):
    width, height = dimensions(entry)
    stride = ((width + 31) // 32) * 4
    pixel_end = 40 + width * height * 4
    if (len(data) != pixel_end + stride * height or
            struct.unpack_from("<IiiHHI", data) != (40, width, height * 2, 1, 32, 0)):
        return None
    rgba = Image.frombytes("RGBA", (width, height), data[40:pixel_end], "raw", "BGRA", 0, -1)
    alpha = rgba.getchannel("A")
    if not alpha.getbbox():
        return None  # All-zero alpha can have legacy AND/XOR behavior.
    mask = Image.frombytes("1", (width, height), data[pixel_end:], "raw", "1", stride, -1)
    if mask.convert("L").tobytes() != alpha.point([255] + [0] * 255).tobytes():
        return None
    return rgba


def compress_image(entry, data):
    if data.startswith(PNG):
        with Image.open(BytesIO(data)) as png:
            if png.mode != "RGBA" or png.info or png.n_frames != 1:
                return data
            rgba = png.copy()
    else:
        rgba = dib_pixels(entry, data)
        if rgba is None:
            return data
    output = BytesIO()
    rgba.save(output, format="PNG", optimize=True)
    compressed = output.getvalue()
    return compressed if len(compressed) < len(data) else data


@lru_cache(maxsize=64)
def compress_frame(frame):
    entries = []
    payloads = []
    directory = list(images(frame))
    offset = 6 + 16 * len(directory)
    for entry, data in directory:
        data = compress_image(entry, data)
        entries.append(entry + struct.pack("<II", len(data), offset))
        payloads.append(data)
        offset += len(data)
    result = frame[:6] + b"".join(entries + payloads)
    return result if len(result) < len(frame) else frame


@lru_cache(maxsize=256)
def frame_content(frame):
    """Compare directory entries (including hotspots) and decoded RGBA."""
    decoded = []
    for entry, data in images(frame):
        if data.startswith(PNG):
            with Image.open(BytesIO(data)) as png:
                require(png.size == dimensions(entry), "PNG size differs from cursor directory")
                data = png.convert("RGBA").tobytes()
        else:
            rgba = dib_pixels(entry, data)
            if rgba is not None:
                data = rgba.tobytes()
        decoded.append((entry, data))
    return frame[:6], decoded


def win_api(dll, name, result, *args):
    function = getattr(dll, name)
    function.restype = result
    function.argtypes = args
    return function


class IconInfo(c.Structure):
    _fields_ = [("is_icon", w.BOOL), ("x", w.DWORD), ("y", w.DWORD),
                ("mask", w.HANDLE), ("color", w.HANDLE)]


def compare_windows(original, optimized, steps, sizes):
    user = c.WinDLL("user32", use_last_error=True)
    gdi = c.WinDLL("gdi32", use_last_error=True)
    handle, integer, pointer = w.HANDLE, c.c_int, c.c_void_p
    load = win_api(user, "LoadCursorFromFileW", handle, w.LPCWSTR)
    load_sized = win_api(user, "LoadImageW", handle, handle, w.LPCWSTR, w.UINT,
                         integer, integer, w.UINT)
    destroy = win_api(user, "DestroyCursor", w.BOOL, handle)
    get_info = win_api(user, "GetIconInfo", w.BOOL, handle, c.POINTER(IconInfo))
    draw = win_api(user, "DrawIconEx", w.BOOL, handle, integer, integer, handle,
                   integer, integer, w.UINT, handle, w.UINT)
    create_dc = win_api(gdi, "CreateCompatibleDC", handle, handle)
    delete_dc = win_api(gdi, "DeleteDC", w.BOOL, handle)
    create_dib = win_api(gdi, "CreateDIBSection", handle, handle, pointer, w.UINT,
                         c.POINTER(pointer), handle, w.DWORD)
    select = win_api(gdi, "SelectObject", handle, handle, handle)
    delete = win_api(gdi, "DeleteObject", w.BOOL, handle)
    flush = win_api(gdi, "GdiFlush", w.BOOL)
    dc = create_dc(None)
    require(dc, "Could not create Windows render surface")
    try:
        for requested, (width, height) in [(False, (72, 72))] + [(True, size) for size in sizes]:
            handles = []
            hotspots = []
            bitmap = previous = None
            try:
                for path in (original, optimized):
                    cursor = (load_sized(None, str(path), 2, width, height, 0x10)
                              if requested else load(str(path)))
                    require(cursor, f"Windows could not load {path} at {width}x{height}")
                    handles.append(cursor)
                    info = IconInfo()
                    require(get_info(cursor, c.byref(info)), "Windows could not read the cursor hotspot")
                    hotspots.append((info.is_icon, info.x, info.y))
                    for image in (info.mask, info.color):
                        if image:
                            delete(image)
                require(hotspots[0] == hotspots[1], f"Windows hotspot mismatch at {width}x{height}")
                header = struct.pack("<IiiHHIIiiII", 40, width, -height, 1, 32, 0, 0, 0, 0, 0, 0)
                pixels = pointer()
                bitmap = create_dib(dc, header, 0, c.byref(pixels), None, 0)
                require(bitmap, "Could not create Windows bitmap")
                previous = select(dc, bitmap)
                require(previous, "Could not select Windows bitmap")
                length = width * height * 4
                for step in range(steps):
                    for background in (0, 255):
                        rendered = []
                        for cursor in handles:
                            c.memset(pixels, background, length)
                            require(draw(dc, 0, 0, cursor, width, height, step, None, 3),
                                    f"Windows could not draw step {step}")
                            flush()
                            rendered.append(c.string_at(pixels, length))
                        require(rendered[0] == rendered[1],
                                f"Windows render mismatch at {width}x{height}, step {step}, background {background}")
            finally:
                if previous:
                    select(dc, previous)
                if bitmap:
                    delete(bitmap)
                for cursor in handles:
                    destroy(cursor)
    finally:
        delete_dc(dc)


def compare(original, optimized):
    before = Animation(original.read_bytes())
    after = Animation(optimized.read_bytes())
    require(before.rates == after.rates, "Animation timing changed")
    require(before.header[2:8] == after.header[2:8], "Animation header changed")
    def metadata(animation):
        return [(kind, body) for kind, body in animation.chunks
                if kind not in (b"anih", b"seq ") and (kind, body[:4]) != (b"LIST", b"fram")]

    require(metadata(before) == metadata(after), "ANI metadata or rate chunk changed")
    sizes = set()
    for old, new in zip(before.sequence, after.sequence, strict=True):
        old_frame = before.frames[old]
        require(frame_content(old_frame) == frame_content(after.frames[new]),
                "Animation frame pixels or cursor directory changed")
        sizes.update(dimensions(entry) for entry, _ in images(old_frame))
    compare_windows(original, optimized, len(before.sequence), sorted(sizes))
    return len(before.sequence)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("original", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--verify", action="store_true", help="Compare an existing complete output tree")
    args = parser.parse_args()
    original, output = args.original.resolve(), args.output.resolve()
    require(original.is_dir() and original != output and original not in output.parents,
            "Use separate input and output directories")
    totals = {}
    for path in sorted(original.rglob("*.ani")):
        target = output / path.relative_to(original)
        before = path.read_bytes()
        try:
            if args.verify:
                candidate = target.read_bytes()
                if candidate == before:
                    continue
                require(len(candidate) < len(before), "Optimized file is larger")
                steps = compare(path, target)
            else:
                candidate = Animation(before).optimize()
                if len(candidate) >= len(before):
                    continue
                target.parent.mkdir(parents=True, exist_ok=True)
                with TemporaryDirectory(dir=target.parent) as temporary:
                    staged = Path(temporary) / path.name
                    staged.write_bytes(candidate)
                    steps = compare(path, staged)
                    staged.replace(target)
        except (ValueError, OSError) as error:
            raise ValueError(f"{path.relative_to(original)}: {error}") from error
        pack = path.parent.relative_to(original)
        total = totals.setdefault(pack, [0, 0, 0, 0])
        total[0] += len(before)
        total[1] += len(candidate)
        total[2] += 1
        total[3] += steps
    require(totals, "No changed animations compared")
    for pack, (before, after, files, steps) in totals.items():
        print(f"{pack}: {before:,} -> {after:,} bytes ({files} files, {steps} verified steps)")


if __name__ == "__main__":
    main()

"""Game HUD reactive lighting.

Reads a small part of the screen where a game draws a HUD element (GTA wanted
stars, a health bar...) and drives the keyboard from it.

Anti-cheat note: this only copies pixels that are already displayed on the
desktop (GDI BitBlt, like a screenshot). It never reads or writes game memory,
never injects into the game process, never hooks DirectX and never sends input
to the game. The game must run in windowed or borderless mode: exclusive
fullscreen usually returns a black capture.

Usage:
  python game_hud.py --profile gta5
  python game_hud.py --profile gta5 --calibrate      # saves the captured region as BMP
  python game_hud.py --profile gta5 --test-image x.bmp  # runs detection on an image
Custom profiles: %LOCALAPPDATA%\\AsusKeyboardFx\\hud_profiles.json (same keys as PROFILES).
"""

from __future__ import annotations

import argparse
import ctypes
import json
import math
import os
import signal
import struct
import sys
import time
from collections import deque
from ctypes import wintypes

from effects_common import DEFAULT_STATE_FILE, blend

Color = tuple[int, int, int]

# Regions are fractions of the primary screen: [left, top, right, bottom].
# Positions are a starting point for 16:9 at default HUD scale: check with --calibrate.
PROFILES: dict[str, dict] = {
    "gta5": {
        "label": "GTA V / GTA VI - etoiles de recherche",
        "kind": "slots",
        "region": [0.80, 0.030, 0.985, 0.090],
        "slots": 5,
        "bright": 205,
        "fill": 0.12,
        "hold": 1.6,
        "idle": "vice",
    },
    "health-red": {
        "label": "Exemple : barre de vie rouge (a calibrer)",
        "kind": "bar",
        "region": [0.02, 0.93, 0.20, 0.95],
        "color": [200, 40, 40],
        "tolerance": 90,
        "low": 0.25,
        "idle": "dim",
    },
}

USER_PROFILE_FILE = os.path.join(os.path.dirname(DEFAULT_STATE_FILE), "hud_profiles.json")
POLICE_RED: Color = (255, 20, 40)
POLICE_BLUE: Color = (20, 70, 255)
OFF: Color = (0, 0, 0)


# ---------------------------------------------------------------- capture ---

class Frame:
    """Top-down BGR pixels of a captured region."""

    def __init__(self, width: int, height: int, data: bytes, stride: int) -> None:
        self.width = width
        self.height = height
        self.data = data
        self.stride = stride

    def pixel(self, x: int, y: int) -> Color:
        offset = y * self.stride + x * 3
        blue, green, red = self.data[offset], self.data[offset + 1], self.data[offset + 2]
        return red, green, blue


class RegionCapture:
    def __init__(self) -> None:
        try:
            ctypes.windll.shcore.SetProcessDpiAwareness(2)
        except (AttributeError, OSError):
            pass
        self._user32 = ctypes.WinDLL("user32", use_last_error=True)
        self._gdi32 = ctypes.WinDLL("gdi32", use_last_error=True)
        self._user32.GetDC.restype = wintypes.HDC
        self._user32.GetDC.argtypes = [wintypes.HWND]
        self._user32.ReleaseDC.argtypes = [wintypes.HWND, wintypes.HDC]
        self._gdi32.CreateCompatibleDC.restype = wintypes.HDC
        self._gdi32.CreateCompatibleDC.argtypes = [wintypes.HDC]
        self._gdi32.CreateCompatibleBitmap.restype = wintypes.HBITMAP
        self._gdi32.CreateCompatibleBitmap.argtypes = [wintypes.HDC, ctypes.c_int, ctypes.c_int]
        self._gdi32.SelectObject.restype = wintypes.HGDIOBJ
        self._gdi32.SelectObject.argtypes = [wintypes.HDC, wintypes.HGDIOBJ]
        self._gdi32.BitBlt.argtypes = [wintypes.HDC, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int,
                                       wintypes.HDC, ctypes.c_int, ctypes.c_int, wintypes.DWORD]
        self._gdi32.GetDIBits.argtypes = [wintypes.HDC, wintypes.HBITMAP, wintypes.UINT, wintypes.UINT,
                                          ctypes.c_void_p, ctypes.c_void_p, wintypes.UINT]
        self._gdi32.StretchBlt.argtypes = [wintypes.HDC, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int,
                                           wintypes.HDC, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int, wintypes.DWORD]
        self._gdi32.SetStretchBltMode.argtypes = [wintypes.HDC, ctypes.c_int]
        self._gdi32.DeleteObject.argtypes = [wintypes.HGDIOBJ]
        self._gdi32.DeleteDC.argtypes = [wintypes.HDC]

    def screen_size(self) -> tuple[int, int]:
        return self._user32.GetSystemMetrics(0), self._user32.GetSystemMetrics(1)

    def grab(self, region: list[float], size: tuple[int, int] | None = None) -> Frame:
        """Copy a screen region. With `size`, the region is averaged down to that many pixels (cheap)."""
        screen_w, screen_h = self.screen_size()
        src_left = int(region[0] * screen_w)
        src_top = int(region[1] * screen_h)
        src_w = max(1, int(region[2] * screen_w) - src_left)
        src_h = max(1, int(region[3] * screen_h) - src_top)
        width, height = size or (src_w, src_h)

        screen_dc = self._user32.GetDC(None)
        memory_dc = self._gdi32.CreateCompatibleDC(screen_dc)
        bitmap = self._gdi32.CreateCompatibleBitmap(screen_dc, width, height)
        previous = self._gdi32.SelectObject(memory_dc, bitmap)
        try:
            if size:
                self._gdi32.SetStretchBltMode(memory_dc, 4)  # HALFTONE: averages the source pixels
                self._gdi32.StretchBlt(memory_dc, 0, 0, width, height, screen_dc, src_left, src_top, src_w, src_h, 0x00CC0020)
            else:
                self._gdi32.BitBlt(memory_dc, 0, 0, width, height, screen_dc, src_left, src_top, 0x00CC0020)  # SRCCOPY
            stride = (width * 3 + 3) & ~3
            header = struct.pack("<IiiHHIIiiII", 40, width, -height, 1, 24, 0, 0, 0, 0, 0, 0)
            info = ctypes.create_string_buffer(header + b"\0" * 4)
            buffer = ctypes.create_string_buffer(stride * height)
            self._gdi32.GetDIBits(memory_dc, bitmap, 0, height, buffer, info, 0)
            return Frame(width, height, buffer.raw, stride)
        finally:
            self._gdi32.SelectObject(memory_dc, previous)
            self._gdi32.DeleteObject(bitmap)
            self._gdi32.DeleteDC(memory_dc)
            self._user32.ReleaseDC(None, screen_dc)


def save_bmp(frame: Frame, path: str) -> None:
    size = frame.stride * frame.height
    with open(path, "wb") as handle:
        handle.write(struct.pack("<2sIHHI", b"BM", 54 + size, 0, 0, 54))
        handle.write(struct.pack("<IiiHHIIiiII", 40, frame.width, -frame.height, 1, 24, 0, size, 2835, 2835, 0, 0))
        handle.write(frame.data[:size])


def load_bmp(path: str) -> Frame:
    with open(path, "rb") as handle:
        raw = handle.read()
    offset = struct.unpack_from("<I", raw, 10)[0]
    width, height = struct.unpack_from("<ii", raw, 18)
    bits = struct.unpack_from("<H", raw, 28)[0]
    if bits != 24:
        raise ValueError("Only 24-bit BMP files are supported.")
    stride = (width * 3 + 3) & ~3
    data = raw[offset:offset + stride * abs(height)]
    if height > 0:  # bottom-up: flip to top-down
        rows = [data[i * stride:(i + 1) * stride] for i in range(height)]
        data = b"".join(reversed(rows))
    return Frame(width, abs(height), data, stride)


# -------------------------------------------------------------- detection ---

def slot_fill(frame: Frame, slots: int, bright: int) -> list[float]:
    """Share of bright, near-white pixels in each horizontal slot."""
    fills = []
    step = max(1, min(frame.width, frame.height) // 24)
    for slot in range(slots):
        x0 = int(slot * frame.width / slots)
        x1 = int((slot + 1) * frame.width / slots)
        lit = total = 0
        for y in range(0, frame.height, step):
            for x in range(x0, x1, step):
                red, green, blue = frame.pixel(x, y)
                total += 1
                if min(red, green, blue) >= bright:
                    lit += 1
        fills.append(lit / total if total else 0.0)
    return fills


def count_slots(frame: Frame, profile: dict) -> int:
    return sum(1 for fill in slot_fill(frame, profile["slots"], profile["bright"]) if fill >= profile["fill"])


def bar_ratio(frame: Frame, profile: dict) -> float:
    """Share of columns (left to right) that contain the bar color."""
    target = profile["color"]
    tolerance = profile["tolerance"]
    y_samples = [int(frame.height * k / 4) for k in (1, 2, 3)]
    filled = 0
    for x in range(frame.width):
        for y in y_samples:
            red, green, blue = frame.pixel(x, min(y, frame.height - 1))
            if abs(red - target[0]) + abs(green - target[1]) + abs(blue - target[2]) <= tolerance:
                filled += 1
                break
    return filled / frame.width if frame.width else 0.0


# ---------------------------------------------------------------- lighting ---

VICE: list[Color] = [(255, 46, 136), (255, 120, 50), (255, 200, 87), (25, 211, 197), (110, 40, 160)]


def idle_frame(kind: str, t: float) -> list[Color]:
    if kind == "vice":
        frame = []
        for zone in range(4):
            position = (t * 0.18 + zone * 0.55) % len(VICE)
            index = int(position)
            color = blend(VICE[index], VICE[(index + 1) % len(VICE)], position - index)
            frame.append(tuple(int(c * 0.7) for c in color))
        return frame
    return [(18, 18, 30)] * 4


def wanted_frame(level: int, t: float) -> list[Color]:
    """1 star = slow red/blue alternation ... 5 stars = fast strobe on the whole bar."""
    rate = 1.2 + level * 1.1
    red_side = int(t * rate * 2) % 2 == 0
    if level >= 4 and int(t * rate * 4) % 4 == 3:
        return [(255, 255, 255)] * 4
    red = POLICE_RED if red_side else OFF
    blue = OFF if red_side else POLICE_BLUE
    if level <= 2:
        return [OFF, red, blue, OFF]  # centre only
    return [red, red, blue, blue]


def gauge_frame(ratio: float, low: float, t: float) -> list[Color]:
    if ratio <= low and int(t * 4) % 2 == 0:
        return [POLICE_RED] * 4
    frame = []
    for zone in range(4):
        share = max(0.0, min(1.0, ratio * 4 - zone))
        color = blend((255, 30, 30), (40, 255, 90), ratio)
        frame.append(tuple(int(c * share) for c in color))
    return frame


# -------------------------------------------------------------------- main ---

def load_profile(name: str) -> dict:
    profiles = dict(PROFILES)
    if os.path.exists(USER_PROFILE_FILE):
        with open(USER_PROFILE_FILE, "r", encoding="utf-8") as handle:
            profiles.update(json.load(handle))
    if name not in profiles:
        raise SystemExit(f"Profil inconnu : {name}. Disponibles : {', '.join(sorted(profiles))}")
    return profiles[name]


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Game HUD reactive lighting (screen pixels only, no game memory).")
    parser.add_argument("--profile", default="gta5")
    parser.add_argument("--fps", type=float, default=10.0, help="Captures per second. Default: 10.")
    parser.add_argument("--calibrate", action="store_true", help="Save the captured region to a BMP and print what is detected.")
    parser.add_argument("--test-image", help="Run detection on a 24-bit BMP instead of the screen and exit.")
    parser.add_argument("--base", choices=["profile", "ambilight", "vice", "dim"], default="profile",
                        help="What to show under the HUD reaction. ambilight = dual mode: screen colors as base, "
                             "flashes on top. Default: the profile's idle look.")
    return parser.parse_args()


class AmbilightBase:
    """Screen colors under the HUD reaction: bottom 40 % of the screen averaged to 16x4 pixels,
    4 zones, saturated pixels weighted more (like the Ambilight engine)."""

    def __init__(self, capture: "RegionCapture") -> None:
        self._capture = capture
        self._colors: list[Color] = [OFF] * 4

    def frame(self, _now: float) -> list[Color]:
        from ambient_bar import boost_color

        try:
            small = self._capture.grab([0.0, 0.6, 1.0, 1.0], (16, 4))
        except OSError:
            return self._colors
        target = []
        for zone in range(4):
            total = [0.0, 0.0, 0.0]
            weight_sum = 0.0
            for x in range(zone * 4, zone * 4 + 4):
                for y in range(4):
                    pixel = small.pixel(x, y)
                    weight = 1.0 + 3.0 * (max(pixel) - min(pixel)) / 255.0
                    for i in range(3):
                        total[i] += pixel[i] * weight
                    weight_sum += weight
            average = tuple(int(c / weight_sum) for c in total)
            target.append(boost_color(average, 2.6, 0.85))
        self._colors = [blend(old, new, 0.5) for old, new in zip(self._colors, target)]
        return self._colors


def overlay(flash: list[Color], base: list[Color], under: float = 0.3) -> list[Color]:
    """Flash where it is lit, dimmed base elsewhere: the two effects stay visible together."""
    return [f if f != OFF else tuple(int(c * under) for c in b) for f, b in zip(flash, base)]


def describe(frame: Frame, profile: dict) -> str:
    if profile["kind"] == "slots":
        fills = slot_fill(frame, profile["slots"], profile["bright"])
        return f"etoiles={count_slots(frame, profile)} remplissage={[round(f, 2) for f in fills]}"
    return f"barre={bar_ratio(frame, profile):.2f}"


def main() -> int:
    args = parse_args()
    profile = load_profile(args.profile)

    if args.test_image:
        print(describe(load_bmp(args.test_image), profile))
        return 0

    capture = RegionCapture()
    if args.calibrate:
        frame = capture.grab(profile["region"])
        out = os.path.join(os.path.dirname(USER_PROFILE_FILE), f"hud_{args.profile}.bmp")
        os.makedirs(os.path.dirname(out), exist_ok=True)
        save_bmp(frame, out)
        print(f"Zone {frame.width}x{frame.height} sauvee dans {out}")
        print(describe(frame, profile))
        return 0

    from ambient_bar import AuraBarController, HID_PATH, HidApi

    stop = False

    def handle_stop(_signum, _frame) -> None:
        nonlocal stop
        stop = True

    signal.signal(signal.SIGINT, handle_stop)
    signal.signal(signal.SIGTERM, handle_stop)

    base_kind = profile.get("idle", "dim") if args.base == "profile" else args.base
    ambilight = AmbilightBase(capture) if base_kind == "ambilight" else None

    def base_frame(now: float) -> list[Color]:
        return ambilight.frame(now) if ambilight else idle_frame(base_kind, now)

    history: deque[tuple[float, float]] = deque()
    delay = 1.0 / max(1.0, args.fps)
    start = time.monotonic()
    with AuraBarController(HidApi(), HID_PATH) as controller:
        print(f"HUD reactif actif ({profile['label']}). Ctrl+C pour arreter.")
        while not stop:
            now = time.monotonic() - start
            try:
                frame = capture.grab(profile["region"])
                value = count_slots(frame, profile) if profile["kind"] == "slots" else bar_ratio(frame, profile)
            except OSError:
                value = 0
            history.append((now, value))
            while history and now - history[0][0] > profile.get("hold", 0.0):
                history.popleft()

            if profile["kind"] == "slots":
                # Wanted stars blink when the police lose sight: keep the highest recent level.
                level = int(max(v for _, v in history)) if history else 0
                colors = overlay(wanted_frame(level, now), base_frame(now)) if level else base_frame(now)
            else:
                colors = overlay(gauge_frame(value, profile.get("low", 0.25), now), base_frame(now)) if value > 0.01 else base_frame(now)

            controller.apply_colors(colors)
            time.sleep(delay)

        controller.apply_colors([OFF] * 4)
    return 0


if __name__ == "__main__":
    sys.exit(main())

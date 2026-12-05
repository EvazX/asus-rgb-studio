"""Extra RGB outputs besides the ASUS light bar: OpenRGB (SDK server) and WLED (UDP).

Effects compute 4 zones; each output stretches them as a gradient over all its LEDs.

Config: %LOCALAPPDATA%\\AsusKeyboardFx\\outputs.json (or RGB_OUTPUTS_FILE), for example:
{
  "asus": true,
  "openrgb": {"enabled": true, "host": "127.0.0.1", "port": 6742, "devices": []},
  "wled": [{"host": "192.168.1.50", "leds": 60}]
}
- asus: drive the ASUS light bar (default true).
- openrgb.devices: device indexes to drive; empty = all. Needs OpenRGB running with
  "SDK Server" started (OpenRGB > SDK Server > Start server).
- wled: list of WLED controllers, with the LED count of each strip.
"""

from __future__ import annotations

import json
import os
import socket
import struct
import sys

from effects_common import DEFAULT_STATE_FILE, blend

Color = tuple[int, int, int]
CONFIG_FILE = os.environ.get(
    "RGB_OUTPUTS_FILE", os.path.join(os.path.dirname(DEFAULT_STATE_FILE), "outputs.json")
)


def load_config() -> dict:
    if not os.path.exists(CONFIG_FILE):
        return {"asus": True}
    with open(CONFIG_FILE, "r", encoding="utf-8") as handle:
        return json.load(handle)


def stretch(zones: list[Color], count: int) -> list[Color]:
    """Spread the zone colors over `count` LEDs with smooth gradients."""
    if count <= 0:
        return []
    if len(zones) == 1 or count == 1:
        return [zones[0]] * count
    result = []
    for led in range(count):
        position = led * (len(zones) - 1) / (count - 1)
        index = min(int(position), len(zones) - 2)
        result.append(blend(zones[index], zones[index + 1], position - index))
    return result


# ------------------------------------------------------------------ OpenRGB ---

class OpenRGBClient:
    """Minimal OpenRGB SDK client (protocol 0: no version negotiation needed)."""

    REQUEST_CONTROLLER_COUNT = 0
    REQUEST_CONTROLLER_DATA = 1
    SET_CLIENT_NAME = 50
    UPDATE_LEDS = 1050
    SET_CUSTOM_MODE = 1100

    def __init__(self, host: str = "127.0.0.1", port: int = 6742, devices: list[int] | None = None) -> None:
        self._socket = socket.create_connection((host, port), timeout=2.0)
        self._send(0, self.SET_CLIENT_NAME, b"ASUS RGB Studio\0")
        count = struct.unpack("<I", self._request(0, self.REQUEST_CONTROLLER_COUNT))[0]
        wanted = devices or list(range(count))
        self.devices: list[tuple[int, str, int]] = []
        for index in wanted:
            if index >= count:
                continue
            name, leds = parse_controller(self._request(index, self.REQUEST_CONTROLLER_DATA))
            if leds:
                self._send(index, self.SET_CUSTOM_MODE)
                self.devices.append((index, name, leds))

    def _send(self, device: int, packet: int, data: bytes = b"") -> None:
        self._socket.sendall(b"ORGB" + struct.pack("<III", device, packet, len(data)) + data)

    def _receive(self, size: int) -> bytes:
        chunks = b""
        while len(chunks) < size:
            chunk = self._socket.recv(size - len(chunks))
            if not chunk:
                raise ConnectionError("OpenRGB closed the connection.")
            chunks += chunk
        return chunks

    def _request(self, device: int, packet: int) -> bytes:
        self._send(device, packet)
        while True:
            magic, _device, reply, size = struct.unpack("<4sIII", self._receive(16))
            if magic != b"ORGB":
                raise ConnectionError("Unexpected OpenRGB reply.")
            data = self._receive(size)
            if reply == packet:
                return data

    def send(self, zones: list[Color]) -> None:
        for index, _name, leds in self.devices:
            colors = stretch(zones, leds)
            body = struct.pack("<H", len(colors)) + b"".join(struct.pack("<BBBx", *c) for c in colors)
            self._send(index, self.UPDATE_LEDS, struct.pack("<I", 4 + len(body)) + body)

    def close(self) -> None:
        try:
            self._socket.close()
        except OSError:
            pass


def parse_controller(data: bytes) -> tuple[str, int]:
    """Return (name, LED count) from a protocol-0 controller data block."""
    offset = 4 + 4  # data size, device type

    def string() -> str:
        nonlocal offset
        length = struct.unpack_from("<H", data, offset)[0]
        value = data[offset + 2:offset + 2 + length].rstrip(b"\0").decode("utf-8", "replace")
        offset += 2 + length
        return value

    def take(fmt: str):
        nonlocal offset
        values = struct.unpack_from(fmt, data, offset)
        offset += struct.calcsize(fmt)
        return values

    name = string()
    for _ in range(4):  # description, version, serial, location
        string()
    mode_count, _active = take("<Hi")
    for _ in range(mode_count):
        string()
        take("<iIIIIIIII")  # value, flags, speed min/max, colors min/max, speed, direction, color mode
        color_count = take("<H")[0]
        offset += color_count * 4
    zone_count = take("<H")[0]
    for _ in range(zone_count):
        string()
        take("<iIII")  # type, leds min/max/count
        matrix_size = take("<H")[0]
        offset += matrix_size
    led_count = take("<H")[0]
    return name, led_count


# --------------------------------------------------------------------- WLED ---

class WledOutput:
    """WLED realtime UDP (DRGB, port 21324). WLED goes back to its own effect 2 s after the last frame."""

    def __init__(self, host: str, leds: int, port: int = 21324) -> None:
        self._target = (host, port)
        self._leds = max(1, min(490, int(leds)))  # DRGB limit
        self._socket = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)

    def send(self, zones: list[Color]) -> None:
        payload = bytearray([2, 2])
        for color in stretch(zones, self._leds):
            payload.extend(color)
        self._socket.sendto(bytes(payload), self._target)

    def close(self) -> None:
        self._socket.close()


def open_extra_outputs(config: dict) -> list:
    outputs: list = []
    openrgb = config.get("openrgb") or {}
    if openrgb.get("enabled"):
        try:
            client = OpenRGBClient(openrgb.get("host", "127.0.0.1"), int(openrgb.get("port", 6742)), openrgb.get("devices"))
            print("OpenRGB: " + ", ".join(f"{name} ({leds} LED)" for _, name, leds in client.devices), file=sys.stderr)
            outputs.append(client)
        except (OSError, ConnectionError, struct.error) as error:
            print(f"OpenRGB unavailable: {error}", file=sys.stderr)
    for strip in config.get("wled") or []:
        try:
            outputs.append(WledOutput(strip["host"], strip.get("leds", 30), int(strip.get("port", 21324))))
        except (OSError, KeyError) as error:
            print(f"WLED output skipped: {error}", file=sys.stderr)
    return outputs

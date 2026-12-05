"""Vice Beach: neon sunset over the ocean, inspired by GTA VI.

The light bar drifts between hot pink, orange, gold and lagoon teal. Every
--wanted-every seconds, a short red/blue "wanted level" flash crosses the bar.
"""

import argparse
import math
import signal
import time

from ambient_bar import AuraBarController, HID_PATH, HidApi
from effects_common import blend

SUNSET = [
    (255, 46, 136),   # hot pink
    (255, 120, 50),   # orange
    (255, 200, 87),   # gold
    (25, 211, 197),   # lagoon teal
    (110, 40, 160),   # dusk purple
]
WANTED_RED = (255, 20, 40)
WANTED_BLUE = (20, 70, 255)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Vice Beach (GTA VI inspired) effect for the ASUS light bar.")
    parser.add_argument("--speed", type=float, default=0.06, help="Seconds per frame. Default: 0.06.")
    parser.add_argument("--wanted-every", type=float, default=18.0, help="Seconds between wanted flashes, 0 to disable. Default: 18.")
    return parser.parse_args()


def sunset_at(position: float) -> tuple[int, int, int]:
    position %= len(SUNSET)
    index = int(position)
    return blend(SUNSET[index], SUNSET[(index + 1) % len(SUNSET)], position - index)


def make_frame(t: float, wanted_every: float) -> list[tuple[int, int, int]]:
    if wanted_every > 0:
        phase = t % wanted_every
        if phase < 1.6:
            red_left = int(phase * 6) % 2 == 0
            off = (0, 0, 0)
            return [WANTED_RED, WANTED_RED, off, off] if red_left else [off, off, WANTED_BLUE, WANTED_BLUE]

    drift = t * 0.18
    swell = 0.78 + 0.22 * math.sin(t * 0.9)
    frame = []
    for zone in range(4):
        color = sunset_at(drift + zone * 0.55)
        frame.append(tuple(int(channel * swell) for channel in color))
    return frame


def main() -> int:
    args = parse_args()
    stop = False

    def handle_stop(_signum, _frame) -> None:
        nonlocal stop
        stop = True

    signal.signal(signal.SIGINT, handle_stop)
    signal.signal(signal.SIGTERM, handle_stop)

    hid_api = HidApi()
    with AuraBarController(hid_api, HID_PATH) as controller:
        print("Vice Beach active. Press Ctrl+C to stop.")
        start = time.monotonic()
        while not stop:
            controller.apply_colors(make_frame(time.monotonic() - start, args.wanted_every))
            time.sleep(max(0.03, args.speed))

        controller.apply_colors([(0, 0, 0)] * 4)

    return 0


if __name__ == "__main__":
    raise SystemExit(main())

"""Game themes: one palette and one motion per game, all in a single script.

  python game_theme.py --theme valorant
  python game_theme.py --list

Motions:
  drift  - the palette slides slowly along the bar
  split  - two team colors, left vs right, breathing in turn
  pulse  - base color breathing, short accent spike now and then
  ember  - warm flickering glow
  glitch - neon gradient that shimmers, with short digital glitch bursts
Add a theme: copy an entry of THEMES. Keep the same name in rgb-control-ui (EffectCatalog).
"""

from __future__ import annotations

import argparse
import math
import random
import signal
import sys
import time

from effects_common import blend

Color = tuple[int, int, int]


def rgb(value: str) -> Color:
    value = value.lstrip("#")
    return int(value[0:2], 16), int(value[2:4], 16), int(value[4:6], 16)


THEMES: dict[str, dict] = {
    # name: palette, motion, speed factor, game it is meant for (informative)
    "cyberpunk":  {"palette": ["#fcee0a", "#02d7f2", "#ff003c", "#1a0a2e"], "motion": "glitch", "speed": 1.0, "game": "Cyberpunk 2077"},
    "festival":   {"palette": ["#ff2d95", "#ff8a00", "#00d4ff", "#7c3aed"], "motion": "drift", "speed": 1.4, "game": "Forza Horizon, Overwatch 2"},
    "overworld":  {"palette": ["#5fbf3a", "#8b5a2b", "#7ec8ff", "#3a7d24"], "motion": "drift", "speed": 0.6, "game": "Minecraft"},
    "red-strike": {"palette": ["#ff4655", "#0f1923", "#ece8e1", "#ff4655"], "motion": "pulse", "speed": 1.0, "game": "Valorant, Apex Legends"},
    "hextech":    {"palette": ["#c8aa6e", "#0ac8b9", "#005a82", "#f0e6d2"], "motion": "drift", "speed": 0.8, "game": "League of Legends"},
    "team-split": {"palette": ["#ff8a00", "#1e7bff"], "motion": "split", "speed": 1.0, "game": "Counter-Strike 2, Rocket League"},
    "erdtree":    {"palette": ["#ffcc4d", "#c9851a", "#fff1b8", "#5a3a0a"], "motion": "ember", "speed": 0.7, "game": "Elden Ring"},
}


def drift(palette: list[Color], t: float) -> list[Color]:
    frame = []
    for zone in range(4):
        position = (t * 0.22 + zone * 0.6) % len(palette)
        index = int(position)
        frame.append(blend(palette[index], palette[(index + 1) % len(palette)], position - index))
    return frame


def split(palette: list[Color], t: float) -> list[Color]:
    left, right = palette[0], palette[1 % len(palette)]
    wave = (math.sin(t * 1.6) + 1) / 2
    def dim(color: Color, level: float) -> Color:
        return tuple(int(c * level) for c in color)
    return [dim(left, 0.45 + 0.55 * wave)] * 2 + [dim(right, 1.0 - 0.55 * wave)] * 2


def pulse(palette: list[Color], t: float) -> list[Color]:
    base, accent = palette[0], palette[2 % len(palette)]
    breath = 0.45 + 0.55 * (math.sin(t * 2.2) + 1) / 2
    spike = (t % 5.0) < 0.25
    frame = []
    for zone in range(4):
        if spike and zone in (1, 2):
            frame.append(accent)
        else:
            color = blend(base, palette[(zone % (len(palette) - 1)) + 1], 0.25 if zone % 2 else 0.0)
            frame.append(tuple(int(c * breath) for c in color))
    return frame


def ember(palette: list[Color], t: float, rng: random.Random) -> list[Color]:
    frame = []
    for zone in range(4):
        flicker = 0.55 + 0.35 * (math.sin(t * 3.1 + zone * 1.7) + 1) / 2 + rng.uniform(-0.08, 0.08)
        color = blend(palette[1], palette[0], (math.sin(t * 0.7 + zone) + 1) / 2)
        if rng.random() < 0.015:
            color = palette[2]
        frame.append(tuple(max(0, min(255, int(c * flicker))) for c in color))
    return frame


def glitch(palette: list[Color], t: float) -> list[Color]:
    """Night City: yellow to cyan neon that shimmers; every ~3.5 s a 0.3 s burst of red/cyan slices."""
    yellow, cyan, red, dark = palette[0], palette[1], palette[2], palette[3]
    cycle = t % 3.5
    if cycle < 0.3:
        step = int(cycle * 20)  # changes every 50 ms during the burst
        pattern = [(step * 7 + zone * 3) % 5 for zone in range(4)]
        return [(red, cyan, dark, yellow, red)[k] for k in pattern]
    # Distinct neon zones (never blended: yellow + cyan would give green). The pattern shifts every
    # 2 s with a quick dip to black, and each zone buzzes slightly like a neon tube.
    pattern = [yellow, yellow, cyan, yellow]
    shift = int(t / 2.0)
    edge = min(t % 2.0, 2.0 - t % 2.0)
    fade = min(1.0, edge * 6)
    frame = []
    for zone in range(4):
        color = pattern[(zone + shift) % 4]
        buzz = 0.82 + 0.18 * (math.sin(t * 9.0 + zone * 2.1) + 1) / 2
        frame.append(tuple(int(c * buzz * fade) for c in color))
    return frame


def make_frame(theme: dict, t: float, rng: random.Random) -> list[Color]:
    palette = [rgb(c) for c in theme["palette"]]
    t *= theme.get("speed", 1.0)
    motion = theme["motion"]
    if motion == "split":
        return split(palette, t)
    if motion == "pulse":
        return pulse(palette, t)
    if motion == "glitch":
        return glitch(palette, t)
    if motion == "ember":
        return ember(palette, t, rng)
    return drift(palette, t)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Game color themes for the ASUS light bar and other outputs.")
    parser.add_argument("--theme", default="festival")
    parser.add_argument("--fps", type=float, default=20.0)
    parser.add_argument("--list", action="store_true", help="List the themes and exit.")
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    if args.list:
        for name, theme in THEMES.items():
            print(f"{name:12} {theme['motion']:6} {theme['game']}")
        return 0
    if args.theme not in THEMES:
        print(f"Theme inconnu : {args.theme}. Voir --list.", file=sys.stderr)
        return 2

    from ambient_bar import AuraBarController, HID_PATH, HidApi

    theme = THEMES[args.theme]
    rng = random.Random()
    stop = False

    def handle_stop(_signum, _frame) -> None:
        nonlocal stop
        stop = True

    signal.signal(signal.SIGINT, handle_stop)
    signal.signal(signal.SIGTERM, handle_stop)

    delay = 1.0 / max(1.0, args.fps)
    start = time.monotonic()
    with AuraBarController(HidApi(), HID_PATH) as controller:
        print(f"Theme {args.theme} ({theme['game']}) actif. Ctrl+C pour arreter.")
        while not stop:
            controller.apply_colors(make_frame(theme, time.monotonic() - start, rng))
            time.sleep(delay)
        controller.apply_colors([(0, 0, 0)] * 4)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

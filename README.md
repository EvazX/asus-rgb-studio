<div align="center">

# ASUS RGB Studio

**Keyboard FX · Ambilight · Game themes · OpenRGB / WLED**

Custom keyboard effects and Ambilight lighting for ASUS Aura laptops, and for any RGB setup through OpenRGB or WLED.

**English** · [Français](./README.fr.md)

[![Latest release](https://img.shields.io/github/v/release/EvazX/asus-rgb-studio?label=release&color=7c3aed)](https://github.com/EvazX/asus-rgb-studio/releases/latest)
![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4)
![.NET 8](https://img.shields.io/badge/.NET-8-512bd4)
![Python](https://img.shields.io/badge/Python-3.9%2B-3776ab)

![ASUS RGB Studio interface](./docs/interface.png)

</div>

## Why

Armoury Crate ships a handful of static presets. ASUS RGB Studio adds effects you actually notice: a real Ambilight that mirrors your screen on the light bar, audio-reactive lighting, handcrafted moods, and game themes that start by themselves when you launch the game.

## Features

| | |
|---|---|
| **Live** | `Daily Mirror`, `Mirror`, `Cinema Glow` (screen colors on the light bar) and `Audio Pulse` (follows what you hear). Native C# engines, auto-reconnect after sleep. |
| **Classics & moods** | `K2000`, `Police`, `Prism Flow`, `Stack Fall`, `Neon Comet`, `Matrix Rain`, `Lava Wave`, `Aurora Drift`, `Deep Ocean`, `Storm Mode`. |
| **Game themes** | Cyberpunk 2077, GTA (Vice Beach, Wanted), Forza / Overwatch, Minecraft, Valorant / Apex, League of Legends, CS2 / Rocket League, Elden Ring, Call of Duty, Red Dead Redemption, Watch Dogs. Each one switches on when its game starts. |
| **GTA Wanted (dual mode)** | Ambilight as the base, police red/blue flashes on top as soon as wanted stars appear, faster with each star. |
| **Any RGB hardware** | OpenRGB (motherboards, RAM, GPUs, keyboards, mice) and WLED (Wi-Fi LED strips). |
| **Control app** | Glass flyout with live keyboard preview, favorites (★), global intensity, test pattern, start with Windows. |

## Install

Open PowerShell and run:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force; irm https://raw.githubusercontent.com/EvazX/asus-rgb-studio/master/install.ps1 | iex
```

The installer downloads the latest release into `%LOCALAPPDATA%\AsusKeyboardFx`, creates shortcuts and launches the app.

If your terminal blocks it:

```powershell
$u='https://raw.githubusercontent.com/EvazX/asus-rgb-studio/master/install.ps1'; $f="$env:TEMP\asus-keyboard-fx-install.ps1"; Invoke-WebRequest $u -OutFile $f; powershell -ExecutionPolicy Bypass -File $f
```

### Requirements

- Windows 10 or 11
- Python 3.9+ in `PATH` (most keyboard effects are Python scripts)
- For the ASUS light bar: an Aura-compatible laptop (developed on the `G513QY` family) and `hidapi.dll`, looked up in this order: `ASUS_HIDAPI_DLL`, next to the app, the install folder, then `C:\Program Files\OpenRGB\hidapi.dll`

The light bar is detected automatically (VID `0B05`, PID `1866`, collection `Col05`). If your model differs, the error message lists the ASUS HID devices found: set `ASUS_HID_PATH` to the right one.

## Other RGB hardware (OpenRGB, WLED)

Every effect, including the C# Ambilight and audio engines, can drive other lights. Create `%LOCALAPPDATA%\AsusKeyboardFx\outputs.json`:

```json
{
  "asus": true,
  "openrgb": {"enabled": true, "host": "127.0.0.1", "port": 6742, "devices": []},
  "wled": [{"host": "192.168.1.50", "leds": 60}]
}
```

- **OpenRGB**: start OpenRGB, then *SDK Server > Start server*. Empty `devices` = all devices.
- **WLED**: LED strips driven by an ESP32/ESP8266 over Wi-Fi. Give the IP and the LED count.
- `"asus": false` on a PC without the ASUS light bar.

The 4 effect zones are stretched as a gradient over every LED.

## Game HUD mode (Wanted Level)

`game_hud.py` watches the small screen area where a game draws a HUD element (wanted stars, health bar) and drives the lights from it.

- **Not a cheat**: it only copies pixels already on screen, like a screenshot. No memory reading, no injection, no DirectX hook, no input.
- Play in windowed or borderless mode: exclusive fullscreen usually captures black.
- Calibrate once in game: `python game_hud.py --profile gta5 --calibrate` saves the captured area to `%LOCALAPPDATA%\AsusKeyboardFx\hud_gta5.bmp` and prints the stars found. Adjust the region in `%LOCALAPPDATA%\AsusKeyboardFx\hud_profiles.json` if needed.
- Other games: add a profile of kind `slots` (icons) or `bar` (gauge). `--base vice` uses the Vice Beach colors instead of Ambilight.

## For developers

```text
rgb-control-ui/   WinForms control app (effect catalog, game detection)
csharp-ambient/   Ambilight / mirror engine (C#)
csharp-audio/     audio-reactive engine (C#)
shared/           OpenRGB + WLED outputs for the C# engines
*.py              effect scripts, game themes, HUD reader
```

From the repository folder:

```powershell
dotnet run -c Release --project .\rgb-control-ui
```

```powershell
powershell -ExecutionPolicy Bypass -File .\build_release.ps1
```

```powershell
powershell -ExecutionPolicy Bypass -File .\publish_release_asset.ps1 -Version v0.1.4
```

`clean_project.ps1` lists rebuildable clutter (`bin/`, `obj/`, `__pycache__/`); add `-Apply` to delete it, `-IncludeReleases` to also remove `dist/` and `release/`.

## Status

An enthusiast tool, not an official ASUS utility. It works best when the ASUS lighting services are healthy and only one program drives the LEDs at a time. Some models may react differently: if the official lighting stack is already broken, repair it first (`repair_asus_rgb.ps1`).

## Roadmap

- Corsair keyboards and controllers
- More native C# effect ports
- More game HUD profiles

## Support

If you like the project, see [`SUPPORT.md`](./SUPPORT.md).

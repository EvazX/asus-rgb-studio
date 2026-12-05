# ASUS Keyboard FX + Ambilight

Custom keyboard effects and Ambilight-style lighting for ASUS laptops, built around a lightweight Windows app and a set of effect engines for the `ASUS G513QY` family and similar Aura-compatible setups.

This project exists because the default ASUS / Armoury Crate experience can feel limiting for advanced effects. The goal here is simple: keep hardware control practical, add better-looking keyboard effects, and bring real Ambilight / mirror-style modes into a cleaner daily-use interface.

## Install in one command

Open PowerShell and run:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force; irm https://raw.githubusercontent.com/EvazX/asus-rgb-studio/master/install.ps1 | iex
```

The installer downloads the latest GitHub Release, installs it in `%LOCALAPPDATA%\AsusKeyboardFx`, creates shortcuts, and launches the app.

If your terminal blocks that command, run this fallback:

```powershell
$u='https://raw.githubusercontent.com/EvazX/asus-rgb-studio/master/install.ps1'; $f="$env:TEMP\asus-keyboard-fx-install.ps1"; Invoke-WebRequest $u -OutFile $f; powershell -ExecutionPolicy Bypass -File $f
```

![GitHub preview](./docs/github-preview.svg)

## What it does

- Runs custom keyboard RGB effects and light bar effects
- Includes a compact right-side Windows control panel
- Provides live previews for each effect
- Stores a global intensity value and applies it live
- Watches the running effect process and restarts it if it dies
- Prevents duplicate app instances from fighting over the LEDs
- Includes Ambilight / mirror / audio-reactive modes plus handcrafted presets

## Current highlights

- New glass interface: now-playing card with keyboard preview, animated effect grid, favorites (★)
- Live: `Daily Mirror`, `Mirror`, `Cinema Glow`, `Audio Pulse`
- Classics and moods: `K2000`, `Police`, `Prism Flow`, `Stack Fall`, `Neon Comet`, `Matrix Rain`, `Lava Wave`, `Aurora Drift`, `Deep Ocean`, `Storm Mode`
- Game themes that start with their game: Cyberpunk 2077, GTA (Vice Beach, Wanted dual mode), Forza / Overwatch, Minecraft, Valorant / Apex, League of Legends, CS2 / Rocket League, Elden Ring, Call of Duty, Red Dead Redemption, Watch Dogs
- GTA Wanted: Ambilight with police flashes when wanted stars show (screen reading only)
- Other RGB hardware through OpenRGB and WLED

## Designed for

- ASUS laptops with Aura-compatible keyboard / light bar behavior
- people who want visible keyboard effects, not just static presets
- users who want Ambilight-style lighting without relying only on Armoury Crate

## Project structure

- [`rgb-control-ui/`](./rgb-control-ui)  
  Windows Forms app used as the main control surface
- [`csharp-ambient/`](./csharp-ambient)  
  C# ambient / mirror engine
- [`csharp-audio/`](./csharp-audio)  
  C# audio-reactive engine
- `*.py` effect scripts  
  Custom effect library and hardware experiments
- [`test_patterns.html`](./test_patterns.html)  
  Local pattern page for visual tuning and testing

## Running the app

Requirements:

- Windows
- An ASUS Aura-compatible laptop setup
- Python 3.9+ in `PATH` (most keyboard effects are Python scripts)
- `hidapi.dll`, looked up in this order: `ASUS_HIDAPI_DLL`, next to the app/scripts, the install folder, then `C:\Program Files\OpenRGB\hidapi.dll`

The light-bar device is detected automatically (ASUS VID `0B05`, PID `1866`, collection `Col05`).
If your model exposes it differently, the error message lists the ASUS HID devices found; set `ASUS_HID_PATH` to the right one.
The shared intensity file defaults to `%LOCALAPPDATA%\AsusKeyboardFx\rgb_intensity.txt` (override with `RGB_STATE_FILE`).

Packaged release:

```powershell
.\START_ASUS_KEYBOARD_FX.cmd
```

Local development run:

```powershell
cd D:\_Projets_Codex\02_Archives_Techniques\asus-ambient-led\rgb-control-ui
dotnet run -c Release
```

Daily Ambilight / mirror profile:

```powershell
cd D:\asus-ambient-led
.\START_DAILY_AMBILIGHT.cmd
```

The daily profile is also the default for the native engine:

```powershell
dotnet .\csharp-ambient\bin\Release\net8.0-windows\AmbientBar.dll
```

It runs full-screen mirror sampling at a conservative update rate, with smoothing and automatic HID reconnect after Windows sleep/resume. Optional profiles are available with `--profile gaming` and `--profile cinema`.

Build:

```powershell
cd D:\_Projets_Codex\02_Archives_Techniques\asus-ambient-led
powershell -ExecutionPolicy Bypass -File .\build_release.ps1
```

Publish the ZIP to GitHub Releases:

```powershell
powershell -ExecutionPolicy Bypass -File .\publish_release_asset.ps1 -Version v0.1.4
```

Clean local build clutter:

```powershell
cd D:\asus-ambient-led
powershell -ExecutionPolicy Bypass -File .\clean_project.ps1
```

By default this only shows what would be removed. Add `-Apply` to delete rebuildable artifacts such as `bin/`, `obj/`, `__pycache__/`, and local runtime state files. Add `-IncludeReleases` only if you also want to remove `dist/` and `release/`.

## Other RGB hardware (OpenRGB, WLED)

Every effect can also drive other lights. Create `%LOCALAPPDATA%\AsusKeyboardFx\outputs.json`:

```json
{
  "asus": true,
  "openrgb": {"enabled": true, "host": "127.0.0.1", "port": 6742, "devices": []},
  "wled": [{"host": "192.168.1.50", "leds": 60}]
}
```

- **OpenRGB**: motherboards, RAM, GPUs, keyboards and mice from most brands. Start OpenRGB, then *SDK Server > Start server*. `devices` empty = all devices.
- **WLED**: LED strips driven by an ESP32/ESP8266 over Wi-Fi. Give the IP and LED count.
- Set `"asus": false` on a PC without the ASUS light bar.

All effects, including the C# Ambilight and audio engines, use this file. The 4 effect zones are stretched as a gradient over every LED.

## Game HUD mode (Wanted Level)

`game_hud.py` reads a small part of the screen where a game draws a HUD element and drives the lights from it. The **Wanted Level** effect is a dual mode for GTA: Ambilight (screen colors) as the base, and police red/blue flashes on top as soon as wanted stars appear, faster with each star. `--base vice` uses the Vice Beach colors instead of Ambilight.

- It only copies pixels already shown on screen, like a screenshot. It does not read game memory, inject anything, hook DirectX or send input: it gives no gameplay advantage.
- Run the game in windowed or borderless mode: exclusive fullscreen usually captures black.
- Calibrate once in game: `python game_hud.py --profile gta5 --calibrate` saves the captured area to `%LOCALAPPDATA%\AsusKeyboardFx\hud_gta5.bmp` and prints the detected stars. Adjust the region in `%LOCALAPPDATA%\AsusKeyboardFx\hud_profiles.json` if needed (same keys as `PROFILES` in `game_hud.py`). Other games: add a profile of kind `slots` (icons) or `bar` (health/fuel bar).

## Status

This project is an enthusiast tool, not an official ASUS utility.

It works best when:

- ASUS lighting services are healthy
- only one RGB controller is driving the device at a time
- the laptop model behaves similarly to the hardware tested during development

## Important note

This project interacts with proprietary ASUS lighting behavior. Some models may react differently. If the official ASUS lighting stack is already unstable, repair that first before using custom effects.

## Roadmap

- More polished Fluent-style UI
- Better effect categorization and favorites
- More native C# effect ports
- Cinema mode
- FPS mode
- Better hardware mapping for keyboards with richer internal interpolation

## Interface preview

The repository already includes a product preview in [`docs/github-preview.svg`](./docs/github-preview.svg).  
A real interface screenshot and demo video can be added later in the same `docs/` folder.

## Support the project

If you like the project and want to support future improvements, see [`SUPPORT.md`](./SUPPORT.md).

## French pitch

A ready-to-share French presentation is available in [`PRESENTATION_FR.md`](./PRESENTATION_FR.md).

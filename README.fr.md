<div align="center">

# ASUS RGB Studio

**Effets clavier · Ambilight · Thèmes de jeux · OpenRGB / WLED**

Des effets clavier et un vrai Ambilight pour les portables ASUS Aura, et pour tout éclairage RGB via OpenRGB ou WLED.

[English](./README.md) · **Français**

[![Dernière version](https://img.shields.io/github/v/release/EvazX/asus-rgb-studio?label=version&color=7c3aed)](https://github.com/EvazX/asus-rgb-studio/releases/latest)
![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4)
![.NET 8](https://img.shields.io/badge/.NET-8-512bd4)
![Python](https://img.shields.io/badge/Python-3.9%2B-3776ab)

![Interface d'ASUS RGB Studio](./docs/interface.png)

</div>

## Pourquoi

Armoury Crate propose quelques préréglages figés. ASUS RGB Studio ajoute des effets qu'on remarque vraiment : un Ambilight qui reprend les couleurs de l'écran sur le bandeau, un éclairage qui réagit au son, des ambiances travaillées et des thèmes de jeux qui se lancent tout seuls avec le jeu.

## Fonctions

| | |
|---|---|
| **Live** | `Daily Mirror`, `Mirror`, `Cinema Glow` (couleurs de l'écran sur le bandeau) et `Audio Pulse` (suit ce que vous écoutez). Moteurs natifs C#, reconnexion automatique après la veille. |
| **Classiques et ambiances** | `K2000`, `Police`, `Prism Flow`, `Stack Fall`, `Neon Comet`, `Matrix Rain`, `Lava Wave`, `Aurora Drift`, `Deep Ocean`, `Storm Mode`. |
| **Thèmes de jeux** | Cyberpunk 2077, GTA (Vice Beach, Wanted), Forza / Overwatch, Minecraft, Valorant / Apex, League of Legends, CS2 / Rocket League, Elden Ring, Call of Duty, Red Dead Redemption, Watch Dogs. Chacun s'active quand son jeu démarre. |
| **GTA Wanted (mode double)** | Ambilight en fond, flashs de police rouge/bleu par-dessus dès que les étoiles de recherche apparaissent, plus rapides à chaque étoile. |
| **Tout matériel RGB** | OpenRGB (cartes mères, RAM, cartes graphiques, claviers, souris) et WLED (rubans LED Wi-Fi). |
| **Application** | Panneau translucide avec aperçu du clavier en direct, favoris (★), intensité globale, mire de test, démarrage avec Windows. |

## Installation

Ouvrez PowerShell et lancez :

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force; irm https://raw.githubusercontent.com/EvazX/asus-rgb-studio/master/install.ps1 | iex
```

L'installeur télécharge la dernière version dans `%LOCALAPPDATA%\AsusKeyboardFx`, crée les raccourcis et lance l'application.

Si le terminal bloque la commande :

```powershell
$u='https://raw.githubusercontent.com/EvazX/asus-rgb-studio/master/install.ps1'; $f="$env:TEMP\asus-keyboard-fx-install.ps1"; Invoke-WebRequest $u -OutFile $f; powershell -ExecutionPolicy Bypass -File $f
```

### Prérequis

- Windows 10 ou 11
- Python 3.9+ dans le `PATH` (la plupart des effets clavier sont des scripts Python)
- Pour le bandeau ASUS : un portable compatible Aura (développé sur la famille `G513QY`) et `hidapi.dll`, cherché dans cet ordre : `ASUS_HIDAPI_DLL`, à côté de l'application, le dossier d'installation, puis `C:\Program Files\OpenRGB\hidapi.dll`

Le bandeau est détecté automatiquement (VID `0B05`, PID `1866`, collection `Col05`). Si votre modèle diffère, le message d'erreur liste les périphériques HID ASUS trouvés : indiquez le bon dans `ASUS_HID_PATH`.

## Autre matériel RGB (OpenRGB, WLED)

Tous les effets, y compris les moteurs C# Ambilight et audio, peuvent piloter d'autres lumières. Créez `%LOCALAPPDATA%\AsusKeyboardFx\outputs.json` :

```json
{
  "asus": true,
  "openrgb": {"enabled": true, "host": "127.0.0.1", "port": 6742, "devices": []},
  "wled": [{"host": "192.168.1.50", "leds": 60}]
}
```

- **OpenRGB** : lancez OpenRGB, puis *SDK Server > Start server*. `devices` vide = tous les périphériques.
- **WLED** : rubans LED pilotés par un ESP32/ESP8266 en Wi-Fi. Indiquez l'IP et le nombre de LED.
- `"asus": false` sur un PC sans bandeau ASUS.

Les 4 zones d'effet sont étirées en dégradé sur toutes les LED.

## Mode HUD de jeu (Wanted Level)

`game_hud.py` surveille la petite zone de l'écran où le jeu dessine un élément du HUD (étoiles de recherche, barre de vie) et pilote les lumières en fonction.

- **Pas de triche** : il copie seulement des pixels déjà affichés, comme une capture d'écran. Aucune lecture mémoire, aucune injection, aucun hook DirectX, aucune entrée envoyée.
- Jouez en fenêtré ou sans bordure : le plein écran exclusif donne en général une capture noire.
- Calibrez une fois en jeu : `python game_hud.py --profile gta5 --calibrate` enregistre la zone capturée dans `%LOCALAPPDATA%\AsusKeyboardFx\hud_gta5.bmp` et affiche les étoiles trouvées. Ajustez la zone dans `%LOCALAPPDATA%\AsusKeyboardFx\hud_profiles.json` si besoin.
- Autres jeux : ajoutez un profil de type `slots` (icônes) ou `bar` (jauge). `--base vice` remplace l'Ambilight par les couleurs Vice Beach.

## Pour les développeurs

```text
rgb-control-ui/   application WinForms (catalogue d'effets, détection des jeux)
csharp-ambient/   moteur Ambilight / miroir (C#)
csharp-audio/     moteur réactif au son (C#)
shared/           sorties OpenRGB + WLED des moteurs C#
*.py              scripts d'effets, thèmes de jeux, lecteur de HUD
```

Depuis le dossier du dépôt :

```powershell
dotnet run -c Release --project .\rgb-control-ui
```

```powershell
powershell -ExecutionPolicy Bypass -File .\build_release.ps1
```

```powershell
powershell -ExecutionPolicy Bypass -File .\publish_release_asset.ps1 -Version v0.1.4
```

`clean_project.ps1` liste ce qui peut être reconstruit (`bin/`, `obj/`, `__pycache__/`) ; ajoutez `-Apply` pour le supprimer, `-IncludeReleases` pour retirer aussi `dist/` et `release/`.

## État

Un outil de passionné, pas un utilitaire officiel ASUS. Il fonctionne au mieux quand les services d'éclairage ASUS sont sains et qu'un seul programme pilote les LED. Certains modèles peuvent réagir autrement : si l'éclairage officiel est déjà cassé, réparez-le d'abord (`repair_asus_rgb.ps1`).

## Feuille de route

- Claviers et manettes Corsair
- Plus d'effets portés en C# natif
- Plus de profils HUD de jeux

## Soutenir

Si le projet vous plaît, voir [`SUPPORT.md`](./SUPPORT.md). Texte de présentation prêt à partager : [`PRESENTATION_FR.md`](./PRESENTATION_FR.md).

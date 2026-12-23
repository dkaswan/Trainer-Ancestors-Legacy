# Trainer - Ancestors Legacy

Single-player / Skirmish trainer for **Ancestors Legacy** (`Anc-Win64-Shipping.exe`, Steam AppID `620590`, Unreal Engine 4.17).

## Features & Hotkeys

- **`[F1]` Freeze Resources:** Keeps Wood, Food, and Iron at `>= 99,999` (plus individual `+1k` buttons, `+10,000 All`, and `Set 99,999 All`).
- **`[F2]` No Population Cap:** Sets and freezes `CurrentSquadLimit` to your chosen value (default `99`).
- **`[F3]` God Mode:** Player squads and Heroes take `0` damage (filtered by `PlayerIndex`).
- **`[F4]` Instant Construction & Recruitment:** Multiplies player build/recruit speed by `1000x` via `GetHandicapBuildSpeed` (`bIsAI == 0`).
- **`[F5]` Instant Ability Cooldowns:** Clears ability cooldowns for player squads only.
- **`[F6]` Full Morale / No Rout:** Keeps player squads at full morale.
- **`[F7]` One-Hit Kill:** Enemy squads die in 1 hit.

## Build

Run `build.bat` (uses the built-in .NET Framework 4.x x64 C# compiler `csc.exe`):

```bat
build.bat
```

## Notes

- Intended for offline Single-Player / Skirmish play only.
- All memory patches are restored cleanly on toggle OFF or when closing the trainer.
- Preferences are saved automatically to `settings.ini`.

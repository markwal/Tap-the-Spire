# Tap the Spire

`Tap the Spire` is a quality-of-life mod for **Slay the Spire 2** focused on touch-first and handheld-friendly controls.

It improves usability (tap interactions, spacing, scrolling, scaling, safe-area handling) while staying close to vanilla gameplay rules.

## Features

- `CombatTap`: two-tap card play flow for combat.
- Optional swipe-up targeting hand-off for targeted cards (`EnableTapCombatSwipeTargeting`).
- `DoubleTapConfirm`: confirmation on event options and merchant purchases.
- `FlatHandLayout`: flatter, readable hand layout with tunable card scaling.
- `MerchantScroll`: scrollable merchant carpet when content overflows.
- `UiScale`: run-wide UI scale with room-specific counter-scaling where needed.
- `SafeArea`: margins for top bar, relic area, and combat piles.
- `CombatCreatureOffset`: vertical creature offset in combat.
- Pause-menu settings scrollbar alignment fix.
- Optional debug logging.

## Requirements

- Slay the Spire 2 (Windows).
- .NET SDK 9.0 (for local builds).
- Game files available for references:
  - `sts2.dll`
  - `0Harmony.dll`
  - `GodotSharp.dll`

## Installation (Manual)

1. Create this folder if it does not exist:
   - `<Slay the Spire 2>/mods/TapTheSpire/`
2. Place these files into it:
   - `TapTheSpire.dll`
   - `TapTheSpire.json`
3. Start the game.

On first launch, a config file is created next to the DLL:

- `TapTheSpire.config.json`

## Build From Source

`TapTheSpire.csproj` already contains defaults for common Steam Windows install paths.

Example build command:

```powershell
dotnet build -c Release `
  /p:Sts2DataDir="C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2\data_sts2_windows_x86_64" `
  /p:Sts2ModsDir="C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2\mods"
```

If `Sts2ModsDir` exists, the build target copies output automatically to:

- `<Sts2ModsDir>/TapTheSpire/`

## Configuration

You can configure the mod in two ways:

1. Through in-game ModConfig (if installed).
2. By editing `TapTheSpire.config.json`.

### Config Keys (defaults)

| Key | Default | Purpose |
| --- | --- | --- |
| `EnableTapCombat` | `true` | Two-tap combat interactions. |
| `EnableTapCombatSwipeTargeting` | `false` | Swipe-up to start vanilla targeting flow. |
| `EnableDoubleTapConfirm` | `true` | Double-tap confirm for events and merchant slots. |
| `EnableFlatHandLayout` | `true` | Flat hand layout behavior. |
| `EnableArmedCardTint` | `false` | Yellow tint on currently armed card. |
| `EnableHandBottomAlign` | `true` | Keep card bottoms anchored to screen edge in flat layout. |
| `EnableMerchantScroll` | `true` | Vertical merchant carpet scrolling. |
| `EnableUiScaling` | `true` | Run-wide UI scaling system. |
| `UiScale` | `1.5` | Main UI scaling factor. |
| `CombatCardScale` | `1.2` | Scale for normal hand cards. |
| `CombatCardScaleActive` | `1.15` | Scale for active/raised hand card. |
| `SafeAreaMargin` | `40.0` | Horizontal safe-area margin (virtual px). |
| `CombatCreatureOffset` | `110.0` | Vertical creature offset in combat (positive = up). |
| `HandSideMargin` | `150.0` | Reserved side margin for hand layout (left + right). |
| `DebugLogging` | `false` | Enables verbose debug logs. |

## Repository Notes

- Vanilla behavior reference lives in:
  - `Ressources/STS2Decompiled/src`
- Reference files are for inspection and should not be edited for feature work.
- Runtime code is organized under:
  - `Config/`
  - `Services/`
  - `Patches/`

## Troubleshooting

- Build error: missing `sts2.dll` / `0Harmony.dll` / `GodotSharp.dll`  
  Verify `Sts2DataDir` points to the game `data_sts2_windows_x86_64` folder.

- Settings not visible in ModConfig  
  The mod still works without ModConfig; use `TapTheSpire.config.json` directly.

- Unexpected UI behavior after updates  
  Delete `TapTheSpire.config.json` to regenerate defaults, then re-apply your settings.

## License

MIT. See [LICENSE](LICENSE).


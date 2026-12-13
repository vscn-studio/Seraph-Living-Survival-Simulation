# Seraph A Living Survival Simulation

**Seraph: A Living Survival Simulation 1.0.11** for Vintage Story **1.22.x**. Install the main mod on both the client and server. The optional debug mod is client-side and requires VSImGui 1.2.7.

[简体中文](README.md) · [Changelog](CHANGELOG.md) · [API documentation](API.md)

## Installation

Get `vsslssmod-1.0.11.zip` from this repository's `artifacts` directory. Install the main package in the `Mods` directory on the client and server. The optional `vsslssmoddebug-1.0.11.zip` package requires VSImGui 1.2.7. Keep the server and all clients on the same mod version.

Seraph runs on its own and does not require other gameplay mods. Its only required dependency is Vintage Story 1.22.x. VSImGui is required only by the optional debug package, not by the main mod.

## Compatibility

Seraph runs on the vanilla game. The mods below have optional integrations and are not dependencies. Integrations cover only the listed features and do not imply that every mod combination has been fully tested.

| Mod | Integration or status | Notes |
| --- | --- | --- |
| Cottage Industry | Water-treatment integration | Tracks water quantity and quality transfers in vats. Cottage Industry retains control of capacity, recipes, taps, and persistence. |
| Rustic Cookery | Food-nutrition integration | Reads ingredient information from supported meal servings for the nutrition simulation. |
| Real Smoke | Smoke and gas integration | Can provide smoke exposure data for pollution simulation. Seraph runs without Real Smoke. Versions 2.0.0-pre.11 and 2.0.0-pre.12 in the compatibility catalogue have not completed in-game version testing. |
| Komet | Performance-sampling integration | Optional diagnostics API with no effect on survival simulation. Version 2.0.0 in the compatibility catalogue is still marked untested. |
| Player Status HUD | Unsupported alongside Seraph | Version 1.0.1 is marked unsupported in the compatibility catalogue. Seraph includes its own body-part diagram and native character-panel integration. |

Other mods can load alongside Seraph. Whether their items or features affect nutrition, water quality, fitness, or other simulation systems depends on Seraph being able to read the corresponding vanilla properties or having a dedicated integration. “Untested” in the compatibility catalogue means that in-game verification for that mod version is incomplete. It is not a compatibility guarantee. If an integration API does not match, Seraph logs diagnostics and disables that integration. Check `/vsslssmod compat` for runtime status.

## Features

- **Nutrition and digestion** — Calories, six nutrient reserves, electrolytes, and a searchable food handbook. When glycogen is sufficient, some post-meal energy is converted to fat, producing up to 25 W of additional body heat in total.
- **Hydration and water quality** — Water absorption, contamination spread and decay, filtration, boiling, distillation, wells, and bathtub water treatment.
- **Fitness and rest** — Stamina, work fatigue, muscle training, sleep, nutritional benefits, and fatigue recovery.
- **Temperature and environment** — Sun exposure and shade, clothing, wind and rain, heat exchange in water, hypothermia, and frostbite. Frostbite risk accumulates on exposed body parts only when the ambient temperature is below 0°C. Core-temperature tooltips show recent heat production and environmental conditions.
- **Injuries and first aid** — Wounds, bleeding, bandages, pressure to stop bleeding, immunity, and disease. In combat, ordinary clothing can absorb up to 10% of remaining physical damage based on coverage and condition. Successful dodges notify both players.
- **Hygiene and pollution** — Defecation, bathing, decay pollution, and Real Smoke gas integration. Smoke grime and air pollution on the character panel use the same reading, with tooltips showing sources and changes. Soil pathogens come from manure, animals, and decaying matter, and gradually decline after the source is removed.
- **Survival fixtures** — Rope-bucket wells, hand pumps, wooden and copper bathtubs, water-treatment pots, chimneys, soap, compost, and stone-ring firepits. Copper bathtubs heat based on game time, heat-source temperature, and water volume.
- **Status interface** — The native character panel, body-part diagram, status tooltips, and a 22-chapter in-game handbook in Chinese and English. The handbook covers controls, fixtures, metric meanings, changes, and treatment.
- **Animal meat yields** — Base meat yield for vanilla animals is calculated by weight and animal group. Body condition and drop modifiers affect the final amount. Animals that drop raw meat yield at least one piece on the first harvest.

The standard temperature range for drinking and bathing is -20 to 50°C. Cold drinks may cause stomach injury, water above 60°C causes heat injury, and burns should be cooled promptly with water between -5 and 26°C.

## Controls

| Action | Key or method |
| --- | --- |
| Open character panel | `C` |
| Open in-game handbook | `H` |
| Open nutrition handbook | Meat icon in the Civilization Core menu |
| Drink from a water source | Hold `Shift + Right Mouse Button` on the source for about 3 seconds |
| Apply pressure to stop bleeding | Hold `P` |
| Rest with eyes closed | `K` |
| Defecate | `Shift + V` |
| Cancel a care action | `/vsslssmod cancel` |

Keys can be changed in the game settings. See handbook chapters 03, 05, 07, and 13 for washing, latrine, hand pump, and other operation requirements. To use a hand pump, keep both hands empty, aim at the handle, and hold the right mouse button. Place an open container under the spout to catch water.

## Commands

| Command | Purpose |
| --- | --- |
| `/vsslssmod`, `/vsslssmod check` | View your status, metrics, and activity restrictions |
| `/vsslssmod cancel` | Cancel a care action |
| `/vsslssmod drink`, `/vsslssmod pressure`, `/vsslssmod clean` | Show instructions for drinking, bleeding control, and washing |
| `/vsslssmod mode survival\|shadow\|observe` | Admin command to change simulation mode |
| `/vsslssmod compat`, `/vsslssmod probe` | Admin commands to inspect compatibility and runtime status |
| `/vsslssmod speed <multiplier>` | Show time-speed guidance. Use the vanilla `/time speed` command to change speed |
| `.vsslssmodhud` | Toggle the body-part diagram |
| `.slssdebug`, `.slsspollution` | Toggle activity debugging and pollution-range display |
| `.slssperf start\|stop\|status` | Performance sampling, 60 seconds by default |
| `.vsslssmod debug` | Open the optional debug window, or press `Ctrl + Shift + V`. Admin rights are required to change state |

## Configuration

Configuration paths are relative to the game data directory. Restart the server after manual edits. Invalid configuration is rejected and the original file is retained. Saves and configuration from older test builds are not migrated automatically.

| File | Purpose |
| --- | --- |
| `ModConfig/vsslssmod.Server.json` | Server configuration generated on first launch |
| `ModConfig/vsslssmod.Foods.json` | Optional food-data overrides. Use `assets/vsslssmod/config/foods.json` in the main package as a template |
| `assets/vsslssmod/config/compatibility.json` | Built-in compatibility catalogue for diagnostics |

Common server settings are listed below. Refer to the generated configuration file for the full set of fields.

| Field | Default | Purpose |
| --- | --- | --- |
| `Mode` | `survival` | `survival` applies physiological effects, `shadow` simulates without applying them, and `observe` does not advance the simulation |
| `EnableClinicalEffects` / `EnableMovementEffects` | `true` | Physiological and movement effects |
| `EnableSymptomVisuals` | `true` | Visual symptoms |
| `EnableGroundWaterDrinking` / `EnableMedicalActions` / `EnableDefecation` | `true` | Drinking from water sources, care actions, and defecation |
| `DrinkServingL` / `DrinkCooldownRealSeconds` | `0.25` / `3` | Serving size in liters and cooldown in real seconds |
| `DigestionGPerGameHour` | `1667` | Food digested per in-game hour, in grams |
| `Digestion.WaterMlPerHour` / `Digestion.WaterHalfLifeHours` | `2000` / `0.3333333333333333` | Hourly water absorption limit in milliliters and stomach-water half-life in hours |
| `SolarPowerWAtFullExposure` | `120` | Maximum heat absorbed in direct sunlight, reduced by sun height, block cover, and headgear shade |
| `ClothingCloByCode` / `HeadgearShadeByCode` | `{}` | Clothing insulation and headgear shade ratio (0–1), keyed by item code |
| `SurfaceWater` / `DiseaseExposure` / `Sanitation` | Objects | Natural water, disease exposure, and sanitation settings |
| `Exertion` / `ThermalAdaptation` / `Pain` / `Circulation` | Objects | Work, thermal adaptation, pain, and circulation settings |
| `TelemetryEnabled` / `CheckpointSeconds` | `false` / `30` | Telemetry toggle and save checkpoint interval in real seconds |

Addon and compatibility-mod developers can use the [API v1 reference and examples](API.md), which cover food and processing nutrition, water quality, pollution sources, clothing and environment, player status, fitness, pathogen exposure, and treatment.

## Authors and licensing

Authors: HansJack, ch4Ver, buzidao9, Zhiketangjiang2, and KitamuraEri.

Project code is licensed under the [MIT License](LICENSE). Models, icons, audio, game-derived assets, and data sources are documented in [Asset Credits](ASSET-CREDITS.md) and [Third-Party Notices](THIRD-PARTY-NOTICES). Third-party assets retain their respective licenses and notices in distributed packages. This README is not included in the release package.

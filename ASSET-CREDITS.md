# Asset Credits and Licensing

Project code and project-created assets are copyright HansJack, except where stated below. They may not be redistributed without prior written permission. Third-party assets remain subject to their original rights and licenses. Mod authors: HansJack, ch4Ver, buzidao9, Zhiketangjiang2 and KitamuraEri.

## Wildlife food web illustrations

- images/food-chain-zh-cn.svg and images/food-chain-en.svg are project-created diagrams. Their layouts, text, arrows and backgrounds are by HansJack and may not be redistributed without prior written permission.
- The embedded animal renders use the Vintage Story 1.22.8 game shapes and textures (Anego Studios), Flocks 0.22.3 assets (Dright), Primitive Survival 5.1.4 assets (SpearAndFang) and Equus: Wild Horses 2.0 1.0.6 (Shintharo12 and Freakyuser396). The animal renders include rasterized, posed, scaled and/or mirrored source models. Source shape and texture rights remain with their respective authors and are not relicensed under MIT.
- Visible species include vanilla bear, deer, wolf, fox, raccoon, hyena, hare, gazelle, sheep, goat, pig, chicken, fish, panda and the installed Flocks and Primitive Survival species, plus the installed Equus horse.
- No standalone Fancy Rat model is installed. The Flocks mouse illustrates the compatible small-rodent rule. The reference projects E:\vintagestory\Seraph Achievements and E:\vintagestory\Seraph Technology Tree informed the geometry and texture rendering approach.
- Sources were read from the local Vintage Story 1.22.8 game installation and the installed mod archives. See each original project for its notices and terms before reusing its assets.

## Models

- Oilseed cake and unstrained rendered meat use original Blockbench geometry and UV layouts. Seed oils, press mash, dry soap alkali, cracklings and simmered fish bones reuse Vintage Story item shapes. All of these items reference textures from the installed game at runtime. The Vintage Story 1.22.8 shapes and textures belong to Anego Studios.
- The six timber machine assemblies and sixteen component item models are original Blockbench geometry. The models reference Anego Studios' Vintage Story 1.22.8 textures for plain oak, debarked oak, end grain, generic and oak planks, iron plate, iron ingot, tarnished iron sheet, steel sheet, leather and rope. The game's wooden axles and angled gears, Logging Expanded and Immersive Woodworking provided visual and mechanical references.
- Timber in transit uses the installed game's and mods' item and block meshes at runtime, including Logging Expanded's branched and limbed trunk variants and Immersive Woodworking products.

- The charcoal odor absorber references the installed Vintage Story linen sack shape and both of its original textures. These assets remain the property of Anego Studios.

- Hand pump Blockbench model geometry, construction stages and component item shapes are by KitamuraEri (喜多村樱璃Eri). The handle and piston animation is by HansJack. The in-game materials reference Vintage Story textures from the installed game.

- Bathtub and its part/inventory variants: copyright Zhiketangjiang2.
- Sediment diversion pot (drainpot and pipe/inventory variants) and water purification filter pot (filterpot and inventory variant, also used by watertreatment): copyright buzidao9.
- These creators authorized use in this project; all other rights remain with them. Permissions were confirmed by the project maintainer on 2026-11-08. This is project-specific permission, not MIT relicensing. See THIRD-PARTY-NOTICES/Authorized-Models.txt; contact the creators for other uses.
- Rainwater reservoir cover, well head, well wall, chimney exhaust and copper bathtub: created by HansJack, MIT. Referenced native game models and textures, including copper and water, remain the property of their owners.

## Player inspection images

The stomach and large intestine icons in `DigestionIcons.cs` are original Cairo drawings. Visual references include the Vintage Story offhand and basket slot icons and [Stomach by Delapouite](https://game-icons.net/1x1/delapouite/stomach.html) from Game-icons.net ([CC BY 3.0](https://creativecommons.org/licenses/by/3.0/)). The mod uses its own outlines and shading and does not include those reference files.

assets/vsslssmod/textures/gui/body-player contains a generated front outline and six region masks used by the current HUD. The underlying Seraph model and skin belong to Anego Studios and are not relicensed as MIT. No player 3D shapes or original skin atlas are distributed. COPYRIGHT.txt and provenance.json in that directory retain source hashes and processing information.

## Heartbeat

assets/vsslssmod/sounds/body/heartbeat.ogg is a trimmed, faded mono excerpt of the supplied recording by Jurij (soundreality) from Pixabay. This audio remains subject to its source recording's terms and is not owned by HansJack.

Author: https://pixabay.com/users/soundreality-31074404/
Original attribution: https://pixabay.com/sound-effects//?utm_source=link-attribution&utm_medium=referral&utm_campaign=music&utm_content=137135
License summary: https://pixabay.com/service/license-summary/
Terms: https://pixabay.com/service/terms/

## Hand pump sound

assets/vsslssmod/sounds/effect/handpump.ogg contains the first second of the supplied hand pump recording and loops while the pump draws without discharging. assets/vsslssmod/sounds/effect/handpump-water.ogg contains the remaining audio and loops while water discharges. Both are format-converted copies of the supplied recording by Paweł Spychała (audiopapkin) from Pixabay. The original MP3 was converted to OGG for Vintage Story sound loading.

Author: https://pixabay.com/users/audiopapkin-14728698/?utm_source=link-attribution&utm_medium=referral&utm_campaign=music&utm_content=329811
Original attribution: https://pixabay.com/sound-effects//?utm_source=link-attribution&utm_medium=referral&utm_campaign=music&utm_content=329811
License summary: https://pixabay.com/service/license-summary/
Terms: https://pixabay.com/service/terms/

## Defecation sound

assets/vsslssmod/sounds/effect/defecation.ogg is a mono OGG conversion of the supplied liquid splash sound by Universfield from Pixabay. The source MP3 was converted to OGG for Vintage Story's spatial sound playback.

Sound Effect by <a href="https://pixabay.com/users/universfield-28281460/?utm_source=link-attribution&amp;utm_medium=referral&amp;utm_campaign=music&amp;utm_content=352472">Universfield</a> from <a href="https://pixabay.com//?utm_source=link-attribution&amp;utm_medium=referral&amp;utm_campaign=music&amp;utm_content=352472">Pixabay</a>.

## Food composition data

Food references credit USDA SR Legacy (April 2018), https://fdc.nal.usda.gov/. assets/vsslssmod/config/foods.json identifies reference foods, portions, substitutions, recipe calculations and fallbacks. The generator verifies the source archive SHA256; the downloaded archive is not redistributed. Processing retention, nutrient reserve conversions and yield calibrations are Seraph simulation parameters, not USDA measurements.

## Referenced implementation and dependencies

The sampled map-cell hover and border rendering pattern references ProspectTogether by p3t3rix and Wooza. Its copyright and full MIT terms are retained in THIRD-PARTY-NOTICES/ProspectTogether-MIT.txt.

Vintage Story, Cairo, Harmony, protobuf-net, Real Smoke and VSImGui assemblies are referenced from local installations and are not redistributed. Compatibility hooks do not imply ownership of other mods' code or resources.

## Sleep

The animated eye and floating letters are original Cairo vector drawings, inspired by the silhouette style of [Game-icons.net](https://game-icons.net/). The mod includes no SVG paths from that collection. The quiet snore in `assets/vsslssmod/sounds/body/softsnore.ogg` was synthesized for this mod from filtered noise and a modulated breath envelope. Dream views use the local game's world render at runtime.

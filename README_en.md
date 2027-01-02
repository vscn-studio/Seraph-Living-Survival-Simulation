# Seraph A Living Survival Simulation

**Seraph: A Living Survival Simulation 1.0.47** for Vintage Story **1.22.x**. Install the main mod on both the client and server. The optional debug mod is client-side and requires VSImGui 1.2.7.

[简体中文](README.md) · [Changelog](CHANGELOG.md) · [Test modpack](MODPACK.md) · [API documentation](API.md)

Earlier builds of Immersive Maps API can read cached water and air pollution levels. Newer builds have retired that callback. Pollution simulation continues independently.

Build with the adjacent Immersive Maps API project or set MapsApiProject or MapsApiDll in MSBuild to include the optional server callback. Without either, the build omits it.

## Installation

Install the main package `vsslssmod-1.0.47.zip` in the `Mods` directory on the client and server. The optional `vsslssmoddebug-1.0.47.zip` package requires VSImGui 1.2.7. Keep the server and all clients on the same mod version.

Seraph runs on its own and does not require other gameplay mods. Its only required dependency is Vintage Story 1.22.x. VSImGui is required only by the optional debug package, not by the main mod.

Install the optional `seraphstatushud-1.0.0.zip` (Seraph Status HUD) on the client to see status icons such as bleeding, drowsiness, dark adaptation and tea alertness in the upper right. The gauges, body diagram and character panel also work without it.

## Compatibility

All mods below are optional. Interface tests on Vintage Story 1.22.8 cover Potter's Wheel 1227.0.8, Herbal Infusions 1.48.2, Herbal Medicinals 1.3.0 and the listed versions of Modular Beds, Butchering, Cottage Industry, Real Smoke and Smoke and Scent. These tests cover specific features. Full modpacks still need in-game testing.

| Mod | Integration or status | Notes |
| --- | --- | --- |
| QP Chisel Tools 1.17.9 | Planing | Each hand planer or mega pantograph stroke counts as one work action. |
| Comfy Beds 0.4.2 | Bed comfort | Reads the bed’s native sleep efficiency. Sleep and wake behavior still needs testing in the full pack. |
| [Modular Beds 0.7.0](https://mods.vintagestory.at/modularbeds) | Single beds, double beds and portable mattresses | Comfort, insulation and breathability depend on the bedding on your side. Modular Beds requires Attribute Rendering Library 3.2.0. |
| Butchering 1.14.3 | Food, pollution and scent | Smoking on hooks preserves nutrition. Carcasses, offal, blood and marrow carry scent. Skinning on hooks, cutting on tables and native harvesting leave blood scent. |
| Cottage Industry 1.4.3 | Water treatment | Treading tubs, stone lagars and fermentation silos mix water by the volume received from buckets, streams and rain. Cottage Industry retains control of capacity, recipes, taps, and persistence. |
| Potter's Wheel 1227.0.8 | Pottery | Only newly filled clay voxels count as light crafting. Mechanical power halves the cost per voxel. |
| Herbal Infusions 1.32.4 / 1.34.0 / 1.48.2 | Herbal treatment | Horsetail tinctures modestly speed the recovery phase of wound infections. Horsetail poultices clean one contaminated Seraph wound and support its healing. Use the strong poultice in 1.48.2. Hover over healing rate to check the remaining duration. Non-alcoholic herbal teas temporarily reduce visual symptoms of drowsiness. |
| Herbal Medicinals 1.3.0 | Medication | Requires Herbal Infusions 1.48.2. Pain follows relief and withdrawal. Medicinals handles healing and overdose damage once. In Immunity, hover over poisoning, withdrawal, dependence or tolerance entries to see the drug family and symptoms. Internal poisoning causes no open wounds. |
| Rustic Cookery | Food-nutrition integration | Reads ingredient information from supported meal servings for the nutrition simulation. |
| Real Smoke 2.0.0 | Smoke and gases | Reads smoke exposure and integrates chimney ventilation and gas transport. Test results apply only to the stable release. |
| Smoke and Scent 2.3.2 | Firepit smoke | Connects firepit smoke exposure sampling with Seraph without double-counting. Seraph does not directly reduce satiety for smoke exposure. Other fume effects remain active. |
| Komet | Performance-sampling integration | Optional diagnostics API with no effect on survival simulation. Version 2.0.0 in the compatibility catalogue is still marked untested. |
| Player Status HUD | Unsupported alongside Seraph | Version 1.0.1 is marked unsupported in the compatibility catalogue. Seraph includes its own body-part diagram and native character-panel integration. |

See the [compatibility catalogue](assets/vsslssmod/config/compatibility.json) for more versions. “Untested” means that in-game verification for that version is incomplete. Seraph can include other mods’ items in the simulation when it can read vanilla properties or data from a dedicated integration. Use `/vsslssmod compat` in a world to check integration status.

## Features

- **Nutrition and digestion** Hover over the stomach icon to see the mass of each colored layer. The large intestine icon shows bowel load. The panel also tracks calories, six nutrient reserves and electrolytes. Use the searchable food handbook to compare foods. When glycogen is sufficient, some post-meal energy is converted to fat, producing up to 25 W of additional body heat in total.
- **Nutrition handbook** Search by name or item code while the creative inventory grid loads. With Pinyin Search enabled, search Chinese names by full pinyin, initials or a mix of pinyin and Chinese characters. Hover to inspect nutrition and left-click to open a recipe. Select a nutrient on the left and use By content, By name and Edible in the title bar.
- **Vitamin A** use is about 3.33 points per game day. A fresh carrot supplies about 1.89 points and a portion of pumpkin 1.83. Food restores twice as much below 20 points. The bonus tapers off by 40. With Butchering installed, use clean offal in pies, blood sausage or black pudding to replenish vitamin A.
- **Calcium** use is 10 points per game day. A full reserve lasts 10 days. Each 1000 mg of calcium supplies 10 points. Start with cabbage and flax grain, then add soybeans to cooked meals. Later, 500 mL of milk and two individually eaten cheddar slices supply about 10.17 points.
- **Simmered fish bones** Cook the bones from a filleted fish with 1 L of water for 350 mg of calcium. Each serving has a 1% chance of a small bone lodging in the esophagus. The pain fades over two game hours.
- **Vegetable oil** Press sunflower seeds, peanuts or soybeans for 20, 40 or 10 mL per portion respectively. Each portion also yields one oilseed cake for small or large troughs. Press eight portions of olives for 10 mL of olive oil. Cook three portions of flax flour with 1 L of water for 50 mL of linseed oil. With Cottage Industry, mill olives or flax grain before pressing. Rustic Cookery counts each bowl’s share of oil toward nutrition.
- **Rendering fat** Larger animals yield more fat based on species and weight. To render meat, fill two pot slots with 1 L of water each and the other two with one portion of raw red meat or bushmeat each. Butchering also supports two raw prime cuts. Stack two cooked batches in one crafting slot for one lump of rendered fat and three portions of edible cracklings.
- **Vegetable oil soap** Boil down 0.5 L of SLSS lye in a cooking pot to obtain dry soap alkali. Seal one portion with 120 mL of any one of the five oils above in a barrel for 12 game hours to make one bar of soap.
- **Food processing** Cooking tracks the portions of each ingredient. Water loss changes the weight and concentration of nutrients. With Long-term Food, press eight portions of chopped corn for 10 mL of oil. One serving of chips uses 20 mL of corn oil or one piece of rendered fat.
- **Specialty foods** Perfectly baked, fully filled pies with a top crust and cooked or salted pemmican restore 5% more vitamin and mineral reserves. Cheddar and mushroom pâté bars give 8% more. Blue cheese and Rustic Cookery braises thickened with roux give 10% more. Only the final dish earns a bonus. Calories stay the same.
- **Food safety** Drop intact fruit, vegetables, grains and legumes into water for a few seconds to rinse them. Cloudy water works more slowly and polluted water can contaminate the harvest. Fully bake pies and Rustic Cookery roasts, and finish cooking braises and egg dishes to clear pathogens from the ingredients. Toppings added afterwards can introduce contamination.
- **Body fat and activity** Each kg of fat above 30 kg lowers the movement cap by 2 percentage points, down to 60%. Walking, running, climbing and working take more energy as the load rises. Fat covers the extra cost.
- **Hydration and water quality** Boil fresh water early on and use a linen-lined diversion pot for wash water. A filter directly above an open bucket or barrel treats 160 L per set of media. A hand pump can supply either pot. Dropped buckets and hand-filled vessels both retain local water quality. Clean fresh water from a three-layer filter qualifies for disinfection at 85°C when the vessel tooltip shows that target. Boil other fresh water and distil salty water.
- **Fitness and rest** — Stamina, work fatigue, muscle training, sleep, nutritional benefits, and fatigue recovery. Adrenaline gradually restores stamina at 1–10% per second, up to 100%. The yellow reserve is spent first and fades within 10 seconds after adrenaline ends.
- **Temperature and environment** Wind and movement help sweat evaporate. Thick clothing and high humidity slow cooling. When the air is hotter than your skin, wind also brings in heat. Sweat output can reach 1.2 L per game hour with dry skin and adequate hydration. Sweat buildup and dehydration lower the limit. Heat warnings start at a core temperature of 39.5°C. With less than 800 mL of available water, the warning starts at 38.5°C. Fever raises this early threshold up to 39.5°C. Hover over core temperature to see recent heat sources and environmental conditions. Frostbite risk accumulates on exposed body parts only below 0°C ambient temperature.
- **Injuries and first aid** — Wounds, bleeding, bandages, pressure to stop bleeding, immunity, and disease. In combat, ordinary clothing can absorb up to 10% of remaining physical damage based on coverage and condition. Successful dodges notify both players.
- **Tracking and bait** — Carriers leave a trace every ten seconds. Wind speed, direction, barriers, mass, quantity, decay and temperature affect reach. Packs share targets and search after losing scent. Curious animals sniff carriers from a distance and wait for people to move away from food. Wild pigs generally avoid people. They can defend nearby piglets or respond when hurt or cornered. A defending pig may strike again if you stay close. Back away to let the herd disengage. Animals compete for loose meat. Armed Primitive Survival snares and deadfalls with meat show trap labels. BloodTrail bleeding and Downed decals add blood scent. Cleaning a decal clears its scent.
- **Feeding and rescue** — Wild sheep, gazelles, piglets and pandas avoid carcasses and fires. Wolf and hyena pups stay out of pack hunts. When a pack has a den and pups, its leader can carry small carcasses back in its jaws and drag heavier ones along the ground. If a steep ledge or obstacle blocks the way, the wolf releases the carcass and waits before trying again. Pups must reach the carcass and eat a portion to gain satiety. Full or tired wolves, bears and hyenas are less likely to give chase but may still pounce on nearby prey. A predator reaching carrion first consumes one real raw-meat portion nearby when available. Appetite returns over time. Animals eat one portion at a time and larger animals need more portions. With Downed, one nearby adult predator may approach a fallen player, sniff, growl and watch briefly. A nearby rescuer or moving the player interrupts the inspection. Inspection deals no damage and takes no items. With Dead installed, scavengers can feed on a fallen player's body in stages. The last bite leaves skeletal remains and drops the player's belongings nearby.
- **Migration and paths** — Deer and other seasonal animals choose routes based on season and temperature. With DesirePaths enabled and `DisableForRemoval` set to `false`, animals favor existing paths along the route and can help wear new ones.
- **Charcoal odor absorber** — Combine powdered charcoal and an empty linen sack. Place it inside a pack or container to cut that container’s scent range to 35% for one world calendar month. Stacks hold 64. Refill spent bags with powdered charcoal and merge stacks by average remaining time. Hotbar items give no protection.
- **Torches and wildlife** — Bleeding can attract wolves, bears and hyenas even if you carry no meat. Wolves and bears may attack immediately within 2 blocks, hyenas within 1.8. A lit torch in either hand or on the ground deters predators in a ring. A predator inside the inner radius of up to 2 blocks may counterattack once. Lit campfires and firepits protect the entire area, including the center. Hungry animals and those with nearby pack support may edge closer. Bears are less wary of firelight. Tap attack with a lit torch in your main hand for three seconds of stronger deterrence. Placed torches and filled holders have a weaker effect. Animals weigh your weapon, facing, movements and distance against their own courage. Calm encounters with people gradually reduce fear of firelight. Animals still avoid wildfires, lava, boiling water and other intense heat and seek a way out of dense Real Smoke plumes.
- **Smoke and ventilation** — Species, courage and hunger affect fire avoidance. Smoke warns after 30 seconds. Real Smoke supplies dose readings. Seal spoiled hides and tainted baths, wear a mask and keep flue intakes clear and outlets open to the sky. Smoke and irritants never directly drain satiety.
- **Admin inspection** — In survival mode, use `/vsslssmod scentdebug on`, select `trails` or `animals` separately, or use `off` to close. Yellow marks trails, red blood, orange meat, pink traps, purple waste, blue fires and green irritants. Large amber squares mark dens. Aim at a marker to check wind and detection range. The wind label shows where scent travels. Stock weather usually supplies only the east-west X component. Weather mods can supply the north-south Z component. During migration you can check progress on the current leg, distance remaining and migration pressure. Overhead panels show each animal’s ID, activity, target, score, appetite, courage, pack, path and cooldown automatically.
- **Indoor heating** — Light a firepit in a room the game recognizes as enclosed. Press C and check Room heat. Even at the far end of the room, the air warms up. Radiant temp rises as you approach the fire. Outdoors and under an open shelter, stay close to the fire to keep warm. With default settings, a 5 × 5 × 3 room reaches half its eventual temperature gain in half a game hour. Stone walls lose heat faster than wood. Add heat sources to warm larger rooms, up to a total gain of 18°C. Without extra ventilation, residual heat halves every 4 game hours. Chimneys carry away some heat. Keep the flue clear to prevent smoke buildup.
- **Survival fixtures** — Rope-bucket wells, hand pumps, wooden and copper bathtubs, water-treatment pots, chimneys, soap and compost. Copper bathtubs heat based on game time, heat-source temperature and water volume. Stone-ring firepits in older saves automatically become standard firepits when loaded, keeping their burn state and contents.
- **Status interface** — Press C and hover over a reading to see highlighted values, causes and practical guidance. Hover over Mobility to see which condition limits speed, how glycogen and other factors affect it, and which bonuses other mods provide. Scroll through illnesses and wounds in Immunity. Hover over an illness or symptom to trace its source. Food poisoning lists the infections involved and the food or water linked to each one. The English and Chinese in-game handbook covers gameplay tutorials, the food chain and all panel metrics.
- **Animal meat yields** — Base meat yield for vanilla animals is calculated by weight and animal group. Body condition and drop modifiers affect the final amount. Animals that drop raw meat yield at least one piece on the first harvest.

The standard temperature range for drinking and bathing is -20 to 50°C. Very cold drinks may injure the stomach, and drinking water above 60°C scalds it. These injuries affect only the stomach, causing pain and slowing digestion. Cool skin burns from hot water promptly with water between -5 and 26°C.

## Automated timber processing

Press H and open Automated timber processing. Click a frame or part to see its crafting grid. With RKN Generic Crafting, hold an ingredient and press left Alt + right-click on a flat surface. Place the materials as shown, facing the same way throughout. Leave the tool cell empty. Hold the saw, chisel, hammer or knife shown in the recipe and hold right-click to craft.

Place the frame and right-click it with one of each part. Aim at the frame to see what is missing. After fitting all parts, hold nails and strips in your main hand and a hammer in your off hand. Right-click once per joint group. The feed rack takes 2 sets, the delimber 3, the crosscut saw 4, and each conveyor, diverter or hopper 1. Each click consumes one set of nails and strips. Changing cutters preserves the fastenings.

Install the compound gears, cutter ring and knives in order. Fit the saw hoist before the bow and blade. Once the machine is empty, Ctrl + empty-hand right-click removes the cutter. Breaking the machine returns the frame and installed parts.

Line up a trunk feed rack, powered delimber and powered crosscut saw with their floor centres three blocks apart. Connect a vertical axle beneath each machine to a windmill, water wheel or animal drive. The feed rack draws trunks from a Logging Expanded storage rack touching the rear. The delimber sends sticks sideways and the saw cuts one log at a time.

Follow the wood on the rollers. Branches disappear after limbing, and the tail on the saw bed shortens with each cut. Aim at a stopped machine to check the input, output, side output and remaining logs and branches. Press H and search for “timber” for illustrated assembly steps, gearing, machine ports and watermill troubleshooting.

Leather belts turn the feed and conveyor rollers. On the delimber and crosscut saw, a 12-tooth gear drives an 8-tooth pinion through an idler. The working shaft runs at 1.5 times the input speed and draws more torque. Cutting scatters wood chips. A working speed above 2.00 produces smoke and occasional sparks at the bearing. Gear down upstream to slow it.

Extend the line with powered rollers and diverters. Right-click a diverter empty-handed to select rotating or fixed outlets. Collection hoppers receive products directly from Immersive Woodworking sawmills, debarkers and choppers. They discharge forward first, then down into storage. Ctrl + empty-hand right-click retrieves a stack. The in-game handbook covers machine footprints and port positions under Automated timber processing.

## Wildlife and the food chain

![Wildlife food web. Arrow colors identify hunter groups. Solid arrows show adult and young prey, and dashed arrows show young only](images/food-chain-en.svg)

Foxes, raccoons, eagles and owls select small prey only. The code also supports badgers, martens and other raptors in this group. Bears can select prey from every group. Wolves, hyenas and omnivores such as boars, crows and gulls can select rodents, rabbits, hares, hens, deer, gazelles, sheep, goats and horse foals. They may select juveniles from other groups. Flocks mice and fancy rats count as small prey. Mallards, fish and crabs are also small prey. Greylag geese, herons and cranes are not marked as prey. Primitive Survival's black rat snake has rat in its entity code, so it follows the small-prey rules. The pictured animals are installed examples for each diet group.

Wild animals can sprint briefly after a hit. Adult wolves, bears and hyenas prioritize their attacker even when exhausted. Only the stronger slowdown from injury or bleeding applies, including when Progressive Bleeding is installed.

The diet lists eligible targets. It does not guarantee a chase or a kill. Wild status, adult hunters, hunger, fatigue, sight, terrain and native AI affect hunting. When a predator finds a carcass, it eats a nearby raw-meat portion before searching for other food. Pandas avoid carrion and fires. Wolf packs with pups need at least two adults for a coordinated hunt. Leaders carry light kills and drag heavier ones. Pups regain satiety after they reach the meal and eat.

Base scent ranges are in blocks. Carcasses reach 60, offal 50, blood 45, raw meat 40, marrow 35, raw fish 30, rot 25 and compost 15. Wind can adjust a range from half its base to 1.5 times its base. Make a charcoal odor absorber from charcoal powder and an empty linen sack. Keep it in the same pack as raw meat to reduce the meat scent to 35% of its range. Cooked and cured meat has no raw-meat scent. The in-game H handbook page “Wildlife and the ecological food chain” covers controls, debugging, hunting and wolf packs.

[查看中文版食物网](images/food-chain-zh-cn.svg)

## Sleep and comfort

In survival you can sleep day or night, even with zero sleep pressure, fatigue and sleep debt. Claims, bed occupancy and temporal storm rules still apply.

- **Ground sleep** — Stand still and press `K` to lie down. You fall asleep after about 3 real seconds. Press `K` again, move or take damage to get up. Sit with `G` before pressing `K` to rest without joining sleep acceleration.
- **Closed eyes and dreams** — The eye, floating Zzz and dreams appear only during accelerated sleep in a bed or on the ground. Higher sleep pressure closes the eye. Chat stays available. Seated rest, waiting for others and sleep without acceleration leave your view clear. Light filters through the eyelids. A tip appears every 6 seconds, drawn from 144 hints filtered by enabled mods. Each eligible hint appears once per rotation. Once asleep, you may hear gentle snoring and see familiar places sway gently in your dreams.
- **Dream capture** — The first clip waits for a stable frame rate while you are awake. Each new clip is scheduled 1–7 full game days later at random. Low frame rates and stutters delay capture while older clips remain available. Up to three complete clips stay in local GPU memory. Only the next capture time survives a reconnect.
- **World acceleration** — Beds and ground sleep work together. Time speeds up when everyone counted by the game is asleep and the world has acceleration time available. Everyone wakes after 8 game hours of shared sleep. Acceleration follows the vanilla sleep speed. Waiting for teammates does not count. If someone gets up, the timer pauses until everyone is asleep again. If everyone gets up, the next round starts with a fresh 8-hour timer.
- **Shared allowance** The whole world shares 10 hours of sleep acceleration in a rolling 24 game hours. Once spent, sleep and recovery continue at normal speed. Time becomes available as each interval reaches 24 hours of age. Getting up, reconnecting and restarting the server preserve usage.
- **Tea and alertness** With Herbal Infusions installed, 250 ml of plain, fine or brewed tea offsets 6, 8 or 10 percentage points of sleep pressure for blur, drooping eyelids and involuntary eye closures. At the default rise of 4 points per game hour, relief lasts 90, 120 or 150 game minutes respectively. Faster pressure buildup shortens these times. Drink at least 50 ml at once. Smaller servings reduce both strength and duration in proportion, up to a maximum of 250 ml. Relief fades over the final quarter. Another dose works 30 game minutes after the scheduled end by default. Sleeping ends relief early. Sleep pressure and debt still accumulate. Hover over sleep pressure to see the remaining effect or cooldown. Tea wine gives no relief.
- **Surfaces** — Beds usually offer better support. Look at a bed to preview sleep quality and hourly recovery. Ground comfort decreases from cloth or carpet to soil, sand, wood, ordinary surfaces, stone and gravel paths. Ice, snow and metal are even less comfortable.
- **Modular Beds** — A simple frame with a hay, feather or spring mattress gives 74%, 83% or 88% base comfort. Slatted frames add one percentage point and sturdy frames add two. Pillows, toppers and blankets can raise comfort to 100%. Each side of a double bed uses its own pillow. Portable mattresses also provide insulation.
- **Seasonal bedding** — In the heat, try a slatted frame, spring mattress and quilted linen topper without a heavy blanket. High humidity and stale air reduce cooling. In the cold, try a feather mattress, hide topper and wool or fur blanket. Blankets slow frostbite buildup on the torso and limbs. Keep your head and neck covered separately. Rain reduces insulation and immersion removes thermal protection. Bedding affects recovery through sleep quality. The shared sleep timer and acceleration allowance stay the same.
- **Changing conditions** — Choose a dim, dry, ventilated spot at a comfortable temperature. Heat, cold, bright light, direct sun, dampness and pollution reduce comfort. Sleep quality has a 30% floor in valid sleep conditions. You can fall asleep in rain. Get out of water before lying down. While asleep, rain and immersion trigger warnings without waking you. Hypothermia, overheating and oxygen loss remain possible.
- **Sleep feedback** — Bed previews show base comfort, environmental and physical factors, and recovery bonuses. Sleep quality below 50% triggers a warning.
- **Cooling in summer** — Sleep is most comfortable at a perceived 16–28°C. Ventilation helps dissipate heat. Damp skin cools more effectively in dry air. Place ice within 3 blocks along a clear horizontal or vertical axis from the player to lower local air temperature by up to 5°C in total. A clean bath at 10°C to below 28°C provides up to 3°C of relief in hot conditions, fading by 1.5°C per game hour.
- **Quality bonuses** — Above 65% quality, sleep speeds the recovery phase of diseases by up to 20% and base blood waste filtration by up to 15%. Incubation and symptom durations stay unchanged. Blood toxicity also depends on waste production, circulation and available bowel space.
- **Recovery** — Higher sleep quality speeds recovery of sleep pressure, fatigue, sleep debt and stamina. Above 70% sleep pressure, sleep debt builds up and can slow stamina recovery by up to 10%. Hover over sleep pressure to check your debt. Only sleep pays it down.

## Controls

| Action | Key or method |
| --- | --- |
| Open character panel | `C` |
| Open in-game handbook | `H` |
| Open nutrition handbook | Meat icon in the Civilization Core menu |
| Drink from a water source | Hold `Shift + Right Mouse Button` on the source for about 3 seconds |
| Apply pressure to stop bleeding | Hold `P` |
| Lie down to sleep or get up | `K` |
| Rest seated without sleeping | Sit with `G`, then press `K` |
| Defecate | Press `Shift + V` on a latrine or on the ground, or `Shift + Right Mouse Button` on a latrine |
| Scoop manure | Hold `Ctrl` and left-click manure with a shovel. Left-click a container to load it or another block to unload it. |
| Cancel a care action | `/vsslssmod cancel` |

Place an unsealed wooden barrel directly below a latrine within 16 blocks to collect slurry. Leave only air in between. Without a barrel, manure piles up on dry ground below. If the latrine sits directly on the floor, pick up the manure at the opening. With [Natural Fertilizer](https://mods.vintagestory.at/naturalfertilizer), droppings from animals standing on the latrine follow the same route.

To carry manure, hold `Ctrl` and left-click it with a shovel. Left-click a container to put the load inside. Any excess drops beside the container. Left-click the ground or another block to unload it. The shovel saves the manure and its item attributes.

Keys can be changed in the game settings. Use the in-game H handbook for washing, latrine, hand-pump setup and recipes, and wildlife guidance. To use a hand pump, keep both hands empty, aim at the handle, and hold the right mouse button. Place an open container under the spout to catch water.

The character panel shows “Syncing” while waiting for the first update. During a brief server stall, it keeps the last readings and shows their status on hover. After 30 seconds without an update it returns to “Syncing”. Pausing singleplayer keeps the readings visible. Disconnecting clears them.

## Commands

| Command | Purpose |
| --- | --- |
| `/vsslssmod`, `/vsslssmod check` | View your status, metrics, and activity restrictions |
| `/vsslssmod cancel` | Cancel a care action |
| `/vsslssmod drink`, `/vsslssmod pressure`, `/vsslssmod clean` | Show instructions for drinking, bleeding control, and washing |
| `/vsslssmod mode survival\|shadow\|observe` | Admin command to change simulation mode |
| `/vsslssmod compat`, `/vsslssmod probe` | Admin commands to inspect compatibility and runtime status |
| `/vsslssmod dreamsample` | Admins can capture their own view immediately while awake, bypassing the timer and frame rate check. Completion starts a new interval |
| `/vsslssmod speed <multiplier>` | Show time-speed guidance. Use the vanilla `/time speed` command to change speed |
| `.vsslssmodhud` | Toggle the body-part diagram |
| `.slssdebug`, `.slsspollution` | Toggle activity debugging and pollution-range display |
| `.slssperf start\|stop\|status` | Performance sampling, 60 seconds by default |
| `.vsslssmod debug` | Open the optional debug window, or press `Ctrl + Shift + V`. Admin rights are required to change state |

## Configuration

Configuration paths are relative to the game data directory. Restart the server after manual edits. Invalid configuration is rejected and the original file is retained. 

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

Copyright (c) 2026 HansJack. All rights reserved. The project's original code may not be redistributed without prior written permission. Models, icons, audio, game-derived assets, and data sources are documented in [Asset Credits](ASSET-CREDITS.md) and [Third-Party Notices](THIRD-PARTY-NOTICES). Third-party assets retain their respective licenses and notices. This README is not included in the release package.

# 更新日志 / Changelog

本文记录 1.0.0 至 1.0.47 的版本更新。日期为对应版本的提交日期。

## 1.0.47 — 2027-01-02

**中文**

- 营养手册改用原版创意物品栏网格，修复滚动时文字重叠和错位。悬停查看营养，左键点击查看配方。保留标题栏筛选按钮、搜索、营养分类和排序规则。
- 手册分帧加载，加载时即可搜索。网格随窗口大小和界面缩放调整行列，滚动时复用可见区域的槽位，调整窗口后保留浏览位置。
- 营养手册支持“拼音搜索”1.0.4。启用后可用全拼、首字母或汉字与拼音混输搜索中文食物名，沿用该模组的模糊音设置和手册当前的筛选、排序。
- 校正手册中的维生素 A 补给量，补充前期和后期的钙来源，以及屠宰、刮皮后的炼脂方法。
- 钙每天消耗 10 点，每 1000 mg 补充 10 点，满储备可维持 10 天。旧存档保留已吸收的储备，待消化的钙按新比例换算。
- 鱼骨加 1 L 水可炖软食用，每份提供 350 mg 钙，有 1% 的概率卡刺并引起短时食道疼痛。
- 按种类和体重提高大型动物的脂肪产量。四份红肉、野味或 Butchering 上等肉经熬煮、分离可得一块炼制脂肪和三份油渣。
- 葵花籽、花生和大豆可压榨成油，油饼可放入大小饲槽。校准原版及 Cottage Industry 的橄榄油与亚麻籽油产量，修正 Rustic Cookery 分餐时的油脂营养。五种油都可配合制皂干碱在桶中制皂。

**English**

- The nutrition handbook now uses the native creative inventory grid to fix overlapping text during scrolling. Hover to inspect nutrition and left-click to open a recipe. The title bar filters, search, nutrient tabs and sorting rules carry over.
- Search while the handbook loads across frames. The grid adjusts its rows and columns to the window size and GUI scale, reuses slots as you scroll and keeps the current food in view when you resize the window.
- The nutrition handbook supports Pinyin Search 1.0.4. Search Chinese food names with full pinyin, initials or mixed Chinese and pinyin. Results follow the mod’s fuzzy matching settings and the handbook’s active filters and sort order.
- Corrected vitamin A amounts in the handbook and added calcium sources for early and late play, plus instructions for rendering fat after butchering and hide scraping.
- Calcium use is now 10 points per day. Each 1000 mg supplies 10 points, and a full reserve lasts 10 days. Existing saves retain absorbed reserves and convert calcium awaiting digestion to the new scale.
- Simmer fish bones in 1 L of water for 350 mg of calcium per serving. Each serving has a 1% chance of a lodged bone causing temporary pain.
- Increased fat yields for large animals by species and weight. Rendering and straining four portions of red meat, bushmeat or Butchering prime meat yields one lump of rendered fat and three portions of cracklings.
- Press sunflower seeds, peanuts or soybeans for oil and cakes that fit both trough sizes. Adjusted olive and linseed oil yields in the base game and Cottage Industry and corrected the oil nutrition in Rustic Cookery servings. All five oils work with dry soap alkali in a barrel.

## 1.0.46 — 2027-01-02

**中文**

- 新增树干进料架、动力去枝机、动力截木锯、原木输送辊道、原木分流器和木工收料斗。进料架可从 Logging Expanded 的树干储物架自动取料，去枝机从侧面送出木棍，截木锯逐根截出原木。
- 分流器可轮流送料或固定出口，轮送时会跳过堵塞的支路。收料斗可直接接收 Immersive Woodworking 锯木机、剥皮机和劈柴机的产物，优先送入前方容器，再尝试下方容器。
- 新增 16 种装配件。放下机架，按提示逐件安装，再用主手的金属钉子和垫片配合副手锤子钉牢。清空设备后，按住 Ctrl 空手右键可卸下去枝刀组或锯条。
- 风车、水轮或畜力可通过竖轴驱动设备。去枝机和截木锯的工作轴转速为输入的 1.5 倍。加工时刀口飞出木屑，工作轴转速超过 2.00 时轴承冒烟，偶尔迸出火星。
- 树干和原木在辊面上可见。去枝后枝杈消失，锯床余料随每次截切缩短。停机或堵料时，瞄准机架可查看进料、出料、侧料及剩余原木和树枝数。
- 按 H 搜索「木工自动化」可查阅五页图文手册，涵盖投料、装配、动力传动、机位与料口布置、水力试车和排障。点击机架或配件名称可查看配方。
- 校正木工机架、整机和配件在手中、物品栏及落地时的位置和大小。修复火堆灰烬和肥皂粉使用原版粉末模型时的贴图错误。

**English**

- Added a trunk feed rack, powered delimber, powered crosscut saw, log roller conveyor, log diverter and timber collection hopper. The feed rack pulls trunks from Logging Expanded storage racks. The delimber sends sticks out to the side, and the saw cuts one log at a time.
- Diverters can cycle through outlets or use a fixed outlet. Cycling skips blocked routes. Hoppers collect products directly from Immersive Woodworking sawmills, debarkers and choppers, filling a container in front first and then one below.
- Added 16 machine parts. Place a frame, fit the parts shown in the tooltip, then fasten the joints with nails and strips in your main hand and a hammer in your off hand. Empty the machine and Ctrl + right-click with an empty hand to remove the delimber knives or saw blade.
- Connect wind, water or animal power through vertical shafts. The delimber and crosscut saw run their working shafts at 1.5 times the input speed. Cutting scatters wood chips. Above a working shaft speed of 2.00, the bearings emit smoke and occasional sparks.
- Follow trunks and logs along the rollers. Branches disappear after delimbing, and the timber on the saw bed shortens with each cut. Aim at a stopped or blocked machine to check its input, output, side output and remaining logs and branches.
- Press H and search for “Automated timber processing” for five illustrated pages covering feeding, assembly, gearing, machine layout, ports, watermill testing and troubleshooting. Click a frame or part name to open its recipe.
- Corrected the position and size of timber frames, assembled machines and parts in hand, in inventory and on the ground. Fixed the textures for fire ash and soap powder on the vanilla powder model.

## 1.0.45 — 2026-12-31

**中文**

- 修复过冷或过热的饮水使全身六个部位同时受损的问题。水温造成的损伤只限胃部，伴随疼痛和消化减慢。
- 修正走路、跑步和劳动时汗液蒸发不足、核心向皮肤传热过慢的问题。寒战和出汗现在共用同一套温度判断，避免同时触发。
- 减轻高温下微风带来的过度升温，改善静止和走动时的蒸发散热。出汗上限从每游戏小时 0.75 L 提高至 1.2 L，缺水和皮肤积汗会降低上限。
- 可用水低于 800 mL 时，热应激预警从 37.5°C 调到 38.5°C。发热会提高这条预警线，核心体温达到 39.5°C 时一律警告。

**English**

- Fixed damage to all six body regions from drinking very hot or cold water. Temperature injuries from drinking affect only the stomach, causing pain and slowing digestion.
- Improved sweat evaporation during movement and work, and increased heat transfer to the skin as the core warms. Shivering and sweating now use a shared temperature signal to prevent simultaneous activation.
- Reduced excessive heating in light, hot winds and balanced evaporative cooling at rest and during movement. Raised peak sweat output from 0.75 to 1.2 L per game hour. Dehydration and sweat buildup lower the limit.
- Raised the early heat warning from 37.5°C to 38.5°C when available water falls below 800 mL. Fever raises this threshold. A core temperature of 39.5°C always triggers a warning.

## 1.0.44 — 2026-12-31

**中文**
- 兼容 [Modular Beds 0.7.0](https://mods.vintagestory.at/modularbeds)。床架、床垫、铺垫、被子和枕头共同决定基础舒适度。双人床两侧分别计算枕头，便携床垫也能提供保暖。
- 寝具按实际冷热、湿度和通风条件影响睡眠。炎热时，排骨架、弹簧床垫和亚麻铺垫更利于散热。寒冷时，羽绒床垫和毛皮被有助于保存体热。盖被还会减缓躯干和四肢的冻伤积累。淋雨会削弱保暖，浸水时寝具失去热防护。
- 床铺提示新增保暖、透气和当前冷热影响。睡眠质量影响睡压、疲劳和缺觉恢复，超过 65% 后还会加快疾病恢复和血液废物过滤。寝具不延长共同睡眠时间，也不增加加速额度。

**English**
- Added support for [Modular Beds 0.7.0](https://mods.vintagestory.at/modularbeds). Frames, mattresses, toppers, blankets and pillows determine base comfort. Each side of a double bed uses its own pillow. Portable mattresses also provide insulation.
- Bedding responds to local temperature, humidity and ventilation. Slatted frames, spring mattresses and linen toppers help in the heat. Feather mattresses and fur blankets retain body heat in the cold. Blankets slow frostbite buildup on the torso and limbs. Rain reduces insulation and immersion removes thermal protection.
- Bed tooltips show insulation, breathability and current thermal effects. Sleep quality affects sleep pressure, fatigue and sleep debt recovery. Above 65% it also speeds disease recovery and blood waste filtration. Shared sleep time and the acceleration allowance stay unchanged.

## 1.0.43 — 2026-12-31

**中文**
- 修复木桶丢入水中取水后浑浊度为零的问题。木桶保留取水地点的水质，补水时按水量混合温度、盐分、浑浊度和病原体。
- 导流锅可加亚麻布粗滤洗浴用水。制作时把第二根原木放在第一根正下方，避免与净水过滤锅配方冲突。压水井可直接向两种锅供水。
- 净水过滤锅可直接放在敞口桶上方，桶满、封口或移走时暂停。每套三层滤材可处理 160 L 水，流速为 3 L/分钟，降低 96% 浑浊度和 95% 病原负荷。符合条件的过滤淡水在游戏内加热至 85°C 即可消毒，目标温度见容器提示。其他淡水需煮沸，盐水需蒸馏。
- 把未加工的果蔬、谷物和豆类丢入水中数秒可清洗表面病原体。浑水洗得慢，污水可能带来新的污染。南瓜和菠萝要在切片前清洗，木薯要在浸泡加工前清洗。清洗不影响腐败。
- 修复原版烤炉和[石烤炉](https://mods.vintagestory.at/stonebakeoven)烤熟馅饼后，饼皮和馅料仍携带病原体的问题。半熟仍有风险，切片不会重新带入原料污染。[Rustic Cookery](https://mods.vintagestory.at/show/mod/75144) 的烤肉、炖菜和蛋料理完成烹饪后也会清除原料病原体，出锅后添加的配料仍可能带来污染。
- 修复 [Primitive Survival](https://mods.vintagestory.at/primitivesurvival) 烟熏肉和腌熏肉被误判为生肉的问题。木桶腌肉、腌菜以及部分风干和熟成食品会保留原有表面污染。
- 按原料份量、失水和维生素保留率修正蔬菜、蘑菇、蟹肉、鱼卵和玉米面包的加工营养，校准部分水果、蜂巢、凝乳和植物汁的份量。Long-term Food 每 8 份切碎玉米可压出 10 mL 油，每份薯片用 20 mL 玉米油或一块炼好的动物油。
- 满馅加盖的完美馅饼、熟制或盐腌肉干饼多补充 5% 的维生素和矿物质储备。切达奶酪和蘑菇酱棒加成 8%，蓝纹奶酪和用面糊勾芡的 Rustic Cookery 炖菜加成 10%。加成只按最终成品计算一次，已计入食物提示，热量不变。
- 放缓脂肪超过 30 kg 后的额外活动耗能增长。32 kg 时增幅为 40%，35 kg 时为 62.5%。静息、睡眠和移动上限规则不变。
- 角色面板用独立的胃和大肠图标显示胃内容物和排便负荷。颜色按占用容量填充，图标下方显示重量，悬停可查看详情。

**English**
- Fixed dropped buckets filling with zero turbidity. Buckets now retain local water quality. Topping up mixes temperature, salt, turbidity and pathogens by volume.
- Line a diversion pot with linen to filter wash water. Place the second log directly below the first when crafting it to avoid matching the filter pot recipe. Hand pumps can supply either pot directly.
- A filter pot can drain directly into an open bucket or barrel. It pauses when the receiver is full, sealed or missing. Each three-layer set treats 160 L at 3 L/min, reducing turbidity by 96% and pathogen load by 95%. In game, qualifying filtered fresh water needs only 85°C for disinfection. Check the vessel tooltip for the target temperature. Boil other fresh water and distil salt water.
- Drop intact fruit, vegetables, grains and legumes into water for a few seconds to rinse off surface pathogens. Cloudy water slows cleaning and polluted water can introduce new contamination. Rinse pumpkins and pineapples before slicing, and raw cassava before soaking. Rinsing leaves spoilage unchanged.
- Fixed pie crusts and fillings retaining pathogens after baking in vanilla ovens and [Stone Bake Oven](https://mods.vintagestory.at/stonebakeoven). Partially baked pies still carry risk. Slicing keeps the pie's current state. Fully cooked [Rustic Cookery](https://mods.vintagestory.at/show/mod/75144) roasts, braises and egg dishes also clear ingredient pathogens. Toppings added afterwards can introduce contamination.
- Corrected raw meat exposure for smoked and cured smoked meats from [Primitive Survival](https://mods.vintagestory.at/primitivesurvival). Barrel curing, pickling and several drying and ripening processes now preserve existing surface contamination.
- Recalculated cooked vegetables, mushrooms, crab, roe and cornbread using ingredient quantities, moisture loss and vitamin retention. Adjusted portions for several fruits, honeycomb, curds and plant juices. With Long-term Food, eight portions of chopped corn yield 10 mL of oil. One serving of chips uses 20 mL of corn oil or one piece of rendered fat.
- Perfectly baked pies with four fillings and a top crust, cooked pemmican and salted pemmican restore 5% more vitamin and mineral reserves. Cheddar and mushroom pâté bars give 8% more. Blue cheese and Rustic Cookery braises thickened with roux give 10% more. Tooltips include the bonus once for the finished food. Calories stay the same.
- Reduced the extra activity cost above 30 kg of body fat. The surcharge is 40% at 32 kg and 62.5% at 35 kg. Rest, sleep and movement limits are unchanged.
- Separate stomach and large intestine icons show stomach contents and bowel load in the character panel. Filled area tracks capacity used. The weight appears below each icon, with details on hover.

## 1.0.42 — 2026-12-30

**中文**
- 维生素 A 储备低于 20 点时，食物补充量翻倍。20 至 40 点之间倍率从 2 逐渐降至 1。每天仍消耗约 3.33 点，满储备维持 30 个游戏日。修正大剂量维生素分步吸收时的递减计算。
- 调整 Butchering 现有内脏、血肠和黑布丁的营养。用洗净内脏制作的馅饼和血制品都能补充维生素 A。
- 补齐 Herbal Infusions 的茶、麦汁、蜂蜜水和酒类营养，按饮用体积结算。药用酊剂继续按药品处理。
- 脂肪超过 30 kg 后，每多 1 kg，移动上限降低 2 个百分点，最低为 60%。步行、奔跑、攀爬和劳动等活动会额外消耗脂肪，增幅随超出量上升。基础代谢、御寒和战斗减伤规则不变。
- 修复耐力耗尽时放置床会丢失物品的问题。放床前统一检查耐力和手部状态，无法放置时保留手中的床。服务端会同步手持栏和床头、床尾两格。
- 移除围石篝火和延长燃烧时间的加成。旧存档中已放置和收纳的围石篝火在加载时自动转为普通篝火，保留炉内物品、剩余燃料和烹饪进度。
- 兼容已停用污染读数回调的 Immersive Maps API。调试包同步更新至 1.0.42。

**English**
- Food restores twice as much vitamin A below 20 points. The multiplier tapers from 2 to 1 between 20 and 40 points. Daily use remains about 3.33 points, so a full reserve lasts 30 game days. Corrected diminishing returns when large vitamin doses are absorbed across multiple steps.
- Updated nutrient values for Butchering offal, blood sausage and black pudding. Pies and sausages made with clean offal supply vitamin A.
- Added nutrition by volume for Herbal Infusions tea, wort, must and alcoholic drinks. Tinctures remain medicinal.
- Each kg of fat above 30 kg lowers the movement cap by 2 percentage points, down to 60%. Walking, running, climbing and working burn extra fat as the load increases. Basal metabolism, cold response and combat protection are unchanged.
- Fixed losing a bed when attempting to place it while exhausted. Stamina and hand function are checked once before placement. If the action is denied, the bed stays in hand and the server resyncs the active slot and both positions.
- Removed stone-ring firepits and their fuel duration bonus. Placed and stored stone-ring firepits in older saves convert to standard firepits on load. Contents, remaining fuel and cooking progress carry over.
- Support Immersive Maps API builds that retired the pollution callback. Updated the debug companion to 1.0.42.

## 1.0.41 — 2026-12-28

**中文**
- 移除独立污染地图图层、悬停补丁和整片视图同步。安装 Immersive Maps API 1.0.0 后，服务端只提供已缓存的水体和空气污染读数。水质、疾病和环境模拟保持运行。
- 调试工具同步更新至 1.0.41。

**English**
- Removed the separate pollution map layer, hover patch and viewport synchronization. Immersive Maps API 1.0.0 can now read cached water and air levels on the server. Water quality, disease and environmental simulation continue to run.
- Updated the debug companion to 1.0.41.

## 1.0.40 — 2026-12-28

**中文**
- 地下水初始状态按世界种子、地形、地质和世界生成气候确定。只读查询留在有界 LRU 缓存中，不再创建持久存档记录。
- 只持久化相对初始状态的含水量、含水层深度、温度和地质变化。缓存淘汰不会删除已经抽取、回灌或交换形成的地下水状态，并兼容迁移旧版绝对状态。
- 统一地下水演化和区域交换的游戏秒数，移除重复时间缩放。地质与气候采样固定在 16×16 区域中心和地表基准高度。

**English**
- Derive initial groundwater from the world seed, terrain, geology and world-generation climate. Read-only queries now remain in a bounded LRU cache without creating persistent save entries.
- Persist only changes in storage, water-table depth, temperature and geology relative to the baseline. Cache eviction preserves groundwater changes from extraction, returns and exchange. Existing absolute-state saves migrate on access.
- Use consistent game seconds for groundwater evolution and regional exchange. Remove repeated time scaling and anchor geology and climate sampling to each 16×16 region center at its surface reference height.

## 1.0.39 — 2026-12-28

**中文**
- 修复既有世界地下水区域超过旧版 8,192 条上限后，导致模组启动失败的问题。提高受限存档容量，并按最近访问顺序维护区域记录。

**English**
- Fixed mod startup failures in existing worlds whose groundwater region count exceeded the previous 8,192-entry limit. Raised bounded save capacity and maintain region records by recent use.

## 1.0.38 — 2026-12-28

**中文**
- 床铺和 `K` 键睡眠仅在时间加速时显示闭眼画面、Zzz 和梦境。中央眼睛取代进度条，随睡压降低逐渐睁开。等待同伴或加速额度用完时，视野保持正常。
- 睡眠期间可照常查看和输入聊天消息。兼容 [VS Director](https://mods.vintagestory.at/vsdirector)，快捷栏和小地图会在梦境中隐藏。
- 环境光会透过眼皮，入睡后可听见轻鼾。最近见过的景物会在梦中朦胧浮现、轻轻摇晃。
- 梦境每隔 1–7 个游戏日自动采集一次。帧率低或卡顿时延后采集，继续回放旧片段。管理员可用 `/vsslssmod dreamsample` 立即采集自己的视野。
- 新增 144 条睡眠提示，涵盖整合包玩法、[炽天使成就](https://mods.vintagestory.at/samod)和[炽天使科技树](https://mods.vintagestory.at/sttmod)。按启用模组筛选，每 6 秒切换，一轮内不重复。
- 移除准心上方的“附近有生肉气味”文字，保留诱饵陷阱提示和动物嗅探。

**English**
- Beds and `K` sleep show closed eyelids, floating Zzz and dreams only while time speeds up. A central eye replaces the progress bars and opens as sleep pressure falls. Your view stays clear while waiting for others or after the acceleration allowance runs out.
- You can read and type in chat while asleep. The hotbar and minimap stay hidden during dreams, including with [VS Director](https://mods.vintagestory.at/vsdirector) installed.
- Light filters through closed eyelids. Once asleep, you can hear quiet snoring and see familiar places drift into view and sway gently in your dreams.
- Dream captures are spaced 1–7 game days apart. Low frame rates or stutters defer capture and keep older clips in rotation. Admins can capture their own view immediately with `/vsslssmod dreamsample`.
- Sleep tips now include 144 hints covering modpack features, [Seraph Achievements](https://mods.vintagestory.at/samod) and [Seraph Technology Tree](https://mods.vintagestory.at/sttmod). They rotate every 6 seconds and cycle through all applicable tips before reshuffling.
- Removed the nearby raw meat message above the crosshair. Baited trap labels and animal scent tracking remain.

## 1.0.37 — 2026-12-27

**中文**
- 旱厕支持 `Shift+V` 排便，粪便可落入下方敞口木桶或堆在地面；安装 [Natural Fertilizer](https://mods.vintagestory.at/naturalfertilizer) 后，动物在厕板上排泄也会落入木桶或地面。
- 手持铲子按住 `Ctrl` 并左键可铲起地面粪便。左键点容器可装入，点其他位置可倒出；操作保留粪便属性和病原记录，并遵守领地及加固权限。
- 修复 `/self kill` 和 Downed 自刎后重生仍保留伤势的问题；倒地获救时继续保留已有伤势。
- 饮水风险按当前单次饮用量显示。感染信息列出累计暴露途径，不再把最后一次饮水或进食显示为已确认病因；肠胃感染症状名称不再暗示感染只来自食物。

**English**
- Latrines support `Shift+V` defecation. Manure can fall into an open barrel below or collect on the ground. With [Natural Fertilizer](https://mods.vintagestory.at/naturalfertilizer), animal droppings on a latrine also fall into the barrel or onto the ground.
- Hold `Ctrl` and left-click ground manure with a shovel to load it. Left-click a container to transfer the load or another location to unload it. Operations preserve manure properties and pathogen records while respecting claims and reinforcement locks.
- Fixed injuries persisting after respawn from `/self kill` or Downed self-execution. Rescued Downed players retain their existing injuries.
- Water-risk tooltips reflect the current serving size. Infection details list accumulated exposure routes without presenting the latest drink or meal as a confirmed cause. The gastrointestinal symptom label no longer implies a food-only source.

## 1.0.36 — 2026-12-27

**中文**
- 修复野生动物追击、逃跑时重复减速的问题。伤势、流血和 [Progressive Bleeding](https://mods.vintagestory.at/show/mod/69110) 造成的减速只取最重的一项，年龄和疲劳仍会影响移动速度。
- 野生动物受到直接攻击后可爆发奔跑 3 秒，随后在 2 秒内逐渐减速。两次爆发至少间隔 15 秒，持续流血不会重新触发爆发。
- 饱食和疲劳会降低捕猎意愿。猎物进入 9 格内时，距离越近，捕食者越可能出击，4 格内概率最高。单独追猎和狼群围猎都遵循这一规则。
- 成年狼、熊和鬣狗即使疲惫，受击后 6 秒内也会优先反击攻击者。修复野兽退开后又冲过火把防护圈的问题。火把内圈最多 2 格，允许一次反击。燃烧的篝火和火坑保护整个范围。
- 封闭房间内的热源会共同加热整间屋子，地下房间也能正常供暖。房间大小、墙体材料和通风影响升温，默认增温上限为 18°C。无额外通风时，熄火后余热每 4 个游戏小时减半。室外热辐射的水平范围扩大到 6 格，实墙可阻挡辐射。
- [Herbal Infusions](https://mods.vintagestory.at/show/mod/85094) 茶饮的提神时长随睡压增长速度调整。默认饮用 250 毫升普通茶、优质茶或煮制茶，可分别提神 90、120、150 个游戏分钟。小杯的效果和时长按比例减少，最后四分之一时间逐渐减弱。悬停睡压可查看剩余时间或冷却时间，睡压和缺觉仍照常累积。
- 修复木炭吸附袋误占背包装备栏、无法放入普通背包和储物容器的问题。已装备的吸附袋取出后仍保留剩余有效期。
- 减少身体指标、伤口恢复、体感温度和环境采样的重复计算与内存分配，降低动物识别、高温探测、巢穴搜索和状态同步的开销。
- 关闭角色面板时，服务器跳过面板专用提示，继续更新 HUD、指标趋势和技能数据。状态条按显示精度刷新，鼠标悬停时才生成数值贴图。
- 慢回调警告新增进程 GC 暂停时长和当前线程的内存分配量，单独记录耗时较长的生理结算。

**English**
- Fixed wildlife slowing down twice during pursuit and flight. Only the strongest slowdown from injury, bleeding or [Progressive Bleeding](https://mods.vintagestory.at/show/mod/69110) applies. Age and fatigue still affect movement speed.
- A direct hit can trigger a 3-second sprint that fades over the next 2 seconds. Bursts are at least 15 seconds apart. Ongoing bleeding cannot trigger another burst.
- Full or tired predators are less likely to hunt. Within 9 blocks, closer prey are more likely to trigger a chase. The chance peaks within 4 blocks. This applies to lone hunters and wolf packs.
- Even exhausted adult wolves, bears and hyenas prioritize their attacker for 6 seconds after a hit. Fixed predators charging back through a torch's protective ring after retreating. The inner radius of up to 2 blocks allows one counterattack. Lit campfires and firepits protect their entire area.
- Heat sources warm the whole enclosed room, including underground rooms. Room size, wall materials and ventilation affect heating. The default temperature gain is capped at 18°C. Without extra ventilation, residual heat halves every 4 game hours after the fire goes out. Outdoors, radiant heat reaches 6 blocks horizontally. Solid walls block it.
- [Herbal Infusions](https://mods.vintagestory.at/show/mod/85094) tea lasts longer when sleep pressure rises more slowly. By default, 250 ml of plain, fine or brewed tea provides 90, 120 or 150 game minutes of relief respectively. Smaller servings reduce both strength and duration proportionally. Relief fades over the final quarter. Hover over sleep pressure to check the remaining effect or cooldown. Sleep pressure and sleep debt still accumulate.
- Fixed charcoal odor absorbers occupying backpack equipment slots and being rejected by ordinary bags and storage containers. Removing an equipped absorber preserves its remaining duration.
- Reduced repeated calculations and memory allocations for body metrics, wound healing, perceived temperature and environmental sampling. Wildlife identification, heat detection, den searches and state updates also cost less.
- With character panels closed, the server skips panel tooltips while continuing to update the HUD, trends and skill metrics. Status bars refresh when their visible fill changes and generate value textures on hover.
- Slow callback warnings now report process-wide GC pause time and bytes allocated on the current thread during the callback. Slow physiology updates are logged separately.

## 1.0.35 — 2026-12-27

**中文**
- 动物的步频随实际移动速度调整，减少滑步和原地跑。慢走时能逐渐恢复体力，疲劳过高时会停下休息。
- 捕食者会随猎物转向调整追击路线。狼群围猎时，首领直追，其他成年狼从两侧和后方包抄。
- 狼、熊和鬣狗会持续追击流血的玩家，受击后也会反击。狼和熊的近身危险距离为 2 格，鬣狗为 1.8 格。若玩家一直贴近防卫中的野猪，它可能再次撞击。
- 手持和放置的火把提供环状防护，内圈半径最多 2 格。捕食者进入内圈时可能反击一次，玩家闪避后也不会连续追咬。燃烧的篝火和火坑在整个防护范围内都有效。
- 安装 [Dead](https://mods.vintagestory.at/dead) 后，食腐动物可以分次取食地上的玩家尸体。吃尽后，尸体会留下骸骨并掉落随身物品。搬运、拖动、悬挂或收纳中的尸体不会被取食。
- 肾上腺素提供临时耐力，增长速度从每秒 1% 逐渐升至 10%，总耐力上限为 100%。黄色部分优先消耗，剩余增量在效果结束后 10 秒内消退。
- 修正黄色耐力段的填充方向、位置和刻度对齐，修复 Vintage Story 1.22.8 绘制耐力条时可能发生的崩溃。
- 修复重生后仍带有重伤的问题。重生时各部位恢复满血，倒地获救时仍保留伤势。

**English**
- Animal strides now follow actual movement speed to reduce sliding and running in place. Animals recover gradually while walking slowly and rest when exhausted.
- Predators adjust course as prey turns. During a pack hunt, the lead wolf gives chase while other adults flank the prey from both sides and behind.
- Wolves, bears and hyenas pursue bleeding players and fight back when attacked. Wolves and bears react immediately within 2 blocks, hyenas within 1.8. A defending boar may strike again if you stay within reach.
- Held and placed torches deter predators in a ring. A predator that enters the inner ring (up to 2 blocks) may strike once, even if you dodge. Lit campfires and firepits protect their entire area.
- With [Dead](https://mods.vintagestory.at/dead) installed, scavengers can feed on a fallen player's body in stages. The last bite leaves skeletal remains and drops the player's belongings. Carried, dragged, hanging and stowed bodies are excluded.
- Adrenaline grants temporary stamina at a rate that rises from 1% to 10% per second. Total stamina caps at 100%. The yellow reserve is spent first and fades within 10 seconds after adrenaline ends.
- Corrected the direction and position of the yellow stamina segment, aligned it with the bar ticks and fixed a crash when drawing the bar in Vintage Story 1.22.8.
- Fixed severe injuries persisting after respawn. Respawning restores all body regions to full health. Being revived from a downed state preserves injuries.

## 1.0.34 — 2026-12-26

**中文**
- 修正野生动物移动速度与步态不同步、动物移动漂移，以及叼取和拖行尸体时的位置偏移。
- 完善食谱判定和小型猎物识别，补齐鼠类、花枝鼠、野兔、家禽、鱼蟹及不同年龄猎物的关系。
- 补充中英文野生动物手册与教程，说明捕食、食腐、狼群围猎、尸体搬运、幼崽进食和管理员调试。
- 重绘完整中英文食物网，采用原版与已安装模组的动物模型和纹理，按猎手类别标色并标明仅限幼体的目标。

**English**
- Fixed wildlife stride speed mismatches, movement drift, and carcass offsets during carrying and dragging.
- Improved diet checks and small-prey recognition, including rodents, fancy rats, hares, poultry, fish, crabs and age-dependent prey.
- Expanded the Chinese and English wildlife handbook and tutorial with hunting, scavenging, pack hunts, carcass transport, pup feeding and administrator debugging.
- Rebuilt the Chinese and English food-web diagrams with vanilla and installed-mod animal models and textures. Arrow colors identify hunter groups, with dashed lines marking juvenile-only prey.

## 1.0.33 — 2026-12-26

**中文**
- 统一捕食者攻击、撤退、疲劳、饥饿和群体目标判定，降低连续扑咬，支持受击后的反击、脱战和救援中止。
- 完善尸体处理。小型尸体可叼运，大型尸体以拖拽为主，移动过程中保持单次抓取，受阻或遇到危险时释放。首领可把猎物带回巢穴并喂养幼崽，进食会实际减少尸体重量并兼容原版和 [Butchering](https://mods.vintagestory.at/butchering) 屠体。
- 完善族群生态。巢穴、领地隔离、族群冲突、狼群围猎、季节迁徙、温度适应、[DesirePaths](https://mods.vintagestory.at/desirepaths) 路径权重和区域种群自然补充共同工作。
- 修复动物动作漂移、休息时移动、步频与速度不同步、寻路卡住、原地跑和狼群反复转向。原版狼保持原生移动和攻击任务，其他动物继续使用外挂兼容行为。
- 增加火源威胁行为。手持火把、挥舞火把、地面火把、森林火灾、余烬、熔岩、沸水和危险高温区域会按物种、胆量、饥饿、群体优势和距离触发警戒、试探或避让。
- 接入 [Real Smoke](https://mods.vintagestory.at/realsmoke) 浓度。浓烟中的动物会寻找低烟路线。长期平静接触人类会逐渐降低对火光的恐惧，但不会降低对真实火灾和高温的回避。武器威胁会结合动作、朝向、武器类型和距离判断。
- 管理员调试信息补充火源、浓烟、武器、避险、试探、族群、巢穴和迁徙状态。危险扫描采用共享预算、分批调度和缓存，减少大型动物群体的服务器开销。

**English**
- Unified predator attack, withdrawal, fatigue, hunger and pack-target checks to reduce repeated bites and support retaliation, disengagement and rescue interruption after damage.
- Improved carcass handling. Small bodies can be carried, while large bodies are dragged by default. A single grip is kept during transport and released when blocked or threatened. Leaders can bring prey to dens and feed pups. Feeding reduces actual carcass weight and works with vanilla and [Butchering](https://mods.vintagestory.at/butchering) carcasses.
- Expanded group ecology with dens, separated territories, group conflicts, wolf hunts, seasonal migration, temperature suitability, [DesirePaths](https://mods.vintagestory.at/desirepaths) weighting and regional wildlife replenishment.
- Fixed animation drift, resting movement, mismatched stride speed, stalled navigation, running in place and repeated wolf turning. Vanilla adult wolves retain native movement and attack tasks. Other animals use compatible external behavior.
- Added fire-threat behavior. Held torches, torch swings, placed torches, wildfires, embers, lava, boiling water and dangerous heat trigger warning, probing or avoidance according to species, courage, hunger, pack support and distance.
- Connected animal behavior to [Real Smoke](https://mods.vintagestory.at/realsmoke) concentration. Animals in dense smoke seek cleaner routes. Calm long-term contact with people gradually reduces fear of firelight, while real fire and heat remain dangerous. Weapon threat uses actions, facing, weapon type and distance.
- Administrator diagnostics now include fire, smoke, weapons, evasion, probing, packs, dens and migration. Shared budgets, staggered scans and caches reduce server work around large herds.

## 1.0.32 — 2026-12-26

**中文**
- 木炭吸附袋改用原版亚麻布袋的外观，并加入 [Seraph](https://mods.vintagestory.at/slssmod) 创意物品分类。失效后可用木炭粉重新填充。每组最多 64 袋，合并时按数量加权平均剩余时长，保留整组的总使用时间。
- 原版和模组动物会根据物种和年龄选择猎物或躲避捕食者。移动距离、年龄、伤势和流血会影响疲劳与移动速度，过度疲劳的动物会暂停追猎。
- 捕食者进食会消耗原版动物尸体或 [Butchering](https://mods.vintagestory.at/butchering) 屠体的剩余重量。狼群首领可将尸体带回天然巢穴，与幼崽一同进食。
- 成年狼会分头包抄猎物。同群原版成年狼对同一玩家共享攻击冷却，减少轮番扑咬。领地重叠时，族群会根据成年成员数量、幼崽和双方距离选择对峙、交战或退让。
- 季节性迁徙的动物会向温度更适宜的区域移动，并优先选择 [DesirePaths](https://mods.vintagestory.at/desirepaths) 土路。服务器会根据附近猎物和捕食者的数量补充野生动物，避开玩家领地和世界出生点附近区域。
- 改善动物受击后的警戒、逃跑与反击，扩展野猪护幼行为。行走和奔跑动画随实际位移调整，寻路卡住时会停止动作并释放任务。
- 气味与动物可视化调试仅限管理员使用。动物头顶显示当前任务、气味目标、疲劳、族群、迁徙和领地冲突。足迹与巢穴用不同颜色的方形标点显示，修复标点密集时整帧消失的问题。
- 浅黄色半透明视锥随动物头部转动，按物种显示 5–12 格的视距。绿线表示视线畅通，红线表示方块遮挡。每帧最多绘制镜头前方 5 只附近动物的视锥。

**English**
- Charcoal odor absorbers now look like vanilla linen sacks and appear in the [Seraph](https://mods.vintagestory.at/slssmod) creative tab. Refill spent bags with powdered charcoal. Stacks hold up to 64 bags and average the remaining time by quantity when merged, preserving total usage time.
- Vanilla and modded animals select prey or avoid predators according to species and age. Distance traveled, age, injuries and bleeding affect fatigue and movement speed. Exhausted animals pause pursuit.
- Feeding reduces the remaining weight of vanilla and [Butchering](https://mods.vintagestory.at/butchering) carcasses. Wolf pack leaders can carry carcasses back to natural dens and feed alongside their pups.
- Adult wolves flank prey. Adult vanilla wolves in the same pack share an attack cooldown for each player to limit successive bites. When territories overlap, groups may challenge, fight or withdraw depending on adult numbers, the presence of young and distance between groups.
- Migrating herds move toward more suitable temperatures and favor [DesirePaths](https://mods.vintagestory.at/desirepaths) soil paths. The server replenishes wildlife based on local prey and predator numbers, avoiding player claims and the area around world spawn.
- Improved alert, flight and retaliation responses after injury and extended piglet defense to boar variants. Walk and run animations follow actual movement. Stalled animals stop the animation and release the navigation task.
- Scent and wildlife overlays are restricted to administrators. Overhead panels show active tasks, scent targets, fatigue, pack details, migration and territory conflicts. Tracks and dens use distinct colored squares. Dense clusters of markers no longer clear the entire overlay.
- Translucent pale-yellow vision cones follow head turns and span 5–12 blocks depending on species. Green links indicate clear sight and red links indicate block obstructions. Each frame shows cones for up to five nearby animals in front of the camera.

## 1.0.31 — 2026-12-25

**中文**
- 携带生肉、内脏、生鱼等物品移动时会留下气味轨迹。风向、风速、遮挡、储存位置、重量、数量、温度和腐败程度影响传播范围。雨水加快气味消散，降雪延长留存时间。
- 用木炭粉和空亚麻布袋制作木炭吸附袋。放进背包或容器后，同一容器内的气味传播范围降至 35%，首次使用后有效期为一个游戏月。
- 狼群会共享目标、循迹搜索。动物会嗅闻、争食并实际消耗地面的肉，吃饱后减少追猎。野猪通常避让玩家，护幼、受伤或被堵住时可短暂反击，随后与附近同群野猪脱战。
- [Butchering](https://mods.vintagestory.at/butchering) 屠宰、[BloodTrail](https://mods.vintagestory.at/bloodtrail) 出血和 [Downed](https://mods.vintagestory.at/downed) 血迹会留下血腥味，清洗血迹可清除对应气味。玩家倒地后，附近一只成年捕食者可能靠近嗅闻、低吼并退开。救援者靠近或搬动玩家可中止调查。
- 篝火驱赶效果随燃料、风和动物状态变化。烟囱通风考虑进气口、室外出口、高度、房间体积和风力。新增烟雾暴露与刺激性气体提示，面罩可减少吸入，烟雾和刺激性气体不会直接消耗饱食度。
- 修复普通地面生肉被标成诱饵陷阱的问题。只有已布设且装有肉饵的 [Primitive Survival](https://mods.vintagestory.at/primitivesurvival) 绳套和落石陷阱显示陷阱标签。
- 管理员可用 `/vsslssmod scentdebug on` 查看彩色轨迹、风向、风速和探测范围。动物头顶显示行为、目标、食欲、寻路和冷却时间。服务器分批处理动物、容器和视线检查。

**English**
- Moving with raw meat, offal or fish leaves a scent trail. Wind, barriers, storage, weight, quantity, temperature and spoilage affect its reach. Rain clears trails faster and snow preserves them longer.
- Craft a charcoal odor absorber from powdered charcoal and an empty linen sack. It reduces scent range inside the same pack or container to 35% for one in-game month from first use.
- Wolves share targets and search along trails. Animals sniff, compete for loose meat and consume portions. Fed predators hunt less. Wild pigs usually avoid players. When protecting piglets, hurt or cornered, they may defend themselves briefly before disengaging with nearby herd mates.
- [Butchering](https://mods.vintagestory.at/butchering), [BloodTrail](https://mods.vintagestory.at/bloodtrail) bleeding and [Downed](https://mods.vintagestory.at/downed) blood decals leave blood scent. Washing a decal clears its scent. One nearby adult predator may approach a downed player, sniff, growl and withdraw. A rescuer approaching or moving the player interrupts the inspection.
- Firepit deterrence varies with fuel, wind and animal state. Chimney ventilation accounts for air intakes, outdoor outlets, height, room volume and wind. New alerts warn of smoke and irritating fumes. Masks reduce inhalation. Exposure does not directly drain satiety.
- Fixed loose meat being labeled as a baited trap. Only armed [Primitive Survival](https://mods.vintagestory.at/primitivesurvival) snares and deadfalls containing meat bait show trap labels.
- Administrators can use `/vsslssmod scentdebug on` to inspect colored trails, wind direction, speed and detection ranges. Overhead panels show behavior, targets, appetite, navigation and cooldowns. The server batches wildlife, container and line-of-sight checks.

## 1.0.30 — 2026-12-24

**中文**
- 食物提示增加实际配料、处理方式、份量、病原体、肠道暴露、植物毒素、腐败、酒精、盐和残渣信息。新制作的营养棒等配方食品记录实际配料，便于定位污染来源。
- 核对营养棒配方和进食风险路径。新鲜营养棒配方自身不产生植物毒素、病原体或肠道暴露风险。
- 耕地病原体过滤微量数值，避免极小负荷持续触发存档与客户端同步；病原数值显示精度调整为两位小数。

**English**
- Food tooltips now show actual ingredients, preparation, portion size, pathogens, enteric exposure, plant toxins, spoilage, alcohol, salt and residue. Newly crafted recipe foods such as nutribars retain their actual ingredients to help trace contamination.
- Reviewed nutribar recipes and ingestion risks. Fresh nutribars do not generate plant toxins, pathogens or enteric exposure by themselves.
- Farmland pathogen storage filters negligible values to avoid repeated saves and client synchronization. Display precision is limited to two decimal places.

## 1.0.28 — 2026-12-21

**中文**
- 修复服务器尚未刷新睡眠状态时，玩家上床可能被误判为“疲惫不足”的问题。

**English**
- Fixed a timing issue that could prevent players from sleeping in a bed and show “Not tired enough” before the server refreshed their sleep status.

## 1.0.27 — 2026-12-20

**中文**
- 在免疫系统中悬停查看疾病来源。食物中毒、痢疾和发热会列出相关感染及各自的来源。进入潜伏期后，再次接触同一病原不会覆盖本次感染的来源。
- 修复 [Herbal Infusions](https://mods.vintagestory.at/show/mod/85094) 1.48.2 的酊剂联动，保留旧版支持。酊剂、药膏和茶饮分别加载，强效药膏可护理受污染的伤口。
- 接入 [Herbal Medicinals](https://mods.vintagestory.at/show/mod/86878) 1.3.0 的镇痛与戒断效果。在免疫系统的疼痛提示和可选状态图标中查看用药、耐受、依赖和中毒情况。治疗与过量伤害只结算一次。
- [Potter's Wheel](https://mods.vintagestory.at/potterwheelfork) 1227.0.8 按实际新增的陶土体素计算劳动。动力运转时，每个体素的劳动消耗减半。
- 在免疫系统的伤病记录中按药物家族显示 [Herbal Medicinals](https://mods.vintagestory.at/show/mod/86878) 的过量中毒、戒断、依赖和耐受。悬停查看来源、毒伤、戒断症状、依赖消退进度或下次用药的药效损失。
- 修复内部中毒被记为开放性毒蚀伤的问题。保留中毒造成的生命值损失和外部毒物造成的伤口。

**English**
- Hover over an illness in Immunity to see its source. Food poisoning, dysentery and fever list each contributing infection and its source. Further exposure after incubation begins preserves the original source.
- Restored tincture support for [Herbal Infusions](https://mods.vintagestory.at/show/mod/85094) 1.48.2 and retained the older signature. Tincture, poultice and tea hooks load independently. Strong poultices can treat contaminated wounds.
- Linked pain to [Herbal Medicinals](https://mods.vintagestory.at/show/mod/86878) 1.3.0 relief and withdrawal. Hover over pain in Immunity or the optional status icon to see medication, tolerance, dependence and poisoning. Healing and overdose damage apply once.
- [Potter's Wheel](https://mods.vintagestory.at/potterwheelfork) 1227.0.8 charges labor only for newly added clay voxels. Powered operation halves the cost per voxel.
- Immunity now lists [Herbal Medicinals](https://mods.vintagestory.at/show/mod/86878) overdoses, withdrawal, dependence and tolerance by drug family. Hover for the source, poison damage, withdrawal symptoms, dependence recovery or reduced potency of the next dose.
- Internal poisoning still reduces health but no longer creates an open wound. Contact poisons can still injure skin.

## 1.0.26 — 2026-12-19

**中文**
- 修复肠内容物达到 5000 g 时，部分玩家无法排便、C 键窗口温度调节数据持续显示“未知”的问题。

**English**
- Fixed an issue that could prevent defecation and leave heat regulation readings stuck on “Unknown” in the C panel when bowel contents reached 5000 g.

## 1.0.25 — 2026-12-19

**中文**
- 修复饮酒和食用腐败食物后胃容量持续被占用的问题。加载旧存档时自动释放多余占用，保留胃里剩余的食物和水。
- C 键窗口统一中文标题长度，缩短指标提示并用颜色突出数值。免疫系统窗口仅在伤病列表超出可见区域时显示滚动条。

**English**
- Fixed stomach space remaining occupied after drinking alcohol or eating spoiled food. Loading an existing save frees the excess space and preserves the food and water still in the stomach.
- The C panels now have shorter titles, concise tooltips and highlighted values. The Immunity scrollbar appears only when the list overflows.

## 1.0.24 — 2026-12-17

**中文**
- 优化 [Real Smoke](https://mods.vintagestory.at/realsmoke) 烟气和水污染共用的植被缓存。缓存满时按调查顺序淘汰旧记录，减少主线程开销，保留原有吸收率和刷新间隔。

**English**
- The vegetation cache shared by [Real Smoke](https://mods.vintagestory.at/realsmoke) gas transport and water pollution now evicts the oldest survey in constant time. Absorption rates and refresh intervals are unchanged.

## 1.0.23 — 2026-12-16

**中文**
- 修复[家庭工坊](https://mods.vintagestory.at/cottageindustry)发酵筒仓无法连续加水的问题。木槽、石制踩果池和发酵筒仓按实际入水量混合水质，支持手动倒水、自动注水和接雨。
- 原版容器和自定义储水设备共用水质转移逻辑。附属模组可调用 `TryPrepareWaterTransferV1` 计算接收量和混合结果。

**English**
- Fixed repeated pours into [Cottage Industry](https://mods.vintagestory.at/cottageindustry) fermentation silos. Treading tubs, stone lagars and fermentation silos mix water by the volume received from buckets, streams and rain.
- Native containers and custom reservoirs share water transfer logic. Addons can use `TryPrepareWaterTransferV1` to calculate the accepted amount and resulting mixture.

## 1.0.22 — 2026-12-15

**中文**
- 修复失血时血液废物未同步减少的问题。部分失血会按失去的血液比例带走乳酸和血液废物，完全失血后不会在同一结算周期重新生成血液废物。
- 右上角的状态图标移至可选客户端模组 [Seraph Status HUD](https://mods.vintagestory.at/seraphstatushud) 1.0.0（`seraphstatushud`），移除旧图标的红色外框，保留图标自带的警示标记、悬停提示和小地图避让。图标较多时，HUD 会调整列数、位置和尺寸，尽量同时显示全部生效状态。未安装时，生命条、人体图和角色面板仍可正常使用。
- 新增茶饮提神图标。悬停可查看茶饮对困倦视效的缓解幅度，入睡或效果结束后图标消失。
- 搭配 [Herbal Infusions](https://mods.vintagestory.at/show/mod/85094) 1.47.0 时，[Seraph Status HUD](https://mods.vintagestory.at/seraphstatushud) 还会显示 26 种原料、陈酿和聚饮效果，以及醉酒和深度醉酒两种状态。

**English**
- Fixed blood waste failing to follow blood loss. Lactate and blood waste now leave in proportion to lost blood, and complete blood loss cannot recreate waste during the same settlement step.
- Moved the upper-right status icons to [Seraph Status HUD](https://mods.vintagestory.at/seraphstatushud) 1.0.0 (`seraphstatushud`), an optional client mod. Removed the red frames from existing icons. Warning symbols, tooltips and minimap avoidance remain. The HUD adjusts the columns, position and icon size to fit all active effects when space is limited. Gauges, the body diagram and the character panel still work without it.
- Added a tea alertness icon. Hover to see how much tea reduces the visual effects of drowsiness. The icon disappears when you fall asleep or the effect wears off.
- With [Herbal Infusions](https://mods.vintagestory.at/show/mod/85094) 1.47.0 installed, [Seraph Status HUD](https://mods.vintagestory.at/seraphstatushud) also displays 26 ingredient, barrel-aging and shared drinking effects, plus two stages of intoxication.

## 1.0.21 — 2026-12-15

**中文**
- 修复低耐力时 [QP](https://mods.vintagestory.at/chiseltools) 手刨和高级缩放仪只改动部分体素的问题。每次刨削开始前检查手部状态和操作间隔，有实际改动才结算一次劳动。

**English**
- Fixed partial strokes at low stamina with [QP](https://mods.vintagestory.at/chiseltools) hand planers and mega pantographs. Each stroke checks hand function and the work interval once and consumes stamina only if it changes voxels.

## 1.0.20 — 2026-12-15

**中文**
- 保留全天自由入睡和每轮共同睡眠 8 小时。全服滚动 24 个游戏小时内共享 10 小时加速额度。额度耗尽时提示玩家，睡眠和恢复按正常速度继续。使用记录随世界保存。
- [Herbal Infusions](https://mods.vintagestory.at/show/mod/85094) 1.32.4 和 1.34.0 的无酒精草药茶可暂时缓解模糊、眼皮下垂和不自主闭眼。持续时间取决于品质和饮用量，每 2 个游戏小时最多触发一次。悬停睡压可查看剩余时间。

**English**
- Kept anytime sleep and 8-hour shared rounds. The world shares 10 hours of sleep acceleration per rolling 24 game hours. When the allowance runs out, sleepers receive a notice and continue resting at normal speed. Usage persists with the world.
- Non-alcoholic teas from [Herbal Infusions](https://mods.vintagestory.at/show/mod/85094) 1.32.4 and 1.34.0 temporarily reduce blur, eyelid droop and involuntary closures. Duration depends on quality and serving size. Tea works once every 2 game hours. Hover over sleep pressure for remaining time.

## 1.0.19 — 2026-12-15

**中文**
- 取消床铺和 K 键的睡意门槛。白天、夜间和雨天均可入睡，睡眠质量影响恢复和增益。
- 全员入睡后累计加速睡眠 8 个游戏小时，一起醒来。等待队友不占时间，提前起身可暂停，全员重新入睡后续计。全员起身后重置。等待队友和恢复加速时会收到提示。
- 取消清晨 06:00、个人恢复满和床铺时限导致的提前起床。睡着后淋雨或浸水只提醒，保留生存风险。

**English**
- Removed the tiredness requirement for beds and K. Players can sleep day or night and in rain. Sleep quality affects recovery and bonuses.
- Players wake together after 8 game hours of shared sleep. Waiting for others does not count. Getting up pauses the timer until everyone sleeps again. It resets when everyone gets up. Sleepers get a notification when waiting for others and when acceleration resumes.
- Removed early wake-ups at 06:00, on full recovery and at individual bed limits. Rain and immersion warn sleepers without waking them. Survival risks still apply.

## 1.0.18 — 2026-12-15

**中文**
- 在 20:00 至次日 06:00 之间入睡，床铺和 K 键地面睡眠可持续至清晨 06:00。白天仍按恢复进度和时限自然醒来。
- 世界睡眠加速时，淋雨和浸水只触发提醒，不会直接唤醒玩家。失温、过热、缺氧和伤害仍然生效。
- 将最佳睡眠体感温度放宽至 16～28°C。新增冰块局部降温、浴后余凉、通风与湿度对蒸发散热的影响，并在睡眠提示中说明。

**English**
- Bed and ground sleep starting between 20:00 and 06:00 can continue until 06:00. Daytime naps still end on recovery or timeout.
- Rain and immersion warn sleepers during world acceleration without directly waking them. Hypothermia, overheating, oxygen loss and damage remain active.
- Expanded optimal sleeping temperature to 16–28°C. Added local ice cooling, lingering relief from cool baths and sleep feedback for ventilation and humidity-dependent evaporation.

## 1.0.17 — 2026-12-14

**中文**
- 降低床铺与 K 键地面睡眠的入睡门槛。睡压、疲劳或睡眠不足任一达到 25% 即满足睡意要求。强光、冷热、皮肤潮湿和地面材质影响恢复，淋雨或浸水仍会打断睡眠。
- 睡眠质量超过 65% 后，疾病恢复期进度最多加快 20%，血液废物基础过滤速度最多提高 15%。保留治疗上限和排泄容量限制。
- 床铺预览显示基础舒适度、环境与身体因素和恢复增益。入睡、质量明显变化和自动醒来时提供提示。

**English**
- Beds and K ground sleep now require 25% sleep pressure, fatigue or sleep debt. Bright light, temperature, damp skin and surfaces affect recovery. Rain exposure and immersion still interrupt sleep.
- Above 65% sleep quality, recovery-stage disease progress gains up to 20% and base blood waste filtration gains up to 15%. Treatment and waste capacity limits still apply.
- Bed previews show base comfort, environmental and physical factors, and recovery bonuses. Notifications explain sleep quality, significant changes and automatic wake-ups.

## 1.0.16 — 2026-12-14

**中文**
- 补齐呕吐动画中下躯干、上躯干和头部关键帧缺失的旋转与位移轴，修复可能导致客户端崩溃或服务端反复报告玩家动画更新失败的空值异常。保留原有姿势与动画时长。

**English**
- Filled in missing rotation and translation axes in the vomiting animation’s torso and head keyframes. This fixes a null value error that could crash the client or cause repeated player animation errors on the server. The pose and duration are unchanged.

## 1.0.15 — 2026-12-14

**中文**
- 修复低睡眠质量玩家在服务端睡眠投票前被提前唤醒、导致多人世界无法加速的问题。有效睡眠质量最低为 30%。
- 保留淋雨、浸水等睡眠中断条件。

**English**
- Fixed low-quality sleepers waking before the server sleep vote, which prevented multiplayer world acceleration. Effective sleep quality now has a 30% minimum.
- Rain and immersion still interrupt sleep.

## 1.0.14 — 2026-12-13

**中文**
- 修复原版疲倦值过低导致高疲劳或高睡压玩家无法上床的问题。生存模式按睡压、疲劳、睡眠不足和环境舒适度判断入睡。
- 按 K 躺下，条件连续满足约 3 秒后入睡。床铺与地面睡眠都参与原版世界加速。先按 G 坐下再按 K 可只休息。
- 床铺类型、地面材质、体感温度、光照、湿润和空气质量动态影响睡眠。淋雨、浸水或舒适度过低会阻止入睡或惊醒玩家。
- 睡眠质量影响睡压、疲劳、睡眠不足与耐力恢复。床铺提示显示睡眠质量与恢复量，睡压提示显示缺觉程度。

**English**
- Fixed vanilla tiredness blocking bed use despite high fatigue or sleep pressure. Survival sleep now considers pressure, fatigue, sleep debt and comfort.
- Press K to lie down and fall asleep after about 3 seconds in suitable conditions. Both bed and ground sleep count toward vanilla time acceleration. Sit with G before pressing K to rest awake.
- Bed type, ground material, thermal comfort, light, dampness and air quality affect sleep as conditions change. Rain, immersion or very low comfort can prevent sleep or wake sleepers.
- Sleep quality affects recovery of sleep pressure, fatigue, sleep debt and stamina. Bed tooltips show quality and recovery rates. Hover over sleep pressure to see sleep debt.

## 1.0.13 — 2026-12-13

**中文**
- 添加 [Herbal Infusions](https://mods.vintagestory.at/show/mod/85094) 1.32.4 可选联动。马尾草酊剂仅加快 [Seraph](https://mods.vintagestory.at/slssmod) 伤口感染进入恢复期后的病程；马尾草药膏仅作用于有污染记录的伤口，提供温和清洁和愈合支持。其他药草的原有效果不变。
- 调整疾病治疗速度加成，使其只影响恢复期，不再加速潜伏或症状阶段。

**English**
- Added an optional [Herbal Infusions](https://mods.vintagestory.at/show/mod/85094) 1.32.4 integration. Horsetail tinctures speed only the recovery phase of [Seraph](https://mods.vintagestory.at/slssmod) wound infections. Horsetail poultices provide modest cleaning and healing support to one wound with recorded contamination. Other herb effects remain unchanged.
- Disease-treatment speed bonuses now affect recovery only, never incubation or symptomatic stages.

## 1.0.12 — 2026-12-13

**中文**
- 单机进入世界时，服务端先发送玩家状态，再开始扫描污染。区块加载与卸载期间分批核对区块，减少反复复制完整区块表和扫描无池塘数据的区域。
- 角色选择期间收到的状态请求会保留到玩家就绪。角色面板在等待首份数据时显示“同步中”，短暂卡顿时保留最近读数，恢复同步后自动刷新。

**English**
- In singleplayer, the server sends player status before starting pollution scans. Chunk checks now run in batches without repeatedly copying the full chunk table, and pond cleanup skips areas with no pond data.
- The server keeps requests received during character selection until the player is ready. The character panel shows “Syncing” on entry, keeps recent readings during short stalls, and refreshes when updates resume.

## 1.0.11 — 2026-12-12

**中文**
- 按动物类别调整原版动物的基础出肉量比例，并根据动物体重计算肉量。
- 对会掉落生肉的动物保证首次收获至少获得一块肉。

**English**
- Adjusted base meat-yield ratios by vanilla animal group and calculate yields from animal weight.
- Guaranteed at least one piece of raw meat on the first harvest from animals that drop raw meat.

## 1.0.10 — 2026-12-11

**中文**
- 限制污染区块协调的处理范围，降低污染重建带来的负载。
- 优化角色面板快照投影，并改为按需请求详细面板数据。

**English**
- Bounded pollution chunk reconciliation to reduce the cost of pollution updates.
- Optimized character-panel snapshot projections and made detailed panel data on-demand.

## 1.0.9 — 2026-12-09

**中文**
- 更新压水井音效，并改进睡眠疲劳恢复。
- 为排泄动作加入音效。

**English**
- Updated hand-pump audio and improved fatigue recovery during sleep.
- Added audio for the defecation action.

## 1.0.8 — 2026-12-09

**中文**
- 改进睡眠后的疲劳恢复。
- 调整压水井音效。

**English**
- Improved fatigue recovery after sleep.
- Adjusted hand-pump audio.

## 1.0.7 — 2026-12-04

**中文**
- 修复大小食槽拒收谷物和蔬菜的问题，旧库存也能正常投喂。混合同种饲料时，污染程度按数量取平均。
- 修复使用旱厕时偶发的掉线和异常仰头。松开 Shift 后再按一次即可原地起身，走开后不会被传回。

**English**
- Fixed small and large troughs rejecting grain and vegetables, including crops from existing saves. Mixing batches of the same feed now averages contamination by quantity.
- Fixed occasional disconnects and unwanted head tilt when using a latrine. Release Shift, then press it again to stand up in place without being pulled back later.

## 1.0.6 — 2026-11-27

**中文**
- 加入餐后能量转化为脂肪的过程，并将其额外产热上限设为 25 W。
- 改进核心体温提示信息、日晒热量、衣物减伤和闪避通知。
- 调整冻伤累积条件、寒战响应和热量交换。

**English**
- Added conversion of post-meal energy into fat, with a 25 W cap on its additional heat production.
- Improved core-temperature tooltips, solar heat, clothing damage reduction, and dodge notifications.
- Refined frostbite accumulation conditions, shivering response, and heat exchange.

## 1.0.5 — 2026-11-26

**中文**
- 新增可操作的压水井及配套零件、配方和音效。
- 修复并改进井结构、水量储存和浴桶接水兼容。

**English**
- Added a usable hand pump with its components, recipes, and audio.
- Fixed and improved well structures, water storage, and bathtub water collection compatibility.

## 1.0.4 — 2026-11-23

**中文**
- 改进卫生、污染来源追踪和污染信息提示，并加强与 [Real Smoke](https://mods.vintagestory.at/realsmoke) 的联动。
- 调整寒战、过热散热、饮水温度和烫伤处理规则。
- 改进铜浴桶加热，并优化模拟与服务端处理性能。
- 扩充游戏内手册指标章节。

**English**
- Improved hygiene, pollution-source tracking and tooltips, and integration with [Real Smoke](https://mods.vintagestory.at/realsmoke).
- Refined shivering, heat dissipation, drinking temperatures, and scald treatment.
- Improved copper-bathtub heating and optimized simulation and server processing performance.
- Expanded the in-game handbook's metric chapters.

## 1.0.3 — 2026-11-22

**中文**
- 发布供附属模组使用的 API v1，涵盖营养、水质、污染、玩家状态、体能和治疗等接口。
- 改进营养手册、食物数据与加工食物营养支持。

**English**
- Released API v1 for addons, covering nutrition, water quality, pollution, player status, fitness, treatment, and related interfaces.
- Improved the nutrition handbook, food data, and support for nutrition in processed foods.

## 1.0.2 — 2026-11-22

**中文**
- 增加与 [Cottage](https://mods.vintagestory.at/cottageindustry) 罐的水处理兼容。
- 改进旱厕粪浆收集与转移。
- 调整肉类产量平衡。

**English**
- Added water-treatment compatibility with [Cottage](https://mods.vintagestory.at/cottageindustry) vats.
- Improved manure-slurry collection and transfer from latrines.
- Rebalanced meat yields.

## 1.0.1 — 2026-11-21

**中文**
- 改进配方元数据兼容与诊断。
- 更新围石篝火模型和实现。

**English**
- Improved recipe metadata compatibility and diagnostics.
- Updated the stone-ring firepit model and implementation.

## 1.0.0 — 2026-11-20

**中文**
- 首次发布，加入营养与消化、饮水与水质、体能与休息、体温与环境、伤病与急救、卫生与污染等生存模拟系统。
- 提供井、浴桶、水处理设施、人体部位图、原生角色面板和中英文游戏内手册。

**English**
- Initial release with survival simulation systems for nutrition and digestion, hydration and water quality, fitness and rest, temperature and environment, injuries and first aid, hygiene, and pollution.
- Included wells, bathtubs, water-treatment fixtures, a body-part diagram, the native character panel, and an in-game handbook in Chinese and English.

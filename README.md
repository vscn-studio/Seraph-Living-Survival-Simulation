# Seraph A Living Survival Simulation

炽天使：生存模拟 **1.0.16**，适用于 Vintage Story **1.22.x**。客户端和服务端均需安装主包。可选调试包仅供客户端使用，并依赖 VSImGui 1.2.7。

[English](README_en.md) · [更新日志 / Changelog](CHANGELOG.md) · [API 文档](API.md)

## 安装

将主包 `vsslssmod-1.0.16.zip` 安装到客户端和服务端的 `Mods` 目录。调试包 `vsslssmoddebug-1.0.16.zip` 为可选项，需要另行安装 VSImGui 1.2.7。服务端与所有客户端应使用同一版本。

Seraph 可独立运行，不要求安装其他玩法模组。唯一必需依赖是 Vintage Story 1.22.x。VSImGui 仅供可选调试包使用，不是主模组的依赖。

## 兼容性

以下模组均为可选项。Seraph 1.0.16 在 Vintage Story 1.22.7 上通过了表中标明版本的 Butchering、Cottage Industry、Herbal Infusions、Real Smoke 和 Smoke and Scent 接口测试。测试只覆盖指定功能，完整整合包仍需游戏内验证。

| 模组 | 联动或状态 | 说明 |
| --- | --- | --- |
| Comfy Beds 0.4.2 | 床铺舒适度 | 读取床铺的原版睡眠效率。仍需在完整整合包中验证实际入睡与唤醒。 |
| Butchering 1.14.3 | 食物与污染 | 保留肉钩熏制前的营养信息，识别腐烂动物尸体与残余物。 |
| Cottage Industry 1.4.1 | 水处理 | 跟踪罐内水量和水质转移。容量、配方、龙头及存档仍由 Cottage Industry 管理。 |
| Herbal Infusions 1.32.4 / 1.34.0 | 草药治疗 | 马尾草酊剂可适度加快伤口感染进入恢复期后的病程；马尾草药膏可清洁一个有污染记录的 Seraph 伤口并辅助愈合。其他药草保持原有效果。 |
| Rustic Cookery | 食物营养联动 | 处理部分餐食份量的原料信息，以便营养模拟读取。 |
| Real Smoke 2.0.0 | 烟雾与气体 | 读取烟雾暴露，联动烟囱排烟和气体输送。测试结果仅针对正式版。 |
| Smoke and Scent 2.3.2 | 篝火烟雾 | Seraph 已计入篝火烟雾暴露时，避免重复扣除饱食度。其他烟气效果保留。 |
| Komet | 性能采样联动 | 可选性能诊断接口，不影响生存模拟。兼容目录中的 2.0.0 仍标记为未测试。 |
| Player Status HUD | 不支持并排使用 | 兼容目录将 1.0.1 列为不支持。Seraph 自带人体部位图与原生角色面板集成。 |

更多版本见[兼容目录](assets/vsslssmod/config/compatibility.json)。其中“未测试”表示该版本尚未完成游戏内验证。其他模组的物品能否参与模拟，取决于 Seraph 能否读取原版属性或专门联动提供的数据。进入世界后可用 `/vsslssmod compat` 查看联动状态。

## 功能

- **营养与消化**：热量、六项营养储备、电解质和可搜索的食物营养手册。糖原充足时，部分餐后能量会转为脂肪，额外产热合计最高 25 W。
- **饮水与水质**：水分吸收、水质污染传播与消退、过滤、煮沸、蒸馏、井水和浴桶处理。
- **体能与休息**：耐力、劳动疲劳、肌肉训练、睡眠、营养增益和疲劳恢复。
- **体温与环境**：日晒遮阳、衣物、风雨、浸水换热、失温与冻伤。环境气温低于 0°C 时，裸露部位才会累积冻伤风险。核心体温提示会显示近期产热与环境信息。
- **伤病与急救**：伤口、出血、绷带、按压止血、免疫与疾病。战斗中，普通衣物可按覆盖部位和衣况吸收最多 10% 的剩余物理伤害，成功闪避会通知双方玩家。
- **卫生与污染**：排泄、洗浴、腐败物污染和 Real Smoke 气体联动。烟雾脏污与角色面板空气污染共用读数，提示可查看来源和变化。土壤病原来自粪污、动物和腐败物，清除污染源后会逐渐衰减。
- **生存设施**：绳桶井、压水井、木浴桶、铜浴桶、导流锅、过滤锅、烟囱、肥皂、堆肥与围石篝火。铜浴桶按游戏时间、热源温度和水量升温。
- **状态界面**：原生角色面板、人体部位图、状态提示和 22 章中英文游戏内手册。手册说明操作、设施、指标含义、变化来源和处理方法。
- **动物肉量**：原版动物按体重和动物类别计算基础肉量，肥瘦与掉落加成影响实际数量。有生肉掉落的动物首次收获至少掉落一块肉。

饮水和洗浴的常规温度范围为 -20～50°C。低温饮水可能伤胃，超过 60°C 会造成热损伤；皮肤烫伤需及时用 -5～26°C 的水冷却。

## 睡眠与环境舒适度

生存模式下，睡压、疲劳或睡眠不足越高，越容易入睡。原版疲倦值不再阻止上床。床铺占用、领地权限和时空风暴规则仍然有效。

- **地面睡眠**　站稳后按 `K` 躺下，条件连续满足约 3 秒后入睡。条件不足时保持闭眼休息。再次按 `K`、移动或受伤会起身。地面一次最多睡 8 游戏小时，休息充分后会提前醒来。
- **世界加速**　床上和地面睡眠都参与原版判定。多人游戏中，所有参与判定的玩家都睡着才会加速。先按 `G` 坐下再按 `K` 可保持清醒。
- **地点选择**　床铺通常比地面舒适。床铺提示显示睡眠质量和每小时恢复量。地面舒适度从高到低为布料或地毯、土壤、沙子、木材、普通材质、石头、碎石路，冰雪和金属更低。
- **环境变化**　选择体感温度适宜、昏暗干燥且通风的位置。过冷、过热、强光、日晒、潮湿和空气污染都会降低舒适度；有效睡眠质量最低为 30%。淋雨、浸水或舒适度过低会阻止入睡，也会让你醒来。
- **恢复**　睡眠质量越高，睡压、疲劳、睡眠不足和耐力恢复越快。睡压超过 70% 时逐渐积累睡眠不足，最多让耐力恢复减慢 10%。悬停睡压可查看缺觉程度。只有睡着才能补回缺觉。

## 操作

| 操作 | 按键或方法 |
| --- | --- |
| 查看角色面板 | `C` |
| 阅读游戏内手册 | `H` |
| 打开营养手册 | 文明核心菜单中的肉图标 |
| 饮用水源 | 对准水源按住 `Shift + 右键` 约 3 秒 |
| 按压止血 | 按住 `P` |
| 躺下尝试入睡或起身 | `K` |
| 坐姿闭眼短休 | 先按 `G` 坐下，再按 `K` |
| 排泄 | `Shift + V` |
| 取消护理动作 | `/vsslssmod cancel` |

快捷键可在游戏设置中修改。对水桶清洗、入座和压水井的操作条件，以及井的安装与配方，详见游戏内手册第 03、05、07、13 章。压水井需要双手空着，对准摇杆按住右键操作，出水嘴下放置敞口容器可接水。

进入世界后，角色面板会在等待首份数据时显示“同步中”。若服务器短暂卡顿，面板会保留上次读数，悬停可查看同步提示。超过 30 秒未更新时，面板会重新等待同步。单机暂停时保留读数，断线后清空。

## 指令

| 指令 | 用途 |
| --- | --- |
| `/vsslssmod`、`/vsslssmod check` | 查看自身状态、指标与行动限制 |
| `/vsslssmod cancel` | 取消护理动作 |
| `/vsslssmod drink`、`/vsslssmod pressure`、`/vsslssmod clean` | 查看饮水、止血和清洗操作提示 |
| `/vsslssmod mode survival\|shadow\|observe` | 管理员切换模拟模式 |
| `/vsslssmod compat`、`/vsslssmod probe` | 管理员检查兼容与运行状态 |
| `/vsslssmod speed <倍率>` | 查看调速提示；实际调速使用原版 `/time speed` |
| `.vsslssmodhud` | 开关人体部位图 |
| `.slssdebug`、`.slsspollution` | 开关活动调试、污染范围显示 |
| `.slssperf start\|stop\|status` | 性能采样，默认 60 秒 |
| `.vsslssmod debug` | 打开可选调试窗口，也可按 `Ctrl + Shift + V`；修改状态需要管理员权限 |

## 配置

配置文件路径相对于游戏数据目录。手动修改后需重启服务端。无效配置会拒绝加载并保留原文件。旧测试版存档和配置不会自动迁移。

| 文件 | 用途 |
| --- | --- |
| `ModConfig/vsslssmod.Server.json` | 首次运行时生成的服务端配置 |
| `ModConfig/vsslssmod.Foods.json` | 可选食物数据覆盖，模板位于主包 `assets/vsslssmod/config/foods.json` |
| `assets/vsslssmod/config/compatibility.json` | 主包内置兼容目录，用于诊断 |

常用服务端配置如下，完整字段以生成的配置文件为准。

| 字段 | 默认值 | 作用 |
| --- | --- | --- |
| `Mode` | `survival` | `survival` 应用生理效果；`shadow` 仅模拟；`observe` 不推进模拟 |
| `EnableClinicalEffects` / `EnableMovementEffects` | `true` | 生理状态与移动影响 |
| `EnableSymptomVisuals` | `true` | 症状视觉效果 |
| `EnableGroundWaterDrinking` / `EnableMedicalActions` / `EnableDefecation` | `true` | 水源饮水、护理和排泄 |
| `DrinkServingL` / `DrinkCooldownRealSeconds` | `0.25` / `3` | 每次饮水量（升）与冷却时间（现实秒） |
| `DigestionGPerGameHour` | `1667` | 每游戏小时食物消化量（克） |
| `Digestion.WaterMlPerHour` / `Digestion.WaterHalfLifeHours` | `2000` / `0.3333333333333333` | 每游戏小时吸水上限（毫升）与胃水吸收半衰期（小时） |
| `SolarPowerWAtFullExposure` | `120` | 太阳直射时吸收的最大热量（瓦），受太阳高度、遮挡和头饰遮阳影响 |
| `ClothingCloByCode` / `HeadgearShadeByCode` | `{}` | 按物品代码设置衣物保暖值和头饰遮阳比例（0–1） |
| `SurfaceWater` / `DiseaseExposure` / `Sanitation` | 配置对象 | 天然水、疾病暴露与卫生污染参数 |
| `Exertion` / `ThermalAdaptation` / `Pain` / `Circulation` | 配置对象 | 劳动、热适应、疼痛与循环参数 |
| `TelemetryEnabled` / `CheckpointSeconds` | `false` / `30` | 遥测开关与存档检查点间隔（现实秒） |

附属与兼容模组开发者可查看 [API v1 接口清单与示例](API.md)，涵盖食物与加工营养、水质、污染源、衣物环境、玩家状态、体能、病原暴露和治疗接口。

## 作者与授权

作者：HansJack、ch4Ver、buzidao9、Zhiketangjiang2、KitamuraEri。

项目代码采用 [MIT 许可证](LICENSE)。模型、图标、音效、游戏衍生素材和数据来源见[素材声明](ASSET-CREDITS.md)与[第三方许可](THIRD-PARTY-NOTICES)。第三方素材遵循各自授权，发行包保留版权声明。README 不包含在发行包内。

# Seraph A Living Survival Simulation

炽天使：生存模拟 **1.0.11**，适用于 Vintage Story **1.22.x**。客户端和服务端均需安装主包。可选调试包仅供客户端使用，并依赖 VSImGui 1.2.7。

[English](README_en.md) · [更新日志 / Changelog](CHANGELOG.md) · [API 文档](API.md)

## 安装

从本仓库的 `artifacts` 目录获取对应版本的 `vsslssmod-1.0.11.zip`。将主包安装到客户端和服务端的 `Mods` 目录。调试包 `vsslssmoddebug-1.0.11.zip` 为可选项，需要另行安装 VSImGui 1.2.7。服务端与所有客户端应使用同一版本。

Seraph 可独立运行，不要求安装其他玩法模组。唯一必需依赖是 Vintage Story 1.22.x。VSImGui 仅供可选调试包使用，不是主模组的依赖。

## 兼容性

Seraph 通过原版游戏运行，以下模组为可选联动，不是运行 Seraph 的前置依赖。联动只覆盖表中所列功能，不能据此推断所有模组组合都经过完整测试。

| 模组 | 联动或状态 | 说明 |
| --- | --- | --- |
| Cottage Industry | 水处理联动 | 对罐内水量与水质转移进行记录；容量、配方、龙头及存档仍由 Cottage Industry 管理。 |
| Rustic Cookery | 食物营养联动 | 处理部分餐食份量的原料信息，以便营养模拟读取。 |
| Real Smoke | 烟雾与气体联动 | 可读取烟雾暴露并联动污染模拟。Real Smoke 未安装时，Seraph 仍可独立运行。兼容目录列出的 2.0.0-pre.11 和 2.0.0-pre.12 尚未完成版本实测。 |
| Komet | 性能采样联动 | 可选性能诊断接口，不影响生存模拟。兼容目录中的 2.0.0 仍标记为未测试。 |
| Player Status HUD | 不支持并排使用 | 兼容目录将 1.0.1 列为不支持。Seraph 自带人体部位图与原生角色面板集成。 |

其他模组可与 Seraph 一起加载，但具体物品或功能是否参与营养、水质、体能等模拟，取决于 Seraph 是否能读取相应的原版属性或专门联动。兼容目录中的“未测试”表示没有完成该模组版本的游戏内验证，不代表已确认兼容。联动接口不匹配时，Seraph 会记录诊断信息并停用对应联动；请以 `/vsslssmod compat` 的运行状态为准。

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

## 操作

| 操作 | 按键或方法 |
| --- | --- |
| 查看角色面板 | `C` |
| 阅读游戏内手册 | `H` |
| 打开营养手册 | 文明核心菜单中的肉图标 |
| 饮用水源 | 对准水源按住 `Shift + 右键` 约 3 秒 |
| 按压止血 | 按住 `P` |
| 闭眼休息 | `K` |
| 排泄 | `Shift + V` |
| 取消护理动作 | `/vsslssmod cancel` |

快捷键可在游戏设置中修改。对水桶清洗、入座和压水井的操作条件，以及井的安装与配方，详见游戏内手册第 03、05、07、13 章。压水井需要双手空着，对准摇杆按住右键操作，出水嘴下放置敞口容器可接水。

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

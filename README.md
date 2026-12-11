# Seraph A Living Survival Simulation

炽天使：生存模拟 **1.0.10**，适用于 Vintage Story 1.22.x。客户端与服务端均需安装主包；可选客户端调试包需要 VSImGui 1.2.7。

## 功能

- 营养与消化：热量、六项营养储备、电解质及可搜索的食物营养手册。
- 农田收获的谷物和蔬菜可按大小食槽各自的饲料清单投放。混合多批同种饲料时，食槽按投入数量合并表面污染。
- 糖原充足时，部分餐后能量会转存为脂肪。转脂对身体的额外产热合计上限为 25 W，可在角色面板的热收支中观察。
- 核心体温悬浮提示可查看最近升温时的产热和环境。战斗中，普通衣物按覆盖部位及衣况吸收最多 10% 的剩余物理攻击伤害，成功闪避会通过普通聊天通知双方玩家。
- 饮水与水质：水分吸收、污染传播与消退、过滤、煮沸、蒸馏和井水。
- 体能与休息：耐力、劳动疲劳、肌肉训练、睡眠与营养增益。
- 体温与环境：日晒遮阳、衣物、风雨、浸水换热、失温与冻伤。环境气温低于 0°C 时，裸露部位才会累计冻伤风险，穿衣覆盖后风险逐渐回落。寒战随核心超过调节目标而减弱，高出 0.5°C 时停止；冷皮肤不再抵消核心过热时的散热响应。
- 伤病与急救：伤口、出血、绷带、按压止血、免疫与疾病。
- 卫生与污染：排泄、洗浴、腐败物污染及 Real Smoke 气体联动；烟雾引起的脏污与角色面板空气污染使用同一读数。悬浮可查看脏污增减来源、速率、近期事件及环境污染来源。土壤病原来自粪污、动物和腐败物，篝火不会产生该项；清除来源后残留逐渐衰减，15°C 时土壤残留约 2 游戏小时减半。
- 生存设施：井、浴桶、导流锅、过滤锅、烟囱、肥皂、堆肥与围石篝火。铜浴桶按游戏时间、热源温度和水量升温，悬浮显示 °C/h。饮水与洗浴常规温度为 -20～50°C，低温饮水可能伤胃，超过 60°C 会造成热损伤；皮肤烫伤需用 -5～26°C 水及时冷却。
- 状态界面：原生角色面板、人体部位图、状态提示和 22 章中英文游戏内手册。第 02–18 章讲操作与设施，第 19–22 章按面板名称解释指标含义、影响、增减来源及处理方法；对应悬浮提示同步说明。

## 操作与指令

压水井与绳桶井共用井壁、地下水补给和水质规则。用任意四颗石头合成石座，放在井壁顶端，按方块提示安装底板、地脚螺栓、一个用烙铁和四张铁板合成的套筒、摇杆和皮活塞。把敞口容器放在出水嘴下，双手空着，对准摇杆按住右键压水。压水井直接使用井内储量作为水量。压水井的自然补水速度是绳桶井的 10 倍，每次按压最多从地下吸入 5 L。储量达到井容量的 90% 时开始滴水，满水时每下最多流出 5 L。停止压水后，井内储量每游戏小时回落 0.15 L。前方的木浴桶、铜浴桶和敞口容器均可接水，溢出或未接住的水会流失。完整配方见游戏内手册第 05 章。

按 `C` 查看角色，按 `H` 阅读手册；文明核心菜单的肉图标打开营养手册。对水源按住 `Shift + 右键` 约 3 秒饮水。按住 `P` 按压止血，`K` 闭眼休息，`Shift + V` 排泄；快捷键可在设置中修改。

按住 `Shift` 并右键旱厕入座。松开 `Shift` 后再按一次即可原地起身，进度完成前起身会取消本次排泄。

空手对已放置水桶按住 `Shift + 右键` 清洗身体/伤口；静止浸水或对准装水的开放木桶按住 `Shift`、不按鼠标，也可尝试清洗。操作条件、水量、温度风险及水质限制见手册第 03、07、13 章。

| 指令 | 用途 |
| --- | --- |
| `/vsslssmod`、`/vsslssmod check` | 查看自身状态、指标与行动限制 |
| `/vsslssmod cancel` | 取消护理动作 |
| `/vsslssmod drink`、`/vsslssmod pressure`、`/vsslssmod clean` | 查看饮水、止血和清洗操作提示 |
| `/vsslssmod mode survival\|shadow\|observe` | 管理员切换模拟模式 |
| `/vsslssmod compat`、`/vsslssmod probe` | 管理员检查兼容与运行状态 |
| `/vsslssmod speed <倍率>` | 查看游戏日历调速提示，实际调速使用原版 `/time speed` |
| `.vsslssmodhud` | 开关人体部位图 |
| `.slssdebug`、`.slsspollution` | 开关活动调试、污染范围显示 |
| `.slssperf start\|stop\|status` | 性能采样，默认采样 60 秒 |
| `.vsslssmod debug` | 打开可选调试窗口，也可按 `Ctrl + Shift + V`；修改状态需要管理员权限 |

## 配置

以下 `ModConfig` 路径相对于游戏数据目录。手动修改后重启服务端；无效配置会拒绝加载并保留原文件，旧测试版存档和配置不自动迁移。

| 文件 | 用途 |
| --- | --- |
| `ModConfig/vsslssmod.Server.json` | 首次运行生成的服务端配置 |
| `ModConfig/vsslssmod.Foods.json` | 可选食物数据覆盖；以主包内 `assets/vsslssmod/config/foods.json` 为模板 |
| `assets/vsslssmod/config/compatibility.json`（包内） | 内置兼容目录，用于诊断 |

常用服务端配置（完整字段以生成文件为准）：

| 字段 | 默认值 | 作用 |
| --- | --- | --- |
| `Mode` | `survival` | `survival` 应用生理效果；`shadow` 仅模拟；`observe` 不推进模拟 |
| `EnableClinicalEffects` / `EnableMovementEffects` | `true` | 生理状态与移动影响 |
| `EnableSymptomVisuals` | `true` | 症状视觉效果 |
| `EnableGroundWaterDrinking` / `EnableMedicalActions` / `EnableDefecation` | `true` | 水源饮水、护理、排泄 |
| `DrinkServingL` / `DrinkCooldownRealSeconds` | `0.25` / `3` | 每次饮水量（升）与冷却（现实秒） |
| `DigestionGPerGameHour` | `1667` | 每游戏小时食物消化量（克） |
| `Digestion.WaterMlPerHour` / `Digestion.WaterHalfLifeHours` | `2000` / `0.3333333333333333` | 每游戏小时吸水上限（毫升）与胃水吸收半衰期（小时） |
| `SolarPowerWAtFullExposure` | `120` | 太阳直射时角色吸收的最大热量（瓦），随太阳高度、方块遮挡和帽子遮阳降低 |
| `ClothingCloByCode` / `HeadgearShadeByCode` | `{}` | 衣物保暖值与头饰遮阳比例（0–1），按物品代码指定 |
| `SurfaceWater` / `DiseaseExposure` / `Sanitation` | 配置对象 | 天然水、疾病暴露与卫生污染参数 |
| `Exertion` / `ThermalAdaptation` / `Pain` / `Circulation` | 配置对象 | 劳动、热适应、疼痛与循环参数 |
| `TelemetryEnabled` / `CheckpointSeconds` | `false` / `30` | 遥测开关与存档检查点间隔（现实秒） |

附属与兼容模组开发者可使用 [API v1 接口清单与示例](API.md)，包含食物与加工营养、水质、污染源、衣物环境、玩家状态、体能、病原暴露和治疗接口。

## 作者与授权

作者：HansJack、ch4Ver、buzidao9、Zhiketangjiang2、KitamuraEri。

项目代码采用 [MIT](LICENSE)。模型、图标、音效、游戏衍生素材和数据来源见 [素材声明](ASSET-CREDITS.md) 与 [第三方许可](THIRD-PARTY-NOTICES)。第三方素材遵循各自授权；发行包保留版权声明，不包含此 README。

# 服务端事件目录 v0.1

这是独立服务端的功能覆盖目录，不是原版类名、SMAPI 事件 API 或网络消息编号的清单。目标版本仍是 1.6.15；尚未逐项核对该程序集。不能将本目录视为“原版全部事件已被穷尽”。具体任务、节日、物品和剧情通过 ID 参数表达，不为每个内容实例创建一个事件类型。

**状态标记：已实现**表示独立原型已有同名 ServerEvent；其行为范围仍受原型限制（例如合成地图、没有原版协议）。**待设计**表示建议的业务概念，尚未承诺必须建立独立 C# 类型。新增项应在落实玩法时明确更新权、事务边界、载荷和同步范围。

## 使用规则

- 请求与事件分开：`OpenChest` 是请求，`ChestOpened` 才是已成立事实；被拒绝的请求不能产生成功事件。
- 基础事实与业务原因不要重复应用。一次收获可形成“作物变化 + 库存变化”的同一提交；`CropHarvested` 若用于通知，不应再次增加物品。实现时选择一个明确的状态写入路径。
- `ItemsTransferred` 已覆盖移动、分堆、合堆，不额外定义会重复扣加物品的 Split/Merge 事务。
- 生命周期事件不全是业务存档：连接、锁、同步和诊断通常不持久化；物品、进度等是持久状态；表现信号通常只发送一次。
- 个人进度与共享进度必须有显式作用域。原版支持共享或独立钱包，任务进度也不能笼统归为团队共享。[多人规则参考](https://stardewvalleywiki.com/Multiplayer)
- 客户端可以产生状态差量。这里的“服务端事件”表示服务端已接受/处理的事实，不表示其全部计算最初都必须发生在服务端。
- `...Changed` 不代表每帧都广播或存盘；只在有业务意义的变化或规定的同步节拍产生。


共 28 类、325 个候选事件，325 个均有独立原型实现。客户端本地行为另列。


## 1. 服务端与世界生命周期

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `WorldCreated` | 新世界创建 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `WorldLoaded` | 世界加载完成 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `WorldMigrated` | 存档结构升级完成 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `WorldSaveStarted` | 开始保存固定版本快照 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `WorldSaveCompleted` | 快照保存成功 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `WorldSaveFailed` | 快照保存失败 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `ServerStopping` | 停止接受新业务输入 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `ServerStopped` | 完成停服 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `WorldRecoveryCompleted` | 从备份恢复世界 | 已实现 | [S0](implementation-roadmap.md#s0) |

## 2. 连接、角色与权限

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `ConnectionOpened` | 建立会话 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `PlayerJoinReserved` | 预占角色 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `PlayerJoined` | 服务端接纳角色并建立同步基线 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `PlayerJoinAborted` | 加入准备失败或取消 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `PlayerLeft` | 角色离开在线世界 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `SessionClosed` | 会话关闭 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `PlayerCreated` | 创建持久角色记录 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `PlayerDeleted` | 删除角色及关联数据 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `PlayerCustomizationChanged` | 角色姓名和外观数据改变 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `PlayerPermissionChanged` | 角色操作权限改变 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `PlayerBanChanged` | 封禁状态改变 | 已实现 | [S0](implementation-roadmap.md#s0) |

## 3. 复制、协调与服务诊断

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `ReplicationBaselineEstablished` | 为连接建立对象同步基线 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `ReplicationScopeChanged` | 连接订阅的场景或对象范围改变 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `ReplicationResyncRequired` | 需要重新同步对象 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `ResourceLockGranted` | 取得共享资源锁 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ResourceLockReleased` | 释放共享资源锁 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ReadyCheckStarted` | 创建多人准备检查 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `PlayerReadyChanged` | 某玩家的准备状态改变 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `ReadyCheckCompleted` | 准备检查完成 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `ReadyCheckCancelled` | 准备检查取消 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `SimulationTimeDiscarded` | 补算预算导致部分耗时被丢弃 | 已实现 | [S0](implementation-roadmap.md#s0) |

## 4. 日历、时钟与天气

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `WorldClockPaused` | 暂停游戏时间 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `WorldClockResumed` | 恢复游戏时间 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `GameTimeAdvanced` | 日内时间推进 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `DayBoundaryReached` | 到达日内时间边界 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `SeasonChanged` | 季节改变 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `YearChanged` | 年份改变 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `WeatherForecastChanged` | 地区次日天气确定或改变 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `LocationWeatherChanged` | 地区当前天气状态改变 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `DailyLuckChanged` | 每日运气改变 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `LightningStrikeResolved` | 一次雷击及其游戏影响已结算 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `SpecialWeatherStarted` | 特殊天气状态开始 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `SpecialWeatherEnded` | 特殊天气状态结束 | 已实现 | [S11](implementation-roadmap.md#s11) |

## 5. 睡眠与跨天

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `PlayerSleepStateChanged` | 玩家上床、离床或就寝状态改变 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `DayTransitionStarted` | 开始跨天状态机 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `DaySettlementCompleted` | 完成本日结算 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `OvernightWorldUpdated` | 完成夜间世界更新阶段 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `OvernightRandomEventResolved` | 夜间随机事件及其状态影响已结算 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `DayTransitionSaveCompleted` | 跨天所需保存成功 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `DayTransitionFailed` | 跨天阶段失败，需要恢复或重试 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `DayStarted` | 新一天已就绪并恢复运行 | 已实现 | [S3](implementation-roadmap.md#s3) |

## 6. 玩家移动与场景

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `PlayerPositionChanged` | 同一场景内位置或朝向改变 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `PlayerLocationChanged` | 切换场景或传送位置 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `LocationCreated` | 动态或新建场景加入世界 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `LocationActivated` | 场景开始需要活跃模拟 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `LocationDeactivated` | 场景不再需要活跃模拟 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `LocationRemoved` | 移除临时场景 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `PlayerMountChanged` | 玩家上马或下马 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `PlayerEmoteTriggered` | 产生需要远端可见的表情信号 | 已实现 | [S0](implementation-roadmap.md#s0) |

## 7. 玩家生命、体力与状态效果

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `PlayerHealthChanged` | 生命值变化 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `PlayerStaminaChanged` | 体力变化 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `PlayerDamaged` | 一次伤害结算完成 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `PlayerHealed` | 一次治疗结算完成 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `PlayerExhaustionChanged` | 疲劳状态变化 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `PlayerPassedOut` | 昏倒状态成立 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `PlayerRescued` | 救援与回到恢复位置 | 已实现 | [S3](implementation-roadmap.md#s3) |
| `PlayerLossesApplied` | 昏倒或战败造成的金钱/物品损失结算 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `BuffApplied` | 状态效果生效 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `BuffRefreshed` | 状态效果持续时间或强度更新 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `BuffExpired` | 状态效果到期 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `BuffRemoved` | 状态效果提前移除 | 已实现 | [S2](implementation-roadmap.md#s2) |

## 8. 物品、背包与装备

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `ItemsTransferred` | 槽位间物品转移，包含分堆与合堆 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ItemsGranted` | 获得有明确来源的物品 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ItemsConsumed` | 消耗物品 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ItemsDiscarded` | 销毁或丢弃物品，掉落实体由具体规则决定 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ItemAttributesChanged` | 品质或实例属性改变 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `InventoryCapacityChanged` | 背包或容器容量改变 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `InventorySorted` | 库存排序完成 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `EquipmentChanged` | 装备栏改变 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `ActiveItemChanged` | 当前手持工具或物品改变 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `ItemRecoveryCompleted` | 找回丢失物品 | 已实现 | [S7](implementation-roadmap.md#s7) |

## 9. 箱子与其他容器

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `ChestOpened` | 取得箱子租约 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ChestClosed` | 释放箱子租约 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ChestPlaced` | 箱子放置到场景 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ChestMoved` | 箱子位置改变 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ChestRemoved` | 箱子移除并处理其内容物 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ChestAppearanceChanged` | 箱子颜色等共享外观改变 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ContainerCapacityChanged` | 容器容量变化 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `GlobalInventoryLinked` | 容器连接到全局共享库存 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `FridgeContentsChanged` | 冰箱库存发生业务变化（可由通用库存事件表达） | 已实现 | [S6](implementation-roadmap.md#s6) |

## 10. 掉落物与采集

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `WorldDropSpawned` | 生成世界掉落物 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `WorldDropPositionChanged` | 掉落物逻辑位置变化 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `WorldDropClaimChanged` | 掉落物拾取归属改变 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `WorldDropPickedUp` | 掉落物转入玩家库存 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `WorldDropRemoved` | 掉落物到期或被清理 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ForageSpawned` | 生成采集物 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `ForageExpired` | 移除过季的未拾取采集物 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `ForageCollected` | 采集物被收集 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `ArtifactSpotDug` | 挖掘文物点并结算产物 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `GarbageCanSearched` | 垃圾桶搜寻状态与结果确定 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `PanningCompleted` | 淘金结果结算 | 已实现 | [S4](implementation-roadmap.md#s4) |

## 11. 土地、浇水与种植

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `SoilTilled` | 土地变为耕地 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `SoilRemoved` | 耕地恢复或被清理 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `SoilWatered` | 耕地浇水 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `SoilMoistureChanged` | 土壤湿润状态更新 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `FertilizerApplied` | 施加肥料 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `FertilizerRemoved` | 肥料移除或失效 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `CropPlanted` | 种子种入土地 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `CropGrowthAdvanced` | 作物生长阶段改变 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `CropMatured` | 作物达到可收获状态 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `CropHarvested` | 作物收获及产物结算 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `CropRegrowthStarted` | 多次收获作物进入再生阶段 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `CropWithered` | 作物枯萎 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `CropRemoved` | 作物被移除 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `CropEaten` | 作物被动物等世界规则损毁 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `GiantCropFormed` | 形成巨大作物 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `GiantCropHarvested` | 巨大作物被破坏并产出物品 | 已实现 | [S4](implementation-roadmap.md#s4) |

## 12. 树木、草与环境资源

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `TreePlanted` | 种植树木 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `TreeGrowthAdvanced` | 树木生长阶段改变 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `TreeDamaged` | 树木受到作用并改变耐久状态 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `TreeFelled` | 树木被砍倒并结算产物 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `FruitProduced` | 果树产出果实 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `FruitHarvested` | 果实被采集 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `TreeShaken` | 摇树及产物结算 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `TapperChanged` | 野树上的采集器安装、进度、收取或拆卸 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `GrassSpread` | 草地扩展 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `GrassCut` | 割草及产物结算 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `GrassTrimmed` | 镰刀修剪多格牧草 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `DebrisGenerated` | 生成石头、杂草、枝条等环境杂物 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `ResourceNodeDepleted` | 石块、矿石、树桩等资源耗尽 | 已实现 | [S4](implementation-roadmap.md#s4) |
| `VeinBroken` | 当天矿脉耗尽，记录采矿者、楼层、坐标和共享掉落 ID | 已实现 | [S4](implementation-roadmap.md#s4) |

## 13. 机器与加工

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `MachineInputAccepted` | 机器接受原料并完成库存扣除 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `MachineProcessingStarted` | 机器开始加工 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `MachineProgressChanged` | 加工进度发生有意义的变化 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `MachineOutputReady` | 加工完成，产物可领取 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `MachineOutputCollected` | 产物转移到库存 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `MachineProcessingCancelled` | 加工被取消或清理 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `MachineStateChanged` | 机器开关或其他运行状态改变 | 已实现 | [S5](implementation-roadmap.md#s5) |

## 14. 制作、烹饪、工具与锻造

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `RecipeLearned` | 解锁制作或烹饪配方 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `ItemCrafted` | 制作完成，材料与产物同一事务结算 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `MealCooked` | 烹饪完成 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `FoodConsumed` | 进食完成并产生对应属性效果 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `ToolUseResolved` | 工具使用完成，记录目标、蓄力等级、体力消耗和剩余耐久 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `ToolPowerChanged` | 工具蓄力开始、升级、释放或中断 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `ToolUpgradeStarted` | 工具升级开始 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `ToolUpgradeCompleted` | 工具升级完成 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `ToolUpgradeCollected` | 领取升级后的工具 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `ToolChargeChanged` | 工具储量改变，例如水壶用水和补水 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `ItemForged` | 锻造或附魔完成 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `ItemUnforged` | 解除锻造并结算返还 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `TrinketEffectChanged` | 饰品提供的游戏效果改变 | 已实现 | [S7](implementation-roadmap.md#s7) |

## 15. 建筑、家具与农场设施

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `BuildingConstructionStarted` | 建筑施工开始 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `BuildingConstructionAdvanced` | 施工剩余时间变化 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `BuildingConstructionCompleted` | 施工完成 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `BuildingUpgradeStarted` | 建筑升级开始 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `BuildingUpgradeCompleted` | 建筑升级完成 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `BuildingMoved` | 移动建筑及关联入口 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `BuildingDemolished` | 拆除建筑并处理内部状态 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `BuildingAppearanceChanged` | 建筑外观改变 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `CabinAssigned` | 小屋与角色绑定 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `HouseRenovated` | 住宅布局或房间改变 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `FurniturePlaced` | 放置家具 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `FurnitureMoved` | 移动或旋转家具 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `FurnitureRemoved` | 移除家具 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `RoomDecorationChanged` | 墙纸、地板等装饰改变 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `FenceStateChanged` | 栅栏耐久或连接状态变化 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `GateStateChanged` | 门或栅栏门开关 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `ObjectPlaced` | 放置普通世界物件 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `SignDisplayChanged` | 变更或清除木牌的物品图标 | 已实现 | [S1](implementation-roadmap.md#s1) |
| `ObjectRemoved` | 移除普通世界物件 | 已实现 | [S1](implementation-roadmap.md#s1) |

## 16. 动物、宠物与坐骑

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `AnimalPurchased` | 购买并登记农场动物 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalBorn` | 动物出生 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `IncubationStarted` | 鸡舍收下一枚蛋并开始计时 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalHatched` | 孵化动物 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalHomeChanged` | 动物住所改变 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalFed` | 动物进食或喂养结果成立 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalGrazed` | 动物吃掉一格牧草并记为今日已进食 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalPetted` | 抚摸动物产生状态变化 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalStateChanged` | 心情、友好度、年龄等动物状态改变 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalPositionChanged` | 动物位置同步 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalProduceCreated` | 动物生成产物 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalProduceCollected` | 挤奶、剪毛等收集产物 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalSold` | 出售动物 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalRemoved` | 动物因世界规则移除 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `PetAdopted` | 收养宠物 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `PetFriendshipChanged` | 宠物友好度改变 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `PetBowlFilled` | 宠物水碗状态变化 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `HorseOwnershipChanged` | 马匹归属改变 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `HorseLocationChanged` | 马匹位置或场景改变 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `AnimalDoorChanged` | 畜舍门状态改变 | 已实现 | [S6](implementation-roadmap.md#s6) |

## 17. 钓鱼与鱼塘

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `FishingCastStarted` | 抛竿的共享状态成立 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `FishingBiteTriggered` | 咬钩状态成立 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `FishingAttemptEnded` | 钓鱼尝试结束或取消 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `FishCaught` | 捕获结果结算 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `FishingTreasureGranted` | 钓鱼宝箱产物结算 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `FishingConsumableChanged` | 鱼饵或浮标消耗变化 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `CrabPotBaited` | 蟹笼投饵 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `CrabPotCatchReady` | 蟹笼产物就绪 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `CrabPotHarvested` | 蟹笼产物收取 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `FishPondStockChanged` | 鱼塘鱼种或数量改变 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `FishPondRequestChanged` | 鱼塘任务状态改变 | 已实现 | [S6](implementation-roadmap.md#s6) |
| `FishPondProduced` | 鱼塘生成产物 | 已实现 | [S6](implementation-roadmap.md#s6) |

## 18. 战斗与危险环境

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `AttackResolved` | 一次攻击结果结算 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `ProjectileSpawned` | 生成需要共享的投射物 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `ProjectileHit` | 投射物命中并结算 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `ProjectileRemoved` | 投射物生命周期结束 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `MonsterSpawned` | 怪物生成 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `MonsterStateChanged` | 怪物行为或位置状态改变 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `MonsterDamaged` | 怪物受伤 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `MonsterDefeated` | 怪物死亡与掉落结算 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `ExplosionResolved` | 游戏内爆炸作用完成 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `PlayerCombatRewardGranted` | 战斗奖励结算 | 已实现 | [S7](implementation-roadmap.md#s7) |

## 19. 矿洞、骷髅洞穴与火山

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `DungeonLevelGenerated` | 生成动态地牢层 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `DungeonLevelEntered` | 玩家进入地牢层 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `DungeonLevelRetired` | 临时地牢层清理 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `LadderRevealed` | 梯子出现 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `ShaftUsed` | 进入竖井及下落结果结算 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `MineProgressChanged` | 矿洞或电梯进度改变 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `MineTargetMoved` | 同层玩家共享敌人的追击位置，空层后重置 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `DungeonRewardClaimed` | 领取地牢奖励 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `DungeonSwitchChanged` | 地牢开关状态改变 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `DungeonGateOpened` | 地牢门开启 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `VolcanoBridgeChanged` | 火山通路状态改变 | 已实现 | [S7](implementation-roadmap.md#s7) |
| `DungeonDifficultyChanged` | 地牢难度或挑战状态改变 | 已实现 | [S7](implementation-roadmap.md#s7) |

## 20. NPC 与日程

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `NpcSpawned` | NPC 加入场景 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `NpcScheduleAssigned` | 当天日程确定 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `NpcPositionChanged` | NPC 逻辑位置改变 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `NpcLocationChanged` | NPC 跨场景移动 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `NpcActivityChanged` | NPC 当前活动或工作状态改变 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `NpcDialogueOutcomeApplied` | 对话选择产生持久游戏影响 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `NpcHomeChanged` | NPC 居所改变 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `NpcRemoved` | NPC 从当前世界实体集合移除 | 已实现 | [S8](implementation-roadmap.md#s8) |

## 21. 社交、婚姻与家庭

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `GiftGiven` | 赠礼事务完成 | 已实现 | [S9](implementation-roadmap.md#s9) |
| `FriendshipChanged` | 友好度改变 | 已实现 | [S9](implementation-roadmap.md#s9) |
| `RelationshipStatusChanged` | 交往关系改变 | 已实现 | [S9](implementation-roadmap.md#s9) |
| `MarriageProposalResolved` | 求婚结果成立 | 已实现 | [S9](implementation-roadmap.md#s9) |
| `WeddingScheduled` | 婚礼排期确定 | 已实现 | [S9](implementation-roadmap.md#s9) |
| `WeddingCompleted` | 婚礼完成 | 已实现 | [S9](implementation-roadmap.md#s9) |
| `DivorceCompleted` | 离婚结算完成 | 已实现 | [S9](implementation-roadmap.md#s9) |
| `ChildEventResolved` | 家庭子女事件结果成立 | 已实现 | [S9](implementation-roadmap.md#s9) |
| `ChildGrowthAdvanced` | 孩子成长阶段改变 | 已实现 | [S9](implementation-roadmap.md#s9) |
| `PlayerGiftTransferred` | 玩家间赠物完成 | 已实现 | [S9](implementation-roadmap.md#s9) |
| `PlayerMarriageChanged` | 玩家之间婚姻状态改变 | 已实现 | [S9](implementation-roadmap.md#s9) |

## 22. 任务、订单、邮件与奖励

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `QuestAccepted` | 接受任务 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `QuestProgressChanged` | 任务进度变化 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `QuestCompleted` | 满足任务完成条件 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `QuestRewardClaimed` | 领取任务奖励 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `QuestCancelled` | 取消任务 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `QuestExpired` | 任务到期 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `SpecialOrderOffered` | 生成可接取的特别订单 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `SpecialOrderAccepted` | 接取特别订单 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `SpecialOrderProgressChanged` | 订单目标进度变化 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `SpecialOrderCompleted` | 订单完成 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `SpecialOrderFailed` | 订单失败或到期 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `MailScheduled` | 邮件进入待投递队列 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `MailDelivered` | 邮件可领取 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `MailRead` | 邮件已读状态改变 | 已实现 | [S8](implementation-roadmap.md#s8) |
| `MailAttachmentClaimed` | 邮件附件或奖励已领取 | 已实现 | [S8](implementation-roadmap.md#s8) |

## 23. 经济、商店与出货

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `WalletBalanceChanged` | 个人或团队钱包余额变化 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `WalletModeChanged` | 共享/独立钱包模式改变 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `MoneyTransferred` | 玩家间或钱包间转账 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `ShopStockRefreshed` | 商店库存更新 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `ShopPurchaseCompleted` | 购买事务完成 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `ShopSaleCompleted` | 出售事务完成 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `ShopBarterCompleted` | 以物易物交易完成 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `ShippingItemDeposited` | 物品放入出货箱 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `ShippingItemWithdrawn` | 从出货箱撤回物品 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `ShippingSettled` | 出货收入结算 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `CurrencyBalanceChanged` | 非金币货币余额变化 | 已实现 | [S5](implementation-roadmap.md#s5) |
| `ServicePurchased` | 购买背包扩容等服务并结算 | 已实现 | [S5](implementation-roadmap.md#s5) |

## 24. 技能、图鉴、书籍与精通

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `SkillExperienceGained` | 获得技能经验 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `SkillLevelChanged` | 技能等级改变 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `ProfessionChosen` | 选择技能专精 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `ProfessionChanged` | 重置技能专精 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `MasteryExperienceGained` | 获得精通经验 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `MasteryRewardClaimed` | 领取精通奖励 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `BookRead` | 读书并结算效果 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `BookPowerUnlocked` | 解锁书籍能力 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `CollectionEntryRecorded` | 图鉴或收集记录改变 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `AchievementUnlocked` | 游戏内成就条件成立 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `StatChanged` | 有业务意义的统计计数变化 | 已实现 | [S2](implementation-roadmap.md#s2) |

## 25. 社区中心、Joja 与世界解锁

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `BundleContributionAdded` | 向献祭包提交物品 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `BundleCompleted` | 完成献祭包 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `BundleRewardClaimed` | 领取献祭包奖励 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `CommunityRoomCompleted` | 社区中心房间完成 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `CommunityCenterRestored` | 社区中心恢复完成 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `JojaMembershipPurchased` | 购买 Joja 会员 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `CommunityUpgradePurchased` | 购买社区或 Joja 项目 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `WorldAreaUnlocked` | 世界区域解锁 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `WorldRouteChanged` | 公交、矿车等路线可用性改变 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `WorldFlagChanged` | 个人或团队的剧情与世界标志设置、变更或清除 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `MuseumItemDonated` | 博物馆捐赠完成 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `MuseumLayoutChanged` | 博物馆展品布局改变 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `MuseumRewardClaimed` | 领取博物馆奖励 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `PerfectionProgressChanged` | 完美度进度变化 | 已实现 | [S10](implementation-roadmap.md#s10) |

## 26. 姜岛、浣熊与其他进度系统

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `GoldenWalnutFound` | 发现核桃并更新收集状态 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `IslandUpgradePurchased` | 购买岛屿升级 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `IslandPuzzleResolved` | 岛屿谜题结算 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `IslandResortStateChanged` | 度假村经营状态改变 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `IslandVisitorScheduleChanged` | 岛上访客安排改变 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `RaccoonRequestChanged` | 浣熊请求阶段改变 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `RaccoonRequestCompleted` | 完成浣熊请求 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `SpecialCollectibleFound` | 特殊收集目标完成 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `SecretNoteRead` | 阅读秘密纸条或日记并记录 | 已实现 | [S10](implementation-roadmap.md#s10) |
| `TreasureResolved` | 藏宝线索的结果结算 | 已实现 | [S10](implementation-roadmap.md#s10) |

## 27. 节日、剧情与小游戏

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `FestivalScheduled` | 节日安排确定 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `FestivalStarted` | 进入节日运行阶段 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `FestivalParticipationChanged` | 玩家节日参与状态变化 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `FestivalPhaseChanged` | 节日环节切换 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `FestivalScoreChanged` | 节日竞赛分数变化 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `FestivalRewardGranted` | 节日奖励结算 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `FestivalEnded` | 节日结束 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `StoryEventStarted` | 需要协调的剧情事件开始 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `StoryChoiceApplied` | 剧情选择生效 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `StoryEventCompleted` | 剧情完成及进度记录 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `StoryEventSkipped` | 剧情跳过并应用必要结果 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `MinigameSessionStarted` | 需要共享的小游戏会话开始 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `MinigameScoreChanged` | 需保存或同步的小游戏成绩变化 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `MinigameRewardGranted` | 小游戏奖励结算 | 已实现 | [S11](implementation-roadmap.md#s11) |
| `MinigameSessionEnded` | 小游戏会话结束 | 已实现 | [S11](implementation-roadmap.md#s11) |

## 28. 多人通信与可见动作

| 事件 | 含义 | 状态 | 主责阶段 |
| --- | --- | --- | --- |
| `ChatMessageAccepted` | 聊天消息接受并确定接收范围 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `AnnouncementPublished` | 服务端公告发布 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `PlayerNotificationIssued` | 需要通知特定玩家的业务结果 | 已实现 | [S0](implementation-roadmap.md#s0) |
| `SharedSoundTriggered` | 产生需要其他玩家播放的声音信号 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `SharedVisualEffectTriggered` | 产生需要其他玩家看到的特效信号 | 已实现 | [S2](implementation-roadmap.md#s2) |
| `PlayerActionPresentationTriggered` | 需要远端展示的工具动作等表现信号 | 已实现 | [S2](implementation-roadmap.md#s2) |

## 客户端本地事件：默认不进入世界业务事件总线

| 本地行为 | 服务端的关联边界 |
| --- | --- |
| 按键、鼠标、手柄输入 | 仅接收它最终产生的操作请求或协议状态 |
| 摄像机移动、缩放、屏幕震动 | 一般本地处理；共享震动可来自表现信号 |
| 菜单打开、光标悬停、物品提示 | 不改变世界；箱子菜单涉及的访问租约例外 |
| 纹理加载、字体缓存、分辨率改变 | 不进入世界状态 |
| 每帧角色动画、粒子插值 | 客户端根据同步状态绘制 |
| 背景音乐切换、音量调整 | 一般本地处理；共享触发与播放实现分开 |
| 对话文字逐字显示 | 对话中产生的物品/关系/任务结果才进入业务链路 |
| 钓鱼小游戏输入与本地显示 | 哪些结果由服务端接受/验证需按原版协议确认 |
| 过场淡入淡出、地图加载画面 | 与场景切换完成事实分开，不假造客户端完成 ACK |
| 本地截图和界面偏好 | 不进入服务端持久世界 |

## 实现分层建议

详细依赖、状态模型、请求及验收条件见 [分阶段实施路线图](implementation-roadmap.md)。每个候选事件已标注唯一主责阶段。

顺序修正：基础属性/工具与可恢复跨天先于完整种植、加工、出货；后续玩法接入统一阶段钩子。协议层单独验证，不以全部玩法完成作为开始验证兼容性的前提。

## 后续每个事件应补齐的规格

通用信封复用 EventId、RunId、EventSequence、WorldRevision、Tick、CausationId、CorrelationId。业务载荷至少明确：玩家/实体/位置标识、作用域、变更内容、业务原因、关联事务、客户端同步对象。与多个资源有关的变更应共享一次提交版本。

例如购买、制作、收获、拾取通常同时涉及库存和世界/货币，不能让两个互不关联的订阅者分别扣除和增加。事件目录本身不提供原子性，实际处理器负责校验和一次提交。

## 资料与证据边界

- 事件名称与 [ValleyServer.Standalone](../src/ValleyServer.Standalone) 程序集中的具体 `ServerEvent` 类型对应。自动化回归逐项比对本表与实施路线图。
- [官方 1.6 更新说明](https://www.stardewvalley.net/stardew-valley-1-6-update-full-changelog/)用于检查玩法覆盖，包括精通、书籍和新增节日；并不定义上述内部事件名称。
- [多人规则说明](https://stardewvalleywiki.com/Multiplayer)用于提醒共享状态与个人进度的差别。
- [已有服务端事件模型](server-event-model.md)与[物品和箱子模型](items-and-chests.md)定义当前落地的处理约束。

本表的覆盖范围是内部合成规则。实际实现、样例参数、控制台用法和限制见[运行说明](../src/ValleyServer.Standalone/README.md)。

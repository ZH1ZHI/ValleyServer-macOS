# 独立服务端分阶段实施路线图

本路线图为[目录中的 325 项候选事件](game-event-catalog.md)逐项指定主责阶段。多个事件可以共用处理逻辑。实现状态随各阶段交付更新。

## 当前基线

独立服务端已覆盖 S0–S11 的合成规则，支持 schema v56 快照与 v1–v55 迁移，325 个事件类型。验收范围为内部请求、状态、事件、按会话分发与存档恢复。地图、物品、配方、数值和剧情使用合成样例。另有单独的[原版客户端联机验收](lan-acceptance.md)，按玩法记录已有的协议和双客户端覆盖。

优先级：P0 = 扩展任何玩法前的基础；P1 = 最小农场经营闭环；P2 = 常规多人游玩系统；P3 = 长期内容与复杂协同。编号是推荐交付顺序，明确依赖才是必须满足的前置条件。

## 依赖关系

```mermaid
flowchart TD
  S0["S0 运行基础"] --> S1["S1 实体与库存"]
  S1 --> S2["S2 属性与规则"]
  S2 --> S3["S3 跨天"]
  S2 --> S4["S4 耕种采集"]
  S3 --> S4
  S2 --> S5["S5 加工经济"]
  S3 --> S5
  S4 --> S6["S6 建筑养殖"]
  S5 --> S6
  S2 --> S7["S7 钓鱼战斗地牢"]
  S3 --> S7
  S5 --> S7
  S4 --> S8["S8 NPC任务邮件"]
  S5 --> S8
  S6 --> S9["S9 社交家庭"]
  S8 --> S9
  S6 --> S10["S10 长期进度"]
  S7 --> S10
  S8 --> S10
  S9 --> S11["S11 节日剧情"]
  S10 --> S11
```

S4 与 S5、S6 与 S7/S8 等存在可独立设计的分支，但当前没有要求同时开发。S3 的跨天框架使用可扩展的阶段钩子，S4/S5/S6 登记各自更新，不能反过来要求框架先知道所有玩法。

## 阶段总览

| 阶段 | 优先级 | 直接依赖 | 候选事件数 | 已有事件数 |
| --- | --- | --- | ---: | ---: |
| [S0 运行基础与可观察性](#s0) | P0 | 无 | 31 | 31 |
| [S1 实体、库存与物品流转](#s1) | P0 | S0 | 27 | 27 |
| [S2 玩家属性、工具与规则基础](#s2) | P0 | S1 | 28 | 28 |
| [S3 跨天、日历与基础天气](#s3) | P0 | S2 | 18 | 18 |
| [S4 耕种、采集与自然资源](#s4) | P1 | S2, S3 | 36 | 36 |
| [S5 加工、经济与出货结算](#s5) | P1 | S2, S3 | 23 | 23 |
| [S6 建筑、居住与养殖](#s6) | P2 | S4, S5 | 46 | 46 |
| [S7 钓鱼、战斗与动态地牢](#s7) | P2 | S2, S3, S5 | 35 | 35 |
| [S8 NPC、任务、订单与邮件](#s8) | P2 | S4, S5 | 23 | 23 |
| [S9 社交、婚姻与家庭](#s9) | P3 | S6, S8 | 11 | 11 |
| [S10 长期解锁与高级进度](#s10) | P3 | S6, S7, S8 | 28 | 28 |
| [S11 节日、剧情与特殊世界事件](#s11) | P3 | S9, S10 | 19 | 19 |

## 所有阶段的共同交付条件

- 状态必须区分持久数据、会话/协调数据和可重建索引；新增持久字段提供 schema 迁移、缺省值和非法引用校验。
- 每个请求注明来源：玩家、管理员、内部规则或调度器。权限身份来自入口上下文，不能由玩家填一个 Origin 字段自称系统。
- 玩家输入校验 SessionId、位置/可达性、租约、目标版本；异步完成额外校验操作 ID 和当前阶段。
- 多资源操作先校验、再一次提交。事件是提交结果，订阅者不能因同一业务事实重复发放物品、扣款或结算。
- 实现每个事件时定义载荷/作用域/前后值或差量/原因/关联事务；同一提交共用 WorldRevision。请求失败不发布成功事件。
- 同阶段验收必须包括重复请求、并发冲突、断线、保存期间变化、恢复和必要的故障注入；只编译通过不算阶段完成。
- 本文的请求名是候选内部 API，可复用现有 API；按类别写出的系统更新请求可以由一个调度处理器完成，不要求一事件一请求。
- 各阶段的完整事件归属在附录逐项列出。新增事件需更新目录和阶段归属，防止遗漏；主责阶段只登记一次，后续阶段通过已有接口复用。


<a id="s0"></a>

## S0 运行基础与可观察性（P0）

**前置依赖：** 无。

**当前情况：** 31 个事件已有内部实现。v56 持久化角色权限和封禁，入场、订阅变化、重同步、回退恢复和关服均有可核验的事件。会话只接收本人背包及有权查看的共享库存。聊天、公告和表情不进存档。

**需要完成的状态模型**

- 持久：WorldId、版本化世界根、存档格式版本、权限/封禁配置。
- 运行：Session、角色占用、在线角色、场景成员、Tick、日内时钟、保存水位、连接同步基线/投影。
- 同步入场使用操作 ID 记录预占或失败结果。异步存储按保存 ID 关联。只读投影按角色、权限和收件范围裁剪。管理入口与玩家命令分开。

**请求/内部输入**

- 已有：OpenSession、JoinPlayer、LeavePlayer、ApplyPlayerMovement、ChangePlayerLocation、AdvanceSimulation；SaveAsync/ShutdownAsync 是已有 API，不要求为了统一命名重写。
- 玩家可发送 SendChat、SendEmote、RequestResync。管理入口提供 SetPlayerPermission、SetPlayerBan、PublishAnnouncement 和 IssueNotification。
- 系统：CreateWorld、LoadWorld、MigrateWorld、RecoverWorld、BeginShutdown；异步准备完成/失败以带操作 ID 的输入回队列。

**事件交付：** `WorldCreated`、`WorldLoaded`、`WorldMigrated`、`WorldSaveStarted`、`WorldSaveCompleted`、`WorldSaveFailed`、`ServerStopping`、`ServerStopped` 等 31 项；完整名称与含义见附录 S0。

**验收门槛：** 并发选角唯一占用；旧会话不能修改新会话；基线先于差量；保存失败不前移水位；生命周期事件与真实结果对应；普通玩家投影不泄露他人背包。

**边界：** 不接原版协议；同步事件只描述内部适配边界。不得因新增生命周期事件就宣称完成网络兼容。


<a id="s1"></a>

## S1 实体、库存与物品流转（P0）

**前置依赖：** S0。

**当前情况** 27 个候选事件均已实现，覆盖场景生命周期、共享资源锁、背包与箱子、普通物件、掉落物和服务端物品流水。场景的持久定义与运行态激活规则见 [独立服务端说明](../src/ValleyServer.Standalone/README.md#场景生命周期)。

**需要完成的状态模型**

- 持久：EntityId、位置/占地、EntityVersion、物品来源与去向、InventoryVersion、堆叠规则、箱子和掉落实体。
- 运行：拾取归属/短期占用、资源租约、实体索引、跨库存事务上下文。
- 必须明确：空箱拆除规则、背包满时的返还策略、掉落寿命；第一版不允许在拆除时静默销毁内容物。

**请求/内部输入**

- 容器请求包括 OpenChest、CloseChest、TransferItems、DepositChestStacks、WithdrawChestStacks、ReorderChest。
- 玩家：PlaceChest、MoveChest、RemoveChest、ChangeChestAppearance、DropItems、PickUpDrop、DiscardItems、SortInventory、PlaceObject、SetSignDisplay、RemoveObject。
- 管理/规则专用：GrantItems、ConsumeItems、ResizeInventory、ResizeContainer、SpawnDrop、MoveWorldDrop、ExpireDrop；不能把发放/扩容作为任意玩家可用的权限。
- 系统：ActivateLocation、DeactivateLocation、CreateLocation、RetireLocation、AcquireResourceLock、ReleaseResourceLock。

**事件交付：** `ResourceLockGranted`、`ResourceLockReleased`、`LocationCreated`、`LocationActivated`、`LocationDeactivated`、`LocationRemoved`、`ItemsTransferred`、`ItemsGranted` 等 27 项，完整名称与含义见附录 S1。

**验收门槛：** 放箱扣物品与创建实体原子完成；拆箱返还失败原状保留；两人抢同一掉落只一方成功；存档/重启不复制物品；数量按来源/去向守恒；旧实体/库存版本拒绝。

**边界：** 物品流转基础，不包含制作配方、作物产出或怪物掉落规则；那些后续只调用同一库存事务能力。


<a id="s2"></a>

## S2 玩家属性、工具与规则基础（P0）

**前置依赖：** S1。

**当前情况** 已实现生命、体力、疲劳、Buff、物品实例属性、装备、手持切换、配方学习、物品制作、进食、工具使用、蓄力、工具储量、技能经验、升级、专精、统计、图鉴、个人及团队进度标志、共享声音、视觉效果和动作表现相关的全部 28 个事件。表现信号按当前场景和距离筛选，实际播放与渲染交给客户端。

**需要完成的状态模型**

- 持久：Health/Stamina、装备/手持槽、具有实例 ID 的工具属性、工具储量和场景水源、技能经验/专精、已知配方、统计/图鉴、个人/团队进度标志。
- 规则定义：作用对象筛选、交互距离、碰撞/通行接口、物品属性等价规则、效果公式和按业务上下文分离的随机数种子/游标。
- 运行：Buff、工具操作上下文、表现信号去重记录与待发送队列；提供最小 ObjectiveState/计数谓词供后续鱼塘和任务复用，不提前实现整套任务内容。

**请求/内部输入**

- 玩家：SelectActiveItem、EquipItem、UnequipItem、BeginToolCharge、CancelToolCharge、UseTool、RefillTool、ConsumeFood、CraftItem、ChooseProfession、ResetProfession。
- 规则专用：ChangeItemAttributes、ApplyDamage、ApplyHealing、ChangeStamina、ApplyBuff、RefreshBuff、RemoveBuff、LearnRecipe、GrantSkillExperience、IncrementStat、RecordCollectionEntry、SetWorldFlag、ClearWorldFlag、TriggerSharedSound、TriggerSharedVisualEffect、TriggerPlayerActionPresentation。
- 系统：ExpireBuffs；效果结果由服务端规则或未来已校验的客户端输入产生，不能接受任意“我要增加经验”的玩家请求。

**事件交付：** `PlayerHealthChanged`、`PlayerStaminaChanged`、`PlayerDamaged`、`PlayerHealed`、`PlayerExhaustionChanged`、`BuffApplied`、`BuffRefreshed`、`BuffExpired` 等 28 项；完整名称与含义见附录 S2。

**验收门槛：** 扣体力/消耗工具资源与目标变化同事务；制作材料扣除与产物加入原子完成；满背包不吞材料；实例属性不同不能合堆；效果到期只执行一次；固定输入和随机状态可重现。

**边界：** 先实现小型工具/配方和健康状态样例，不要求完整战斗；昏倒后的跨天和经济损失在 S3/S5 接入。


<a id="s3"></a>

## S3 跨天、日历与基础天气（P0）

**前置依赖：** S2。

**当前情况** 已实现 18 个事件，覆盖地区天气、次日预报、每日运气、上床与离床、多人准备检查、取消就寝、日界限、结算、夜间恢复、跨季跨年、存档提交、失败重试与次日启动。控制台时钟到达 26:00 后自动结算，宿主也可提前结束当日。全员在床上确认后自动跨天。跨天结算保留当日天气与运气，夜间兑现预报并生成新预报和每日运气。生命归零、宿主判定过劳和强制日界限可触发昏倒。宿主可当日救援，跨天救援随次日存档提交，由 S5 按救援原因结算费用。

**需要完成的状态模型**

- 持久：DayId、日期、地区天气/预报、每日运气、已提交结算标识、睡眠恢复点、待救援记录、随机数状态。
- 运行：ReadyCheck、参与者集合、睡眠状态、DayTransitionId 与明确阶段、阶段失败信息。
- 新增按阶段有序的 DayUpdateHook：农场、经济等模块在不可变草稿上分别登记规则。

**请求/内部输入**

- 玩家：EnterBed、LeaveBed、SetReady。
- 系统：BeginReadyCheck、CancelReadyCheck、BeginDayTransition、RunDaySettlement、RunOvernightUpdate、CommitDaySnapshot、ResumeDay、RetryDayTransition、SetWeatherForecast、SetLocationWeather、SetDailyLuck、ResolvePassout、RescuePlayer。
- 管理员可调试日期，但不得绕过跨天事务作为正常玩法路径。

**事件交付：** `ReadyCheckStarted`、`PlayerReadyChanged`、`ReadyCheckCompleted`、`ReadyCheckCancelled`、`SeasonChanged`、`YearChanged`、`WeatherForecastChanged`、`LocationWeatherChanged` 等 18 项；完整名称与含义见附录 S3。

**验收门槛：** 无人、有人取消睡眠、成员断线、强制日界限都有定义；月/季/年进位正确；保存失败不开始新一天；每个阶段故障重试不重复结算；重启回到最后完整提交日或明确定义的恢复阶段。

**边界：** 确定性基础天气和日期先落地；随机夜间剧情、雷击和特殊天气影响留到 S11。救援费用由 S5 处理。


<a id="s4"></a>

## S4 耕种、采集与自然资源（P1）

**前置依赖：** S2, S3。

**当前情况** 已实现 36 个事件，覆盖耕地与作物、巨大作物、树木与果实、树液采集器、草地与资源节点、每日矿脉、采集、挖掘、垃圾桶搜寻与淘金。玩家可铺草并用镰刀逐次修剪，宿主可指定初始草地、杂物和采集点，树木生长、结果与草地扩展通过夜间钩子结算。农场成组操作先校验整批地块、工具与背包，再按格提交。采集点在夜间向空闲格子补货。换季时，已过季的采集物随新一天存档提交后移除。跨天按结束日湿度和肥料结算生长，再按次日天气更新湿度。

**需要完成的状态模型**

- 持久：逻辑格子属性、耕地湿度/肥料、CropDefinition/实例/生长阶段、再生状态、树木/草地、资源节点、采集物、每日搜寻标记。
- 规则：种植条件、每日生长/换季规则、收获数量与品质、资源刷新/损毁；随机决策接 S2，上日/新日语义接 S3。

**请求/内部输入**

- 玩家请求包括 TillSoil、WaterSoil、RemoveSoil、CultivateFarm、ApplyFertilizer、RemoveFertilizer、PlantCrop、HarvestCrop、RemoveCrop、PlantTree、ShakeTree、ChopTree、CutGrass、BreakResourceNode、CollectForage、DigArtifactSpot、SearchGarbageCan、PanForResources。
- 系统：UpdateSoilOvernight、AdvanceCropGrowth、ResolveCropDamage、UpdateTrees、SpreadGrass、GenerateForage、GenerateDebris、FormGiantCrop。

**事件交付：** `ForageSpawned`、`ForageExpired`、`ForageCollected`、`ArtifactSpotDug`、`GarbageCanSearched`、`PanningCompleted`、`SoilTilled`、`SoilRemoved`、`SoilWatered` 等 33 项；完整名称与含义见附录 S4。

**验收门槛：** 重复播种/收获拒绝；种子扣除与作物生成原子；背包满时收获策略明确且不丢物；跨天重试不重复生长；天气/季节规则可测试；所有实体可保存恢复。

**边界：** 使用独立定义的小型规则集验收，不声称已经复现每种原版种子、地图或产物概率。


<a id="s5"></a>

## S5 加工、经济与出货结算（P1）

**前置依赖：** S2, S3。

**当前情况** 已实现 23 项事件。合成作物可加工、出售或出货。城镇柜台支持限购、代币、以物易物、背包扩容和工具升级。跨天存档提交后才公布救援费用、出货收入、商店刷新和升级完成。

**需要完成的状态模型**

- 持久：机器配方/输入/待取产物、逻辑完成时间；钱包归属与货币余额、共享/独立模式、商店库存/购买限制；出货条目与结算批次；工具升级订单。
- 规则：价格/利润、交易事务、可领取标识、每日刷新；异步保存不等于交易提交，结算采用 S3 的日批次去重。

**请求/内部输入**

- 玩家：InsertMachineInput、CollectMachineOutput、CancelProcessing、BuyItem、SellItem、BarterItems、TransferMoney、DepositShippingItem、WithdrawShippingItem、PurchaseService、StartToolUpgrade、CollectToolUpgrade。
- 管理/系统：SetWalletMode、RefreshShopStock、AdvanceMachines、SettleShipping、CompleteToolUpgrades、ApplyPlayerLosses。
- 切换钱包模式需要原子分配策略，不能丢失或凭空增加余额。

**事件交付：** `PlayerLossesApplied`、`MachineInputAccepted`、`MachineProcessingStarted`、`MachineProgressChanged`、`MachineOutputReady`、`MachineOutputCollected`、`MachineProcessingCancelled`、`MachineStateChanged` 等 23 项；完整名称与含义见附录 S5。

**验收门槛：** 购买/出售同时更新库存与钱包；两人抢最后库存不超卖；加工与升级重启后完成时间一致；产物只领一次；出货跨天只结算一次；利润/货币范围校验。

**边界：** 没有 NPC 时商店/升级先通过服务终端和规则 ID 调用，NPC 只在 S8 接入入口，不形成循环依赖。


<a id="s6"></a>

## S6 建筑、居住与养殖（P2）

**前置依赖：** S4, S5。

**当前情况** 已实现 46 项事件，覆盖角色与小屋、施工与升级、房间与装修、家具、围栏、共享库存、冰箱、烹饪、养殖、宠物、坐骑和鱼塘。天气适宜且门开启时，动物在畜舍附近逐格寻找牧草，傍晚回舍。动物位置按会话运行期重建，角色与建筑归属、库存、产物及每日照料通过快照恢复。

**需要完成的状态模型**

- 持久：建筑定义/占地/施工和升级订单/内部场景；住房与角色绑定；家具/装修/门/栅栏；全局容器与冰箱；动物居所、年龄、心情、产物；宠物、坐骑；鱼塘状态和目标。
- 运行：建筑操作锁、场景实体迁移计划、动物移动；鱼塘目标使用 S2 的最小计数谓词，不依赖 NPC 任务系统。

**请求/内部输入**

- 玩家：StartBuildingConstruction、UpgradeBuilding、MoveBuilding、DemolishBuilding、RenovateHouse、PlaceFurniture、MoveFurniture、RemoveFurniture、ChangeDecoration、ToggleGate、BuyAnimal、SellAnimal、FeedAnimal、PetAnimal、CollectAnimalProduce、AdoptPet、FillPetBowl、MountHorse、DismountHorse、StockFishPond、SubmitFishPondItem、CollectPondProduce、CookMeal。
- 管理/系统：CreatePlayer、DeletePlayer、CustomizePlayer、AssignCabin、LinkGlobalInventory、AdvanceConstruction、UpdateAnimals、HatchAnimal、UpdateFishPond。
- 角色创建/删除必须维护住房、背包、共享引用；在线角色先按已有离开链路处理。

**事件交付：** `PlayerCreated`、`PlayerDeleted`、`PlayerCustomizationChanged`、`PlayerMountChanged`、`GlobalInventoryLinked`、`FridgeContentsChanged`、`MealCooked`、`BuildingConstructionStarted` 等 46 项；完整名称与含义见附录 S6。

**验收门槛：** 建筑占地冲突无副作用；移动/拆除不遗留室内玩家或孤立库存；删除角色释放关联；全局箱库存只保存一份；动物/鱼塘/施工每天更新一次；离线恢复一致。

**边界：** 动物/NPC 交互商店入口可仍为服务终端；住房升级不要求提前实现婚姻。


<a id="s7"></a>

## S7 钓鱼、战斗与动态地牢（P2）

**前置依赖：** S2, S3, S5。

**当前情况** 已实现 35 项事件。合成水域支持抛竿、捕获和蟹笼。六层临时矿洞支持开关、下行、桥梁、魔法与怪物、个人奖励和失物找回。房间和遭遇仅在当前运行中存在，深度、领奖、桥梁、难度和戒指效果可恢复。

**需要完成的状态模型**

- 持久：装备战斗属性、锻造/附魔实例、渔具和消耗、捕获记录、永久矿洞进度、奖励领取状态。
- 运行：战斗目标/伤害结算、投射物/怪物、钓鱼尝试 ID、蟹笼、动态楼层种子与活动实例、机关、梯子、清理策略。
- 规则：结果更新权与校验接口显式声明；后续原版客户端可能提供差量，内部请求名不预设其网络包形式。

**请求/内部输入**

- 玩家：BeginFishing、ResolveFishingAttempt、CancelFishing、BaitCrabPot、CollectCrabPot、PerformAttack、EnterDungeonLevel、UseLadder、UseShaft、ActivateDungeonSwitch、ClaimDungeonReward、ForgeItem、UnforgeItem、RecoverLostItems。
- 系统：SpawnMonster、UpdateMonster、ResolveHit、ResolveExplosion、GenerateDungeonLevel、RetireDungeonLevel、AdvanceCrabPots、ChangeDungeonDifficulty。
- 钓鱼结果/伤害奖励须匹配活动尝试和规则，不能把玩家声称的结果直接当事实。

**事件交付：** `ItemRecoveryCompleted`、`ItemForged`、`ItemUnforged`、`TrinketEffectChanged`、`FishingCastStarted`、`FishingBiteTriggered`、`FishingAttemptEnded`、`FishCaught` 等 35 项；完整名称与含义见附录 S7。

**验收门槛：** 同一捕获/击杀/奖励不重复发放；工具消耗与结果原子；楼层清理不删除仍有玩家的实例；动态与永久进度分开恢复；旧场景消息不能伤害新场景实体。

**边界：** 先用合成地牢验证，不复制原版地图/生成素材；鱼塘养殖已经归 S6。


<a id="s8"></a>

## S8 NPC、任务、订单与邮件（P2）

**前置依赖：** S4, S5。

**当前情况** 已实现 23 项事件。NPC 采用合成居民与重复日程。个人任务和团队订单在统计事务内按角色和计数器版本消费事实。奖励领取与完成分开，个人邮件支持排期、送达、已读和附件领取。

**需要完成的状态模型**

- 持久：NPC 身份/居所/日程定义；个人/团队任务实例、目标进度、完成和领取标记、订单期限；邮件队列/已读/附件领取记录。
- 运行：路径/活动、对话上下文、任务事件消费位置。
- 复用 S2 ObjectiveState；事件可能被诊断环形队列淘汰，不能靠该队列保证任务进度，需提交内更新或可恢复的进度处理机制。

**请求/内部输入**

- 玩家：TalkToNpc、ChooseDialogueOutcome、AcceptQuest、SubmitQuestItem、ClaimQuestReward、CancelQuest、AcceptSpecialOrder、ReadMail、ClaimMailAttachment。
- 系统：SpawnNpc、AssignNpcSchedule、MoveNpc、ChangeNpcHome、RemoveNpc、ApplyObjectiveFact、ExpireQuests、OfferSpecialOrders、ScheduleMail、DeliverMail。
- 任务奖励接口供 S9—S11 复用；指定 NPC 尚未出现时先验证合成任务。

**事件交付：** `NpcSpawned`、`NpcScheduleAssigned`、`NpcPositionChanged`、`NpcLocationChanged`、`NpcActivityChanged`、`NpcDialogueOutcomeApplied`、`NpcHomeChanged`、`NpcRemoved` 等 23 项；完整名称与含义见附录 S8。

**验收门槛：** 个人/团队范围正确；重复事实不累计两次；完成与领奖分开；满背包奖励不丢失；离线目标/邮件可恢复；跨天过期与完成存在确定顺序。

**边界：** 不依赖所有未来任务内容已经实现。S7 的击杀/捕获目标在集成时接入已有事实接口。


<a id="s9"></a>

## S9 社交、婚姻与家庭（P3）

**前置依赖：** S6, S8。

**当前情况** 已实现 11 项事件。NPC 与角色配对使用不同标识，玩家间送礼及关系请求需对方确认。婚礼、离婚、家庭成员成长随日结生效，删除角色或居民前检查家庭关系。

**需要完成的状态模型**

- 持久：双边关系标识、好感度、每日/每周交互限制、礼物记录、婚姻/婚礼排期、配偶住房、家庭成员及成长阶段。
- 运行：求婚/玩家赠礼确认、婚礼阶段；复用 S3 准备/阶段协调机制，后续 S11 只增加剧情呈现适配。

**请求/内部输入**

- 玩家：GiveGift、TransferGiftToPlayer、ProposeRelationship、ProposeMarriage、RespondToProposal、RequestDivorce、ChooseFamilyOutcome。
- 系统：ApplyFriendshipChange、ScheduleWedding、CompleteWedding、AdvanceChildGrowth、UpdateFamily。
- 玩家对玩家赠礼先验证接收容量和同意条件，再一次提交物品归属。

**事件交付：** `GiftGiven`、`FriendshipChanged`、`RelationshipStatusChanged`、`MarriageProposalResolved`、`WeddingScheduled`、`WeddingCompleted`、`DivorceCompleted`、`ChildEventResolved` 等 11 项；完整名称与含义见附录 S9。

**验收门槛：** 赠礼扣物与好感只发生一次；限额跨天恢复一致；婚礼/离婚失败可重试；玩家和 NPC 关系作用域区分；住房及角色删除不留下悬空关系。

**边界：** 不把对话逐字动画、摄像机或纯本地婚礼画面放入业务状态。


<a id="s10"></a>

## S10 长期解锁与高级进度（P3）

**前置依赖：** S6, S7, S8。

**当前情况：** 合成规则已覆盖本阶段 28 项事件。v50 以互斥的团队捐献或付费升级开通渡船，博物馆展示位、奖励凭据与物品流水交叉校验。v51 保存核桃来源、岛屿升级、访客和浣熊交付。v52 从有效技能经验推导精通，书籍、线索、奖励和成就归个人。完美度按已接入的指标计算，S11 已接入节日领奖指标。

**需要完成的状态模型**

- 持久：献祭包/房间、Joja 项目、世界区域/路线开关、博物馆捐赠/布局/奖励、核桃收集、岛屿升级/谜题/度假村/访客、浣熊目标；精通、书籍能力、秘密线索、成就/完美度指标。
- 规则：个人与团队收集范围、互斥路线选择、目标前置条件、不可重复的奖励凭据；基础 FlagState 来自 S2。

**请求/内部输入**

- 玩家：ContributeBundle、ClaimBundleReward、BuyJojaMembership、PurchaseCommunityUpgrade、DonateMuseumItem、RearrangeMuseum、ClaimMuseumReward、PurchaseIslandUpgrade、SolveIslandPuzzle、SetResortState、SubmitRaccoonRequest、ReadBook、ClaimMasteryReward、ReadSecretNote、ResolveTreasure。
- 系统：UnlockArea、UpdateRoute、RecordWalnut、ScheduleIslandVisitors、UpdatePerfection、EvaluateAchievement。
- 解锁命令一般为规则/管理入口，不允许普通玩家直接跳过前置条件。

**事件交付：** `MasteryExperienceGained`、`MasteryRewardClaimed`、`BookRead`、`BookPowerUnlocked`、`AchievementUnlocked`、`BundleContributionAdded`、`BundleCompleted`、`BundleRewardClaimed` 等 28 项；完整名称与含义见附录 S10。

**验收门槛：** 同一捐赠/收集目标不重复记账；团队项目不会每个玩家重复付费；奖励重连后不可重复领取；互斥路线校验；未实现玩法的完美度指标明确标记不可用。

**边界：** 机制先于内容；不因少量样例通过就宣布全部原版解锁链已复现。


<a id="s11"></a>

## S11 节日、剧情与特殊世界事件（P3）

**前置依赖：** S9, S10。

**当前情况：** 合成规则已覆盖本阶段 19 项事件。v53 以 Town 柜台为集会点，复用场景、时钟和跨天事务。个人准备绑定活跃会话，参赛名单、扣物计分和领奖凭据跨重启保留。v54 剧情持久选择与个人标志、邮件奖励一起结算，小游戏按服务端信号和时钟核分。v55 加入限时雾、雷击和港口解锁后的夜间事件。

**需要完成的状态模型**

- 持久：节日日程、参与/得分/奖励领取、剧情已见标记与选择后果、夜间事件结果、小游戏记录。
- 运行：活动阶段、参与者/准备屏障、临时场景、异常退出/跳过策略、特殊天气生命周期。
- 雷击/特殊天气通过已存在的作物、建筑、资源模型施加影响；夜间随机事件使用 S3 已提交的随机状态和阶段 ID。

**请求/内部输入**

- 玩家：JoinFestival、SetFestivalReady、SubmitFestivalAction、ClaimFestivalReward、ChooseStoryOption、SkipStoryEvent、StartMinigame、SubmitMinigameAction。
- 系统：ScheduleFestival、StartFestival、AdvanceFestivalPhase、EndFestival、StartStoryEvent、CompleteStoryEvent、ResolveOvernightRandomEvent、ResolveLightning、StartSpecialWeather、EndSpecialWeather、EndMinigame。
- 小游戏结果接收策略需逐项确认；不将客户端宣称的分数直接等同可发奖事实。

**事件交付：** `LightningStrikeResolved`、`SpecialWeatherStarted`、`SpecialWeatherEnded`、`OvernightRandomEventResolved`、`FestivalScheduled`、`FestivalStarted`、`FestivalParticipationChanged`、`FestivalPhaseChanged` 等 19 项；完整名称与含义见附录 S11。

**验收门槛：** 玩家断线/跳过不永久阻塞宿主流程；剧情奖励和世界标志恰好一次；临时场景清理后位置有效；活动失败可恢复；跨天与节日时间冻结不冲突。

**边界：** 本地动画、音乐播放实现、UI 不进入业务引擎；只发必要的共享表现信号。


## 近期推荐交付包

以下三个基础交付包均已实现。箱子沿用共享农场策略和同场景交互，通用权限管理属于 S0。

| 交付包 | 必需前置 | 状态 | 请求 | 事件与验收 |
| --- | --- | --- | --- | --- |
| A：可摆放/回收箱子（已实现） | 复用现有库存事务和会话绑定；采用共享农场权限，新增 S1 实体 ID/占地索引 | 可放置物品定义、箱子实体版本、占地与返还物品关联 | PlaceChest、MoveChest、RemoveChest | ChestPlaced/Moved/Removed + 关联库存变更；首次只拆空箱，返还容纳失败整笔拒绝 |
| B：掉落与拾取（已实现） | A 的实体版本/索引及共享库存事务 | WorldDrop、拾取占用、寿命、来源标识 | DropItems、SetDropClaim、PickUpDrop、CleanupDrop、时钟到期处理 | WorldDropSpawned/ClaimChanged/PickedUp/Removed；双人争抢不复制、满背包不吞物 |
| C：物品消耗与制作基础（已实现） | A/B；S2 基础实例/配方定义 | 配方材料/产物、消耗原因、装备和工具实例 | ConsumeItems（规则）、CraftItem（玩家）、SelectActiveItem | ItemsConsumed/Granted、ItemCrafted、ActiveItemChanged；拒绝时材料和产物均不变 |

S0 管理和诊断现已接入这些链路。运行方式、合成参数及控制台命令见[独立服务端说明](../src/ValleyServer.Standalone/README.md)。

自动化回归已覆盖开垦、播种、浇水、跨天、生长、收获、加工、出货及次日入账。见独立服务端的 `ShippingTests.FarmLoop`。

## 原版协议适配

独立事件引擎保持与传输无关。[联机入口](../src/ValleyServer.Lan/README.md)负责 1.6.15 的选角、场景、增量、多人准备和跨天等协议。客户端可以先显示预测结果，服务端根据库存、实体版本和权限计算正式结果。兼容性按玩法单独测试。

[联机验收记录](lan-acceptance.md)列出各优先级的进展、自动测试、双客户端实际交互和未覆盖范围。下表继续记录独立引擎事件，不用它估算联机完成比例。

## 附录：325 项事件的唯一主责阶段

“已有”指独立原型中存在对应的具体事件类型。事件目录、此处的阶段归属和程序集中的类型名由回归测试交叉核对。玩法边界见各阶段说明。


### S0 运行基础与可观察性

| 事件 | 状态变化/事实 | 当前状态 |
| --- | --- | --- |
| `WorldCreated` | 新世界创建 | 已实现 |
| `WorldLoaded` | 世界加载完成 | 已实现 |
| `WorldMigrated` | 存档结构升级完成 | 已实现 |
| `WorldSaveStarted` | 开始保存固定版本快照 | 已实现 |
| `WorldSaveCompleted` | 快照保存成功 | 已实现 |
| `WorldSaveFailed` | 快照保存失败 | 已实现 |
| `ServerStopping` | 停止接受新业务输入 | 已实现 |
| `ServerStopped` | 完成停服 | 已实现 |
| `WorldRecoveryCompleted` | 从备份恢复世界 | 已实现 |
| `ConnectionOpened` | 建立会话 | 已实现 |
| `PlayerJoinReserved` | 预占角色 | 已实现 |
| `PlayerJoined` | 服务端接纳角色并建立同步基线 | 已实现 |
| `PlayerJoinAborted` | 加入准备失败或取消 | 已实现 |
| `PlayerLeft` | 角色离开在线世界 | 已实现 |
| `SessionClosed` | 会话关闭 | 已实现 |
| `PlayerPermissionChanged` | 角色操作权限改变 | 已实现 |
| `PlayerBanChanged` | 封禁状态改变 | 已实现 |
| `ReplicationBaselineEstablished` | 为连接建立对象同步基线 | 已实现 |
| `ReplicationScopeChanged` | 连接订阅的场景或对象范围改变 | 已实现 |
| `ReplicationResyncRequired` | 需要重新同步对象 | 已实现 |
| `SimulationTimeDiscarded` | 补算预算导致部分耗时被丢弃 | 已实现 |
| `WorldClockPaused` | 暂停游戏时间 | 已实现 |
| `WorldClockResumed` | 恢复游戏时间 | 已实现 |
| `GameTimeAdvanced` | 日内时间推进 | 已实现 |
| `DayBoundaryReached` | 到达日内时间边界 | 已实现 |
| `PlayerPositionChanged` | 同一场景内位置或朝向改变 | 已实现 |
| `PlayerLocationChanged` | 切换场景或传送位置 | 已实现 |
| `PlayerEmoteTriggered` | 产生需要远端可见的表情信号 | 已实现 |
| `ChatMessageAccepted` | 聊天消息接受并确定接收范围 | 已实现 |
| `AnnouncementPublished` | 服务端公告发布 | 已实现 |
| `PlayerNotificationIssued` | 需要通知特定玩家的业务结果 | 已实现 |

### S1 实体、库存与物品流转

| 事件 | 状态变化/事实 | 当前状态 |
| --- | --- | --- |
| `ResourceLockGranted` | 取得共享资源锁 | 已实现 |
| `ResourceLockReleased` | 释放共享资源锁 | 已实现 |
| `LocationCreated` | 动态或新建场景加入世界 | 已实现 |
| `LocationActivated` | 场景开始需要活跃模拟 | 已实现 |
| `LocationDeactivated` | 场景不再需要活跃模拟 | 已实现 |
| `LocationRemoved` | 移除临时场景 | 已实现 |
| `ItemsTransferred` | 槽位间物品转移，包含分堆与合堆 | 已实现 |
| `ItemsGranted` | 获得有明确来源的物品 | 已实现 |
| `ItemsConsumed` | 消耗物品 | 已实现 |
| `ItemsDiscarded` | 销毁或丢弃物品，掉落实体由具体规则决定 | 已实现 |
| `InventoryCapacityChanged` | 背包或容器容量改变 | 已实现 |
| `InventorySorted` | 库存排序完成 | 已实现 |
| `ChestOpened` | 取得箱子租约 | 已实现 |
| `ChestClosed` | 释放箱子租约 | 已实现 |
| `ChestPlaced` | 箱子放置到场景 | 已实现 |
| `ChestMoved` | 箱子位置改变 | 已实现 |
| `ChestRemoved` | 箱子移除并处理其内容物 | 已实现 |
| `ChestAppearanceChanged` | 箱子颜色等共享外观改变 | 已实现 |
| `ContainerCapacityChanged` | 容器容量变化 | 已实现 |
| `WorldDropSpawned` | 生成世界掉落物 | 已实现 |
| `WorldDropPositionChanged` | 掉落物逻辑位置变化 | 已实现 |
| `WorldDropClaimChanged` | 掉落物拾取归属改变 | 已实现 |
| `WorldDropPickedUp` | 掉落物转入玩家库存 | 已实现 |
| `WorldDropRemoved` | 掉落物到期或被清理 | 已实现 |
| `ObjectPlaced` | 放置普通世界物件 | 已实现 |
| `SignDisplayChanged` | 变更或清除木牌的物品图标 | 已实现 |
| `ObjectRemoved` | 移除普通世界物件 | 已实现 |

### S2 玩家属性、工具与规则基础

| 事件 | 状态变化/事实 | 当前状态 |
| --- | --- | --- |
| `PlayerHealthChanged` | 生命值变化 | 已实现 |
| `PlayerStaminaChanged` | 体力变化 | 已实现 |
| `PlayerDamaged` | 一次伤害结算完成 | 已实现 |
| `PlayerHealed` | 一次治疗结算完成 | 已实现 |
| `PlayerExhaustionChanged` | 疲劳状态变化 | 已实现 |
| `BuffApplied` | 状态效果生效 | 已实现 |
| `BuffRefreshed` | 状态效果持续时间或强度更新 | 已实现 |
| `BuffExpired` | 状态效果到期 | 已实现 |
| `BuffRemoved` | 状态效果提前移除 | 已实现 |
| `ItemAttributesChanged` | 品质或实例属性改变 | 已实现 |
| `EquipmentChanged` | 装备栏改变 | 已实现 |
| `ActiveItemChanged` | 当前手持工具或物品改变 | 已实现 |
| `RecipeLearned` | 解锁制作或烹饪配方 | 已实现 |
| `ItemCrafted` | 制作完成，材料与产物同一事务结算 | 已实现 |
| `FoodConsumed` | 进食完成并产生对应属性效果 | 已实现 |
| `ToolUseResolved` | 工具使用完成，记录目标、蓄力等级、体力消耗和剩余耐久 | 已实现 |
| `ToolPowerChanged` | 工具蓄力开始、升级、释放或中断 | 已实现 |
| `ToolChargeChanged` | 工具储量改变，例如水壶用水和补水 | 已实现 |
| `SkillExperienceGained` | 获得技能经验 | 已实现 |
| `SkillLevelChanged` | 技能等级改变 | 已实现 |
| `ProfessionChosen` | 选择技能专精 | 已实现 |
| `ProfessionChanged` | 重置技能专精 | 已实现 |
| `CollectionEntryRecorded` | 图鉴或收集记录改变 | 已实现 |
| `StatChanged` | 有业务意义的统计计数变化 | 已实现 |
| `WorldFlagChanged` | 个人或团队的剧情与世界标志设置、变更或清除 | 已实现 |
| `SharedSoundTriggered` | 产生需要其他玩家播放的声音信号 | 已实现 |
| `SharedVisualEffectTriggered` | 产生需要其他玩家看到的特效信号 | 已实现 |
| `PlayerActionPresentationTriggered` | 需要远端展示的工具动作等表现信号 | 已实现 |

### S3 跨天、日历与基础天气

| 事件 | 状态变化/事实 | 当前状态 |
| --- | --- | --- |
| `ReadyCheckStarted` | 创建多人准备检查 | 已实现 |
| `PlayerReadyChanged` | 某玩家的准备状态改变 | 已实现 |
| `ReadyCheckCompleted` | 准备检查完成 | 已实现 |
| `ReadyCheckCancelled` | 准备检查取消 | 已实现 |
| `SeasonChanged` | 季节改变 | 已实现 |
| `YearChanged` | 年份改变 | 已实现 |
| `WeatherForecastChanged` | 地区次日天气确定或改变 | 已实现 |
| `LocationWeatherChanged` | 地区当前天气状态改变 | 已实现 |
| `DailyLuckChanged` | 每日运气改变 | 已实现 |
| `PlayerSleepStateChanged` | 玩家上床、离床或就寝状态改变 | 已实现 |
| `DayTransitionStarted` | 开始跨天状态机 | 已实现 |
| `DaySettlementCompleted` | 完成本日结算 | 已实现 |
| `OvernightWorldUpdated` | 完成夜间世界更新阶段 | 已实现 |
| `DayTransitionSaveCompleted` | 跨天所需保存成功 | 已实现 |
| `DayTransitionFailed` | 跨天阶段失败，需要恢复或重试 | 已实现 |
| `DayStarted` | 新一天已就绪并恢复运行 | 已实现 |
| `PlayerPassedOut` | 昏倒状态成立 | 已实现 |
| `PlayerRescued` | 救援与回到恢复位置 | 已实现 |

### S4 耕种、采集与自然资源

| 事件 | 状态变化/事实 | 当前状态 |
| --- | --- | --- |
| `ForageSpawned` | 生成采集物 | 已实现 |
| `ForageExpired` | 移除过季的未拾取采集物 | 已实现 |
| `ForageCollected` | 采集物被收集 | 已实现 |
| `ArtifactSpotDug` | 挖掘文物点并结算产物 | 已实现 |
| `GarbageCanSearched` | 垃圾桶搜寻状态与结果确定 | 已实现 |
| `PanningCompleted` | 淘金结果结算 | 已实现 |
| `SoilTilled` | 土地变为耕地 | 已实现 |
| `SoilRemoved` | 耕地恢复或被清理 | 已实现 |
| `SoilWatered` | 耕地浇水 | 已实现 |
| `SoilMoistureChanged` | 土壤湿润状态更新 | 已实现 |
| `FertilizerApplied` | 施加肥料 | 已实现 |
| `FertilizerRemoved` | 肥料移除或失效 | 已实现 |
| `CropPlanted` | 种子种入土地 | 已实现 |
| `CropGrowthAdvanced` | 作物生长阶段改变 | 已实现 |
| `CropMatured` | 作物达到可收获状态 | 已实现 |
| `CropHarvested` | 作物收获及产物结算 | 已实现 |
| `CropRegrowthStarted` | 多次收获作物进入再生阶段 | 已实现 |
| `CropWithered` | 作物枯萎 | 已实现 |
| `CropRemoved` | 作物被移除 | 已实现 |
| `CropEaten` | 作物被动物等世界规则损毁 | 已实现 |
| `GiantCropFormed` | 形成巨大作物 | 已实现 |
| `GiantCropHarvested` | 巨大作物被破坏并产出物品 | 已实现 |
| `TreePlanted` | 种植树木 | 已实现 |
| `TreeGrowthAdvanced` | 树木生长阶段改变 | 已实现 |
| `TreeDamaged` | 树木受到作用并改变耐久状态 | 已实现 |
| `TreeFelled` | 树木被砍倒并结算产物 | 已实现 |
| `FruitProduced` | 果树产出果实 | 已实现 |
| `FruitHarvested` | 果实被采集 | 已实现 |
| `TreeShaken` | 摇树及产物结算 | 已实现 |
| `TapperChanged` | 野树上的采集器安装、进度、收取或拆卸 | 已实现 |
| `GrassSpread` | 草地扩展 | 已实现 |
| `GrassCut` | 割草及产物结算 | 已实现 |
| `GrassTrimmed` | 镰刀修剪多格牧草 | 已实现 |
| `DebrisGenerated` | 生成石头、杂草、枝条等环境杂物 | 已实现 |
| `ResourceNodeDepleted` | 石块、矿石、树桩等资源耗尽 | 已实现 |
| `VeinBroken` | 当天矿脉耗尽，记录采矿者、楼层、坐标和共享掉落 ID | 已实现 |

### S5 加工、经济与出货结算

| 事件 | 状态变化/事实 | 当前状态 |
| --- | --- | --- |
| `PlayerLossesApplied` | 昏倒或战败造成的金钱/物品损失结算 | 已实现 |
| `MachineInputAccepted` | 机器接受原料并完成库存扣除 | 已实现 |
| `MachineProcessingStarted` | 机器开始加工 | 已实现 |
| `MachineProgressChanged` | 加工进度发生有意义的变化 | 已实现 |
| `MachineOutputReady` | 加工完成，产物可领取 | 已实现 |
| `MachineOutputCollected` | 产物转移到库存 | 已实现 |
| `MachineProcessingCancelled` | 加工被取消或清理 | 已实现 |
| `MachineStateChanged` | 机器开关或其他运行状态改变 | 已实现 |
| `ToolUpgradeStarted` | 工具升级开始 | 已实现 |
| `ToolUpgradeCompleted` | 工具升级完成 | 已实现 |
| `ToolUpgradeCollected` | 领取升级后的工具 | 已实现 |
| `WalletBalanceChanged` | 个人或团队钱包余额变化 | 已实现 |
| `WalletModeChanged` | 共享/独立钱包模式改变 | 已实现 |
| `MoneyTransferred` | 玩家间或钱包间转账 | 已实现 |
| `ShopStockRefreshed` | 商店库存更新 | 已实现 |
| `ShopPurchaseCompleted` | 购买事务完成 | 已实现 |
| `ShopSaleCompleted` | 出售事务完成 | 已实现 |
| `ShopBarterCompleted` | 以物易物交易完成 | 已实现 |
| `ShippingItemDeposited` | 物品放入出货箱 | 已实现 |
| `ShippingItemWithdrawn` | 从出货箱撤回物品 | 已实现 |
| `ShippingSettled` | 出货收入结算 | 已实现 |
| `CurrencyBalanceChanged` | 非金币货币余额变化 | 已实现 |
| `ServicePurchased` | 购买背包扩容等服务并结算 | 已实现 |

### S6 建筑、居住与养殖

| 事件 | 状态变化/事实 | 当前状态 |
| --- | --- | --- |
| `PlayerCreated` | 创建持久角色记录 | 已实现 |
| `PlayerDeleted` | 删除角色及关联数据 | 已实现 |
| `PlayerCustomizationChanged` | 角色姓名和外观数据改变 | 已实现 |
| `PlayerMountChanged` | 玩家上马或下马 | 已实现 |
| `GlobalInventoryLinked` | 容器连接到全局共享库存 | 已实现 |
| `FridgeContentsChanged` | 冰箱库存发生业务变化（可由通用库存事件表达） | 已实现 |
| `MealCooked` | 烹饪完成 | 已实现 |
| `BuildingConstructionStarted` | 建筑施工开始 | 已实现 |
| `BuildingConstructionAdvanced` | 施工剩余时间变化 | 已实现 |
| `BuildingConstructionCompleted` | 施工完成 | 已实现 |
| `BuildingUpgradeStarted` | 建筑升级开始 | 已实现 |
| `BuildingUpgradeCompleted` | 建筑升级完成 | 已实现 |
| `BuildingMoved` | 移动建筑及关联入口 | 已实现 |
| `BuildingDemolished` | 拆除建筑并处理内部状态 | 已实现 |
| `BuildingAppearanceChanged` | 建筑外观改变 | 已实现 |
| `CabinAssigned` | 小屋与角色绑定 | 已实现 |
| `HouseRenovated` | 住宅布局或房间改变 | 已实现 |
| `FurniturePlaced` | 放置家具 | 已实现 |
| `FurnitureMoved` | 移动或旋转家具 | 已实现 |
| `FurnitureRemoved` | 移除家具 | 已实现 |
| `RoomDecorationChanged` | 墙纸、地板等装饰改变 | 已实现 |
| `FenceStateChanged` | 栅栏耐久或连接状态变化 | 已实现 |
| `GateStateChanged` | 门或栅栏门开关 | 已实现 |
| `AnimalPurchased` | 购买并登记农场动物 | 已实现 |
| `AnimalBorn` | 动物出生 | 已实现 |
| `IncubationStarted` | 鸡舍收下一枚蛋并开始计时 | 已实现 |
| `AnimalHatched` | 孵化动物 | 已实现 |
| `AnimalHomeChanged` | 动物住所改变 | 已实现 |
| `AnimalFed` | 动物进食或喂养结果成立 | 已实现 |
| `AnimalGrazed` | 动物吃掉一格牧草并记为今日已进食 | 已实现 |
| `AnimalPetted` | 抚摸动物产生状态变化 | 已实现 |
| `AnimalStateChanged` | 心情、友好度、年龄等动物状态改变 | 已实现 |
| `AnimalPositionChanged` | 动物位置同步 | 已实现 |
| `AnimalProduceCreated` | 动物生成产物 | 已实现 |
| `AnimalProduceCollected` | 挤奶、剪毛等收集产物 | 已实现 |
| `AnimalSold` | 出售动物 | 已实现 |
| `AnimalRemoved` | 动物因世界规则移除 | 已实现 |
| `PetAdopted` | 收养宠物 | 已实现 |
| `PetFriendshipChanged` | 宠物友好度改变 | 已实现 |
| `PetBowlFilled` | 宠物水碗状态变化 | 已实现 |
| `HorseOwnershipChanged` | 马匹归属改变 | 已实现 |
| `HorseLocationChanged` | 马匹位置或场景改变 | 已实现 |
| `AnimalDoorChanged` | 畜舍门状态改变 | 已实现 |
| `FishPondStockChanged` | 鱼塘鱼种或数量改变 | 已实现 |
| `FishPondRequestChanged` | 鱼塘任务状态改变 | 已实现 |
| `FishPondProduced` | 鱼塘生成产物 | 已实现 |

### S7 钓鱼、战斗与动态地牢

| 事件 | 状态变化/事实 | 当前状态 |
| --- | --- | --- |
| `ItemRecoveryCompleted` | 找回丢失物品 | 已实现 |
| `ItemForged` | 锻造或附魔完成 | 已实现 |
| `ItemUnforged` | 解除锻造并结算返还 | 已实现 |
| `TrinketEffectChanged` | 饰品提供的游戏效果改变 | 已实现 |
| `FishingCastStarted` | 抛竿的共享状态成立 | 已实现 |
| `FishingBiteTriggered` | 咬钩状态成立 | 已实现 |
| `FishingAttemptEnded` | 钓鱼尝试结束或取消 | 已实现 |
| `FishCaught` | 捕获结果结算 | 已实现 |
| `FishingTreasureGranted` | 钓鱼宝箱产物结算 | 已实现 |
| `FishingConsumableChanged` | 鱼饵或浮标消耗变化 | 已实现 |
| `CrabPotBaited` | 蟹笼投饵 | 已实现 |
| `CrabPotCatchReady` | 蟹笼产物就绪 | 已实现 |
| `CrabPotHarvested` | 蟹笼产物收取 | 已实现 |
| `AttackResolved` | 一次攻击结果结算 | 已实现 |
| `ProjectileSpawned` | 生成需要共享的投射物 | 已实现 |
| `ProjectileHit` | 投射物命中并结算 | 已实现 |
| `ProjectileRemoved` | 投射物生命周期结束 | 已实现 |
| `MonsterSpawned` | 怪物生成 | 已实现 |
| `MonsterStateChanged` | 怪物行为或位置状态改变 | 已实现 |
| `MonsterDamaged` | 怪物受伤 | 已实现 |
| `MonsterDefeated` | 怪物死亡与掉落结算 | 已实现 |
| `ExplosionResolved` | 游戏内爆炸作用完成 | 已实现 |
| `PlayerCombatRewardGranted` | 战斗奖励结算 | 已实现 |
| `DungeonLevelGenerated` | 生成动态地牢层 | 已实现 |
| `DungeonLevelEntered` | 玩家进入地牢层 | 已实现 |
| `DungeonLevelRetired` | 临时地牢层清理 | 已实现 |
| `LadderRevealed` | 梯子出现 | 已实现 |
| `ShaftUsed` | 进入竖井及下落结果结算 | 已实现 |
| `MineProgressChanged` | 矿洞或电梯进度改变 | 已实现 |
| `MineTargetMoved` | 同层玩家共享敌人的追击位置，空层后重置 | 已实现 |
| `DungeonRewardClaimed` | 领取地牢奖励 | 已实现 |
| `DungeonSwitchChanged` | 地牢开关状态改变 | 已实现 |
| `DungeonGateOpened` | 地牢门开启 | 已实现 |
| `VolcanoBridgeChanged` | 火山通路状态改变 | 已实现 |
| `DungeonDifficultyChanged` | 地牢难度或挑战状态改变 | 已实现 |

### S8 NPC、任务、订单与邮件

| 事件 | 状态变化/事实 | 当前状态 |
| --- | --- | --- |
| `NpcSpawned` | NPC 加入场景 | 已实现 |
| `NpcScheduleAssigned` | 当天日程确定 | 已实现 |
| `NpcPositionChanged` | NPC 逻辑位置改变 | 已实现 |
| `NpcLocationChanged` | NPC 跨场景移动 | 已实现 |
| `NpcActivityChanged` | NPC 当前活动或工作状态改变 | 已实现 |
| `NpcDialogueOutcomeApplied` | 对话选择产生持久游戏影响 | 已实现 |
| `NpcHomeChanged` | NPC 居所改变 | 已实现 |
| `NpcRemoved` | NPC 从当前世界实体集合移除 | 已实现 |
| `QuestAccepted` | 接受任务 | 已实现 |
| `QuestProgressChanged` | 任务进度变化 | 已实现 |
| `QuestCompleted` | 满足任务完成条件 | 已实现 |
| `QuestRewardClaimed` | 领取任务奖励 | 已实现 |
| `QuestCancelled` | 取消任务 | 已实现 |
| `QuestExpired` | 任务到期 | 已实现 |
| `SpecialOrderOffered` | 生成可接取的特别订单 | 已实现 |
| `SpecialOrderAccepted` | 接取特别订单 | 已实现 |
| `SpecialOrderProgressChanged` | 订单目标进度变化 | 已实现 |
| `SpecialOrderCompleted` | 订单完成 | 已实现 |
| `SpecialOrderFailed` | 订单失败或到期 | 已实现 |
| `MailScheduled` | 邮件进入待投递队列 | 已实现 |
| `MailDelivered` | 邮件可领取 | 已实现 |
| `MailRead` | 邮件已读状态改变 | 已实现 |
| `MailAttachmentClaimed` | 邮件附件或奖励已领取 | 已实现 |

### S9 社交、婚姻与家庭

| 事件 | 状态变化/事实 | 当前状态 |
| --- | --- | --- |
| `GiftGiven` | 赠礼事务完成 | 已实现 |
| `FriendshipChanged` | 友好度改变 | 已实现 |
| `RelationshipStatusChanged` | 交往关系改变 | 已实现 |
| `MarriageProposalResolved` | 求婚结果成立 | 已实现 |
| `WeddingScheduled` | 婚礼排期确定 | 已实现 |
| `WeddingCompleted` | 婚礼完成 | 已实现 |
| `DivorceCompleted` | 离婚结算完成 | 已实现 |
| `ChildEventResolved` | 家庭子女事件结果成立 | 已实现 |
| `ChildGrowthAdvanced` | 孩子成长阶段改变 | 已实现 |
| `PlayerGiftTransferred` | 玩家间赠物完成 | 已实现 |
| `PlayerMarriageChanged` | 玩家之间婚姻状态改变 | 已实现 |

### S10 长期解锁与高级进度

| 事件 | 状态变化/事实 | 当前状态 |
| --- | --- | --- |
| `MasteryExperienceGained` | 获得精通经验 | 已实现 |
| `MasteryRewardClaimed` | 领取精通奖励 | 已实现 |
| `BookRead` | 读书并结算效果 | 已实现 |
| `BookPowerUnlocked` | 解锁书籍能力 | 已实现 |
| `AchievementUnlocked` | 游戏内成就条件成立 | 已实现 |
| `BundleContributionAdded` | 向献祭包提交物品 | 已实现 |
| `BundleCompleted` | 完成献祭包 | 已实现 |
| `BundleRewardClaimed` | 领取献祭包奖励 | 已实现 |
| `CommunityRoomCompleted` | 社区中心房间完成 | 已实现 |
| `CommunityCenterRestored` | 社区中心恢复完成 | 已实现 |
| `JojaMembershipPurchased` | 购买 Joja 会员 | 已实现 |
| `CommunityUpgradePurchased` | 购买社区或 Joja 项目 | 已实现 |
| `WorldAreaUnlocked` | 世界区域解锁 | 已实现 |
| `WorldRouteChanged` | 公交、矿车等路线可用性改变 | 已实现 |
| `MuseumItemDonated` | 博物馆捐赠完成 | 已实现 |
| `MuseumLayoutChanged` | 博物馆展品布局改变 | 已实现 |
| `MuseumRewardClaimed` | 领取博物馆奖励 | 已实现 |
| `PerfectionProgressChanged` | 完美度进度变化 | 已实现 |
| `GoldenWalnutFound` | 发现核桃并更新收集状态 | 已实现 |
| `IslandUpgradePurchased` | 购买岛屿升级 | 已实现 |
| `IslandPuzzleResolved` | 岛屿谜题结算 | 已实现 |
| `IslandResortStateChanged` | 度假村经营状态改变 | 已实现 |
| `IslandVisitorScheduleChanged` | 岛上访客安排改变 | 已实现 |
| `RaccoonRequestChanged` | 浣熊请求阶段改变 | 已实现 |
| `RaccoonRequestCompleted` | 完成浣熊请求 | 已实现 |
| `SpecialCollectibleFound` | 特殊收集目标完成 | 已实现 |
| `SecretNoteRead` | 阅读秘密纸条或日记并记录 | 已实现 |
| `TreasureResolved` | 藏宝线索的结果结算 | 已实现 |

### S11 节日、剧情与特殊世界事件

| 事件 | 状态变化/事实 | 当前状态 |
| --- | --- | --- |
| `LightningStrikeResolved` | 一次雷击及其游戏影响已结算 | 已实现 |
| `SpecialWeatherStarted` | 特殊天气状态开始 | 已实现 |
| `SpecialWeatherEnded` | 特殊天气状态结束 | 已实现 |
| `OvernightRandomEventResolved` | 夜间随机事件及其状态影响已结算 | 已实现 |
| `FestivalScheduled` | 节日安排确定 | 已实现 |
| `FestivalStarted` | 进入节日运行阶段 | 已实现 |
| `FestivalParticipationChanged` | 玩家节日参与状态变化 | 已实现 |
| `FestivalPhaseChanged` | 节日环节切换 | 已实现 |
| `FestivalScoreChanged` | 节日竞赛分数变化 | 已实现 |
| `FestivalRewardGranted` | 节日奖励结算 | 已实现 |
| `FestivalEnded` | 节日结束 | 已实现 |
| `StoryEventStarted` | 需要协调的剧情事件开始 | 已实现 |
| `StoryChoiceApplied` | 剧情选择生效 | 已实现 |
| `StoryEventCompleted` | 剧情完成及进度记录 | 已实现 |
| `StoryEventSkipped` | 剧情跳过并应用必要结果 | 已实现 |
| `MinigameSessionStarted` | 需要共享的小游戏会话开始 | 已实现 |
| `MinigameScoreChanged` | 需保存或同步的小游戏成绩变化 | 已实现 |
| `MinigameRewardGranted` | 小游戏奖励结算 | 已实现 |
| `MinigameSessionEnded` | 小游戏会话结束 | 已实现 |

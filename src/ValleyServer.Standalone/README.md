# 独立服务端基础实现

这是使用合成数据的 .NET 10 独立服务端。默认世界含两个角色和三个场景，支持从耕种、加工和结算到居民、家庭、岛屿与节日的内部请求。阶段范围见[实施路线图](../../docs/implementation-roadmap.md)，事件名称见[目录](../../docs/game-event-catalog.md)。项目不加载原版 DLL、Content 或 MonoGame，此命令行入口不开启网络监听。另有[独立联机入口](../ValleyServer.Lan/README.md)，负责对接本机 1.6.15 客户端。联机入口在新建世界时扩展了室外地图、床位和初始背包，已验证的多人操作见[联机验收记录](../../docs/lan-acceptance.md)。

## 构建与运行

在仓库根目录使用 .NET 10 SDK：

```sh
dotnet build src/ValleyServer.Standalone -c Release
dotnet run --project src/ValleyServer.Standalone -- --manual-time --data ./standalone-data
```

去掉 `--manual-time` 后按单调时钟自动推进，每 7 秒对应游戏 10 分钟；无人在线时暂停。`tick` 只允许在手动时间模式使用。默认保存目录是启动工作目录下的 `standalone-data/`，不读写原项目的 `saves/`。

## 演示六条链路

```text
open alice
join alice 1
outbox alice
move alice 4 5
warp alice Farm 10 10
tick 7000
status
events
outbox alice
save
leave alice
open alice2
join alice2 1
status
quit
```

- `open` 创建新的内部连接，`join` 绑定角色；新世界默认提供角色 1、2，宿主可用 `player-add` 增加角色。重连用新的别名和 SessionId。
- `move` 和 `warp` 的坐标是本模型定义的格子单位，不是原版位置编码。朝向目前由 CLI 沿用已有值；API 可以显式设置。
- `outbox` 消费该连接的模拟出站数据，显示基线与事件。它不发送网络数据。每个会话默认最多保留 256 条出站消息。拥堵时先丢弃表现信号，若状态消息本身超出上限则关闭连接并记录原因。
- `events` 显示新事件；诊断日志为有界内存环形队列，默认保留最近 4096 条。它不是持久化事件日志。
- `save` 等待对应版本实际写盘；`quit`、EOF、Ctrl+C 执行关服保存。写盘失败会报错并返回非零退出码。
- 重新运行同一数据目录会恢复角色位置、世界时间和角色记录，但不恢复连接。

## 文件结构

| 文件 | 作用 |
| --- | --- |
| Model.cs | 业务模型、不可变快照、配置、合成初始世界与校验 |
| InventoryModel.cs | 物品、库存、箱子、请求与事件、实体校验及存档迁移 |
| ChestLifecycle.cs | 箱子摆放、移动、拆除请求与事务事件 |
| ServerEngine.Chests.cs | 箱子生命周期与可重建占地索引 |
| ServerEngine.Inventory.cs | 箱子租约与原子物品转移处理器 |
| Messages.cs | 类型化命令、事件、信封及内存同步输出 |
| ServerEngine.cs | 单消费者输入队列、处理器、事件日志、同步队列、保存协调 |
| SnapshotStore.cs | 异步写盘、校验摘要、当前/上一代快照与恢复 |
| Administration.cs、Lifecycle.cs | 权限、封禁、消息、世界和会话生命周期 |
| ServerEngine.Projection.cs、ServerEngine.Replication.cs | 基线、重同步和按接收人裁剪事件 |
| ServerEngine.DayTransition.cs | 跨天阶段、夜间更新顺序及提交后发布 |
| 其余领域文件和同名 ServerEngine.*.cs | 分别定义状态、请求、事件及其处理逻辑，具体范围见下方各阶段 |
| Program.cs | 本地控制台适配器、单调时钟调度和退出处理 |

外部调用 `ExecuteAsync` 进入有界队列，不可直接修改内部状态。处理器在单消费者上顺序执行，没有并发世界写入；不要求固定 OS 线程。所有公开查询返回不可变数据，文件 I/O 只接触提交边界捕获的快照。

核心 API：

```csharp
await using var server = await ServerEngine.CreateAsync(new FileSnapshotStore("./standalone-data"));
var session = Guid.NewGuid();
await server.ExecuteAsync(new OpenSession(session));
await server.ExecuteAsync(new JoinPlayer(session, 1));
await server.ExecuteAsync(new ApplyPlayerMovement(session, new Position(4, 5), 2, Sequence: 0, MovementEpoch: 0));
var messages = await server.DrainOutboundAsync(session);
var receipt = await server.SaveAsync();
```

## 已实现的边界与约束

| 链路 | 行为 |
| --- | --- |
| 加入 | 唯一角色占用、容量检查、角色列表、快照先于后续差量、重复请求幂等 |
| 离开 | 在线角色投影到持久记录、清除场景成员/占用/同步范围、重复离开幂等、旧会话隔离 |
| 位置 | 有限坐标和边界校验、序号与场景代际校验、无变化不递增业务版本 |
| 场景 | 验证目标后一次提交位置和成员关系，发送目标基线后再发送切换事件 |
| 时间 | 无人暂停、分钟进位、补算预算、26:00 冻结当日并由宿主时钟驱动跨天提交 |
| 保存 | 固定版本不可变快照、单写入任务、按请求最低版本合并、成功水位、失败重试、关服最终保存 |

同步输出按角色裁剪背包和个人进度，共享表现按场景和半径筛选。事件序号、世界版本、模拟 tick、MovementEpoch 都是内部概念。尚未实现原版对象根或二进制序列化。

入场和切换使用服务端合成场景，校验与提交同步完成。加入失败产生 `PlayerJoinAborted`，操作编号可与请求关联。切图时先发场景基线，随后发送更新。离开、走远、切图、撤销权限和停服会释放箱子租约。

## S0 生命周期、权限和消息

- 使用 `EventsAsync` 可追踪世界创建、旧格式迁移、从上一代恢复、加载、保存及停服。最后一次写盘成功才发 `ServerStopped`。失败后可以再次调用 `ShutdownAsync`。每次入场操作以因果编号关联预占、建立基线与加入记录，或给出拒绝原因。
- `permit 1 Chat,Emote 0` 只保留角色 1 的聊天与表情权限，最后一个参数是该角色的权限版本。可选项还有 Construction、Containers、All、None。Construction 控制建筑、装修与摆放，Containers 控制箱子访问和冰箱烹饪，移动与个人背包不受这四项开关限制。调整箱子还需两项权限。撤销容器权限立即解锁。`ban 1 true 1` 使用同一版本序列，封禁会立即关闭在线角色的会话，解封后需要重新加入。旧版角色默认拥有全部四项权限。
- 客户端收到 `JoinBaseline` 时，用 `Invitations` 和 `ReadyCheck` 整体替换本地待处理状态。空数组和 `null` 分别表示清除邀请和准备检查。邀请仅发给接收会话，隐藏赠礼方的背包槽位和版本。准备检查包含检查 ID、日期、参与者及已准备玩家，投票时使用本人在 `OnlinePlayers` 中的 `SleepVersion`。重同步不会延长邀请有效期或重开投票，这两类状态均不写入存档。
- 新连接和 `resync alice 0` 都按当前玩家生成 `JoinBaseline`。重同步保留在先的可靠消息，清空临时表现，然后排入基线。慢读导致可靠队列溢出时记录重同步原因并断开。基线中的 `World.ViewerId` 标明接收人，这份裁剪后的视图不能回写存档。操作者获取本人的完整库存变更。旁观者只能看到有权限的共享库存变化及手持外观等公开结果，混合事件中空库存 ID、槽号 −1 表示省略了私人部分。
- `chat alice 0 Team 大家好` 发送团队消息。范围也可用 Location 或 Private，私聊在正文前填接收角色 ID。`emote alice 0 0 wave` 的两个数分别为序号和移动代际，表情只发同场景的其他玩家。两种序号按会话独立递增。`announce <操作ID> <正文>` 和 `notify <操作ID> <角色ID> <正文>` 为宿主命令，运行期内有限去重。通知和聊天不持久化，需要离线投递时使用邮件。
- `InspectAsync`、`EventsAsync`、本机控制台和存档是可信宿主接口。未来的网络适配器应绑定真实会话，只转发本连接的同步队列，不向客户端开放调试查询或管理 API。

## 快照与恢复

每次保存写入独立 `snapshot-<id>.json`，数据 flush 后通过替换 `current.json` 提交当前和上一代引用。带 SHA-256 完整性校验；当前一代损坏时回退上一代。若 manifest 无法解析或所有引用均无效，启动报错，不静默创建新世界。

快照使用 schemaVersion 56，包含世界 ID、Revision、日期时间、玩家恢复记录、场景定义、物品定义、库存、箱子、普通物件、耕地、肥料、作物、树木、资源节点、每日搜寻标记、世界掉落物、机器批次、钱包、出货、商店、工具升级订单、建筑、房间、家具、共享库存、退役角色 ID、牲畜、宠物、马匹、鱼塘、矿洞进度、居民、任务、邮件、家庭、社区、岛屿、个人解锁、活动和角色权限。v1–v3 升级时掉落物列表为空。v1 会升级为空背包；v2 保留内容并按容量补齐旧箱子的返还物品定义，两者都不补发演示物品。箱子实体版本和返还物品会保存，租约不保存。不保存连接、网络序号、诊断事件、出站队列或时间累计器。当前未实现快照清理，因此历史文件会保留；每个目录只能由一个服务端进程使用，尚未实现跨进程目录锁。文件 flush 和同目录替换不构成对所有文件系统/断电情形的绝对保证；没有额外执行目录 fsync。

保存完成只更新该快照的 Revision 水位；如果世界已经继续变化，仍保持未保存状态。后台 I/O 失败不回滚游戏。停服先拒绝新输入并清理在线会话，再等待包含最终 Revision 的保存。API 可再次调用 `ShutdownAsync` 重试失败的关服保存。

## 验证

不依赖第三方测试包，测试程序失败时返回非零退出码：

```sh
dotnet run --project tests/ValleyServer.Standalone.Tests -c Release
```

测试覆盖争抢角色、基线顺序、不可变快照、过期移动、场景一致性、断线重连、无人暂停、日界限、保存版本竞争、单写入任务、存储失败与停服重试、损坏恢复、慢连接关闭及输入校验。测试替身通过显式屏障控制写入完成。测试程序还会读取随测试构建复制的两份 Markdown 文档，用反射比对事件名与阶段归属。这两份文件不参与服务端的独立发布。跨年回归用两名在线玩家连续结算 112 天，每季重新从磁盘载入，核对每天的访客、成就、结算编号和两端的新日通知。

此处通过只代表内部事件链路成立，不代表已兼容原版星露谷协议。

## 物品与箱子演示

详见 [状态、请求与事件设计](../../docs/items-and-chests.md)。首次创建的新世界可以运行：

```text
open alice
join alice 1
outbox alice
chests
chest-open alice starter
inventory alice
transfer alice player:1 0 chest:starter 0 4
transfer alice chest:starter 1 player:1 2 1
inventory alice
chest-close alice starter
save
quit
```

槽位从 0 开始。CLI 自动取得当前库存版本与租约；未来网络适配器必须携带发起请求时的版本，不能自动重试旧意图。`chest:starter` 是箱子库存 ID，`starter` 是世界箱子 ID。老版本存档升级后没有演示箱子，可用新的 `--data` 目录体验预置数据。

## 箱子摆放、移动与拆除

见 [S1 箱子生命周期说明](../../docs/chest-lifecycle.md)。新世界背包槽位 4 有两个示例箱子。

```text
chest-place alice 4 1 2
chests
chest-move alice <新箱子ID> 1 3
chest-remove alice <新箱子ID> 4
```

箱子 ID 从 `chests` 输出读取。移动允许保留内容，但必须关闭；拆除只允许关闭的空箱，返还到指定背包槽。失败整笔拒绝。旧世界不赠送示例物品，可清空并拆除原有箱子得到可再次摆放的物品。

## 丢弃与拾取

已加入的角色可用 `drop alice 0 3` 从自己的背包槽 0 丢弃三件物品，用 `drops` 查看 ID，再用 `pickup alice <DropId> 2 1` 拾取一件到槽 2。CLI 自动读取当前版本。

- `WorldDropState` 保存 ID、场景、位置、带品质的物品堆、来源角色及实体版本。掉落物可由服务端移动，不阻挡玩家，不随断线或重启消失，保持独立堆叠，到期时移除。默认世界最多容纳 4096 堆；达到上限时拒绝丢弃，原背包不变。
- `DropItems` 校验源背包版本，在玩家的服务端位置生成一堆。一次提交后按顺序发布 `ItemsDiscarded`（背包槽位与版本变化）和 `WorldDropSpawned`（掉落物初态）；两者共享世界修订号及请求标识。
- `PickUpDrop` 校验背包及掉落物版本。同场景且横纵距离各不超过 1.5 格的玩家可拾取公开掉落物，认领期间仅认领者可拾取。指定数量须全部装入目标槽；部分拾取更新地面余量和版本，取尽则删除实体。`WorldDropPickedUp` 携带入包变化及掉落物前后状态（删除后为 null）。失败不改状态、不发成功事件。

掉落物生成时公开。玩家可用 `claim alice <DropId>` 认领，用 `release alice <DropId>` 提前释放。认领绑定角色，持续两个世界时钟步（20 个游戏分钟）。重复认领不续期，部分拾取保留原期限。认领、释放和保护期结束均更新实体版本并发布 `WorldDropClaimChanged`。

每堆寿命为十二个世界时钟步（120 个游戏分钟）。暂停期间时间冻结。到期自动删除剩余物品，本机控制台也可用 `cleanup-drop <DropId> <ExpectedVersion>` 清理指定版本。两者均发布 `WorldDropRemoved`，带删除前状态和原因。寿命与保护期同时结束时只发布到期删除。完整拾取沿用 `WorldDropPickedUp`。

v5 快照保存认领者及两个绝对期限。角色重连后保留剩余保护时间。v4 掉落物升级后公开，从迁移时的游戏时刻起获得完整寿命，保留原 ID、数量、品质及版本。

## 服务端发放与消耗

宿主和规则可调用 `GrantItemsAsync` 和 `ConsumeItemsAsync`。每次请求指定操作 ID、背包或箱子库存 ID、槽位、物品类型、品质、数量、预期库存版本，以及发放来源或消耗去向。每笔操作仅涉及一个槽位。关闭的箱子和离线角色的背包都可处理。容量或数量不足、版本过期、类型或品质不匹配、箱子正在使用时整笔拒绝。

在新世界的本机控制台可运行以下示例，从任务发放三份金品质石料，再为制作消耗一份。

```text
grant 00000000-0000-4000-8000-000000000001 player:1 2 stone 3 Gold 0 quest:reward-17
consume 00000000-0000-4000-8000-000000000002 player:1 2 stone 1 Gold 1 recipe:stone-path
item-flows
```

成功后在同一世界修订号提交库存和流水，发布 `ItemsGranted` 或 `ItemsConsumed`。流水保存规则引用、物品、槽位前后值与库存版本。调用方为每笔业务操作分配稳定的 UUID，重试时原样提交。同一 ID 与相同参数返回 NoChange，同一 ID 搭配不同参数会被拒绝。v6 快照完整保存流水，升级旧存档时从空流水开始。流水随成功操作累积。

## 调整容量与整理

宿主或规则调用 `ResizeInventoryAsync` 调整指定角色的背包，调用 `ResizeContainerAsync` 调整关闭的箱子。容量为 1–1024 格。扩容在尾部补空槽，缩容要求被移除的槽位全部为空。两个请求均校验库存版本，箱子另校验实体版本。容量取自库存槽位数。箱子调整同时更新其返还物品定义，因而拆除重放仍能还原容量，其他箱子保持原有容量。v7 快照保存不同容量的箱子物品与基础定义的关联，升级 v6 时保留既有库存和流水。

玩家可整理自己的背包，或凭有效访问租约整理可达的箱子。`SortInventory` 按物品 ID 的序数顺序、品质升序排列。同类型同品质按堆叠上限填满后再建下一堆，空位集中在末尾。布局已相同时返回 NoChange。有变化时递增库存版本和世界修订号，箱子调容也递增实体版本。调容发布 `InventoryCapacityChanged`，箱子额外发布同次提交的 `ContainerCapacityChanged`。整理发布带完整新槽位布局的 `InventorySorted`。

持锁者还可提交 `ReorderChest` 变更布局，或用 `DepositChestStacks`、`WithdrawChestStacks` 在箱子和背包之间批量转移。请求携带箱子 ID、有效租约和库存版本。跨库存操作还需背包版本。服务端根据原槽位及数量确定物品身份与品质，取出时先补同类同品质的现有堆，再用允许范围内的空格。任一移动失败都不会改动库存。成功时整批使用一个世界修订号，每次移动按顺序发布 `ItemsTransferred`，纯重排发布 `InventorySorted`。

新世界控制台示例：

```text
resize-bag 1 24 0
resize-chest starter 16 0 0
open alice
join alice 1
sort alice player:1
chest-open alice starter
sort alice chest:starter
```

## 箱子颜色与掉落物位置

玩家可用 `chest-color alice starter 12ABEF` 设置六位 RGB 色，或用 `chest-color alice starter default` 恢复默认。请求 `ChangeChestAppearance` 要求同场景可达并校验箱子版本。打开时仅租约持有者能凭当前租约改色。颜色随已摆放的箱子移动、调容和保存，拆除后重新摆放使用默认色。v8 存档为旧箱子采用默认色。

宿主用 `move-drop <DropId> <x> <y> <预期版本>` 或 `MoveWorldDropAsync` 更新当前场景内的逻辑坐标，支持小数。移动保留物品、认领和到期时间，拾取距离按新位置计算。

实际变化分别发布 `ChestAppearanceChanged` 和 `WorldDropPositionChanged`，包含变更前后状态。相同值返回 NoChange。客户端可根据事件自行渲染。

## 普通物件摆放与拆除

新世界可用以下命令发放两块金品质示例牌子并摆放一块。

```text
open a
join a 1
grant 00000000-0000-4000-8000-000000000003 player:1 2 sign 2 Gold 0 demo
object-place a 2 1 2
objects
```

复制输出中的物件 ID，执行 `object-remove a <物件ID> 2` 即可返还到槽 2。旧世界若已有同名自定义定义，升级时保留其原有用途。

`PlaceObject` 从本人背包扣除一件标记为 `PlaceableObject` 的物品。物件与箱子共用单格占地，目标必须是同场景内可达的整数格，并避开在线玩家。共享农场内的附近玩家可用 `RemoveObject` 拆除，返还原类型和品质到拆除者指定槽。槽位不兼容或已满时整笔拒绝。两个请求均校验背包版本，拆除还校验实体版本。

`SetSignDisplay` 校验木牌、移动代次、距离、背包版本和手持槽。传入当前手持槽会复制物品类型、品质与升级等级作为图标，空值用于清除。操作不转移物品，也不会把实例 ID 或其他背包内容放到牌上。变化时提高木牌版本，发布 `SignDisplayChanged`。图标随物件存档，旧档缺少该字段时显示空白。

`ObjectPlaced` 和 `ObjectRemoved` 各自包含物件、操作者、背包槽位和版本变化。v9 快照保存物件，加载时重建占地。旧存档升级后物件列表为空。

## 通用共享资源锁

宿主规则以在线会话身份调用 `AcquireResourceLockAsync`，按资源类型和区分大小写的 ID 独占资源。成功返回服务端分配的 LeaseId。同会话再次申请返回 NoChange 和原凭证，其他会话争抢时立即拒绝。调用 `ReleaseResourceLockAsync` 时须提供原会话、资源键和凭证。重新申请会获得新凭证。

本机控制台示例中，最后一行的凭证取自第一笔申请的输出。

```text
open a
join a 1
lock a Rule board
locks
unlock a Rule board <LeaseId>
```

- Rule 供宿主规则协调同名资源。调用方在临界操作完成后释放锁。
- Chest 使用与开关箱相同的锁和访问检查。每个会话同时只能打开一个箱子。
- Object 只允许认领可达的普通物件。持锁期间所有人须先解锁才能拆除物件。

每次实际授予或释放均记录 `ResourceLockGranted` 或 `ResourceLockReleased`。箱子继续使用开关箱事件同步凭证，其他类型直接同步通用锁事件。加入基线和运行态视图包含当前锁。锁随会话离开、切换场景、跨日或停服释放，远离箱子或普通物件也会释放对应锁。锁仅保存在内存中，锁状态由运行时管理。

## 场景生命周期

宿主用 `location-create Room 12 12` 创建一个初始停用的动态场景。执行 `locations` 查看场景定义、成员、活跃状态和实例 ID。同名重建时会分配新 ID。以下命令中的 `<InstanceId>` 取自 Room 的定义。

```text
location-activate Room <InstanceId>
location-deactivate Room <InstanceId>
open a
join a 1
warp a Room 1 1
warp a Cabin 2 2
location-remove Room <InstanceId>
```

首位玩家进入或在场景中重连时自动激活，最后一位离开时自动停用。常驻场景始终活跃。宿主可手动激活已停用的场景，使其在玩家离开后保持活跃，直至空场景被手动停用。对已活跃场景重复激活返回 NoChange。内置场景的手动激活和停用命令省略实例 ID。加入和切换基线包含活跃场景列表，订阅范围按常驻场景和玩家所在场景计算。

仅可移除已停用且无引用的动态场景。玩家住房、离线恢复点、箱子、普通物件和掉落物均会阻止移除。v10 快照保存场景定义及实例 ID，旧存档中的场景作为内置场景保留。重启后根据常驻配置和在线成员重新计算活跃状态。

创建与移除分别发布 `LocationCreated`、`LocationRemoved` 并递增世界修订号。运行态发生切换时发布 `LocationActivated` 或 `LocationDeactivated`，手动切换仅更新运行态。

## S2 生命与体力

宿主规则通过 `ApplyDamageAsync`、`ApplyHealingAsync`、`ChangeStaminaAsync` 操作在线角色。每笔请求携带来源和预期属性版本。生命和体力共用该角色的版本，实际变化时属性版本和世界修订号各加一。v11 快照保存当前值、上限和版本。旧角色默认获得 100 点生命和 270 点体力。

新世界可在本机控制台运行以下命令。每行数值后的整数是预期属性版本，可用 `vitals a` 查看。

```text
open a
join a 1
damage a 30 0 fall
stamina a -270 1 tool
heal a 15 2 rest
stamina a 12.5 3 rest
vitals a
events
```

伤害和治疗使用正整数，实际变化受零和生命上限约束。每次结算以 `PlayerHealthChanged` 同步前后状态，随后用 `PlayerDamaged` 或 `PlayerHealed` 记录请求量与实际量。体力变化支持两位小数，负数扣除，正数恢复。体力不足时拒绝整笔消耗，恢复以当前上限为准。体力变化发布 `PlayerStaminaChanged`，进入或离开零体力状态时另发 `PlayerExhaustionChanged`。满值恢复返回 NoChange。生命归零立即昏倒，获救前拒绝普通伤害、治疗和体力变更。

## S2 玩家 Buff

宿主规则通过 `ApplyBuffAsync`、`RefreshBuffAsync`、`RemoveBuffAsync` 操作在线会话，世界时钟每推进一步自动执行 `ExpireBuffs`。每步为 10 个游戏分钟。Buff 按区分大小写的 ID 唯一，强度和持续步数均为正整数。刷新从当前步重新计算到期时间，可修改强度和来源。具体加成公式由使用这些状态的玩法规则定义。

同一会话的全部效果共用 `BuffVersion`。每次实际变化递增一次版本，并发布对应的 `BuffApplied`、`BuffRefreshed`、`BuffExpired` 或 `BuffRemoved`。重复施加同名效果会被拒绝，刷新结果相同或移除已不存在的效果返回 NoChange。会话结束时清除效果。切图保留，时钟暂停时停止计时。加入及切图基线包含在线角色的效果。存档沿用 v11。

使用 `--manual-time` 运行以下示例。前一个效果刷新后自然到期，后一个效果提前移除。

```text
open a
join a 1
buff-apply a focus 1 2 0 meal
tick 7000
buff-refresh a focus 2 2 1 drink
tick 14000
buff-apply a speed 1 2 3 meal
buff-remove a speed 4 cleanse
buffs a
events
```

## S2 物品实例、装备与手持

v12 存档为最大堆叠数为 1 且不可摆放的物品分配唯一实例 ID，保存升级等级（0–10）和耐久（0–100）。旧存档升级时补齐实例，装备栏和手持选择默认为空。服务端用 `ChangeItemAttributesAsync` 修改背包或关闭箱子中的整堆品质，实例物品还可修改等级与耐久。成功发布 `ItemAttributesChanged`。

玩家请求 `EquipItem` 和 `UnequipItem` 支持 Hat、Boots、LeftRing、RightRing。换装时原装备回到新装备所在的背包槽，卸下需要指定空槽。成功发布 `EquipmentChanged`。手持通过 `SelectActiveItem` 引用背包槽，使用 `none` 清空。背包内整堆转移和整理时选择跟随物品，分堆时保留原槽。物品离开背包后清空选择，选择变化发布 `ActiveItemChanged`。这些操作共用背包版本。

新世界控制台示例中，`gear` 显示装备、手持槽和背包版本。

```text
open a
join a 1
grant 00000000-0000-4000-8000-000000000004 player:1 2 hat 1 Normal 0 demo
attributes player:1 2 1 Gold 3 85
equip a 2 Hat 2
hold a 0 3
gear a
unequip a 2 Hat 4
hold a none 5
```

## S2 配方学习和物品制作

宿主规则用 `LearnRecipeAsync` 按角色解锁配方并记录来源，支持离线角色。首次学习发布 `RecipeLearned`，重复学习返回 NoChange。v13 存档保存每位角色的已知配方，旧存档升级时从空列表开始。

| 示例配方 ID | 每份所需普通品质材料 | 每份产物 |
| --- | --- | --- |
| sign | 2 木材 | 1 牌子 |
| chest | 5 木材、2 石料 | 1 箱子 |
| tool | 2 木材、1 石料 | 1 独立工具实例 |

新世界控制台示例中，`craft` 的最后两个参数是制作份数和预期背包版本。

```text
open a
join a 1
learn-recipe 1 chest quest:1
recipes a
craft a chest 1 0
inventory a
item-flows
```

玩家通过 `CraftItem` 使用本人背包。服务端按槽位顺序跨堆扣料，优先合并同类型同品质的产物，然后使用空槽。材料不足或产物无法全部装入时整批拒绝。成功只递增一次背包版本和世界修订号。材料和产物流水按顺序发布 `ItemsConsumed`、`ItemsGranted`，`ItemCrafted` 汇总配方、份数及流水 ID。手持材料用尽时另发 `ActiveItemChanged`。

## S2 玩家进食

`ConsumeFood` 指定会话、自己的背包槽以及背包、生命体力和 Buff 三个预期版本。服务端从 `ItemDefinition.Food` 读取恢复量和可选的单个 Buff。示例物品 `berry` 恢复 5 生命和 12.5 体力，`stew` 恢复 20 生命和 50 体力，并施加强度 2、持续 3 个模拟步的 `focus`。品质保留在流水中，当前不影响效果。

生命和体力分别按上限截断，两者共用一次版本更新。同 ID 的 Buff 保留最初施加时间，按本次食物更新强度、来源和到期时间，其他 Buff 不变。即使生命体力已满，仍可获得或刷新 Buff。所有效果都无变化时返回 `NoChange`，不扣物品。

成功时一次提交扣除一份食物、消耗流水、恢复和 Buff 变化。吃完手持槽的最后一份会清空手持选择。`FoodConsumed` 包含实际恢复量、发生变化的 Buff 和关联 `ItemsConsumed` 的流水 ID。各项变化事件共享同一世界版本和请求标识。v14 快照保存食物定义、库存、生命体力和流水。升级旧存档时仅补充缺失的示例定义，保留同名自定义物品，不发放食物。Buff 随在线会话结束而清除。

新世界使用 `--manual-time` 可执行以下命令。进食后生命为 90，体力为 220，推进 21 秒后 `focus` 到期。

```text
foods
open a
join a 1
grant 00000000-0000-4000-8000-000000000005 player:1 2 stew 1 Normal 0 demo
damage a 30 0 fall
stamina a -100 1 tool
eat a 2 1 2 0
vitals a
buffs a
tick 21000
buffs a
events
```

## S2 工具使用与蓄力

当前支持合成工具 `tool` 和水壶 `watering-can`。通过 `SelectActiveItem` 选中背包里的工具实例后，可直接发送 `UseTool`，也可先发送 `BeginToolCharge`。服务端按模拟时间每 500 毫秒提升一级，等级上限为 `min(3, 升级等级 + 1)`。未蓄力时按 0 级结算。客户端只提供目标格和预期版本，无法指定蓄力时长、等级或消耗量。

- `OnlinePlayer.Power` 绑定当前槽与实例。开始、每次升级和结束会递增 `PowerVersion` 并广播 `ToolPowerChanged`。蓄力进度仅存在于在线会话，不修改快照版本。水壶储量由 `ToolChargeChanged` 表示。
- `CancelToolCharge` 主动取消蓄力。切换手持槽、修改手持工具属性、场景切换、离线及当日结束也会中断，均不扣体力和耐久。
- `UseTool` 校验当前场景内的整数目标格、交互距离、移动代次、背包版本、生命体力版本和蓄力版本。每次成功使用消耗 `2 + 蓄力等级` 体力及 1 点耐久。耐久为零时工具保留在原槽且无法使用。体力不足或版本过期时保留当前蓄力，允许重新读取状态或取消。
- 成功使用时，蓄力结束、工具属性、体力与疲劳事件和 `ToolUseResolved` 共享一次世界版本更新。快照保存耐久与体力。通用工具使用只记录位置和力度。改变耕地需使用 S4 的专用请求。

在新世界用 `--manual-time` 验证。以下操作将基础工具蓄到 1 级，使用后剩余 267 体力、99 耐久。可用 `power a` 查看当前蓄力版本和移动代次。

```text
open a
join a 1
grant 00000000-0000-4000-8000-000000000006 player:1 2 tool 1 Normal 0 demo
hold a 2 1
charge a 2 0
tick 500
power a
use-tool a 2 3 2 0 2 0
vitals a
inventory a
events
```

## S2 工具储量与水源

示例水壶 `watering-can` 的容量由 `ItemDefinition.WaterCapacity` 配置，独立引擎样例初始满水 6 单位，LAN 新档为 40 单位。剩余水量保存在 `ItemInstance.Charge`，随该实例转移、丢弃、拾取和存档。普通工具的这两个字段均为空。

- `UseTool` 直接使用消耗 1 单位水，蓄力后消耗 1 加当前蓄力等级。水量、耐久、体力和蓄力结束在同一次提交中结算。水量不足返回 `InsufficientToolCharge`，保留已有蓄力，可先取消再补水。空壶无法开始蓄力。
- `RefillTool` 指定会话、水源格、背包版本、蓄力版本和移动代次。玩家须手持可用的水壶且未在蓄力，目标须为当前场景内可触及的 `LocationDefinition.WaterSource`。服务端一次补满，体力和耐久不变。满壶返回 `NoChange`，不产生事件。
- 水量变化时，`ItemAttributesChanged` 和 `ToolChargeChanged` 共享背包版本。后者记录实例、变化前后储量、容量、原因、场景和位置，供客户端展示同一次变化。地块湿度由 S4 的耕作规则更新。
- v15 迁移为旧世界补充缺失的水壶定义，不覆盖同名物品、不发放实例。预设静态场景 Farm 在范围允许且未配置水源时补入示例水源 (2, 3)。每个场景目前可配置一个水源格。

使用新世界和 `--manual-time`，以下示例将水量从 6 降至 5 并补满，最终耐久 99，体力 268。

```text
open a
join a 1
grant 00000000-0000-4000-8000-000000000007 player:1 2 watering-can 1 Normal 0 demo
hold a 2 1
warp a Farm 2 2
use-tool a 1 2 2 0 0 1
refill a 2 3 3 0 1
inventory a
events
```

## S2 技能经验与升级

`PlayerRecord.Skills` 保存 Farming（耕种）、Fishing（钓鱼）、Foraging（采集）、Mining（采矿）和 Combat（战斗）各自的累计经验、等级和版本。新角色与 v15 及更早的存档从零开始。加入基线包含这些持久状态。

宿主规则通过 `GrantSkillExperienceAsync` 发放经验，可用于在线或离线角色。请求 `GrantSkillExperience` 包含角色 ID、技能、正整数经验、该技能的预期版本和来源。玩家命令无法直接发放经验。重复使用旧版本会返回 `StaleEntity`，每个角色的各项技能独立计版。

示例规则按累计经验立即升级。1 到 10 级门槛依次为 100、380、770、1300、2150、3300、4800、6900、10000、15000。超出上限的部分不计入，满级后使用当前版本继续发放会返回 `NoChange`。

一次有效发放只递增一次世界版本和一次技能版本。先发布 `SkillExperienceGained`，记录请求量、实际增量、来源和前后状态，再按顺序为每个跨过的等级发布 `SkillLevelChanged`。当前未绑定具体采收等经验来源，也未自动解锁配方或专精。

以下命令在新世界中为角色 1 发放两次耕种经验，累计 770 点，达到 3 级，技能版本为 2。

```text
grant-xp 1 Farming 99 0 harvest
grant-xp 1 Farming 671 1 quest
skills 1
events
```

## S2 技能专精

五项技能各有两个 5 级基础专精，每个基础专精下有两个 10 级进阶选项。使用 `professions <alias> <skill>` 查看技能等级、当前选择、专精版本和分支定义。示例专精仅记录选择，暂不提供数值加成或配方奖励。

- `ChooseProfession` 根据会话确定玩家，并校验技能、专精 ID、等级、前置分支和专精版本。即使已达 10 级也要先选基础专精。同一层只能选择一个，重复选择当前项返回 `NoChange`，改选须先重置。成功发布 `ProfessionChosen`。
- `ResetProfession` 一次清空指定技能的基础和进阶专精，发布一条含前后状态的 `ProfessionChanged`。当前规则允许免费即时重置，保留经验、等级和其他技能的选择。空分支重置返回 `NoChange`。
- `PlayerRecord.Professions` 按技能保存 `Basic`、`Advanced` 和 `Version`。专精版本与经验版本独立。成功选择或重置使专精版本加一，旧请求返回 `StaleEntity`。v17 快照保存重置后的版本，旧存档升级会保留已有经验和等级，默认不选专精。

在新世界运行以下命令，最终耕种为 10 级，基础专精为 `herder`，进阶专精为空，专精版本为 4。

```text
open a
join a 1
grant-xp 1 Farming 15000 0 demo
choose-profession a Farming grower 0
choose-profession a Farming seed-keeper 1
reset-profession a Farming 2
choose-profession a Farming herder 3
professions a Farming
events
```

## S2 玩家统计与收集图鉴

`PlayerRecord.Activity` 保存每位角色的统计和图鉴。统计项各自保存累计值和版本。图鉴以类别和物品定义 ID 为键，保存累计数量、最高品质、首次与最近登记的世界版本和条目版本。第一次登记使用预期版本 0。

| 来源 | 更新的统计 | 图鉴类别 |
|---|---|---|
| 成功制作，按产出件数累计 | ItemsCrafted | Crafted |
| 成功进食，每次一份 | MealsEaten | Eaten |
| 成功使用工具，每次一次 | ToolsUsed | 无 |
| 宿主登记采收、捕获、出货、发现 | ItemsHarvested、FishCaught、ItemsShipped、ItemsFound | Harvested、Caught、Shipped、Found |
| 宿主累计步数、任务数、击败怪物数 | StepsTaken、QuestsCompleted、MonstersDefeated | 无 |

- 宿主通过 `IncrementStatAsync` 和 `RecordCollectionEntryAsync` 更新在线或离线角色。前者校验统计版本，后者校验对应图鉴条目的版本。只接受正数增量和有效来源，图鉴还需指定已定义的物品及有效品质。重复提交旧版本会返回 `StaleEntity`。
- 登记图鉴同时累计类别总量，发布 `StatChanged` 和 `CollectionEntryRecorded`。后者的 `FirstDiscovery` 标记是否首次发现。两个事件共享同一个世界版本和请求标识。图鉴总量、工具使用次数、制作与进食记录由各自的事务维护，不能通过额外的宿主请求重复累加。
- 发放、转移、丢弃、拾取、工具蓄力和补水不会自动登记。个人任务完成、洞穴遭遇、作物与果树收获、钓鱼与蟹笼、出货、采集均在各自的事务中登记。步数仍由宿主规则上报。
- v18 存档保存所有统计与图鉴。旧存档迁移时统计从零开始，图鉴为空，不追溯历史流水。加载时核对图鉴合计、版本、品质和物品引用。

新世界执行以下命令后，角色 1 累计采收 5 个浆果，最高品质为 Gold，条目版本为 2。步数独立累计为 8。

```text
add-stat 1 StepsTaken 8 0 walk
record-entry 1 Harvested berry 2 Gold 0 field
record-entry 1 Harvested berry 3 Normal 1 field
activity 1
events
```

## S2 世界与剧情进度标志

宿主规则使用 `SetWorldFlagAsync` 设置或变更标志，使用 `ClearWorldFlagAsync` 清除标志。请求指定目标、键、预期版本和来源，设置时另传非空字符串值。键区分大小写且不能包含空白字符。键、值和来源各限 256 个字符，不能包含控制字符或首尾空白。玩家命令无法直接修改进度。

| 目标 | 持久状态 | 事件和加入快照 |
|---|---|---|
| `FlagTarget.Personal(playerId)` | `PlayerRecord.PersonalFlags` | 仅所属角色可见，支持离线更新 |
| `FlagTarget.Team` | `WorldSnapshot.TeamFlags` | 当前世界全体玩家共享 |

团队和每个角色的同名键各自计版，互不覆盖，也不会自动回退到其他范围的值。大厅角色列表不带任何个人标志。宿主检查、诊断事件和存档保留完整数据。

- 初次设置使用版本 0。每次有效写入递增该键版本和世界版本，并发布一条 `WorldFlagChanged`，记录目标、键、操作类型及前后状态。状态中包含值、版本和最后一次修改的来源。
- 判定标志是否生效时读取 `IsSet`。缺少键或 `IsSet == false` 均表示未设置。清除会将值置空并保留版本与来源，重新设置须使用清除后的版本。字符串 `false` 是一个已设置的值。
- 预期版本过期返回 `StaleEntity`。使用当前版本重复设置相同值或清除未设置的标志返回 `NoChange`，不会改写来源或发事件。
- v19 快照保存两个范围及清除后的版本，v18 及更早存档升级时初始化为空。S8 对话和 S11 港口剧情写入个人标志，已绑定剧情的标志由剧情事务维护。

在新世界执行以下示例。角色 1 的个人标志最终已清除，版本为 3。团队的同名标志仍为 `open`，版本为 1。

```text
set-flag 1 story.bridge started 0 quest
set-flag team story.bridge open 0 project
set-flag 1 story.bridge completed 1 quest
clear-flag 1 story.bridge 2 reset
flags 1
flags team
events
```

## S2 共享声音、视觉效果和玩家动作

服务端规则通过以下接口触发一次性表现信号。客户端根据逻辑 ID 选择本地声音、图像和动画资源。服务端不加载资源，也不提供客户端播放或渲染代码。

| 宿主接口 | 事件 | 主要参数 |
|---|---|---|
| TriggerSharedSoundAsync | SharedSoundTriggered | 声音 ID、位置、音量（大于 0 且不超过 1） |
| TriggerSharedVisualEffectAsync | SharedVisualEffectTriggered | 特效 ID、位置、持续毫秒数 |
| TriggerPlayerActionPresentationAsync | PlayerActionPresentationTriggered | 动作 ID、角色与会话、移动代次、位置、朝向、持续毫秒数 |

- 声音和特效使用 `PresentationOrigin` 指定场景、位置及动态场景实例 ID。场景须处于激活状态。动作使用当前会话和预期移动代次，服务端从在线角色读取位置与朝向。动作和特效持续时间为 1 至 60000 毫秒。逻辑 ID 长度上限为 128，以英文字母或数字开头，其余字符可包含点、下划线和连字符。
- 仅发给触发时实际在同一场景的玩家。可选半径以格为单位，按直线距离计算并包含边界，省略时覆盖整个场景。动作排除发起者，声音和特效包含范围内的发起者。没有接收者时仅产生诊断记录。
- 普通工具和水壶成功使用后自动发布动作、声音和特效，沿用工具结算的世界版本与请求标识。动作携带目标、工具实例 ID 和蓄力等级。声音和特效以目标格为中心，半径为 12 格。客户端可通过事件信封的 `EventId` 识别同一条消息。
- 独立宿主请求带有非空 `OperationId`。本次运行默认保留最近 512 个成功请求，同 ID 同内容重试返回 `NoChange`，内容冲突则拒绝。通过 `PresentationHistoryCapacity` 调整容量。超出窗口或重启后不保证请求去重。
- 表现消息与状态消息共用每个会话的出站上限，按发送序号合并读取。拥堵时优先丢弃最早的表现消息。换场景和断开连接会清空待发送的表现信号。信号本身不递增世界版本，不进入存档或加入基线，重连时不重播。

在新世界用 `--manual-time` 打开两个会话。最后两次读取中，a 收到声音和特效，b 额外收到 a 的挥手动作。命令行每次触发都生成新的操作 ID。

```text
open a
join a 1
open b
join b 2
outbox a
outbox b
sound Cabin 2 2 bell 0.75 4
effect Cabin 2 2 spark 350 4
action a wave 600
outbox a
outbox b
```

## S3 每日结束、结算和新一天

`Calendar.DayId` 从 1 起按日期递增，每季 28 天，每年 4 季，季节编号为 0 至 3。控制台和手动 `tick` 使用 `AdvanceClockAsync`，到达 26:00 自动执行跨天。无人时日内时间暂停。底层 `ExecuteAsync(new AdvanceSimulation(...))` 保留 26:00 暂停点，嵌入式宿主可调用 `BeginDayTransitionAsync` 继续。

1. 宿主可用 `end-day <当前 DayId>` 提前结束有玩家在线的一天。过期日期会被拒绝。提前结束会把当日时钟推进至 26:00，先处理掉落物和 Buff 到期，再中断蓄力、释放共享锁、清空待发送表现和剩余时间。边界只触发一次。
2. `DayTransitionStarted` 创建跨天 ID。结算阶段记录当日 ID 和结束时的世界版本，发布 `DaySettlementCompleted`。夜间阶段生成次日 06:00 的不可变快照草稿，发布 `OvernightWorldUpdated`。机器在日界限先处理到期批次。有序的 `DayUpdateHook` 在草稿上结算救援、出货及钱包，再推进天气、建筑、养殖、居民、家庭、任务、节日与农田。
3. 示例恢复规则对所有角色生效，包括离线角色。生命与体力恢复到各自上限，有变化时共用一次属性版本更新。正常就寝和昏倒的玩家在各自床位醒来，其余角色保留位置。恢复本身不会清空背包、技能或进度。剩余临时 Buff 在提交成功后清除。S5 结算救援费用，当前不会随机丢失物品。
4. 新日快照与普通保存共用串行写入通道。写入成功后发布 `DayTransitionSaveCompleted`、必要的 `YearChanged`、`SeasonChanged` 和角色变化事件，最后发布 `DayStarted` 并恢复日内操作。关服会等待正在写入的跨天结果。
5. 失败时发布 `DayTransitionFailed`。用 `status` 查看 `Transition.Stage`、`Failure` 和 `TransitionId`，排除故障后执行 `retry-day <TransitionId>`。同一进程内从失败阶段重试，保留已完成的草稿。等待期间不会自动反复写盘。

v20 存档用 `LastSettlement` 记录最近成功提交的跨天 ID、结束日和版本。旧版迁移保留原日期，不补造历史结算。内存草稿不会单独保存。重启读取最后成功保存的世界，控制台遇到已保存的 26:00 边界会重新准备跨天，即使还没有玩家上线。若读到已提交的次日快照，则直接恢复，不重放结算。

新世界使用 `--manual-time` 验证。第一次 `status` 应显示第 2 天 06:00，角色已恢复。推进 7 秒后显示 06:10。

```text
open a
join a 1
damage a 20 0 fall
stamina a -30 1 work
end-day 1
status
events
tick 7000
status
```

## S3 上床、多人准备检查与取消就寝

每个角色在自己的 `HomeLocationId` 中有一个合成床位 `BedPosition`。新世界两名角色的床位为 Cabin (2, 2) 和 (3, 2)。v21 快照持久化床位，旧存档按玩家顺序从 (2, 2) 向右分配，并限制在住宅范围内。床位使用坐标校验。宿主分配新床位时会检查场景占地与其他角色的床位。

1. `EnterBed` 校验会话、日期、个人睡眠版本、住宅和床位距离。横纵距离均须在 1.5 格以内。首位上床者自动开启检查，宿主也可调用 `BeginReadyCheckAsync`。参与者为当时所有未昏倒的在线角色。没有合格参与者时不能发起。
2. 上床后角色进入 `InBed`，释放共享锁并中断工具蓄力。等待期间时钟继续推进，清醒角色可以照常活动。床上的玩家不能移动、换场景、操作库存或使用工具。
3. `SetReady` 使用检查 ID 和个人睡眠版本。确认后进入 `Ready`，撤回后回到 `InBed`。其他玩家的确认不会使自己的版本过期。`ready-check` 可以查看参与者、已准备成员和各角色状态。
4. `LeaveBed` 或宿主 `CancelReadyCheckAsync` 取消整轮并让所有参与者起床。成员加入、断线、关服或强制日界限也会取消未完成的检查。不会因为人数减少自动通过。取消本身不触发结算。
5. 全员确认后只发布一次 `ReadyCheckCompleted`，参与者进入 `Sleeping`，最后一次确认等待跨天结果。保存失败时保持冻结，使用 `retry-day` 重试，不能再撤回确认。提交成功后玩家在床位醒来，移动代次递增，随后发布 `DayStarted`。

准备检查、确认状态和个人睡眠版本只保存在运行态。重启不恢复未完成的投票。已确认就寝后，若保存了 26:00 边界，恢复位置会保留床位坐标。

在新世界使用 `--manual-time` 验证。第一轮撤回准备并离床，第二轮两人确认后进入第 2 天 06:00。控制台会自动读取当前检查 ID 和个人版本。

```text
open a
join a 1
open b
join b 2
enter-bed a
ready a true
ready-check
ready a false
leave-bed a
enter-bed a
enter-bed b
ready a true
ready b true
ready-check
status
events
```

## S3 地区天气、次日预报与每日运气

`WorldSnapshot.Conditions` 保存各地区的 `Today`、`Forecast` 和全世界共享的 `Luck`。每条记录带生效日 `DayId` 与独立版本。示例世界中 Farm 和 Town 使用各自的天气，Cabin 不绑定天气。动态场景可通过 `location-create Garden 12 12 Farm` 共享农场天气，省略地区时无室外天气。规则通过 `Conditions.ForLocation(location)` 查询，未绑定时返回空值。

- 示例天气有 Sunny、Rain、Storm、Wind、Snow。按天气生效日判定季节，冬季允许雪、风和晴天，其他季节允许雨、雷暴、风和晴天。夏季的雷暴概率更高。每日运气范围为 -0.100 到 0.100，步长 0.001。
- 规则以世界 ID、目标日和独立的地区或运气标识生成稳定结果。生成不依赖玩家人数、场景加载顺序、现实时间或跨天重试次数。天气表现由客户端处理。S11 增加雾、雷击和夜间结果。
- 宿主使用 `SetLocationWeatherAsync`、`SetWeatherForecastAsync` 和 `SetDailyLuckAsync` 覆盖结果。三个请求均传入**当前世界日**和对应字段的预期版本。当天同值写入返回 `NoChange`，过期日期或版本返回 `StaleEntity`。跨天期间禁止修改。
- 结算将当日数据写入 `LastSettlement.ClosingConditions`。夜间更新先把昨天的预报转为今天的实际天气，再生成下一天的预报和今天的运气。新日期的字段版本从 0 开始。存档成功后按地区顺序发布 `LocationWeatherChanged` 和 `WeatherForecastChanged`，再发布一次 `DailyLuckChanged`。即使数值相同，日期变化仍会发布新记录。全部事件在 `DayStarted` 前发出。
- v22 快照和加入基线都包含每日数据。旧存档按世界 ID 和现有日期初始化，既往结算没有历史天气时保留空值。重启不会重新抽取已保存的结果。

在新世界用 `--manual-time` 运行以下命令。第二次查询时，农场应为雨天，城镇应为有风，预报属于第 3 天。第 1 天的运气 0.075 保留在最近结算记录中。

```text
open a
join a 1
set-weather Farm Sunny 1 0
set-forecast Farm Rain 1 0
set-forecast Town Wind 1 0
set-luck 0.075 1 0
weather
end-day 1
weather
events
```

## S3 昏倒与获救

v23 在角色记录和加入基线中保存可空的 `Passout`。它记录本次昏倒的唯一 ID、原因、日期时间、场景和坐标。旧存档中的零生命角色会在升级时按存档时间和位置补建待救援记录。单纯零体力保留疲劳状态。

| 触发条件 | 服务端处理 |
| --- | --- |
| 伤害使生命归零 | 与伤害共享一次世界修订，发布 `PlayerPassedOut` |
| 体力归零 | 仍可进食。宿主可用 `ResolvePassout(PlayerId, ExpectedDayId, ExpectedVitalsVersion)` 确认过劳昏倒 |
| 时钟到达 26:00 或宿主提前结束一天 | 未完成的准备检查取消。未正式入睡的在线角色昏倒，已有记录保留原始原因 |

昏倒会中断蓄力、释放租约并取消进行中的就寝检查。角色无法移动、使用物品、申请锁或上床。其余玩家可重新发起就寝检查。断线重连保留待救援记录。

宿主调用 `RescuePlayer(PlayerId, PassoutId)` 可在当天把角色送回住宅床位。示例规则仅将归零的生命和体力各恢复到 1，受各自上限限制。过期或重复的救援请求被拒绝。在线获救会取消当前就寝检查，以便重新确认参与者。

夜间统一恢复在线和离线角色的全部生命和体力。待救援角色的位置和状态先写入次日草稿，保存成功后才同步位置、更新移动代次并在 `DayStarted` 前发布 `PlayerRescued`。失败重试沿用原记录。两种救援事件均包含原昏倒记录、目的地、恢复前后属性及是否跨天。

使用新世界和 `--manual-time` 可验证过劳和跨天救援。若要当天获救，在 `end-day` 前执行 `rescue 1 <Passout.Id>`，将占位符替换为 `vitals a` 输出中的 ID。

```text
open a
join a 1
warp a Farm 4 4
stamina a -270 0 tool
passout a 1 1
vitals a
end-day 1
vitals a
events
```

## S4 耕地、浇水与跨天更新

### 农场成组操作

`ApplyFarmToolsAsync` 接受一组 `FarmToolEdit`，用于同一批开垦、浇水或移除空地。`CultivateFarm` 接受一组带耕地版本的 `FarmTarget`，用于施加同一种肥料、播种同一种种子、清除肥料或采收普通作物。常规操作每批 1–16 个不同的 Farm 或 Greenhouse 坐标，受角色位置、移动代次、权限和背包可见范围约束。镰刀收割要求角色手持可用的普通镰刀，只接受小麦、甘蓝、未碾米和种植的纤维。一批作物共用同次背包检查，按服务器种植记录计算产量和品质。混合收割的作物与牧草共用 16 格上限。任一目标失效或背包满时两者均不改动。

手持升级锄头或水壶时，超出近身范围的开垦和浇水必须匹配一次正向蓄力。以角色站立格为起点，铜级向前 3 格，钢级 5 格，金级 3×3 格，铱级 3×6 格。最多 18 个目标，按能覆盖所有变化格的最低档位结算一次工具消耗、体力和统计。每格仍检查占用、状态与版本。仅在近身范围内的成组操作保持逐格结算。普通命令、清地、播种和收割不增加距离。

引擎先在临时状态上逐格校验消耗、背包空间和目标版本。最后一格失败也不会改变工具选择、体力、库存、耕地、统计或流水。通过后在同一次引擎处理过程中依次提交地块事件。一次蓄力的地块共用同一个世界修订号。采收保留逐格的品质、经验和任务进度。巨大作物仍走单独的采收规则。

### 单格请求

v24 在 `WorldEntities.Soil` 保存耕地。每个 `SoilTile` 以场景 ID 和整数格坐标定位，记录开垦日、是否湿润和版本。旧存档从空列表开始，加入基线包含当前地块。重启后从快照重建占地索引。

- `TillSoil` 使用样例工具 `tool` 作为锄头。仅 Farm 天气区可开垦，包含绑定该地区的动态场景。目标必须在触及范围内，且无水源、箱子、物件、玩家或已有耕地。成功时发布 `SoilTilled`，新地块以最近一次清地的世界修订号作为起始版本，未清过地时为 0。雨或雷暴中开垦的新地立即湿润。
- `WaterSoil` 要求手持水壶，额外校验耕地版本。只能浇灌干燥的耕地。成功后发布 `SoilWatered` 和 `SoilMoistureChanged`，两者描述同一笔操作，客户端只应用一次湿度变化。
- 两个请求共用工具使用的背包、体力、蓄力和移动代次校验。一次仅处理一格，蓄力沿用工具消耗公式。体力、水量、耐久、使用统计与地块在同一次世界修订中提交。校验失败保留原有资源和蓄力。
- 当天 Farm 开始下雨或出现雷暴时，已有耕地变湿。停雨后湿度保留到当天结束。修改预报不影响当日。夜间先兑现预报，再按次日天气更新所有耕地，包括未激活场景。雨和雷暴使地块湿润，晴、风和雪使地块干燥。
- 单独更新湿度时，只有干湿发生变化才增加地块版本。同一轮降雨或跨天变化合并为一个事件，包含日期、原因和每格前后状态。跨天更新在次日快照提交成功后、`DayStarted` 之前发布。
- 耕地存在期间阻止同格放置箱子和普通物件，也会阻止移除所在场景。

使用新世界和 `--manual-time` 运行以下示例。三次 `soil` 应依次显示干燥版本 0、湿润版本 1 和次日干燥版本 2。

```text
open a
join a 1
set-weather Farm Sunny 1 0
set-forecast Farm Sunny 1 0
warp a Farm 2 2
grant 00000000-0000-4000-8000-000000000021 player:1 2 tool 1 Normal 0 demo
grant 00000000-0000-4000-8000-000000000022 player:1 3 watering-can 1 Normal 1 demo
hold a 2 2
till a 1 2 3 0 0 1
soil
hold a 3 4
water a 1 2 5 1 0 1 0
soil
end-day 1
soil
```

## S4 耕地移除与肥料

v25 为 `SoilTile` 增加可空的 `Fertilizer`，保存物品 ID、肥料类型、施加日、玩家和消耗流水 ID。升级 v24 时保留地块、湿度和版本，补充缺失的示例物品定义，不覆盖同名定义或发放物品。读档时校验肥料与背包消耗流水的对应关系。

- `ApplyFertilizer` 校验当前场景、距离、移动代次、地块版本和背包版本，从本人指定槽扣除一份肥料。每格只能有一份，换肥前需先清肥。`ItemsConsumed` 与 `FertilizerApplied` 共享请求和世界修订号，流水去向包含场景和格坐标。
- `RemoveFertilizer` 仅清除肥料，保留耕地和湿度。耕地上没有肥料时返回 `NoChange`。施肥与清肥均要求未蓄力。
- `RemoveSoil` 复用 `tool` 工具消耗和蓄力规则。有肥料时先发布 `FertilizerRemoved`，再发布 `SoilRemoved`。清地释放占地，快照保存 `LastSoilRemovalRevision`，防止同格重耕后旧请求命中新地块。任何清除途径都不会返还肥料。
- `fertilizer` 为普通肥料，影响收获品质。`retaining-soil` 为保水肥料，同季跨夜让湿地保持湿润，不会自行润湿干地。换季首日先清除肥料，再按当天雨雪规则计算湿度。
- `FertilizerRemoved` 区分主动清肥、清地和换季。清地时变化后的地块为空。换季时存档成功后批量发布，若湿度也改变，两个事件共享同一份地块前后状态，版本只增加一次。

用新世界和 `--manual-time` 依次施肥、清肥、再次施肥和清地。最后一次 `soil` 应显示空列表，`item-flows` 中有两条肥料消耗。

```text
open a
join a 1
warp a Farm 2 2
grant 00000000-0000-4000-8000-000000000031 player:1 2 tool 1 Normal 0 demo
grant 00000000-0000-4000-8000-000000000032 player:1 5 retaining-soil 2 Normal 1 demo
hold a 2 2
till a 1 2 3 0 0 1
fertilize a 1 2 5 4 1 0
soil
remove-fertilizer a 1 2 1 1
fertilize a 1 2 5 5 1 2
remove-soil a 1 2 6 1 0 1 3
soil
item-flows
```

## S4 作物播种、生长与收获

v26 将 `CropDefinition` 保存在种子的物品定义中，地块用 `SoilTile.Crop` 保存种子、作物、种植者、种子消耗流水、播种日、生长天数、阶段、受肥天数、成熟日、上次收获日和枯萎日。升级时保留现有耕地和肥料，补齐缺失的示例物品定义，不发放物品。若旧存档的同名产物与示例产量或种类不兼容，跳过对应种子。用 `seeds` 查看种子，用 `soil` 查看地块及作物。

| 示例种子 | 适生季 | 各阶段所需湿润天数 | 产物 | 再生 |
| --- | --- | --- | --- | --- |
| `turnip-seed` | 春 | 1、2 | 1 个 `turnip` | 收获后清空作物 |
| `bean-seed` | 春、夏 | 1、2、1 | 2 个 `bean` | 再生期 2 个湿润日 |

- `PlantCrop` 从本人指定背包槽消耗一粒种子，验证适生季、距离、移动代次、地块和背包版本。允许在干地播种。同格已有作物时拒绝播种和直接移除耕地。`ItemsConsumed` 与 `CropPlanted` 共享世界修订号。
- 夜间若新季节不适生，作物先枯萎。否则按当天结束时的湿度决定是否生长一天。干地暂停生长，次日降雨只影响次日。普通肥料记录本轮受肥生长天数，保水肥料按原规则保持地块湿润。换季先结算结束日的作物，再清除肥料。
- 成熟后停止累积。跨天保存成功后批量发布 `CropGrowthAdvanced`、`CropMatured` 或 `CropWithered`。生长、肥料失效和湿度更新共享同一地块版本。重试不会重复推进。
- `HarvestCrop` 指定背包目标槽。整份产物必须能放入，失败时保留作物。本轮每个生长日都使用普通肥料时产出银品质，否则为普通品质。入包、发放流水、收获统计、图鉴和 `CropHarvested` 同次提交。可再生作物另发 `CropRegrowthStarted`。
- `RemoveCrop` 可清除未成熟、成熟或枯萎作物，发布 `CropRemoved`。不产出物品，不改变肥料与湿度。枯萎作物只能清理，无法收获。

用新世界和 `--manual-time` 运行以下示例。手动结束一天会把清醒角色送回住宅，收获前需要回到农场。最后检查背包槽 5 和收获图鉴。

```text
open a
join a 1
warp a Farm 2 2
set-weather Farm Rain 1 0
grant 00000000-0000-4000-8000-000000000041 player:1 2 tool 1 Normal 0 demo
grant 00000000-0000-4000-8000-000000000042 player:1 5 turnip-seed 1 Normal 1 demo
hold a 2 2
till a 1 2 3 0 0 1
plant a 1 2 5 4 1 0
set-forecast Farm Rain 1 0
end-day 1
set-forecast Farm Rain 2 0
end-day 2
set-forecast Farm Rain 3 0
end-day 3
soil
warp a Farm 2 2
harvest a 1 2 5 5 5 4
inventory a
activity 1
```

### 作物损毁与巨大作物

- 宿主可用 `ResolveCropDamageAsync` 结算单株被动物等规则损毁的结果。控制台命令为 `crop-eaten <场景> <x> <y> <当日 ID> <地块版本> <播种流水 ID> <来源>`。播种流水 ID 取自 `soil` 输出的 `Crop.ConsumptionId`。请求成功后发布 `CropEaten`，保留地块、湿度和肥料，不发放产物。拒绝处理已枯萎或已合并的作物。动物行为尚未接入。
- v27 在夜间寻找 3×3 格同种成熟芜菁，按场景、行、列的顺序选取互不重叠的方阵。巨大作物以左上角的播种流水 ID 标识。每格保存相同的 `Giant` 信息，读档时校验完整方阵。保存成功后批量发布 `GiantCropFormed`。换季枯萎时解除合并。
- 通过 `harvest` 选取方阵内任意可触及地块，服务端一次收获 12 个芜菁，发布 `GiantCropHarvested`。全部 9 格均全程使用普通肥料才产出银品质。目标槽无法容纳全部产物时保留整个方阵。单格清除、施肥和清肥在合并期间不可用。

## S4 树木、草地与自然资源

这些是独立服务端的示例规则。v28 持久化树木和种植流水，v29 保存环境资源，v30 增加采集点、文物点与每人每日的搜寻记录。旧快照补充缺失的示例定义，不会自动发放物品。场景移除前须清空树木和资源节点。加入基线包含这些实体，重新加载后重建占地索引。

### 树木与果实

- `PlantTree` 在 Farm 天气区的可触及空地消耗一个树种，树 ID 即消耗流水 ID。用 `trees` 查询位置、版本、健康、阶段和果实。树和耕地、箱子、普通物件、其他资源互斥。
- 每次跨天推进一个阶段，第三次跨天成熟。成熟橡树每天可摇出一颗 `acorn`。苹果树在成熟后的春季早晨每次新增一个 `apple`，最多保留三个。换季保留未采果实。`ShakeTree` 一次取出全部产物，目标槽必须能装下，入包和收获图鉴一起提交。
- `ChopTree` 复用样例 `tool`、蓄力、耐久与体力支付。树有 3 点健康，每次减少 1 加蓄力等级。砍倒时释放占地，幼树掉 1 份木材，成熟树掉 3 份木材，树上的苹果另行掉落。世界掉落物容量不足时拒绝整次砍伐。
- 树木生长、结果与草地扩展包含未激活的场景。次日存档成功后按事件类型批量发布，保存失败时不对外更新。

以下示例使用新世界与 `--manual-time`，跨四天后采到一个苹果。其他世界应先用 `trees`、`resources`、`inventory` 和 `status` 核对版本。

```text
open a
join a 1
warp a Farm 2 2
grant 00000000-0000-4000-8000-000000000051 player:1 2 tool 1 Normal 0 demo
grant 00000000-0000-4000-8000-000000000052 player:1 5 apple-sapling 1 Normal 1 demo
hold a 2 2
plant-tree a 1 2 5 3 1
end-day 1
end-day 2
end-day 3
end-day 4
warp a Farm 2 2
trees
shake-tree a 1 2 5 4 6 14
resources
spread-grass Farm 3 2 16
cut-grass a 3 2 5 0 0 6 17
spawn-forage Farm 3 2 Forage 18
collect a 3 2 6 6 6 19
pan a 2 3 7 7 6 5
inventory a
drops
```

### 资源与采集

宿主通过 `spread-grass`、`debris` 和 `spawn-forage` 指定场景、坐标和预期世界修订号。`resources` 列出当前世界修订号和各节点版本。草和杂物限 Farm 天气区，采集点和文物点可放在绑定天气的户外场景。宿主可指定初始布局和补充节点。

场景可选配 `LocationDefinition.ForageSites`，每处 `ForageSite` 指定坐标和一组奖励。`ForagingExperience` 默认为 0，配置后在采集成功的同一笔世界修订中发放一次采集经验。夜间更新在空闲的点位补充一个 `Forage` 节点，冬季也可补充。未被采集的节点保留原版本和数量。采集后地块可用于耕种或建造。若已被占用，次日跳过该点。`CollectForageAtAsync` 校验场景、移动代次和节点版本后自动查找可见背包槽位。玩家采集成功后发布 `ForageCollected` 并登记物品流水，夜间新增发布 `ForageSpawned`。旧存档缺省时不会获得新点位。

| 节点或地点 | 请求 | 结果 |
| --- | --- | --- |
| Grass | `CutGrass` | 掉落 1 份纤维 |
| Rock、Branch | `BreakResourceNode` | 掉落 1 份石头或木材 |
| ArtifactSpot | `DigArtifactSpot` | 掉落 1 件文物 |
| Forage | `CollectForage` | 按点位配置发放，未配置时为 1 份野草药 |
| Town (2, 3) | `SearchGarbageCan` | 每位玩家每天获得 1 份木材 |
| 场景水源格 | `PanForResources` | 每位玩家每天获得 1 份矿石，所有水源共用一次额度 |

- 非冬季早晨每片旧草按上、右、下、左寻找一格空地，至多新增一片。新草当夜不会继续扩展。冬季保留草地，暂停扩展。
- 割草、清理杂物与挖掘复用工具支付和世界掉落物链路。采集、搜寻和淘金直接发放到指定槽，更新发现统计与图鉴。失败不扣工具资源、不移除节点、不消耗每日额度。
- 每日额度以角色为单位，垃圾桶与淘金独立，重连保留。提交次日快照后清空，旧日期的请求无法领取新一天的奖励。

## S5 加工、经济和跨天结算

以下均为合成规则。宿主可以发放货币和切换模式。玩家交易校验会话、版本、位置与行动状态，价格和产物由服务端计算。所有业务事件与关联库存、钱包事件共用一次世界版本。消费方按库存和余额差量更新，业务完成通知不再加减物品或货币。

### 柜台与钱包

城镇柜台在 Town (2, 1)。从新存档依次执行以下命令可购买种子、出售木材、扩容背包、送修水壶并出货。控制台的槽号从 0 开始，最后几列版本可通过 `status`、`shop`、`wallet`、`shipping` 和库存查询核对。

```text
open a
join a 1
currency 1 Gold 300 0 demo
warp a Town 2 2
shop
buy a turnip-seed 4 2 0 1 1 0 1
sell a 0 2 1 1 2
expand-bag a 2 1 3
grant 181a525f-67d2-45a1-a74d-d4702f2f17aa player:1 3 watering-can 1 Normal 3 demo
tool-upgrade a 3 4 1 4
warp a Farm 2 2
ship a 1 1 5 0 2 1
end-day 1
end-day 2
wallet
shipping
```

示例第三天余额为 142，水壶已可领取。回到城镇后用 `tool-collect` 指定订单 ID 和空槽。两次过夜之间可以保存重启，重连后请读取新会话的位置代数。

- `currency <角色> <Gold|Voucher> <有符号差额> <钱包版本> <来源>` 和 `wallet-mode <Shared|Separate> <钱包版本>` 只供宿主使用。共享金币归团队 0 所有。切换独立模式时向全部角色均分，余数按角色 ID 递增分配。切回共享时合并。个人代币不参与分配。农场总金币与个人代币上限各为一万亿。
- `pay <会话> <收款角色> <金额> <钱包版本>` 仅支持独立钱包，可以转给离线角色。
- `buy <会话> <商品> <数量> <目标槽> <背包版本> <位置代数> <日ID> <商店版本> <钱包版本>` 按商品定义扣金币或代币。`barter` 同格式，末项改为付款槽。三份木材可换一个橡子，扣空的槽可直接放入产物。每日购买记录同时限制全场总量与个人份额，跨天成功才重置。
- `sell <会话> <来源槽> <数量> <背包版本> <位置代数> <钱包版本>` 立即结算。`expand-bag <会话> <背包版本> <位置代数> <钱包版本>` 花费 60 金币扩四格，最多扩到 36 格。
- `tool-upgrade <会话> <来源槽> <背包版本> <位置代数> <钱包版本>` 托管一件工具，花费为目标等级乘 50，最高 10 级。每人仅持有一张订单。两个日界限后自动完成，保留实例 ID、品质、储量与耐久。`tool-collect <会话> <订单ID> <目标槽> <背包版本> <位置代数>` 仅限本人一次领取，目标槽被占用时保留订单。

### 加工与出货

- `object-place` 可摆放 `preserver`。用 `machines` 查看机器、配方和批次。`machine-power <会话> <物件ID> <true|false> <物件版本>` 只允许对空闲机器操作。
- `machine-in <会话> <物件ID> <来源槽> <背包版本> <物件版本>` 消耗一份芜菁或两份苹果，分别经过 3 或 6 个十分钟步制成等品质的腌菜或果汁。无人在线时暂停，提前结束一天时推进至日界限。队友可以用 `machine-out` 取货，只有投入者可在完工前用 `machine-cancel` 退料。两者的参数与投入相同，槽位改为接收槽，最后追加批次 ID。机器内有物品时不能拆除。
- 农场出货点在 Farm (3, 2)。`ship <会话> <来源槽> <数量> <背包版本> <出货版本> <位置代数> <日ID>` 锁定单价并预留入账空间。`unship <会话> <条目ID> <目标槽> <背包版本> <出货版本> <位置代数> <日ID>` 仅限当日本人整笔撤回。
- 同日救援即时收费。夜间按角色 ID 顺序从所属钱包扣除余额的十分之一，向下取整，单次最多 100 金币。在家触及强制日界限免收。随后按结算时的钱包模式入账并更新出货图鉴，离线角色同样处理。最近一期报表保存在 `LastSettlement.Economy`。写盘失败时保留待结算内容，重试同一跨天事务。
- v31–v35 依次加入机器、钱包、出货、商店及工具升级。迁移补齐缺失定义，默认使用零余额共享钱包、当日空购买记录、空出货列表和无升级订单。读取时校验流水、领取与撤回关联、库存实例唯一性、订单日期和余额边界。

## S6 角色、建筑和居住

### 角色与小屋

- 宿主使用 `player-add <ID> <姓名> <住宅> <床x> <床y> <世界版本>` 创建空背包角色。使用 `player-style <ID> <姓名> <十进制RGB> <档案版本>` 修改资料，使用 `assign-cabin <ID> <住宅> <床x> <床y> <档案版本>` 调整住房。Cabin 可分配多个不同床位，新建 House 仅容纳一名住户。离线且停留在原住宅的角色随床位迁移。
- `player-delete <ID> <接收角色ID> <世界版本>` 由宿主调用。先校验接收方是否能装下背包、装备、个人金币与代币，失败时双方保持原状。升级、机器、出货或昏倒尚未处理时拒绝删除。在线角色先按离开流程释放会话和租约，再移除背包、释放住房和掉落物认领。仅保留退役 ID 供历史流水和种植来源校验，禁止复用。

### 施工和室内

- `buildings` 可查类型、价格、尺寸、施工进度及入口。`build <会话> <House|Barn|Stable|Pond> <x> <y> <位置代数> <钱包版本>` 在 Farm 就近开工。占地包括正面的入口格，入口可通行，其他格阻挡移动和摆放。两次跨天后完工。House 和 Barn 会创建独立室内场景，从入口附近使用 `warp` 进入。
- 管理命令共用参数 `<会话> <建筑ID> <建筑版本> <位置代数>`。`building-upgrade` 追加钱包版本，花费基础价格的两倍，次日升到二级。`building-color` 追加十进制 RGB，传 `-` 还原。`building-move` 追加新坐标，保留室内 ID 和物品。`demolish` 无额外参数，要求室内无活动、住户、离线恢复点或实体。操作锁使用 `Building` 和无连字符的小写 ID。
- 在本人家中使用 `decorate <会话> <墙纸> <地板> <装修版本> <位置代数>`，编号范围 0–255。`renovate <会话> <装修版本> <位置代数> <钱包版本>` 花 80 金币向右扩四格，每套房一次。
- `chair`、`table`、`gate`、`fence` 复用 `object-place` 和 `object-remove`。以下三个编辑命令的公共参数是 `<会话> <物件ID> <物件版本> <位置代数>`。`furniture-move` 追加坐标和方向 0–3，不能覆盖床位。`gate` 追加 true 或 false，门上有人时不能关闭。围栏和门每日损耗一点耐久，七天后失去阻挡作用。`fence-repair` 追加木材槽和背包版本，消耗一份木材修复。

### 共享库存、冰箱与烹饪

`link-inventory <箱ID> <目标箱ID> <Storage|Fridge> <世界版本>` 是宿主请求。首次让目标箱指向自身，再把同容量的空箱连接到该目标。所有入口共用一份库存和互斥租约，冰箱仅限住宅。多入口时不能扩容，拆除某个入口保留底层库存，最后一个入口必须先清空。消费 `ChestRemoved` 时查看 `InventoryRetained`。

学会 `stew` 后，打开附近冰箱，使用 `cook <会话> <冰箱ID> stew <目标槽>`。每次消耗一份普通芜菁和一份普通豆子，优先从冰箱取，背包补足。失败时两边均不改变。产物可进入刚消耗清空的背包槽。每份库存只增加一次版本，`FridgeContentsChanged` 提供最新快照，`MealCooked` 关联本次流水，进食继续使用既有食物与 Buff 规则。

v36–v39 依次引入角色档案和退役 ID、建筑与室内绑定、装修与家具、共享容器与跨库存烹饪流水。旧存档保留原背包和箱子，初始没有新建筑，箱子独立持有各自库存。

### 畜舍、动物和宠物

`animals` 同时列出持久的动物状态和本次运行的位置。以下命令前缀为 `<会话> <目标ID> <目标版本> <位置代数>`。

| 目标 | 命令与后续参数 | 规则 |
| --- | --- | --- |
| Barn | `animal-buy <Hen或Cow> <钱包版本>`、`animal-hatch <蛋槽> <背包版本>` | 在建筑旁购买或用一枚蛋孵化。每级容纳两只，鸡 60 金币，牛 90 金币 |
| Barn | `animal-door <true或false>` | 开门后宿主可将动物移到附近农场，仍有动物在外时不能关门或搬迁 |
| 动物 | `animal-feed <纤维槽> <背包版本>`、`animal-pet` | 靠近后每天各一次，喂食消耗一份 fiber。抚摸提高友好度，夜间更新心情和年龄 |
| 动物 | `animal-collect <目标槽> <背包版本>` | 满两日、当日已进食、结算心情大于零时产蛋或奶。心情达到 80 产金品质。未领取的产物不会被覆盖 |
| 动物 | `animal-home <新畜舍ID> <新畜舍版本>`、`animal-sell <钱包版本>` | 调整居所或出售。需先取走待领取产物才能出售或移除 |

宿主使用 `animal-move <动物ID> <位置令牌> <场景> <x> <y>` 更新模拟位置，每次移动后令牌改变。跨天回到畜舍，重启从室内重建位置。`animal-birth <母牛ID> <版本> <日ID>` 仅限已进食的成年牛每天一次，`animal-remove <动物ID> <版本> <原因>` 不产生出售收益。

在床位附近使用 `adopt <会话> <Cat或Dog> <名字> <位置代数>` 收养宠物。`pet-water <会话> <宠物ID> <版本> <位置代数> <背包版本> <蓄力版本>` 从手持水壶取一单位水，水碗次日清空并增加 5 点友好度，上限 100。宿主使用 `assign-horse <马厩ID> <角色ID或-> <世界版本>` 绑定、转交或解除马匹，每位玩家、每座马厩限一匹。用 `mount <会话> <马ID> <马版本> <骑乘版本> <位置代数>` 和 `dismount <会话> <马ID> <骑乘版本>` 上下马。马匹跟随玩家在农场内移动，离场、昏倒和断线自动下马。

### 鱼塘

`pond-stock`、`pond-submit`、`pond-collect`、`pond-remove` 均接收 `<会话> <鱼塘建筑ID> <建筑版本> <位置代数> <槽> <背包版本>`，提交材料时再追加数量。每次放入或取出一条普通品质的 river-fish 或 lake-fish，不能混养。两条鱼触发三份石头的目标，可分次提交。完成后每天繁殖一条，一级最多四条，二级最多六条。每天产一份鱼卵，达到四条后产两份，旧产物未领取时保留原数量。升级施工日暂停。拆除前需先收取产物并移走鱼。

v40–v42 依次加入畜舍与动物、宠物与坐骑、鱼塘。旧存档补空状态和缺少的合成定义，所有日更新沿用跨天草稿、保存和失败重试。

## S7 钓鱼、临时矿洞与遭遇

### 钓鱼和蟹笼

手持合成 `fishing-rod`，靠近 Farm 或 Town 的 (2, 3)。使用 `cast <会话> 2 3 <饵槽或-> <背包版本> <位置代数>`。有饵时抛竿立即消耗一份 bait，一个十分钟步后咬钩，无饵需要两步。之后两个时钟步内可用 `reel <会话> <尝试ID> <目标槽> <位置代数>` 收竿。鱼种由水域决定，成功才扣一点耐久、记入捕获图鉴并增加钓鱼经验。有饵成功且代币未满时额外获得一枚代币。目标槽不合适可在窗口内重试。主动 `fish-cancel <会话> <尝试ID>`、走动、切图、昏倒、断线或超时都会结束尝试，不退已投的饵。

使用 `object-place` 把 `crab-pot` 放在水点上下左右一格。`pot-bait` 和 `pot-collect` 均接收 `<会话> <物件ID> <背包槽> <物件版本> <背包版本> <位置代数>`。次日生成一条鱼，未领取前不重复产出，不能拆除。普通品质鱼可放入 S6 鱼塘。

### 矿洞与装备

- `mine <会话> <层数> <日ID> <位置代数>` 从 Town (4, 4) 进入第一层或已抵达的层。`levels` 查看房间、实例 ID、层版本、怪物和机关。角色初始在 (3, 2)。`mine-switch` 对 0、1 两个开关各操作一次开门，清空怪物后在 (7, 2) 出现出口。
- `mine-switch`、`ladder`、`shaft`、`bridge`、`mine-reward` 的公共参数是 `<会话> <实例ID> <层版本> <位置代数>`。开关追加序号，梯子下一层，竖井下两层并损失最多 5 点生命，最低保留 1 点。第三层出口用 `bridge` 追加木材槽、背包版本、规则版本，消耗三份木材开通后续楼层。每层每人限领一次矿石，`mine-reward` 追加目标槽、背包版本、个人矿洞进度版本。
- 宿主可用 `level-generate <层> <日ID>` 预生成，`level-retire <实例ID> <层版本>` 只回收无人楼层。没有活动实例时用 `mine-difficulty <Standard或Challenge> <规则版本>` 切换难度。生成种子由世界、日期、楼层和难度确定，每次创建分配新 ID。普通切图不能进入临时矿洞，洞内不能摆放永久物件或丢弃物品。重连时回到城镇入口，跨天疏散后回收楼层。
- 宿主通过 `monster-add`、`monster-move`、`monster-contact` 提供合成遭遇。玩家用 `spell <会话> <实例ID> <层版本> <位置代数> <怪物ID> <Pulse或Star> <生命体力版本>`，每次消耗两点体力。Star 在下一时钟步结算，切图、昏倒或离线取消。Puff 被击败后只触发一轮范围效果。服务器决定扣减值，每次击败只记录一份统计、经验和代币奖励，余额到上限时不再加代币。
- 在城镇柜台使用 `forge` 或 `unforge`，后接 `<会话> <戒指槽> <矿石槽> <背包版本> <位置代数>`。两份普通 ore 可给戒指镶嵌 Spark，卸下返还一份。仅佩戴时增加法术效果。洞内生命耗尽时，首个符合条件的可出售资源会暂存一份，最多一笔未取回记录。在柜台用 `recover-item <会话> <损失流水ID> <目标槽> <背包版本> <位置代数>` 取回，满包保留原记录。
- v43–v45 增加鱼竿与蟹笼、永久矿洞进度与领取凭证、戒指符文和失物记录。抛竿、楼层、怪物与魔法投射物只存在于运行态。旧存档按空进度迁移。

## S8 居民、任务、订单与邮件

- `npcs` 查看居民。`npc-add <姓名> <住宅> <x> <y> <世界版本>` 创建合成居民。`npc-schedule <ID> <版本> [时间 场景 x y 活动]...` 设置每天重复的有序日程，活动可选 Home、Working、Visiting。宿主还可用 `npc-home`、`npc-move` 和 `npc-remove`。日程、住宅或当前位置引用的场景不能移除。
- `talk <会话> <NPC ID> <版本> <位置代数>` 建立三步内有效的对话。`answer <会话> <对话ID> <Greeting或Advice>` 选择结果。服务端核对距离、居民版本和发起会话，每日对同一居民只记录一个个人结果。居民变动、玩家移动或断线会清理上下文。
- `quests` 查看任务和订单。个人任务用 `quest-accept <会话> <种类> <日ID>` 接取。宿主用 `order-offer <种类> <日ID>` 发布团队订单，任意队员可用 `order-accept <会话> <订单ID> <版本>` 接取。Harvest、Fishing、Monsters 直接跟踪收获、捕获和击败计数，按贡献者保存上次处理的计数器版本，无需重放事件日志。Delivery 用 `quest-submit <会话> <ID> <版本> <来源槽> <背包版本>` 提交木材。
- 个人目标持续两天，团队目标持续三天，接受日计入。未完成的个人任务可用 `quest-cancel` 取消。跨天只过期未完成内容，已完成的可继续用 `quest-claim <会话> <ID> <版本> <目标槽> <背包版本>` 领取。每张订单全队共用一次领取机会。
- `mail-add <唯一ID> <收件角色> <内容键> <送达日> [物品 数量]` 支持即时和预约送达。相同 ID 重试不重复发送。收件人用 `mail-read <会话> <邮件ID>` 阅读，再用 `mail-claim <会话> <邮件ID> <目标槽> <背包版本>` 取附件。队友基线隐藏个人任务、邮件和个人标志。库存变化沿用公共库存事件。
- v46–v48 依次引入居民、目标、邮件。异步日结在成功提交后才公布到期和投递结果。任务及邮件的领取记录与发放流水交叉校验，失败可重试。

## S9 赠礼、关系与家庭

使用 `social` 查看关系、未答复邀请和家庭成员。关系对象用数字角色 ID 或居民 GUID 区分，玩家双方共享同一份关系记录。宿主通过 `friendship <角色ID> <对象> <有符号差值> <关系版本> <来源>` 调节好感，范围 0–100。

- `gift <会话> <居民ID> <居民版本> <关系版本> <背包槽> <背包版本> <位置代数>` 给附近居民一份资源，增加 10 点好感。每对关系每日一次，每七个自然日最多两次，从第 1 日起分周。
- `player-gift <会话> <接收角色> <关系版本> <背包槽> <背包版本> <位置代数>` 只发出邀请。对方用 `respond <会话> <邀请ID> <true或false>` 答复。同意时再次核对双方会话、位置、关系版本、原背包版本和接收空间，完整转移实例。三步后或任一方离开时邀请失效。
- `date` 和 `propose` 后接 `<会话> <对象> <关系版本> <位置代数>`，分别要求 10 和 20 点好感。求婚还要求正在交往。玩家之间需要接受邀请，居民按服务端条件判断。每个角色只能维持一段交往或婚姻。
- 婚礼于次日存档成功后完成。家庭住宅跟随求婚者住宅，居民配偶清晨回到该住宅，玩家保留各自床位。户主在扩建的住宅内可使用 `adopt-child <会话> <名字> <关系版本> <位置代数>` 接纳家庭成员，最多两人，在第 2、5 个跨天后成长。`divorce <会话> <关系版本>` 可取消交往或婚约，已婚时次日结算离婚。仍有关系时不能删除角色或居民。
- v49 保存关系、每周赠礼记录、婚期和家庭成员，旧存档补空集合。邀请只在会话期间有效。

## S10 社区、岛屿与个人解锁

- v50 在 Town 的 (2,1) 柜台按团队项目版本和背包版本提交。首笔献祭锁定社区路线，Supplies 需木材 5、石头 3，Harvest 需萝卜、豆各 1。每项材料一次交齐，每包全队仅领一次。另一条路线先付 100 入会，再付 300 升级，均检查钱包版本。两条路线各自完成后开放同一个岛屿。柜台也接受 ore、relic 各 1，展位 0–7 支持换位，集齐后可领一本 field-guide。
- 用 `community` 查看动态场景 IslandId。渡船开启时从柜台 `warp` 前往，返程始终可用。v51 的核桃来自 Beach (2,2)、Grove (5,2)、Spring (5,5) 三处服务端核验和 (2,5) 的石阵谜题 312。每处全队一次。在 (2,2) 各花两枚购买 Resort 或 Workshop。度假村开门且通航时每天轮选至多两名居民，18 时或关门返回原日程。工坊依次收取 turnip、egg 各 1，完成后记入团队纪念品。
- v52 精通累计每项技能超过等级 5 门槛的有效经验。阅读 field-guide 后每笔技能经验加 1，仍受等级上限约束。100 精通可领 sealed-note，读后去 Farm (6,6) 领取矿石。书籍、纸条、奖励均按个人去重。用 `evaluate <player> <revision>` 检查已满足的成就，每日结算也覆盖离线角色。完美度分母为代码中可验证的 Milestone 数。
- `help` 显示所有参数。项目、贡献者、交付物品质和领取凭据随世界保存，读取时核对扣物与发放流水。旧版默认未参与项目，原技能经验保留。

## S11 节日、剧情与世界事件

- v53 的农产品节复用 Town 柜台。用 `fair-plan` 按世界版本安排当天或未来 112 天内的一天，`festivals` 查看编号和版本。活动当天 `fair-start` 后玩家报名、准备。第一次 `fair-next` 锁定在场且已准备的选手，第二次进入结果阶段。每人最多提交三件农产品，turnip 计 2 分，bean 计 3 分。满 4 分可领一次奖励，结束后可补领。离开柜台、断线和重启清除准备。活动不冻结时钟，强制跨天只在落盘成功后发布结束。
- v54 港口开通后，宿主可在柜台对在线玩家启动一次港口剧情。选择 Grower 或 Angler，跳过时保留已选结果，未选时默认 Grower。个人标志与附奖邮件同步提交，可离线结算。信号小游戏也在柜台启动，限五个时钟步，按当前提示逐步作答，连续三次正确发放首次通关奖励。离场、断线或超时结束会话，最高分和奖励凭据持久化。
- v55 `mist` 持续 1–12 步，湿润农区已有耕地和期间新开的耕地。雷雨天宿主可用 `lightning` 指定 Farm 普通作物，每天一次，校验种植流水与地块版本。港口开放后按世界和日期独立抽取晨露或幸运星，前者使新一天耕地湿润，后者使运气增加 0.02，最高 0.1。跨天记录绑定结算编号，保存失败重试沿用同一结果。

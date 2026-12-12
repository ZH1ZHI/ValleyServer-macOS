# 物品与箱子：状态、请求与事件

范围：独立服务端内部模型，已实现槽位物品转移和箱子独占访问；不引用原版游戏程序集、不定义或发送原版网络消息。

新增生命周期链路见 [S1 箱子的摆放、移动与拆除](chest-lifecycle.md)。

## 状态关系

```text
WorldSnapshot (v3 起支持箱子生命周期)
  Entities
    ItemDefinitions                物品定义目录
    Inventories                    全世界的库存
      player:<PlayerId>            每位玩家的背包
      <Chest.InventoryId>          箱子的库存
    Chests                         地图上的箱子实体

ServerView
  ChestAccess                      当前会话的箱子租约（不保存）
```

| 类型 | 字段 | 语义 |
| --- | --- | --- |
| ItemDefinition | Id、Name、MaxStack、ChestCapacity? 等 | 物品类型与每槽最大堆叠数；独立定义，不使用原版 ID |
| ItemStack | DefinitionId、Quantity、Quality、Instance? | 一堆可互换物品；数量必须在 1..MaxStack 范围 |
| InventoryState | Id、Version、Slots、ActiveSlot? | 固定容量、零起始下标、不可变槽位数组，空槽是 null |
| ChestState | Id、LocationId、Position、InventoryId、Version、ReturnItem | 世界中的箱子，位置为整数格子，可通过 SharedKind 关联共享库存 |
| ChestLease | ChestId、SessionId、LeaseId | 会话访问凭据；每次重新打开生成新 LeaseId |

每个玩家有且只有一个背包。普通箱子使用独立库存。S6 允许多个同类型的共享存储或冰箱端点指向同一库存。库存必须有明确的归属。相同地图中两个箱子不能占同一格子。

可堆叠物品合并要求 DefinitionId 与 Quality 相同。Quality 是本项目枚举。工具、装备等实例物品不可堆叠，Instance 保存唯一编号、升级等级、耐久、储量或符文。转移和赠礼保留实例身份。

## 请求与事件

| 请求 | 校验 | 状态变化 | 事件/输出 |
| --- | --- | --- | --- |
| OpenChest(SessionId, ChestId) | Active 会话、Running 世界、Containers 权限、同场景、可达、库存未被他人占用、该会话未开其他箱子 | 创建独占租约；不改变世界/库存版本 | 先给请求者 ChestInventoryBaseline，再产生 ChestOpened |
| CloseChest(SessionId, ChestId, LeaseId) | 当前租约的会话和 LeaseId 匹配 | 删除租约；不改变世界/库存版本 | ChestClosed |
| TransferItems(...) | 库存访问权、租约、版本、槽位、数量、堆叠相容、容量 | 同一次提交更新两个槽位、递增相关库存版本与世界版本 | 一个 ItemsTransferred，含双方槽位的前后值及版本 |

TransferItems 完整参数：

```text
SessionId
SourceInventoryId / SourceSlot
TargetInventoryId / TargetSlot
Quantity
ExpectedSourceVersion / ExpectedTargetVersion
ChestLeaseId?       涉及箱子时必填；背包内部整理不需要
```

玩家只能访问自己的背包和当前持有有效租约的箱子。不能以其他玩家的 inventoryId 转走其物品，也不能绕过 OpenChest 直接操作箱子。背包内部和已打开箱子内部都允许分堆/合堆；第一版不提供跨两个箱子的直接转移。

可达性采用本模型的简单规则：同地图，横纵距离各不超过 1.5 格。不检查墙壁、寻路或原版交互条件。这是独立原型的规则，不是已经复现原版行为的结论。

## 转移事务

1. 获取当前会话绑定的玩家，校验世界阶段。
2. 检查两端库存属于玩家本人或持有当前租约的箱子。
3. 比较两端 ExpectedVersion，拒绝陈旧请求。
4. 校验槽位与源物品数量；同一槽位返回 NoChange。
5. 校验目标槽位为空，或包含同类型同品质物品，并且整笔数量能容纳。
6. 构造不可变的新库存值，所有校验完成后一次提交。
7. 世界 Revision 增加 1；两个不同库存的 Version 各加 1，同库存只加 1。
8. 发布 ItemsTransferred，包含两个 SlotChange 和去重后的 InventoryVersion。

操作是全量成功或完全拒绝。目标只剩一个空位而请求存入两个时，返回 InventoryFull，不擅自改成转移一个。失败不会扣除源物品、改版本或发布转移成功事件。此请求支持拆分和合并。整理、丢弃、拾取和宿主发放使用各自的请求。

重复提交相同请求时，第一次成功会改变库存版本，后续返回 StaleInventory。版本检查与单消费者队列共同防止两个使用相同旧版本的请求各自扣除/增加物品。客户端适配器不应把失败请求自动换成新版本重试，否则可能重复执行用户意图。

## 租约生命周期

- 同一会话重复 OpenChest 返回 NoChange，保留原租约。需要重新读取时使用状态查询；可靠出站队列里原基线不会因重复打开而被覆盖。
- 他人打开已占用箱子返回 ContainerBusy。
- 关闭后重新打开会生成新的 LeaseId。旧关闭请求不能关闭新租约，旧转移请求也不能借用新租约，即使库存内容版本未改变。
- 走出交互范围、切换场景、离开、撤销容器权限、输出队列溢出导致断线、停服、到达日界限都会释放租约并产生 ChestClosed(reason)。
- 关闭操作在 TransitionPending 仍可调用；打开和转移只允许 Running。
- 无租约时重复关闭返回 NoChange；旧 SessionId 的延迟消息不能操作重连后的租约。
- 本原型无真实网络心跳或租约计时器；将来传输层必须把超时转为 LeavePlayer，不能假定无人读消息就立即断线。

租约是运行协调状态。打开/关闭不会把世界标成未保存，事件顺序由 EventSequence 区分。物品数量变化才改变业务版本。

## 保存与迁移

schemaVersion 3 保存物品定义、可摆箱容量、所有槽位、库存版本及箱子引用关系、实体版本和返还物品，不保存访问租约。新加入的模拟基线包含持久实体状态和当前租约视图；重启则所有箱子均未占用。

读入 v1 时：保留角色/地图/日历等原数据，为每个角色创建 12 格空背包并添加原型定义目录；不添加箱子或赠送物品。迁移递增世界版本，使其标成待保存，下一次保存写为当前版本。未知版本或无效实体图拒绝加载（磁盘层可回退上一代有效快照）。

v2 存档会保留箱内物品，按容量生成旧箱子的返还定义，具体策略见生命周期文档。

只有首次创建新世界才使用演示数据：每人背包有 10 木头、5 石头，槽位 4 有两个示例箱子；Cabin 的 (3,3) 放一个 ID 为 starter 的 8 格箱子，内含 5 木头和 1 个不可堆叠的示例工具。物品目录最大堆叠数为 99/99/1，均是原型数据。

## 同步与代码边界

- InventoryModel.cs：实体记录、请求、事件、初始数据、迁移及关系校验。
- ServerEngine.Inventory.cs：打开、关闭、转移及租约清理处理器；沿用核心单消费者队列。
- Model.cs / ServerEngine.cs：把实体纳入快照，连接移动、离开、切图、跨天边界等生命周期。
- Program.cs：新增 inventory、chests、chest-open、chest-close、transfer 调试命令。

入场和重同步基线只展示本人的背包和允许查看的共享库存。库存转移按各自可见部分发送，跨背包赠礼不会把任意一方的完整背包交给对方。宿主调试查询和存档仍保留完整世界。操作校验、租约和投影由独立服务端处理，协议适配尚未接入。

## 验收

自动化验证覆盖：堆叠/分堆/整堆取出、数量守恒、同库存版本、拒绝操作原子性、并发旧版本、独占争抢、旧租约隔离、移动/切图/断线/日界限/溢出清理、异步保存隔离、磁盘恢复、v1 迁移及非法实体关系。

已实现箱子摆放、移动和空箱拆除，扣除/返还来自自己的背包。物品制作、公共箱子权限、消耗流水、掉落物、工具属性和整理已接入各阶段的内部事件。原版协议仍未接入。普通玩家请求不能凭空生成物品或箱子。

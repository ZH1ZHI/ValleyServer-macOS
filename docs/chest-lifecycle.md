# S1：箱子的摆放、移动与拆除

状态：已实现独立内部请求、事件、持久状态与测试。无原版协议、无原版地图碰撞数据；使用本项目的格子坐标和共享农场交互规则。

## 状态

- `ItemDefinition.ChestCapacity`：可选值。非空表示该物品可摆放为此容量的箱子；由世界定义提供，玩家请求不能指定容量。
- `ChestState.Version`：实体版本，初始 0，移动时递增；和箱子内部 `InventoryState.Version` 分开。
- `ChestState.ReturnItem`：拆除后返还的一件物品，保存类型及品质；数量固定为 1。对应定义的 ChestCapacity 必须等于箱子库存槽位数。
- `_occupancy` 记录已占用的 `(LocationId, 整数格子坐标)`，从已验证实体重建，不单独保存。
- 新实体及其库存 ID 由服务端生成，不复用已移除的 ID。删除后靠实体缺失拒绝旧请求；没有持久化 tombstone 列表。

每个箱子占一格。目标格必须在地图范围内、距离当前玩家横纵各不超过 1.5 格、没有其他箱子，也没有在线玩家站在该格（玩家位置向下取整）。摆放还检查普通物件、地块、树木、资源和建筑的占地。移动使用合成通行规则，没有原版地图碰撞数据。

箱子属于共享农场。访问需要 Containers 权限，摆放、移动、拆除与改色同时需要 Construction 权限。所有库存扣除/返还只作用于当前会话绑定角色自己的背包，不能由请求指定其他玩家背包。

## 请求

| 请求 | 参数 | 前置条件 | 原子状态变化 |
| --- | --- | --- | --- |
| PlaceChest | SessionId、SourceSlot、Position、ExpectedBackpackVersion | 玩家 Active、世界 Running；源槽是可摆箱物品；版本匹配；目标格有效且空闲 | 扣除恰好一个源物品；创建空箱库存和实体；登记占地；背包版本与世界版本各加 1 |
| MoveChest | SessionId、ChestId、Position、ExpectedChestVersion | 实体版本匹配；原位置和目标均可达；箱子关闭；目标有效 | 更新箱子位置和占地索引；实体版本与世界版本各加 1；箱内库存和库存版本不变 |
| RemoveChest | SessionId、ChestId、TargetSlot、ExpectedChestVersion、ExpectedChestInventoryVersion、ExpectedBackpackVersion | 三个版本匹配；箱子关闭、可达、为空；指定返还槽能装下 ReturnItem | 删除箱子及其库存、释放占地；背包增加一件返还物；背包版本与世界版本各加 1 |

移动只允许在箱子所在的当前场景内；跨地图搬运需要拆除为空箱物品后到目标场景重新摆放。移动允许箱内有物品，但不能持有任何访问租约（包括自己），必须先关闭箱子。

普通箱子或共享库存最后一个端点只能在库存为空时拆除。仍有其他共享端点时可拆除未锁定的端点并保留原库存。指定槽为空则创建物品堆；已有同类型同品质物品且未满则增加 1；不同类型/品质、已满或槽位非法时整笔拒绝。不自动寻找其他空槽、不生成地面掉落、不销毁箱内物品。

移动到原位置返回 NoChange（仍检查会话、阶段、版本、距离和租约）；不递增任何版本。重复摆放由背包版本拒绝；重复移动由实体版本拒绝；重复拆除因实体已不存在而拒绝。

## 事件

```csharp
ChestPlaced(
    PlayerId, Chest, Inventory,
    ConsumedItem: SlotChange,
    BackpackVersion: InventoryVersion)

ChestMoved(PlayerId, Before: ChestState, After: ChestState)

ChestRemoved(
    PlayerId, Chest, Inventory, RemovalVersion,
    ReturnedItem: SlotChange,
    BackpackVersion: InventoryVersion)
```

每次成功操作只发布一个上述生命周期事件，载荷包含该次事务需要的实体/库存变化。摆放和拆除不额外发出让订阅者重复扣加的 `ItemsTransferred`；状态在发布事件前已经完成提交。

`RemovalVersion` 为删除前实体版本 + 1，只作为事件里的删除代际；被删除实体和已移除的库存不留在存档里。保留共享库存时 InventoryRetained 为 true。事件经现有内存出站队列同步，慢读者溢出时沿用断线清理策略，不回滚已经成立的世界变更。

失败不改世界、库存或占地，不发布成功事件。主要错误包括 StaleEntity、StaleInventory、PositionBlocked、NotPlaceable、ContainerBusy、ContainerNotEmpty、OutOfReach、InvalidSlot、IncompatibleStack、InventoryFull。

## 存档 v3 与兼容

v3 新增可摆放定义、箱子实体版本和返还物品。保存所有这些字段，启动校验容量/类型/品质/数量、引用归属和重复占地，并重建占地索引。

- v1：直接升级到 v3，为角色补空背包与基础定义，不赠送物品，不生成箱子。
- v2：保留所有物品、槽位、箱子位置和库存版本；现有箱子实体版本初始化为 0。根据原库存容量创建 `legacy-chest-<capacity>` 类型，作为旧箱子的返还物品。
- 旧世界若已有同名自定义类型，新增定义使用后缀避让，不改写原定义。
- 升级仅增加一次世界 Revision，并标记待保存；重复加载已升级存档不再次迁移。
- 新世界每人背包槽位 4 有两个示例箱子物品。旧世界升级不添加这些物品。

旧箱子的原始制作来源在 v2 中不存在，因此不能推断原始物品 ID。容量专用返还定义是明确的迁移策略，不代表恢复了原版来源。

## 控制台

```text
open alice
join alice 1
outbox alice
chest-place alice 4 1 2
chests
```

从 `chests` 输出复制新 ChestId，然后执行：

```text
chest-move alice <ChestId> 1 3
chest-remove alice <ChestId> 4
inventory alice
save
```

槽位从 0 开始。CLI 自动取得当前版本便于人工演示；API 调用者必须携带产生意图时看到的版本，不自动重试旧请求。后续接原版协议时另做映射。

## 验证范围

覆盖：恰好扣一件、空槽/合堆返还、品质保持、容量恢复、同格争抢、重复请求、非空箱移动、占地释放、玩家占格、边界/小数/非有限坐标、距离、同/其他会话租约、跨图拒绝、陈旧实体与库存版本、箱子清空后的旧版本、非空箱拆除拒绝、返还槽满/类型不符、删除后重放、保存期间移动、重启后的占地与删除状态、v1/v2 迁移、旧定义命名冲突、非法元数据。

原版协议与真实地图仍在范围外。箱子制作、建筑占地、角色权限和掉落物分别在相关领域测试中验证。

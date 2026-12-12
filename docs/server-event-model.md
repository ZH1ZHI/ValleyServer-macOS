# 独立服务端事件模型 v0.1

玩法覆盖索引：[服务端事件总目录](game-event-catalog.md)。

状态：目标设计；基础实现已落地，尚未通过原版客户端验证。

实现进展：已新增 [独立基础项目](../src/ValleyServer.Standalone/README.md)，覆盖六条链路的内存状态处理、按角色裁剪的同步输出和文件快照，已在此基础上接入 S1–S11 的合成规则。本文仍是目标设计；异步场景准备、原版协议与完整世界规则尚未接入，实际实现范围见该项目说明。

范围：加入、离开、位置变化、场景切换、时间推进、保存。延续 [独立服务端目标](standalone-server-plan.md)，不依赖游戏程序集，兼容层负责原版协议。下列名称均为内部类型，不是发给客户端的新协议。

## 1. 基本约定

| 概念 | 定义 | 示例 |
| --- | --- | --- |
| Command | 要求执行某个动作，可能失败 | JoinPlayer、ChangePlayerLocation |
| Observation | 已观测的外部输入，仍需验证如何应用 | ClientFarmerDeltaReceived、TransportClosed |
| Event | 本地状态提交后已经成立的事实 | PlayerJoined、PlayerLocationChanged |
| State | 当前世界、会话和协调状态 | 玩家位置、角色占用、保存中的版本 |
| Effect | 需要执行的外部工作，不代表已成功 | 发送入场包、准备场景、写快照 |
| CommandResult | 请求的处理结果 | Applied、NoChange、Pending、Rejected |

网络到达不等于业务事件成立，发送队列接受数据不等于客户端已加载，写入任务启动不等于保存成功。

处理流程：输入排队 → 单线程处理器校验 → 构造变更 → 提交状态及事件批次/待执行副作用 → 执行副作用 → 完成结果重新排队。

第一版采用内存世界与快照保存，不做事件溯源；事件发布也不是持久化事务。正常运行中的崩溃可能丢失上次成功快照之后的变化。

## 2. 状态划分

| 状态 | 关键字段 | 持久化 |
| --- | --- | --- |
| WorldState | WorldId、Revision、Calendar、WorldPhase、Players、Locations、Team | 业务字段保存 |
| PlayerRecord | PlayerId、HomeLocationId、ResumeLocationId、ResumePosition、角色业务数据 | 是 |
| OnlinePlayer | PlayerId、SessionId、CurrentLocationId、Position、Facing、MovementEpoch | 否；保存时投影到角色记录 |
| SessionState | SessionId、Phase、BoundPlayerId、PendingOperationId、输入序号 | 否 |
| RoleClaims | PlayerId → SessionId，包含加入中的预占用 | 否 |
| ReplicationState | 每连接/根的协议时钟、基线、同步范围、有序发送队列 | 否 |
| ClockState | ElapsedAccumulator、是否允许推进、暂停原因 | 第一版累计器不保存 |
| SaveState | InFlightSaveId、SnapshotRevision、LastSavedRevision、待处理保存请求 | 否；快照元信息另存 |

LocationId 使用稳定且唯一的内部标识；协议中的 name/uniqueName/isStructure 在适配层转换。场景标识与网络根标识不是一回事，建筑内部可能属于父场景的网络根。

SessionId 每次连接生成，不复用。重连只复用 PlayerId。关闭后立即从活动集合移除，引擎保留最近 64 条关闭记录以识别重复请求。连接与角色绑定不代表完成了 Steam 等外部账号认证。

WorldPhase 包含 Running、TransitionPending、Stopping。跨天期间暂停日内操作，保留旧日期。次日快照成功提交后才恢复 Running。

## 3. 消息信封与顺序

输入信封：InputId、Origin（Network/Console/Scheduler/Storage）、SessionId?、CorrelationId、ReceivedAt、Payload。

事件信封：EventId、RunId、EventSequence、WorldRevision、Tick、CausationId、CorrelationId、SubjectId?、Payload。

- EventSequence 在同一次运行内严格递增，RunId 区分重启；WorldRevision 在业务状态提交时递增，同一提交的多个事件共享该版本。
- 会话或保存状态事件可以携带当前 WorldRevision 而不递增它；事件顺序由 EventSequence 表达。
- Tick 用于模拟调度，Calendar 用于游戏时间，UTC 时间只用于诊断。它们都不能替代原版 NetVersion。
- Payload 必须是不可变值或独立快照，不向订阅者暴露可变 WorldState、Farmer 或 NetRoot 引用。
- InputId 是本地跟踪标识，不能据此识别客户端重发。只有协议确认提供的顺序/版本信息才能用于去重；其余依靠状态前置条件和幂等处理。
- MovementEpoch 是内部场景/传送代际，不是原版客户端已携带的字段。必须结合实际协议版本/顺序建立映射，不能在收到旧包时简单盖上当前代际。

请求失败返回稳定原因：InvalidSession、InvalidPhase、RoleUnavailable、CapacityExceeded、InvalidLocation、StaleUpdate、InvalidPayload、PreparationFailed、StorageFailed。通常不发布成功领域事件；失败信息返回发起者并记录诊断。网络错误响应必须使用已确认的原版机制，不额外发送自定义数据包。

## 4. 六条链路总览

| 链路 | 入口 | 主要事件 | 核心变化 |
| --- | --- | --- | --- |
| 加入 | JoinPlayer | PlayerJoinReserved、PlayerJoined、PlayerJoinAborted | 预占角色 → 绑定在线角色与同步基线 |
| 离开 | LeavePlayer / TransportClosed | PlayerLeft、SessionClosed | 角色快照、退出场景、解除绑定与占用 |
| 位置 | ClientFarmerDeltaReceived → ApplyPlayerMovement | PlayerPositionChanged | 更新位置/朝向，不改变所属场景 |
| 场景 | ChangePlayerLocation | PlayerLocationChanged | 场景成员关系、位置、同步范围一起改变 |
| 时间 | AdvanceSimulation | GameTimeAdvanced、WorldClockPaused/Resumed、DayBoundaryReached | 按条件推进日内时间 |
| 保存 | SaveWorld → SnapshotWriteCompleted/Failed | WorldSaveStarted、WorldSaveCompleted/Failed | 保存固定版本快照，更新保存水位 |

## 5. 加入

输入：JoinPlayer(SessionId, PlayerId, DecodedJoinPayload)。连接建立是前置条件；TransportOpened 使 Session 进入 Lobby，并产生发送角色列表的副作用。

前置校验：会话处于 Lobby；世界允许加入；角色在本世界；未被其他会话预占或激活；包含预占角色在内的容量未超限；角色数据符合可接受字段范围；存在可解析的住房和出生点。已有角色不能因入场包而任意覆盖其持久数据，首次创建与恢复的字段规则需按目标协议确认。

状态转换：

1. 原子预占 RoleClaims，Session: Lobby → Joining，分配 JoinOperationId，发布 PlayerJoinReserved。
2. 准备所需场景及可编码的数据。耗时工作携带操作 ID，完成后重新校验会话仍有效；场景数据准备完成不代表世界快照已经冻结。
3. 在模拟线程选择基线版本 R，为该连接建立协议同步上下文，生成一致的入场快照及其后续差量顺序边界。
4. 将必要的出站工作成功登记在本地有序队列后，提交 OnlinePlayer、场景成员关系，Session: Joining → Active，发布 PlayerJoined。

PlayerJoined 字段：PlayerId、SessionId、LocationId、Position、BaselineRevision。其含义是服务端接纳并排好初始同步，不是客户端画面已经加载；目前不设计虚构的客户端完成 ACK。

同步副作用：以现有实现为参考，必要场景介绍先于 ServerIntroduction，随后其他玩家介绍；新玩家信息向已有玩家传播。原版精确依赖顺序仍以兼容测试为准。基线之后的变化不能抢在基线之前发送，也不能因生成快照而丢失。

失败：激活前失败或超时，释放预占，清理暂建同步上下文，发布 PlayerJoinAborted，回 Lobby 或关闭会话。激活后发送失败按离开链路清理，不撤销已经对外可见的 PlayerJoined。操作完成回调若属于已关闭会话/过期操作，丢弃。

重复：Joining 中同会话的重复请求不重复预占；Active 后消息 2 可能是原版再介绍更新，必须由适配层分流，不能全部当作再次加入。

## 6. 离开

输入：LeavePlayer(SessionId, Reason)，来源可为玩家退出、超时、传输关闭、管理员操作或停服。

处理：

1. 找到绑定的在线角色；将可恢复业务数据投影到 PlayerRecord，记录断线位置。
2. 在同一次逻辑提交内移除场景成员、在线角色、角色占用，释放该会话持有的协调锁，撤销未完成操作，解除绑定。
3. 发布 PlayerLeft(PlayerId, SessionId, LastLocationId, Reason)，必要时发布 WorldClockPaused。
4. 移除订阅和协议 peer 状态，向仍在线的相关客户端发送离开通知，关闭连接，最终发布 SessionClosed。

Joining 状态退出只发布 PlayerJoinAborted 和 SessionClosed，不伪造 PlayerLeft。Lobby 退出只需清理会话。

同一 SessionId 重复断线返回 NoChange。旧会话的延迟回调不得清除重连后的新会话占用。角色进入离线记录不等于已经写盘；是否自动触发 SaveWorld 是策略，不隐含在 PlayerLeft 中。

## 7. 位置变化

输入：ClientFarmerDeltaReceived(SessionId, DecodedDelta, ProtocolVersionContext)，适配层提取经确认的位置部分，形成 ApplyPlayerMovement。一个 FarmerDelta 可能还包含背包等内容，不能把整个包都视为位置包，也不能静默丢弃其他字段。

校验：会话 Active；消息角色与绑定角色一致；位置值有限且格式合法；更新版本可接受；不与场景切换/服务端传送冲突。第一版不声称具备完整碰撞或速度判定，也不能因简单距离阈值误拒原版合法行为。

状态变化：更新 OnlinePlayer.Position/Facing，世界版本递增。发布 PlayerPositionChanged(PlayerId, LocationId, PreviousPosition, Position, Facing, MovementEpoch)。无实际变化时可以只推进必要的协议版本处理，不产生业务事件。

副作用：向需要该角色状态的客户端同步。可以合并同 tick 的最终显示位置，但不能跳过原版差量的版本合并与其他字段处理，也不能跨越传送/切换场景边界合并。

失败：过期/重复更新不改变位置；结构错误或会话不匹配返回拒绝。若确实需要位置纠正，只能使用已验证的原版同步方式。

## 8. 场景切换

输入：ChangePlayerLocation(SessionId, TargetLocationId, TilePosition, Facing, ProtocolFlags)。原版请求的格子坐标与内部位置单位在适配层显式转换，不能混用。

前置条件：会话 Active；目标场景存在或能按已实现规则准备；目标坐标有效；世界阶段允许；该角色没有冲突的切换操作。S7 的临时矿洞通过专用请求进入，通用位置切换不能直接进入矿洞。

处理：

1. 创建 LocationChangeOperationId；等待场景准备期间玩家仍归属旧场景，不能先删除旧场景成员。
2. 准备完成回调重新校验会话/操作，使用当前世界状态提交，而不是覆盖成准备开始时的旧快照。
3. 一次提交：从旧场景移除玩家 → 加入新场景 → 更新位置、朝向和 MovementEpoch → 调整连接同步范围。
4. 发布 PlayerLocationChanged(PlayerId, FromLocationId, ToLocationId, FromPosition, ToPosition, Facing, MovementEpoch)。该事件已经包含出生位置，不再为同一次切换额外发布普通移动事件。
5. 同步层按需要建立目标网络根基线，并排序目标场景和角色更新。客户端已经持有场景时仍需更新服务端成员关系。

同步范围必须结合原版常驻场景、角色可见性及父根关系确定，不能简化成只同步同地图玩家。

失败：准备失败保留旧场景和原位置；客户端可能已经进入等待/过场状态，只有确认原版恢复机制后才发送恢复响应，否则关闭会话以避免无限等待。旧移动包与切换的交错处理依赖真实协议顺序/版本；未确认前不得宣称此链路兼容完成。

## 9. 时间推进

输入：AdvanceSimulation(ElapsedMonotonicTime)，只能由服务端调度器产生，不能信任客户端传入的耗时。

规则：

- 首版沿用当前项目无人在线暂停日内时间的策略；暂停日内时间不停止网络、命令或保存完成回调。
- 仅在有 Active 玩家、WorldPhase 为 Running 且无冻结条件时累积时间。
- 第一个玩家进入时不计入此前无人在线的时间；最后一个玩家退出时清空未完成的日内累计量。
- 每达到配置阈值推进游戏 10 分钟，产生 GameTimeAdvanced(PreviousTime, CurrentTime, CalendarDate)。涉及定时规则时逐步执行，不直接跳过中间时间点。
- Calendar 使用明确的时间值转换，禁止将 650 直接加 10 得到 660。
- 到达日界限时将 WorldPhase 设为 TransitionPending，发布 DayBoundaryReached；同一天只触发一次。宿主驱动结算和夜间更新，在不可变草稿上准备次日状态。
- 跨天按 DayTransitionStarted、DaySettlementCompleted、OvernightWorldUpdated、DayTransitionSaveCompleted、DayStarted 推进。结算记录保留当日天气、预报和运气。夜间更新在草稿内兑现预报并生成下一份预报和运气。保存成功后发布必要的日期变化、各地区的 LocationWeatherChanged 与 WeatherForecastChanged、全局 DailyLuckChanged 和角色属性变化，最后发布 DayStarted。各阶段以 TransitionId 关联。失败发布 DayTransitionFailed，保留当前阶段供重试。

ClockAccumulator、暂停原因在内存里维护；恢复后从所保存的游戏时间继续，累计器重置。长时间卡顿的补偿采用有预算的分步推进，过量耗时的丢弃/限额必须可配置并记录，避免一次循环无限追赶。

本阶段 GameTimeAdvanced 只保证时钟变化；机器加工、NPC、作物等行为需要后续规则处理器，不能据此宣称完整时间模拟完成。

## 10. 保存

输入：SaveWorld(Reason, RequestId)，来自管理员、周期策略或停服。正常游戏中允许继续处理世界变化。

处理：

1. 在模拟线程的稳定提交边界获取不可变快照 S，标记 SnapshotRevision = R，在线角色投影到快照中的持久记录，不修改其在线对象或网络根。
2. 设置 InFlightSaveId，发布 WorldSaveStarted(SaveId, R, Reason)。深拷贝或持久化数据结构均可，后台线程不得遍历仍在修改的世界对象。
3. 存储线程写入独立一代快照，包含 schemaVersion、WorldId、Revision 和必要的校验元信息；完成数据落盘后原子更新当前快照指针，保留上一代。具体原子替换/flush 的平台保证由实现和测试确认。
4. SnapshotWriteCompleted/Failed 回到模拟线程，只接受当前 SaveId 对应的完成结果。
5. 成功发布 WorldSaveCompleted(SaveId, R)，LastSavedRevision = R；失败发布 WorldSaveFailed(SaveId, R, ErrorCode)，保存水位不变，上一份有效快照不被破坏。

世界若已推进到 R+N，保存 R 成功仍意味着 Dirty = true。不能因收到保存成功回调就清空全世界的未保存标记。

单世界只运行一个写入任务。后续请求记录所需的最低版本；当前快照能覆盖则共享结果，否则完成后再捕获较新快照。停服先停止接受新的业务变更并清理在线角色，再要求覆盖最终 Revision 的保存；不能用较早的后台保存冒充停服保存成功。

保存策略是自有快照，允许记录日内时间和恢复位置。导入/导出原版存档不属于本阶段，不能声称与原版日终存档完全等价。

## 11. 必须保持的不变量

1. 一个角色同一时刻最多由一个会话预占或激活；一个会话最多绑定一个角色。
2. Active 角色必须有有效场景；场景成员索引与角色 CurrentLocationId 一致。
3. 玩家在线对象、离线记录、同步根分离，保存不改变在线同步归属。
4. 同一连接先收到根基线，再收到基线之后的变化；加入期间的变化不丢失。
5. 旧会话或过期异步操作不能修改重连后的状态。
6. 事件描述已提交事实；处理器校验失败不得发布成功事件。
7. 出站失败不回滚已被其他客户端观察到的历史事实，使用补偿动作或断线清理。
8. 已保存版本不得超过实际写入版本；失败不得前移保存水位。
9. 时间推进、位置更新不隐式启动尚未实现的世界规则。

## 12. 模块边界与执行方式

```text
ProtocolAdapter
  解码原版消息，维护协议字段/版本规则，构造内部输入
       ↓
InputQueue → SimulationDispatcher → Handlers → World/SessionState
                                      ↓
                               CommittedEventBatch
                                      ↓
                      ReplicationPlanner / SaveCoordinator / Diagnostics
                                      ↓
                              EffectQueue → 外部 I/O
                                      ↓
                                  完成输入回队列
```

只有处理器修改核心状态。订阅者不能任意反向修改世界；需要业务动作时入队下一条输入。副作用不能在状态提交前直接发送或写盘。日志故障与同步故障分开处理：前者不阻断世界，后者必须重试或关闭受影响连接，不能静默跳过。

第一版不需要外部消息中间件。命令/生命周期事件保持顺序；高频数据须设置队列和批处理预算，不能在队列溢出时随机丢弃尚未解码的原版可靠差量。

## 13. 后续实现的验收用例

| 链路 | 核心验证 |
| --- | --- |
| 加入 | 两会话同时选同角色仅一方成功；加入中断线不遗留占用；快照生成期间变化不丢失 |
| 离开 | 重复断线仅一次 PlayerLeft；旧会话关闭不影响重连；锁和待处理操作被清理 |
| 位置 | 过期差量不回退位置；保存不破坏移动同步；位置事件不吞掉同包其他字段 |
| 场景 | 准备失败仍在旧场景；切换后成员索引一致；旧移动包不覆盖新出生点 |
| 时间 | 无人暂停；加入不补算空闲时段；分钟进位正确；日界限只触发一次 |
| 保存 | 保存 R 时世界继续到 R+N，完成后仍标脏；写入失败可恢复旧快照；停服保存覆盖最终版本 |

这些是待实现测试，不是已运行的结果。原版客户端兼容还需单独验证消息结构、顺序、根字段模式及差量版本；内部事件单元测试通过不能替代联机测试。

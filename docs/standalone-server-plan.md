# 独立服务端目标与协议依赖分析

后续设计：[六条基础链路与服务端事件模型](server-event-model.md)。

实施顺序：[按依赖与优先级分阶段的路线图](implementation-roadmap.md)。

## 目标与边界

- 原版 Stardew Valley 1.6.15 客户端无需安装 Mod 即可连接。
- 最终服务端构建、部署、运行均不依赖原版游戏 DLL、Content、游戏安装路径或 Steam。
- 客户端负责渲染；服务端维护世界状态、处理协议和执行必要的世界规则。
- .NET 和独立获取的第三方网络库可以使用；不能从游戏安装目录引用这些库来满足独立构建要求。
- 开发阶段的原版客户端兼容性验证与最终服务端运行依赖是两回事。
- [独立项目](../src/ValleyServer.Standalone/README.md)已完成 S0–S11 的合成数据原型，入场和同步通过内存接口验证。原版协议仍未接入。下文对游戏文件及网络依赖的分析针对原有服务端。

## 当前依赖为何不能直接删除

项目文件通过 GameDirectory 引用 Stardew Valley、StardewValley.GameData、MonoGame.Framework、Lidgren.Network 和 xTile。世界状态不是独立模型，而是原版 Game1、Farmer、GameLocation、FarmerTeam 和 NetWorldState 对象。

| 环节 | 代码入口 | 当前原版依赖 | 替换方向 |
| --- | --- | --- | --- |
| 消息封包/拆包 | MockLidgrenMessageUtils | 反射调用 LidgrenMessageUtils | 独立应用层帧编解码器 |
| 角色列表 | HeadlessGameServer.BuildAvailableFarmhandsMessage | NetRef<Farmer>.WriteFull、SaveSerializer | 独立角色列表与兼容序列化 |
| 入场角色解析 | HandlePlayerIntroduction | Multiplayer.readFarmer | 独立角色入场解码与会话校验 |
| 入场快照 | SendLocation、sendServerIntroduction | NetRoot.CreateConnectionPacket | 实现所需对象模式、字段顺序与根对象协议 |
| 增量同步 | ProcessAuthenticatedClientMessage、SimulationLoop | Multiplayer、NetFields、UpdateEarly/UpdateLate | 独立同步状态、版本与差量处理 |
| 世界逻辑 | WorldManager、各 Coordinator | 原版游戏对象和方法 | 独立世界模型及规则 |
| 持久化 | SaveManager | SaveGame、原版序列化器 | 自有版本化存档；原版存档转换另行实现 |
| 无界面兼容 | HeadlessRuntime、HeadlessContentManager 等 | MonoGame、xTile、反射、占位纹理 | 完成迁移后删除 |

CLI、配置结构和部分连接管理可复用，但需切断其对原版类型的引用。Protocol.cs 中消息编号可以独立提取；该文件的诊断类仍引用原版消息类型。

## 从当前代码确认的加入流程

以下描述是当前服务端实现的行为，不等同于已验证的完整原版协议规范。

1. Lidgren 使用应用标识 StardewValley，默认 UDP 24642；发现响应写入协议版本字符串和 ValleyServer 字符串。
2. 批准连接后发送消息 9（AvailableFarmhands）；世界繁忙时发送消息 11 并等待。
3. 消息 9 的构造代码依次向 BinaryWriter 写入 year、seasonIndex、dayOfMonth、byte 类型的角色数量，然后写入每个 NetRef<Farmer>。写入角色前临时设置 SaveSerializer.GetSerializer(typeof(Farmer))。
4. 客户端通过消息 2 请求启用角色。服务端调用 Multiplayer.readFarmer 解析，检查角色是否存在、是否已占用、容量和小屋归属，再绑定连接与角色 ID。
5. 将新角色介绍给已有玩家；向新玩家发送消息 3，介绍所有 AlwaysActive 顶层场景。Farm 根对象包含建筑和 Cabin 内部对象。
6. 根据断线位置或睡眠位置，必要时补发额外场景。
7. 发送消息 1，参数包括宿主、团队、世界的完整根对象字节；再发送已有在线玩家的消息 2。
8. 进入增量同步阶段。消息 0、6、12、13 分别涉及玩家、场景、世界、团队；实际解析和同步语义目前主要由原版 Multiplayer 承担。

当前 SendRaw 使用 Lidgren ReliableOrdered。一个收到的数据包通过循环可解析多个应用层消息，不能假定 UDP 包和游戏消息一一对应。

## 尚未确认的协议细节

仓库只包含调用方，以下内容不能凭消息 ID 或方法名推断为已实现：

- 应用层帧头、长度编码、角色 ID 布局，以及嵌套字节数组边界。
- 游戏所用 Lidgren 版本与独立可获取实现之间的传输兼容性。
- NetRef 与 NetRoot 的类型标识、对象引用、空值、字段注册顺序和完整快照格式。
- 角色列表中的 SaveSerializer 实际输出及它与 NetRef 外层编码的关系。
- NetFields 的时钟、变更版本、字段差量、集合操作与连接级状态。
- 新客户端入场所需的最小场景/对象集合，以及客户端对默认值的要求。
- 每类状态由哪个客户端或服务端更新；不能统一假设所有客户端消息都是操作指令，或所有差量都能直接转发。

验证方式应包括可重复的本地联机观测、已知输入输出的编解码样本，以及原版客户端端到端测试。记录样本版本和来源；未确认字段保持待定，不填猜测值。服务端不能以回放固定入场数据包替代动态世界模型。

## 建议的实现边界

起步时用一个独立项目与若干模块即可，不必立刻拆成多个程序集：

```text
src/ValleyServer.Standalone/    新入口，无 GameDirectory 引用
  Transport/                  连接与传输适配
  Protocol/                   消息帧、对象模式、完整快照、差量
  Sessions/                   连接状态机和角色占用
  World/                      独立世界数据模型
  Simulation/                 时间和世界规则
  Persistence/                自有存档
  Definitions/                独立定义的地图逻辑和规则
tests/                        协议样本、状态机和持久化验证
```

世界模型不依赖网络库或原版对象；协议层负责世界模型与线上格式之间的转换。协议同步时钟与游戏日历分别建模。原项目暂时保留，供行为对照，避免在独立加入流程验证前破坏已有开服能力。

## 分阶段验收

### P0：协议规格与传输可行性

- 明确传输库来源、版本及兼容性验证方法。
- 确认应用层帧格式和消息 9 的完整编码。
- 独立构建并让原版客户端发现服务端、建立连接、显示一个角色槽位。
- 此阶段不能宣称已实现进服。

### P1：最小入场闭环

- 实现消息 2 解析、必要的消息 3 场景快照和消息 1 的宿主/团队/世界快照。
- 维护真实的角色、场景与连接级同步状态，拒绝重复角色占用。
- 原版客户端能选角进入固定场景，保持连接并正常退出。
- 记录测试所用客户端版本、最小对象集合和已知限制。

### P2：最小多人持久化世界

- 两个原版客户端能互见移动、断线重连。
- 世界和角色状态保存后可在服务端重启时恢复。
- 处理加入/离开、差量版本和完整快照之间的一致性。

### P3：可玩世界规则

- 逐步增加物品、箱子、耕种、机器、建筑和跨天。
- 再扩展 NPC、节日和动态地牢，每项单独定义兼容性测试。
- 服务端不需要纹理和音频，但需要独立的地图逻辑及规则定义。

## 最终独立性验收

- 在没有游戏安装目录和相关环境变量的干净环境完成构建与启动。
- 发布依赖清单和实际文件访问均不包含原版 DLL、Content 或从原版导出的运行必需资源。
- 原版客户端完成选角、入场、多人同步、存档重启和跨天测试。
- 不把“没有游戏窗口”“没有加载图形设备”或“UDP 端口已监听”当作独立服务端完成的证据。

## 本次分析依据

- src/ValleyServer/ValleyServer.csproj
- src/ValleyServer/Program.cs
- src/ValleyServer/Protocol.cs
- src/ValleyServer/MockLidgrenMessageUtils.cs
- src/ValleyServer/HeadlessGameServer.cs
- src/ValleyServer/SimulationLoop.cs
- src/ValleyServer/WorldManager.cs
- src/ValleyServer/SaveManager.cs

本次没有修改现有服务端行为，没有启动游戏或执行联机测试。

# 矿井联机测试

## 开发分支的追击和救援 / Pursuit and rescue in development

以下改动未包含在 Alpha 1 发布包里。每个战斗层的敌人按最短连通路线追击，路线相同时优先选择角色编号较小的玩家。只使用服务器已接收的相邻移动格，半径为初始位置周围 5 格。每 0.8 秒最多移动一格，避开入口、电梯、梯子和矿脉。没有保存玩家地图或美术资源。最后一人离开或重启时位置复原，同日血量和已结算掉落继续以存档为准。

追上玩家后会检查碰撞，即使没有收到受击提示也能生效。原版受击提示与服务端碰撞使用相同的距离和冷却检查。不同敌人每次造成 1–6 点伤害。生命耗尽时，角色以 1 HP 在自己的床边恢复，按当前钱包的 10% 向下取整收费，最高 100g。不会扣背包、推进日期或把队友送回家。服务端以 `!me` 为准，原版 HUD 的本地血条和动画仍需实机核对。以上为独立服规则。

The Alpha 1 archive predates this change. Enemies follow connected steps within five tiles of their spawn, at most one step every 0.8 seconds. They follow the shortest observed path, breaking ties by player ID, and avoid arrivals, elevators, ladders and veins. Emptying a floor or restarting resets movement. Saved enemy HP and drops survive a same-day return.

Server collisions and client hurt cues share reach and cooldown checks. A hit costs 1–6 HP. On depletion only the injured player returns to bed at 1 HP. The current wallet pays 10% rounded down, capped at 100g. Items and the day are unchanged. Use `!me` for server health. The local HUD and animation still need a graphical playtest.

<!-- end-packaged-guide -->

### 本机复验 / Local regression

```sh
python3 -B tests/ValleyServer.Lan.GameTests/run.py --network-case pursuit --network-case combat --network-case sword --network-case mining
```

在有本机原版安装的 Mac 上运行。四项均通过普通回环和加上 `--impaired` 的模拟弱网测试。`pursuit` 在第 101 层让两名客户端核对同一只敌人的移动。第一名玩家剩 2 HP，未发送受击提示。两人收到一致的回家位置，停服存档核实第一人 1 HP，队友原地 100 HP，共享余额由 100g 变为 90g。该次弱网测试丢弃 6 个包，额外复制 8 个包，延迟 11 个包。未做跨机或真人验收。

These four headless cases passed locally with the installed client libraries, both normally and with `--impaired`. The pursuit case checks both peers on floor 101, rescue without a hurt cue, the unchanged teammate and one 10g fee in the saved world. Cross-machine and graphical tests remain pending.

## 历史验收 / Earlier builds

当前独立服有 [120 层矿井与共享电梯](p1-gameplay.md#zh)。下文记录早期两层版本，原始数据保留用于回归对照。

The [current guide](p1-gameplay.md#en) covers 120 mine floors and the shared elevator. The results below refer to the earlier two-floor build.

2026-12-13，Apple Silicon，独立服务端。Mac mini 运行解压包，MacBook Pro 上的图形测试程序使用本机安装的 1.6.15.24356 客户端程序集，经局域网 UDP 24643 直连。安装包默认端口仍是 UDP 24642。原版地图、贴图、游戏程序集均由玩家本机提供。

[Issue #2](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/2) 在本轮矿井测试结束时已验证 7 项。后续[交通专项](transport.md)补齐了第 2 项的备料档验收。[从零开荒测试](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/5)另行跟踪。保留两个版本及各自存档。[前六项报告](stage-6-report.md) · [PR #3](https://github.com/ZH1ZHI/ValleyServer-macOS/pull/3)

## 第 7 项 · 下矿、受击、攻击和离开

从山区 (54,5) 进入矿井大厅，在 (23,9) 使用梯子。第一层落点为 (10,4)，目标在 (10,6)。接触会受伤，使用锄头命中两次可击败目标。在 (10,3) 使用梯子并选择离开，可返回大厅 (23,8)。大厅的 `!attack` 仍是独立练习，不能改变地下目标。

| 用例 | 核对内容 |
| --- | --- |
| `mine-floor` | 一名玩家从 100 HP 降到 99，连续两击清场，离开并正常停服。存档保留伤害、击败状态及返回位置。 |
| `mine-duo` | 两名玩家在同一层轮流出手。双方都看到目标从 2 HP 降至 1，随后消失。仅玩家 1 受伤，两人都收到确认消息。返回大厅后存档为 99 和 100 HP。 |

首次跨机双人测试暴露了临时落点覆盖问题。客户端加载途中上报的 (6,6.25) 会导致下一步被距离检查拒绝。现在只在刚进层时忽略这个临时位置，其余输入和原有移动距离限制保持不变。回归用例先复现失败，修复后同一序列通过。引擎 277 项、LAN 142 项和原版网络库读写检查通过。

### 范围

图形程序将测试角色定位在交互点，调用安装版的地图动作、工具和对话框，检查真实客户端对象和停服快照。没有手动操作两个 Steam 账号。自动化未覆盖从农场步行到此、外网 FRP、不同游戏版本或长期运行。

服务端核对房间、距离、工具、冷却和输入版本。接触依赖客户端发出的受击提示，最多等待 300 毫秒匹配移动。目标血量按楼层和游戏日保存。玩家自己的界面显示本地血量，同层玩家通过聊天看到服务器核实的数值。服务端最低留 1 HP。仅验证固定目标和锄头，未实现完整追击、武器伤害、死亡和救援。旧独立服存档需要先备份，在副本上用 `--extend-maps` 添加缺少的场景。

## 第 8 项 · 同时攻击、共享掉落与重连

第一层击败目标后，使用 (11,6) 的新梯子下到第二层。落点是 (4,5)，目标在 (4,7)，上方的 (4,4) 返回大厅。服务端要求先击败第一层目标并站在下行梯旁。进度和经验采用独立服测试规则。

- 每层每天一个固定目标，最后一击记一次击败并获得 5 点战斗经验。两名玩家可竞争捡取同一份铜矿石。拾取者和击败者可以不同。
- 每人首次到达更深一层获得 5 点采矿经验。个人最深层按角色保存，共享进度取所有角色的最大值。同一游戏日重进已清场的第一层可继续下楼。
- 击败、经验、击败计数和生成掉落在引擎的一次更新内完成。进层、击败和拾取会请求保存。测试覆盖正常停服和重启，强制断电可能丢失尚未写入磁盘的操作。

### Mac mini 实测

两名图形客户端在目标剩 1 HP 时同步挥击，都看到一份铜矿石，再同时靠近拾取。服务端保存到修订 34 后退出。用同一存档重新启动，两个新客户端重新进入两层并返回大厅，保存到修订 53。两次快照的背包、技能、击败计数、生命值和矿层标记一致。下表是两次均相同的结果。

| 角色 | 生命值 | 击败计数 | 背包铜矿石 | 战斗经验 | 采矿经验 | 个人最深层 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 99 | 0 | 1 | 0 | 10 | 2 |
| 2 | 100 | 1 | 0 | 5 | 10 | 2 |

两次客户端读取的共享最深层均为 2。重连时第一层目标与地面铜矿石均未重现，下行梯仍存在，第二层保有独立的满血目标。此次未在第二层实测击败。另有引擎测试在拾取前保存，重启后让两个会话争抢，只有一个成功，再重启后重复拾取被拒。

在 M4 Mac mini 上按约一秒间隔使用 `ps` 采样服务端进程。争抢用例 43 个样本中最高 RSS 为 109.0 MiB，CPU 中位数为 4.6%。重连用例 37 个样本中最高 RSS 为 107.0 MiB，CPU 中位数为 4.8%。仅反映短时间的双人测试。

### 第八项最终包

独立引擎 279/279、LAN 143/143、解压包无窗口联测 14/14、Mac mini 跨机图形用例 4/4 通过。四个图形用例为 `mine-floor`、`mine-duo`、`mine-race`、`mine-resume`。本机另从解压包运行 `start.sh` 两次，验证新建世界及重新加载同一世界。

`ValleyServer-Lan-osx-arm64.zip` 共 30,277,905 字节。SHA-256 为 `91a29c45462d79cab54abefc8577301057407741c57cec69220f81a39f6d0819`。已检查压缩包完整性与启动权限，未包含客户端、个人存档或测试日志。

## English

On December 13, 2026 the Mac mini hosted a standalone build on a private LAN. A MacBook Pro ran graphical tests using a locally installed 1.6.15.24356 client. The harness positions players and invokes the game's own map, hoe and dialog actions. It checks client objects and the saved world. Manual Steam play, internet forwarding and long sessions remain untested.

Use the ladder at (23,9) in the mine lobby. Contact with the target at (10,6) costs one HP. Two hoe hits defeat it. Use (10,3) and select Leave to return. The solo and paired cases check hit replication, room membership, individual HP and saved positions. Other players see validated HP in chat. Contact depends on a client hint. The host stops at 1 HP. Full combat, pursuit, death and rescue remain outside this test.

Both players attempted the final hit, saw one copper ore, then moved to collect it. Player 2 received one defeat credit and 5 combat XP. Player 1 picked up the ore. Both reached the second floor, earned 10 mining XP each and saw a shared depth of 2. Repeating the trip after a server restart preserved those totals, the empty first floor and the ladder at (11,6). The second floor had its own target at full health. Use (4,4) to leave it. The graphical test did not fight the second target.

The preview uses one target per floor per day, one shared ore drop per kill and 5 mining XP for each new personal depth. The host requests a checkpoint for kills, pickups and new depths. A crash before a write completes can roll back recent changes. On the M4 Mac mini, sampled server RSS peaked at 109 MiB in the race and 107 MiB during the restart case. These were short two-player runs. Seven of eight checks in Issue #2 are complete. Regular bus and ferry progression remains open. Keep both editions.

The final build passed 279 engine checks, 143 LAN checks, 14 headless scenarios and four graphical mine cases on the Mac mini. The extracted `start.sh` also created and reopened the same isolated world locally.

## 复测 / Reproduction

在含游戏安装的测试机上运行以下命令。图形用例使用临时世界和本机回环。`mine-resume` 会先运行 `mine-race`。The graphical runner needs a local game install. Selecting `mine-resume` automatically runs the race first.

```sh
dotnet run -c Release --project tests/ValleyServer.Standalone.Tests
dotnet run -c Release --project tests/ValleyServer.Lan.Tests
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case mine-floor --case mine-duo --case mine-resume
```

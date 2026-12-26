# 牧场交互本机验收 / Local ranch verification

2026-12-26 · macOS arm64 · [服务端 8ad455a](https://github.com/ZH1ZHI/ValleyServer-macOS/commit/8ad455a8caa9a1721cee228431f7a582b1c8799d) · [English](#english) · [玩家指南](p1-gameplay.md#zh) · [脱敏记录](evidence/ranch-local.json)

同一安装包后续完成了[双机验收](ranch-lan-verification.md)。下文保留本机阶段的范围和计数。

> 本页记录旧版指令流程。本机新版菜单的支持范围见[玩法指南](p1-gameplay.md#zh)。
> This report covers the earlier chat flow. The [gameplay guide](p1-gameplay.md#en) describes the new menus.

## 本机结果

**本机自动化回归通过。** 解压后的独立服和脚本客户端在同一台 Mac 上通过 UDP 回环通信。客户端调用本机安装的 1.6.15.24356 网络库、菜单和交互代码。服务端自带运行时，启动环境里没有游戏路径或 .NET SDK。所有世界均为独立测试档或副本。

| 检查 | 结果 | 验证内容 |
| --- | --- | --- |
| 引擎、LAN、Python | 329/329、252/252、49/49 | 引擎和 LAN 用 ZIP 中的程序集复跑，通过项与源码逐条一致 |
| 构建与解压 | 12/12 | 另在含空格和中文的目录实际运行三个启动脚本。普通档与场景档分开，读取报告前后存档哈希相同 |
| 常规回环 | 48/48 | 含牧场 8 次运行。四人连续 112 晚，服务端过夜、恢复和客户端清晨记录逐日相符 |
| 模拟弱网 | 48/48 | 同一组场景。四人用例跑 1 晚。双向收到 21,623 个数据报，丢弃 720 个，重复发送 949 个，对 1,200 个额外加延迟 |
| NPC | 2/2 日程用例 | 检查清晨、开门、次日、重启和反序登录。另在协议测试中核对了 11 位居民的对话，包括罗宾和玛妮 |
| 进程恢复 | 2/2 | 30 轮加入、换图、离开、检查存档。中断隔离的测试进程后，同端口重启、恢复已保存的位置、重连并再次保存 |
| 八人 | 112 晚及重连通过 | 两人抢第八个位置仅一人成功，满员拒绝额外连接。离线后可补位。八端共 56 条队友引用，第 113 天反序重连后仅修订号变化 |

模拟弱网使用[本地 UDP 转发器](../tests/ValleyServer.Lan.GameTests/impair.py)，没有改动系统网络。数据报数只统计弱网 48 项。表内的分组和复跑不重复计数。

### 交易与动物

首次联购时，第二位买家等不到预期的同步消息。修复后，玛妮的工具限购按购买者和物品分别记录，店铺库存、背包和扣款必须相符。测试覆盖收包顺序、重复消息、错误金额、同价工具错配和换日重置。

- 两人共用 12,000g。第一人从罗宾处购入 300 木材、95 石头。第二人从玛妮处购入奶桶、剪刀各一件和 5 份干草。五笔订单支出 7,150g，反序登录后还剩 4,850g。第 5 天个人限购重置，工具和余额保留。
- 双人检查了开关动物门、往食槽放干草、抚摸、争抢同一枚鸡蛋、挤奶和剪毛。同一枚蛋仅发放一次，牛奶、羊奶和羊毛在重登后保留品质。
- 两份普通新档分别验证了旅行货车的共享库存。常规与弱网均能同步售罄、重登和换日刷新。另一份新档第 4 天购买 10 份干草，重登后有 85g。

### 双人普通新档

两组从第 1 天开始，未预置资金或鸡舍。常规与弱网各跑 12 段，56 晚无漏日或重复结算。每段核对日期、余额和物品流水。**建造、升级和购买动物仍需聊天指令**。本路线使用了 `!build` 和 `!animal`，未验证原版升级界面。

| 日期 | 进度 | 共享余额 | 累计物品流水 |
| --- | --- | ---: | ---: |
| 第 1 天 | 首次采集并重登 | 0g | 4 |
| 第 50 天 | 采集出货后到木匠店 | 10,290g | 190 |
| 第 50 天 | 菜单购料，用初始的 5 石头补足材料，支付建造费 | 1,390g | 202 |
| 第 53 天 | 鸡舍完工，买一只鸡和 5 份干草 | 340g | 203 |
| 第 57 天 | 第二位玩家照料三次，第一位玩家拾蛋出货，到账 50g 后重启核对 | 390g | 208 |

取旧独立服第 50 天测试档的副本，在弱网下重跑最后五段。建造后与旧指令版的日期、钱包、玩家和背包逐项相符。第 57 天结果与两份新档一致，原档未改动。这项检查只涉及独立服存档。

首次八人检查把 16 份快照的上限误用到了整个目录。[存档轮换](../src/ValleyServer.Standalone/SnapshotStore.cs)只处理当前进程新写入的文件。修正测试后重跑，首进程保留 16 份，重启新增 2 份，原有文件哈希全部不变。修订号从 2051 变为 2067。多次重启会累积历史快照。

**本轮边界**　未使用 Mac mini，未做真人、图形窗口、Finder 双击提示、FRP 外网或 SMAPI 组合验收。旧版跨机结果见 [P1 报告](p1-verification.md)。本轮没有修改八人上限。

## English

See the [subsequent two-Mac test](ranch-lan-verification.md#english) for the same archive. These counts describe the original local run.

**Local automated checks passed.** The extracted macOS arm64 host and scripted, headless clients used UDP loopback on one Mac. Clients loaded the installed 1.6.15.24356 libraries for networking, menus and interactions. The self-contained server ran with no game directory or SDK on its path.

- The engine passed 329 checks, LAN 252, Python 49 and packaging 12. The engine and LAN suites produced the same passing cases with the two assemblies from the ZIP. All three launchers ran from a path with spaces and Chinese characters. The scene preset left the ordinary farm unchanged.
- All 48 cases passed on loopback and again under simulated faults. Four players completed 112 ordinary nights and one impaired night. Both NPC schedule checks passed, and the contract tests exercised conversations with 11 residents. The stability tests covered 30 join, warp and disconnect cycles plus same-port recovery after interrupting a disposable host.
- Eight scripted players completed 112 nights. Only one claimant won the last slot. A full farm rejected another connection and allowed a released slot to be reclaimed. Reverse-order login changed only the revision. The first retention check incorrectly applied a per-process limit to the whole directory. On rerun, all 16 earlier snapshots remained byte-identical and the second process wrote two more.
- The original shopping run stalled on the second buyer. The fix matches each limited tool to the buyer, item and debit. Five menu orders spent 7,150g, leaving 4,850g after rejoin. The next day cleared the limits and kept the tools. The traveling cart still shared stock across buyers in both network modes.
- Two independent farms each completed 12 stages from day 1 to day 57. Both finished with 390g and 208 item records after three days of care and one 50g egg shipment. A copy of an earlier day-50 standalone save matched the old post-build inventory, players, calendar and wallet, then reached the same outcome under simulated faults. The source files stayed unchanged.

Construction, upgrades and animal purchases still use chat. The run used `!build` and `!animal`. This local run excluded the second Mac, human play, windowed clients, Finder prompts, WAN forwarding and SMAPI combinations. See the [player guide](p1-gameplay.md#en) and [sanitized results](evidence/ranch-local.json).

## 复测 / Reproduction

在仓库根目录执行。测试客户端需要本机游戏、Python 3、.NET 10 SDK 和 Xcode 命令行工具。每条联机命令都创建独立测试档。已解压时可以直接把 `server` 指向所测包的 `start.sh`。

Run from the repository root with the local game, Python 3, .NET 10 SDK and Xcode command line tools. Each invocation creates disposable test data. For an existing extraction, set `server` to its `start.sh` and skip the build and extraction.

```sh
bash tests/lan-package.sh
trial=$(mktemp -d)
ditto -x -k dist/ValleyServer-Lan-osx-arm64.zip "$trial"
server="$trial/ValleyServer-Lan-osx-arm64/start.sh"
runner=tests/ValleyServer.Lan.GameTests/run.py
python3 -B "$runner" --server "$server" --network --days 112
python3 -B "$runner" --server "$server" --network --impaired
python3 -B "$runner" --server "$server" --npc-network
python3 -B "$runner" --server "$server" --forage-journey coop
python3 -B "$runner" --server "$server" --forage-journey coop --impaired
python3 -B "$runner" --server "$server" --forage-journey ranch
python3 -B "$runner" --server "$server" --forage-journey cart
python3 -B "$runner" --server "$server" --forage-journey cart --impaired
```

[牧场分组 / Ranch subset](lan-acceptance.md#本机牧场回归) · [八人复测 / Eight-player setup](mp1-acceptance.md#复测方法) · [完整验收数据 / Evidence](evidence/ranch-local.json)

八人复测请另建空白测试存档，地址改为 `127.0.0.1`。两条客户端命令均去掉 `--windowed`，增加 `--days 112`。重启后在同一份测试档上执行 `--resume`。

For the eight-player test, use a separate empty farm and `127.0.0.1`. Omit `--windowed` and add `--days 112` to both client commands. Restart the same test farm before running the client with `--resume`.

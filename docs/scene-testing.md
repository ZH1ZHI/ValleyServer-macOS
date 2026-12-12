# ValleyServer 独立服场景测试报告

2026-12-12 · Apple Silicon macOS · .NET 10 · 客户端 1.6.15.24356 · 基于 `4d44bcf` 的本地测试版

**建议继续保留两个版本。** 独立服可用于测试联机、切图、对话和有限购物。需要按原版流程解锁地图、推进剧情或正常战斗的农场，请继续用游戏依赖版。此次未覆盖已有安装、正式存档或 Mac mini 上的服务，也未推送 GitHub。

后续已在 Mac mini 开服、MacBook Pro 运行图形客户端。双人购物、突然断线重连和资源数据见[跨机复测报告](mac-mini-scenes.md)。下文保留第一轮本机结果。当前版本另有[室内日程](resident-schedule.md)、[对话与赠礼](resident-interactions.md)、[三家商店的柜台交易](retail.md)和[矿井实测](mine-combat.md)记录。

**后续变更**　下表中的社区中心、沙漠和姜岛路线需要新建场景测试档。普通农场默认锁定这三处，旧档不会因补图自动解锁。[出行限制与复测](travel-access.md)

## 本轮结论

这里的 P0–P3 指本轮场景任务。仓库原有的联机验收清单按项目模块编号，两者范围不同。

| 阶段 | 结果 | 实际验证 |
| --- | --- | --- |
| P0 进门掉线 | 通过 | 从缺少杂货店的测试世界开门，客户端仍在镇上原坐标，恢复操作，钱包和背包不变。双连接协议测试还确认同伴在线，可继续前往巴士站。 |
| P1 店铺和住宅 | 10 处往返通过 | 杂货店、酒吧、诊所、铁匠铺、山姆家、海莉家、木匠店、牧场商店、鱼店和社区中心。另用角色保存在社区中心的测试档进服并走回镇上。 |
| P2 特殊区域 | 4 处往返通过，解锁流程未完成 | 秘密森林、矿洞入口、沙漠、姜岛南部。只验证可进入并返回，未验证矿井下层、其他岛区、解锁任务、乘车或乘船。 |
| P3 互动 | 对话和两种商品通过，战斗只完成练习 | 9 名 NPC 的对话框和说话者均正确，关闭后可以移动。两笔购物跨重启记账正确。矿洞验证了聊天指令触发的命中和目标消失。 |

独立服的新世界共有 **23 个场景**，含原有 9 个和新增 14 个。测试使用临时生成的独立世界。原版农场存档不能直接导入，未下载第三方存档或修改器，也没有改动个人存档。

## 怎样试玩

1. 将 `ValleyServer-Lan-osx-arm64.zip` 解压到可写目录。主机无需游戏、Steam 或单独安装 .NET。这个测试包未经 Apple 公证。
2. 双击 `启动场景测试.command`，等终端显示 `UDP 127.0.0.1:24642`。在同一台 Mac 的原版游戏里选择「合作 → 加入局域网游戏」，输入 `127.0.0.1`。另一台 Mac 加入时需在开服机用 `./启动场景测试.command --bind 开服机私网IPv4`，将最后一个参数换成该机真实地址，并在同一子网内连接。此版没有账号认证，本轮未测公网或 FRP。
3. 新测试档从春季第 2 天 12:30 开始，出生在杂货店门外。四个角色各有 100g。想和皮埃尔对话，走到他身旁互动。想购物，回到柜台前点击柜台，购买后将种子放入背包的一个格子。
4. 按 Ctrl+C 停服，等到 `Shutdown saved revision` 再退出。场景测试档保存在 `scene-test-data/`，普通启动器用 `lan-data/`。两个入口默认端口相同，请先停服再切换。各自重启都会读取对应的旧进度。
5. 旧独立服世界如需补图，先停服并复制整个存档目录，给副本命名为 `farm-copy`，在解压目录执行 `./启动独立服.command --data ./farm-copy --extend-maps`。该选项会写入副本，只添加缺失的地图，保留世界标识、已有地图、角色和钱包。续玩需保留同一 `--data` 路径。

### 入口和返回路线

坐标是起步格。测试程序把角色放到入口附近，再由客户端开门或移动触发切图。未验证玩家从出生点全程徒步的每一段寻路和碰撞。

| 目的地 | 从哪里进入 | 返回 |
| --- | --- | --- |
| 社区中心 | 镇上 (53,22) 向北 | (32,23) 向南 |
| 矿洞入口 | 山区 (54,5) 向北 | (18,13) 向南 |
| 秘密森林 | 森林 (2,7) 向西 | (57,15) 向东 |
| 沙漠 | 巴士站 (29,16) 向北 | (33,29) 向北 |
| 姜岛南部 | 海滩 (12,37) 向南 | (21,41) 向南 |

社区中心、沙漠和姜岛使用步行测试入口。矿洞首次剧情曾阻止角色恢复控制，当前独立服向客户端发送已看过该剧情的标记。社区中心重连时先用通用地图类型预载，捐赠和献祭进度不在验收范围内。春季第 1 天鱼店会出现提示，本轮从第 2 天验证进店。

## 互动细节

**对话**　皮埃尔、哈维、山姆、海莉、克林特、艾米丽、德米特里厄斯、谢恩和威利均在对应室内完成对话检查。对话内容由玩家的游戏安装加载。NPC 站位固定，未接入日程、送礼、好感存档或剧情推进。

**购物**　柜台可结算时段为 09:00 至 17:00 前。以下两笔在同一共享钱包测试世界中通过原版商店菜单完成，期间正常停服重启并重新选角。

| 操作 | 钱包 | 背包 | 累计交易 |
| --- | --- | --- | --- |
| 买 1 包防风草种子 | 100 → 80g | 10 → 11 | 1 笔 |
| 重启后重新登录 | 80g | 防风草种子 11，青豆种子 3 | 1 笔 |
| 再买 1 包青豆种子 | 80 → 20g | 3 → 4 | 2 笔 |

另在四角色分账档用一个图形客户端购买防风草种子，四个钱包分别为 80、100、100、100g。服务端依据柜台附近单格背包增量结算，核对品种、距离、营业时间、库存、限额和余额。原版菜单可能显示其他商品。其他商品、卖出、折扣、多格交易和其他店铺的结算尚不支持。未进行四人同时购物测试。

**矿洞练习**　站在距离 (18,11) 不超过 2.5 格的位置，在聊天中发送两次 `!attack`，间隔至少 0.8 秒。客户端显示目标生命值从 2 到 1，再移除目标。双会话测试覆盖距离、冷却、同步和重新进图。目标重启后重置。原版挥击、追击、反击、掉落、经验与楼层推进仍未接入。

## 验收记录

| 环境 | 结果 | 检查方式 |
| --- | --- | --- |
| 独立世界引擎 | 275/275 | 运行引擎自动化套件 |
| LAN 协议 | 116/116 | 含同一用例连续 48 次切图、拒绝无效入口、旧档补图、结算和双人练习 |
| 解压包无窗口回环 | 10/10 | 包含双人、四人、过夜、制作和重启等用例。另用游戏网络库读取 14 个新增场景及 9 位 NPC |
| 解压包单窗口 | 8/8 | `unavailable`、`store`、`store-resume`、`town-tour`、`coast`、`inland`、`center-resume`、`demo` |
| 解压包双窗口 | 1/1 | `travel` 中两名角色各切图 22 次，含进出小屋。校验落点、同伴可见性、天气以及返回农场后的存档 |
| 启动器和交付包 | 通过 | 从新解压的副本分别启动、停服、重启两种世界，核对世界标识和快照摘要。主程序为 ARM64，两个启动器均可执行，未发现游戏文件或玩家存档 |

图形测试由脚本驱动本机游戏程序集，实际运行游戏更新、渲染、交互和菜单点击，使用隔离的用户目录和临时世界。未通过 Steam 手动从主菜单操作，也没有在两台 Mac 上运行本轮图形测试。每个用例均检查返回标题画面、服务端退出状态和快照校验值。不同层次会覆盖相同行为，不把它们相加计算功能覆盖率。

### 从源码复测

构建及测试需 .NET 10 SDK。客户端测试另需本机同版本游戏、Python 3、Xcode 命令行工具和可运行 x86_64 代码的环境。先停止占用 UDP 24642 的服务，再在仓库根目录运行。最后两行会打开游戏窗口。测试结果写到 `dist/lan-game-tests/`，通过 `--server` 指向已解压的 `启动独立服.command` 可复测指定包。

```sh
dotnet run --project tests/ValleyServer.Standalone.Tests -c Release
dotnet run --project tests/ValleyServer.Lan.Tests -c Release
python3 tests/ValleyServer.Lan.GameTests/run.py --network
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case unavailable --case store-resume --case demo --case town-tour
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case coast --case inland --case center-resume --case travel
```

`store-resume` 自动先跑 `store`。下一步建议验证正常解锁和交通流程。若要平替现有版本，还需要完善人物进度、战斗、存档兼容和长时间联机。

## English

**Follow-up** · The three shortcuts to the Community Center, Desert and Island South are now available in new practice worlds. Regular farms begin with those destinations locked. [Access checks](travel-access.md#english)

**Keep both editions.** This standalone preview on Apple Silicon provides 23 locations. Fourteen new destinations passed entrance and return checks. An unavailable door kept the player connected at the original position. The community center, desert and south island use test entrances. The server marks the first mine event as seen. Transport, unlock quests, deeper mine floors and the rest of the island remain outside the tested scope.

Run `启动场景测试.command` and join `127.0.0.1` over UDP 24642. A new practice farm starts outside the general store on Spring 2 at 12:30 with four separate 100g purses. Stop with Ctrl+C and wait for the saved revision. Practice and regular worlds use separate folders. The server includes .NET 10 and runs without the game. Players need their own installation. Vanilla saves cannot be imported.

For later builds see [indoor schedules](resident-schedule.md), [conversations and gifts](resident-interactions.md), [counter trades](retail.md) and [mine tests](mine-combat.md#english). The results below describe the first local build.

Nine stationary villagers opened the correct dialogue and released player control. No schedules or relationship progress are persisted. In a shared-wallet world, the client bought parsnip seeds for 20g and then a bean starter for 60g after restarting. The wallet went from 100 to 80 to 20g with exactly two purchases. Only these two products in a single inventory slot are supported. The training target responds to two `!attack` commands at least 0.8 seconds apart. Standard combat and loot are pending.

All 275 engine checks, 116 LAN checks, 10 headless loopback scenarios, 8 single-window cases and one two-window route passed. The windowed harness used the locally installed 1.6.15.24356 client libraries and isolated worlds. It positioned players near entrances before triggering client interactions. [Follow-up testing on two Macs](mac-mini-scenes.md#english) covered graphical clients, concurrent shopping and reconnection. Manual Steam play, FRP and extended uptime remain unverified.

# 普通农场的出行限制

2026-12-12 · Issue #2 第一项及第二项的前置检查 · 客户端 1.6.15.24356

普通新档不再能通过步行测试入口直接到达社区中心、沙漠和姜岛南部。服务端在换图前检查世界进度。条件不足时，玩家收到一条双语私聊，回到原图最近一次有效位置，可以继续移动。旧角色如果已在受限场景内，仍可离开。

| 目的地 | 普通档检查 | 未解锁时的实测恢复位置 |
| --- | --- | --- |
| 社区中心 | 已取得团队通行权限，且从城镇进入 | 城镇 (53, 21) |
| 沙漠 | 检查巴士状态，步行切图无法代替购票 | 巴士站 (29, 15) |
| 姜岛南部 | 检查渡船状态，步行切图无法代替购票 | 海滩 (12, 38) |

这些条件由独立服引擎判断。原版客户端尚不能通过完整剧情、献祭、修车和修船流程取得全部权限。正向通行测试只验证测试路线，不包含购票和实际乘坐。

## 普通档和测试档

- 普通启动器默认读取 `lan-data/`。安装新版或给旧世界补图不会授予测试通行权限。
- `启动场景测试.command` 仅在创建新世界时写入测试标记。旧测试档没有此标记时，用 `./启动场景测试.command --data ./new-trial` 另开空目录，原档保留。路线见[场景报告](scene-testing.md)。
- 标记属于存档。用普通启动器打开已有测试档，测试通行权限仍然保留。

## 复测

在安装了游戏和 .NET 10 SDK 的 Apple Silicon Mac 上，从仓库根目录运行。图形用例会占用 UDP 24642 和桌面焦点，测试进程创建自己的独立存档。

```sh
dotnet run -c Release --project tests/ValleyServer.Standalone.Tests
dotnet run -c Release --project tests/ValleyServer.Lan.Tests
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case locked-travel
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case town-tour --case coast --case center-resume
```

旧版三个入口都允许未解锁角色进入。复测使用春 1 日 12:30、共享钱包 5000g 的独立测试农场，角色预置在各入口附近。图形驱动让角色走向入口，核对私聊与恢复位置，再向反方向移动并退回标题。两名角色的背包、初始箱子、钱包和物品流水均与开服前一致。保存坐标与角色恢复移动后的客户端坐标一致。

双人协议套件对每个入口分别发送两种切图请求，检查在线人数、会话、坐标、朝向、移动序号、背包及余额。引擎另测权限撤销、世界升级、停航和返程。旧档重启测试同时传入 `--extend-maps` 和 `--new-scenes`，确认没有写入测试标记。

## 第一项验证结果

| 环境 | 通过 | 覆盖 |
| --- | --- | --- |
| 独立引擎及 LAN | 275/275、118/118 | 状态、联机、双人拒绝与旧档恢复 |
| 解压包回环 | 10/10 | 两人及四人无窗口联机 |
| MacBook Pro 本机图形 | 6/6 | 三处拦截、城镇、海岸和社区中心内重登 |
| Mac mini M4 开服，MacBook Pro 图形客户端 | 6/6 | 同六项，全程从独立测试档开服，逐项停服后校验快照 |

两台 Mac 在同一子网。跨机版驱动只在临时构建中调整了目标地址和端口，按相同用例运行。上面列出的仓库命令复测本机图形场景。跨机测试期间无需在开服机运行游戏，客户端使用本机游戏程序集，未覆盖公网、FRP 或长期运行。

## 第二项前置测试记录

以下是接入献祭前的结果。[当前进度与局限见交通专项报告](transport.md)。

独立引擎的示例城镇柜台保留原规则。完成一次示例捐赠不会开放社区中心，购买示例会员和升级也不会开放姜岛南部。正式路线未接入售票前，即使存档上标记了线路可用，普通切图请求也会被拒绝，并收到需要购票的提示。没有扣费操作。

| 第二轮环境 | 验证结果 |
| --- | --- |
| 引擎、LAN 和解压包回环 | 275/275、119/119、10/10 |
| Mac mini M4 开服，MacBook Pro 运行原版程序集 | 8/8。未解锁 3 项、已开通但无票 2 项、测试档往返及重登 3 项 |
| MacBook Pro 本机解压包 | 无票拒绝 2/2 |
| 主机剧情观察 | 本机和双机都成功进镇，均未见剧情。单独记录，不计入通过数 |

五项拒绝测试都按物品栏标识比较开服前和停服后每个格子。另核对了世界标识、地图、角色移动后的落点、钱包、交易记录和团队标记。跨机包的 SHA-256 为 `e9a6a24f413bd5df6aafb59dd274f9542388bbe1a919e4a29193c69418bacb46`。

### 2026-12-13 更新 · 社区中心开放

春 5 日起，城镇非雨天 08:00–13:00，从巴士站东侧步行进镇可以触发开场事件。服务器只向一位符合条件的在线玩家发送事件编号，由玩家自己的原版客户端读取和播放。服务端没有游戏文件。加载剧情内景时角色的存档位置留在城镇，其他人无法借此提前进入。服务器按会话、地点、移动序号、当日和进度版本核对完成回执，通过后为团队保存开放状态，并在重连及过夜时同步主机记录。

测试用普通独立服规则和专门生成的春 5 日晴天存档，起点在巴士站东侧。图形驱动点击对话框，没有跳过剧情，没有提前设置开放标记。客户端完成事件、收到团队记录、再次步行进入社区中心并回镇。本机解压包从该存档副本重启后，角色仍可进出。双人协议测试还验证了重复、错人和离开后迟到的回执。临时剧情会话上限为五分钟，离线或跨天会取消，超时后需重新进镇。

```sh
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case intro-return
```

此命令先执行 `intro-complete`，再重启并运行 `intro-return`。这两项会打开游戏窗口，并占用 UDP 24642。已验证的是社区中心开场。巴士与船的完整解锁、乘坐和结算仍待验收。

### 修复前的主机事件观察

按[社区中心的开放条件](https://stardewvalleywiki.com/Community_Center)，多人模式需要主机在春 5 日或之后的非雨天，上午 8 时到下午 1 时之间从巴士站进镇。独立服的主机编号为 `-2`，仅用于网络同步。1 号玩家仍是加入农场的助手。

修复前本机和双机各做一次观察。两个地区均为晴天，第一年春 5 日 10:00，从巴士站 (42, 24) 向东走到城镇 (2, 54)。两个客户端均报告 `IsMasterGame=False`。从进入巴士站到进镇后约 10:10 的观察期间，均未发现剧情开始。角色恢复移动，停服后世界没有新增团队标记。尚不能断定主机身份是唯一原因。

```sh
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case intro-probe
```

这项观察要显式选择。输出中的 `PASS intro-probe` 只代表角色成功进镇，`OBSERVATION` 记录有无任何事件。将来即使观察到事件，也要核对事件身份、完成状态、其他玩家所见和重启后的权限才能验收。

### 路线与车船票

```sh
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case unticketed-desert --case unticketed-island
```

测试档仅预设相应线路处于可用状态。玩家没有购票凭据。另用引擎测试写盘并重载两次，核对团队进度、不同玩家先后加入、权限撤销后能离开和个人标记不能覆盖团队状态。测试不会启动真实解锁任务。

后续按[巴士](https://stardewvalleywiki.com/Bus_Stop#The_Bus)和[威利的船](https://stardewvalleywiki.com/Fish_Shop#Willy.27s_Boat)的流程验证。还需要验证金库或 Joja 修车进度、司机与售票条件、船坞邀请和三项修理、过夜恢复，再核对每位玩家的付款、往返落点和异常退出。当前版本不能完成正式的购买和乘坐流程。

## English

New regular worlds lock the Community Center, Desert and Island South. A rejected trip restores the last accepted position on the original map and explains the reason privately. A player already inside may leave. New practice worlds allow all three shortcuts. Use an empty folder with `./启动场景测试.command --data ./new-trial` to keep your previous save intact.

The three locked-route tests start near each entrance with 5,000g and use the installed client to walk into the trigger, recover and move away. They check the saved position and inventory. The positive controls use practice permissions. Normal progression, tickets, bus rides and ferry trips remain open.

In the first round, engine checks passed 275/275, LAN checks 118/118 and packaged loopback cases 10/10. The six graphical cases passed locally and again with an M4 Mac mini hosting and a MacBook Pro running the client. The two-Mac run used a temporary harness on the same subnet. The commands above reproduce the local checks.

**Transport prerequisites remain in progress.** The sample town projects cannot unlock the LAN routes. A route flag alone never proves payment. The `intro-probe` diagnostic observed player 1 entering Town from the Bus Stop on a sunny Spring 5 at 10 AM, both locally and across two Macs. The player was a farmhand and no event was observed. The diagnostic verifies entry into Town only. The normal host event, repair progression, ticket purchase and actual vehicle travel remain unverified.

The second build passed 275 engine checks, 119 LAN checks, 10 packaged loopback cases and 8 two-Mac graphical regressions. The two no-ticket cases also passed locally. The town-entry observation is separate from those eight cases.

**2026-12-13 update.** The server now requests the center introduction on a qualifying walk from the Bus Stop. The installed client plays the event and reports completion. The team permission and the host record survive a restart. Run `--windowed --case intro-return` for the introduction and restart. This leaves the full repair and passenger ticket flows open.

两台 Mac 实测通过。Mac mini M4 运行独立包，MacBook Pro 图形客户端分别验证未解锁拦截、正常触发开场和完成后往返。本机使用同一份测试存档重启复验成功。LAN 回归 120/120。

The M4 Mac mini hosted the standalone package for both graphical checks. The MacBook Pro client confirmed denial before the introduction and a round trip after the event. The local packaged restart reused the same test save and passed. All 120 LAN checks passed.

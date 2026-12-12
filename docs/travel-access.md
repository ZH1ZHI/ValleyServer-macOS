# 普通农场的出行限制

2026-12-12 · Issue #2 第一项 · 客户端 1.6.15.24356

普通新档不再能通过步行测试入口直接到达社区中心、沙漠和姜岛南部。服务端在换图前检查世界进度。条件不足时，玩家收到一条双语私聊，回到原图最近一次有效位置，可以继续移动。旧角色如果已在受限场景内，仍可离开。

| 目的地 | 普通档检查 | 未解锁时的实测恢复位置 |
| --- | --- | --- |
| 社区中心 | 世界已开放社区中心，或已经开始社区捐赠 | 城镇 (53, 21) |
| 沙漠 | 世界已开放巴士 | 巴士站 (29, 15) |
| 姜岛南部 | 世界已开放岛屿且渡船在运营 | 海滩 (12, 38) |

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

## 本轮结果

| 环境 | 通过 | 覆盖 |
| --- | --- | --- |
| 独立引擎及 LAN | 275/275、118/118 | 状态、联机、双人拒绝与旧档恢复 |
| 解压包回环 | 10/10 | 两人及四人无窗口联机 |
| MacBook Pro 本机图形 | 6/6 | 三处拦截、城镇、海岸和社区中心内重登 |
| Mac mini M4 开服，MacBook Pro 图形客户端 | 6/6 | 同六项，全程从独立测试档开服，逐项停服后校验快照 |

两台 Mac 在同一子网。跨机版驱动只在临时构建中调整了目标地址和端口，按相同用例运行。上面列出的仓库命令复测本机图形场景。跨机测试期间无需在开服机运行游戏，客户端使用本机游戏程序集，未覆盖公网、FRP 或长期运行。

## English

New regular worlds lock the Community Center, Desert and Island South. A rejected trip restores the last accepted position on the original map and explains the reason privately. A player already inside may leave. New practice worlds allow all three shortcuts. Use an empty folder with `./启动场景测试.command --data ./new-trial` to keep your previous save intact.

The three locked-route tests start near each entrance with 5,000g and use the installed client to walk into the trigger, recover and move away. They check the saved position and inventory. The positive controls use practice permissions. Normal progression, tickets, bus rides and ferry trips remain open.

Engine checks passed 275/275, LAN checks 118/118 and packaged loopback cases 10/10. The six graphical cases passed locally and again with an M4 Mac mini hosting and a MacBook Pro running the client. The two-Mac run used a temporary harness on the same subnet. The commands above reproduce the local checks.

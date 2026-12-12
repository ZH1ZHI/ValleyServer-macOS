# 独立服第六项验收报告 / Standalone server progress

2026-12-13 · [Issue #2](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/2) · [PR #3](https://github.com/ZH1ZHI/ValleyServer-macOS/pull/3)

**前六项通过五项。建议继续保留两个版本。** 独立包适合在 Apple Silicon Mac 上开新测试农场，开服端无需安装游戏、Steam、Docker 或 .NET。游戏依赖版和独立版的存档不互通。本轮使用独立测试目录，没有迁移原有农场。

## 按清单验收

| 项 | 结果 | 实测范围和限制 |
| --- | --- | --- |
| 1 | 通过 | [未解锁区域](travel-access.md)拒绝进入并给出反馈，保留玩家位置和物品。对应提交 `40ecd58`。 |
| 2 | 部分通过 | 普通档可以触发社区中心开场。客户端报告完成后保存团队权限，重启可进入。公交和乘船的修复、售票、时段、同行及重启后的完整往返仍待完成。未用练习入口替代正式解锁。对应提交 `0218999`、`30cef3c`。 |
| 3 | 通过 | [9 名居民](resident-schedule.md)按日期、时段和天气在室内换位。双人切图、过夜、重启并逆序重连后状态一致。跨建筑通勤与完整原版日程仍缺。对应提交 `5a4efca`。 |
| 4 | 通过 | [对话、送礼与好感](resident-interactions.md)按角色独立保存。同日重复尝试后仍只有一笔赠礼。每日和每周重置由引擎测试覆盖。分数沿用独立服现有规则，尚无原版偏好和生日加成。对应提交 `654f6a8`。 |
| 5 | 通过 | [三家柜台](retail.md)覆盖部分商品的批量购买、多格背包、卖出、库存、余额与营业时间检查。图形测试分别买入种子、铜矿石和鱼饵。鱼店测试档预置钓鱼 2 级。对应提交 `a6de6eb`。 |
| 6 | 通过 | 两种钱包下验证同时购买、最后一件、丢失回执、重启和重试。仅带号订单可以跨连接去重。 |

本报告截至第六项。后续见[第七、八项矿井联机测试](mine-combat.md)。未验证公网、FRP、长时间运行、四人图形客户端同时操作或第三方模组。当前 LAN 可选择任一空闲角色，测试建议使用可信局域网。

## 第六项实测

Mac mini M4 从解压包运行 `./start.sh`。MacBook Pro 上两个独立的 UDP 测试会话向同一商店请求购买。每组初始库存为 20 包防风草种子，每包 20g，每名玩家背包已有 10 包。先分别购买 10 和 9 包，再同时请求最后 1 包。此处使用带号聊天交易，图形菜单单独测试。

| 钱包 | 抢到最后一包 | 最终余额 | 玩家 1 / 2 背包数量 | 存档版本，重启前 → 重试后 |
| --- | --- | --- | --- | --- |
| 共享，初始 2000g | 玩家 2 | 合计 1600g | 20 / 20 | 8 → 12 |
| 独立，每人初始 2000g | 玩家 1 | 1780g / 1820g | 21 / 19 | 9 → 13 |

两组都只成交 3 笔，库存归零，钱包总计扣除 400g。分别在运行中及停服后读取存档，正常重启后再次提交原单。相同订单返回已处理，改数量重用同号会被拒绝。谁抢到最后一件由当次请求到达顺序决定。

Mac mini 另在本机回环跑了 15 项交易专项检查。其中包括禁用周期存档、强制终止测试子进程后恢复、初始 20g 抢购、物品消息与扣款配对、存储异常及延迟 650 毫秒写盘。服务端等待另一笔交易落盘时，暂停计算配对超时。上述异常为测试注入，没有强停用户的服务。

**实际使用**　如果需要断线重试，在柜台输入 `!buy 472 1 spring-001`。若没收到回执，使用同一角色在同一柜台重发完全相同的命令。新订单换新编号。普通菜单和无号命令在重连后请先查看钱包、背包再决定是否重买。若提示待保存，交易仍在内存中，此时强退可能回滚。恢复旧备份也会恢复当时的交易记录。

## 最终包回归结果

| 环境 | 已通过 |
| --- | --- |
| MacBook Pro | 引擎 275/275，LAN 140/140，解压包无窗口联机 14/14（常规 12、日程 2） |
| Mac mini M4 | 交易专项 15/15，覆盖共享与独立钱包 |
| 两台 Mac，双会话 | 两组库存争抢、在线重发、重启后重试、余额和流水核账 |
| 两台 Mac，图形客户端 | 杂货店两种钱包买卖各 1 例，鱼店与铁匠铺购买各 1 例，合计 4/4 |

图形客户端首轮未在 35 秒内加入，服务端记录没有连接，未发生交易。跨机测试驱动把等待上限改为 90 秒后，四项均通过。没有修改服务端连接超时。图形客户端和存档均确认杂货店结余 550g、鱼店 495g、铁匠铺 425g，三家店分别使用独立测试档。

## 构建与复测

服务端用 .NET 10 构建。图形检查使用本机已安装的 1.6.15.24356 客户端程序集与隔离测试驱动，自动操作游戏菜单，未修改玩家安装目录。协议测试使用不同的无窗口会话。交易专项和全量 LAN 套件存在重叠，不能直接相加。

```sh
./scripts/build-lan.sh
dotnet run -c Release --project tests/ValleyServer.Standalone.Tests
dotnet run -c Release --project tests/ValleyServer.Lan.Tests
python3 tests/ValleyServer.Lan.GameTests/run.py --network
python3 tests/ValleyServer.Lan.GameTests/run.py --npc-network
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case retail --case retail-separate --case fish-counter --case smith-counter
```

上述命令复现本机检查。跨机使用临时测试驱动和独立存档，默认正式端口仍为 UDP 24642。该构建的压缩包为 30,269,250 字节，SHA-256 为 `08dec80534a35514662079f13313d493c07dfb358522dd291dda4a22e4f42fdd`。已核对解压内容、启动脚本执行权限和校验值。包未经过 Apple 公证。

## English

Five of the first six checks passed. See the [mine report](mine-combat.md#english) for stages 7 and 8. Keep both editions and their saves separate. Regular farms support the Community Center introduction. Normal bus and ferry repairs, tickets and passenger travel remain open. Indoor schedules, per-player conversations and gifts, and a limited selection of trades are available. The client still needs the game. The standalone Mac host runs the extracted package with `./start.sh`.

Two clients on a MacBook Pro competed for the last seed packet on an M4 Mac mini. Both wallet modes ended with 20 packets sold in three transactions for a total of 400g. Restarting and replaying the same IDs changed neither gold nor inventory. Each player needs a fresh ID for each new chat order. Menu clicks have no cross-session order ID. Check your wallet and bag after a disconnect. A pending save can roll back if the host stops before a successful write.

The final package passed 275 engine checks, 140 LAN checks, 14 headless network cases and four cross-machine graphical shop cases. The first graphical launch exceeded the harness’s 35-second join timeout. The rerun passed with a 90-second wait in the harness. The separate 15-case trading suite ran on the Mac mini over loopback. It covered abrupt test process stops, low funds, duplicate input, failed writes and slow storage. The two-Mac tests used temporary harnesses. Public access, FRP, mods, extended sessions and four concurrent graphical clients remain unverified. Stages 7 and 8 are outside this report.

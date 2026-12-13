# 普通农场交通进度 / Travel on regular farms

2026-12-13 · [Issue #2](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/2) · 1.6.15.24356

**测试中**。从已备好资金和材料的存档，双人测试走通了两条路线。[普通新档](fresh-farm.md)已核对标准材料来源，并在双人无窗口回环走通公交和渡船，双机图形实测仍待完成。使用旧独立服存档前先备份，在副本上执行 `./start.sh --data ./farm-copy --extend-maps` 补齐法师塔、船坞和材料定义。该操作保留进度，不会解锁交通。

**Testing in progress.** Both routes work from a supplied farm. The [fresh farm report](fresh-farm.md#english) covers supply checks and two headless sessions through both round trips. The two-Mac graphical journey is pending. Back up older standalone worlds and run `./start.sh --data ./farm-copy --extend-maps` on a copy to add the tower, dock and item definitions without unlocking either route.

## 社区中心 / Community Center

按[开场条件](travel-access.md)进入社区中心后，每名玩家各自查看工艺室的金色卷轴。次日到法师塔看完剧情，返回中心就能打开献祭菜单。识读进度跟随角色，贡献记录全队共享。初始只有工艺室，完成 1 个收集包开放茶水间和鱼缸，2 个开放锅炉房，3 个开放布告栏，4 个开放金库。

Each player inspects the Crafts Room scroll and visits the Wizard the following day. Reading is personal. Bundle contributions are shared. Completing one bundle reveals the Pantry and Fish Tank. The Boiler Room, Bulletin Board and Vault appear at two, three and four completed bundles respectively.

- 用本机原版校对了 30 个[标准收集包](https://stardewvalleywiki.com/Bundles)，涵盖 125 个候选材料槽、数量、品质、必选数和四笔金库价格。菜单和本地化由玩家自己的客户端加载。
- 服务端核对读者、距离、房间锁、背包版本和已有槽位，再扣物品。房间进度随世界存盘。当前没有混搭包、废弃超市包及收集包奖励领取。独立服尚缺部分材料的正常产出途径。
- The server validates position, reader, room access, inventory revision and slot eligibility. The client supplies its own menus and localization. Remixed bundles, the Missing Bundle, reward collection and some ingredient sources remain outside this build.

普通新档的[材料清单与双人试跑记录](fresh-farm.md)单独列出。下文保留备料档的历史验收结果。

### 复测 / Reproduce

图形测试使用本机安装的游戏和隔离测试档。剧情用例分别从查看卷轴前、次日已获邀请开始。建设收集包用例从已识读、有 109 个木材的测试档开始，重启后复用同一份存档。

The tests use an installed client and isolated fixtures. The scroll, next-day visit and contribution start at separate checkpoints. The restart case reopens the actual donation save.

```sh
dotnet run -c Release --project tests/ValleyServer.Standalone.Tests
dotnet run -c Release --project tests/ValleyServer.Lan.Tests
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case center-scroll --case wizard-visit --case center-build --case center-return
```

### 2a 验收 / Verification

Mac mini 运行独立服务端，MacBook 运行隔离的原版游戏程序集。下列图形操作由测试脚本驱动。每项都核对了关服后的快照。并行启动图形窗口时出现过选角后未进图的超时，这些尝试未计入通过数。重试使用同一构建、独立测试目录。

The Mac mini served the world. A MacBook drove the installed game assemblies through their normal menus. Checks included the shutdown snapshot. Some attempts timed out after character selection with concurrent windows. Only successful, verified attempts are counted.

| 场景 / Case | 结果 / Result |
| --- | --- |
| `center-scroll` | 首次查看后存下日期，尚未识读 / Inspection date saved, reading still locked |
| `wizard-visit` | 次日触发 112，剧情结束后存下个人识读能力 / Event 112 completed and reading persisted |
| `center-offer` → `center-return` | 109 个木材扣 99，重启仍余 10，只完成一格 / One slot survived restart with 10 wood left |
| `center-build` | 同一窗口连续献祭木材 99、木材 99、石头 99、硬木 10，存档有四条对应扣料记录 / All four slots filled and charged exactly once |
| 引擎与联机 / Regression | Mac mini 引擎 281/281，MacBook 联机 145 项通过 / 281 engine and 145 LAN checks passed |

## 2b 金库与巴士 / Vault and bus

1. 完成任意四个标准收集包后到金库。四笔分别为 2,500g、5,000g、10,000g、25,000g，共 42,500g。每笔绑定具体收集包，同一笔只能付一次。
2. 全部交清后过夜。次日存档成功才开通线路。普通日 10:00 起司机在岗，17:00 停止售票。节日、体检与无人驾驶日期有单独判断。尚未模拟司机随机到姜岛度假。
3. 在巴士站售票机确认前往沙漠。每位乘客去程 500g，回程免费。同行玩家分别决定是否上车，共享钱包只够一张票时只让一位乘客出发。切换地图本身无法购买车票。

Finish four standard bundles, then pay the four Vault installments totaling 42,500g. The bus opens after the overnight save commits. On ordinary days, buy a 500g ticket between 10 AM and 5 PM. Each passenger boards separately and returns for free. The server handles fixed schedule exceptions but does not simulate random island vacations.

图形测试分两段。金库用例从已完成四包、余额 50,000g 的世界开始。乘车用例从已修好巴士、余额 1,000g 的世界开始。引擎另测实际过夜结算、资金竞争和重启。

The graphical tests use separate pre-payment and post-repair saves. Engine tests cover the actual overnight transition, wallet races and reload.

```sh
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case vault-menu --case passenger-bus --case passenger-bus-separate --case unticketed-desert
```

### 2b 验收 / Verification

- Mac mini 引擎 284/284，MacBook LAN 147 项通过。涵盖错价、重复付款、售票时间、同一份旅费的竞争，以及服务器重启后仍能免费返程。
- 原版菜单依次显示 50,000 → 47,500 → 42,500 → 32,500 → 7,500g。当天存档金库四格均完成，未提前通车。
- 共享和分账图形用例从 09:50 开始，司机到岗后购票。乘客抵达沙漠 (18, 27)，返程到巴士站 (22, 10)，两种模式最终都余 500g。坐标来自客户端完成下车动画后的站位。
- All 284 Mac mini engine tests and 147 MacBook LAN checks passed. The vault save showed four distinct installments before the overnight repair. In shared and separate wallet tests, the rider arrived at (18, 27) in the Desert and returned to (22, 10) at the Bus Stop with 500g remaining.

## 2c 船坞与姜岛 / Dock and Ginger Island

完成六个房间并过夜后，服务端向玩家同步威利的后门邀请。进入鱼店后门，到三个损坏部件前分别确认捐赠。顺序不限，团队可分工，每个部件只收一次。最后一项交完后再过一夜才能购票。

Once all six rooms are restored overnight, use Willy’s invitation to enter the back room of the Fish Shop. Contribute the materials at each part in any order. Players can repair different parts. Sleep after the final contribution to open the route.

| 部件 / Part | 消耗 / Cost | 交互位置 / Tile |
| --- | --- | --- |
| 售票机 / Ticket machine | 电池组 / Battery pack × 5 | (4, 9) |
| 船体 / Hull | 硬木 / Hardwood × 200 | (6, 8) |
| 船锚 / Anchor | 铱锭 / Iridium bar × 5 | (8, 10) |

普通日 08:00 至 17:00 前购票，去程 1,000g，返程免费。车票和船票都在服务器批准时检查营业时间，动画跨过打烊时间仍可登乘。真正切图时复查余额和旅客身份，一次性提交扣款和位置。尚未登乘就断线会取消本次请求。已经登乘后应正常停服并等待写盘，断电可能回退到上个成功快照。

On ordinary days the ferry sells tickets from 8 AM until 5 PM. The outbound fare is 1,000g and the return is free. A trip approved before closing may finish boarding after closing. Funds are checked again at departure. The debit and movement commit together. Disconnecting before departure cancels the request. A power failure can roll the world back to the last successful checkpoint.

### 同一存档验证 / Single-save verification

Mac mini 上的双人引擎测试从已开放社区中心、无人识读、零献祭、无交通权限开始。测试提供物资和金币，玩家移动及推进时间由测试驱动。两次重启都读回同一份落盘存档。

| 步骤 / Step | 核对项 / Check |
| --- | --- |
| 第一夜 / Night 1 | 两名玩家分别查看卷轴，次日学会识读 / Each player inspects the scroll and learns to read the next day |
| 第二夜 / Night 2 | 完成前四包并缴清金库才修车，船坞仍锁定 / Four bundles and the Vault open the bus only |
| 第三夜 / Night 3 | 累计 106 次材料献祭和四次缴款，30 包完成，六个房间修复，解锁船坞 / 106 item contributions and four payments restore all six rooms and open the dock |
| 第四夜 / Night 4 | 三个部件修好，重启后两条线路可用 / All three parts repaired and both routes available after reload |
| 营业后 / At opening | 两人各走一条线路，互不带走对方。500g 和 1,500g 两个钱包在往返后分别余 0g 和 500g / Separate round trips leave 0g and 500g in the two wallets |

The engine journey uses a single ordinary world after the town introduction. Its harness supplies money and materials and drives movement and time. There are no pre-filled slots, repair markers or route permissions. The graphical tests use independent late-game saves for repairs and sailing.

```sh
dotnet run -c Release --project tests/ValleyServer.Standalone.Tests -- --restoration
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case boat-repair --case boat-ferry --case unticketed-island
```

### 2c 验收 / Verification at `681c978`

| 环境 / Environment | 结果 / Result |
| --- | --- |
| Mac mini，独立引擎 / Mac mini engine | 288/288，其中包含双人连续存档测试 / Includes the two-player single-save journey |
| Mac mini，交通协议 / Mac mini transport subset | 17 项通过 / 17 checks passed |
| MacBook Pro，完整 LAN 测试 / Full LAN suite | 151 项通过，包含上述 17 项 / 151 passed, including the 17 above |
| 最终包跨机图形 / Two-Mac graphical checks | 5 个场景通过 / Repair, first round trip, no-ticket denial, bus and four consecutive donations |
| MacBook Pro，解压包回环 / Extracted ZIP loopback | 14/14，含 NPC 交谈、赠礼、重连和四人联机 / Includes dialogue, gifts, reconnects and four-player sessions |

使用 `dotnet run -c Release --project tests/ValleyServer.Lan.Tests -- --transport` 可单独复测交通协议。两种交通都测试了 16:50 购票、17:00 后登乘，及 17:00 新购票被拒。两名玩家争用最后一张票时，未买到票的人仍在原地图。

The transport subset tests boarding after 5 PM with a ticket approved at 4:50 PM, rejection of new tickets at closing, and competing requests for the last shared fare. The non-rider stays on the original map.

Mac mini 开服、MacBook 运行原版程序集的图形验收中，三项修理各扣一次，停服时还不能立即开航。另一个已修复的测试档从 2,500g 开始，原版首航后到达姜岛南部 (21, 43)，免费返回船坞 (6, 9)，余额 1,500g，存档记录了乘客的首次航行。原版可跳过的过场由脚本跳过。第一次到岛时，脚本在切图空帧读取地图导致异常。改为等待地图后，使用相同服务端包重跑，往返及快照均通过。

The original client donated all three parts, with sailing locked until the next day. A separate post-repair fixture went from 2,500g to 1,500g and returned for free. The driver skipped skippable cutscenes. Its first landing check read a missing map during a transition. The same server package passed the full round trip after the driver waited for the map.

### 覆盖范围 / Scope

这里验证了备料后的解锁、付款、往返、同伴状态和持久化。独立服尚未覆盖全部作物、钓鱼、养殖和采集来源。[Issue #2](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/2) 的交通验收覆盖备料后的全流程。材料来源和不预置物资的实机验收移至 [Issue #5](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/5)，尚未通过。测试不使用免费步行通道来完成任何一次付费旅程。Joja 路线、原版存档导入和模组兼容未覆盖。

The routes work with supplied materials. Some products rely on the traveling cart. Full fishing, farming and animal husbandry parity is outside these tests. [Issue #5](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/5) tracks acquiring all supplies in play on a fresh farm. The two-machine graphical test is still pending. No paid trip relied on the practice shortcuts. The Joja route, base-game save import and mods are outside this verification.

- `ValleyServer-Lan-osx-arm64.zip` · 30,307,011 bytes · SHA-256 `f0de3c19d2d5dbb62c0de2b1955d019fbf8afc1ad19875df67e3433d0080f1ea`

### 合并前复验 / Pre-merge verification · `5accce3`

一名玩家开着献祭菜单到凌晨两点时，强制过夜会直接把角色送回小屋。修复前，次日另一名玩家尝试打开同一张卷轴时，测试报错 `expected room owner 2 for viewer 2`。现在过夜会释放卷轴占用，并清理上次乘车或乘船的临时状态。新增的 LAN 回归让首位玩家留在小屋，确认第二位玩家可在次日取得卷轴。

A player who passed out with the donation menu open could keep the scroll locked overnight. The server now releases the scroll and clears pending travel interactions when the day changes. A LAN regression checks that a second player can claim the scroll the next morning while the first stays in the cabin.

| 环境 / Environment | 复验结果 / Results |
| --- | --- |
| MacBook Pro | 引擎 288/288、LAN 152/152、解压包无窗口回环 14/14 / Engine 288/288, LAN 152/152, extracted package headless loopback 14/14 |
| Mac mini | 单独复跑了 LAN 中的 18 项交通检查，全部通过 / All 18 transport checks from the LAN suite passed independently |
| Mac mini 开服，MacBook Pro 图形客户端 / Two-Mac graphical tests | 连续四次献祭和双人强制过夜分别通过，均已核对存档 / Four consecutive donations and a two-player forced overnight passed as separate scenarios, with saved state verified for each |

- `ValleyServer-Lan-osx-arm64.zip` · 30,307,029 bytes · SHA-256 `d06724280a71e76f8e97016c3bb36eeed1dc7159f78cd356841ddec71f3c9e02`

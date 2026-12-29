# 独立服务端联机验收

本轮目标是让本机安装的 1.6.15 客户端进入由独立进程维护的示例世界。服务端独立运行，不读取原版 DLL、存档和 Content。客户端负责载入资源、交互和表现。当前范围包括 macOS 本机回环和同一子网两台 Mac 的无窗口与图形联测，使用独立物品目录、示例规则和世界快照。启动、存档和可用操作见[联机入口](../src/ValleyServer.Lan/README.md)。

## 验收结果

### Alpha 1

[2026-12-27 发布包](https://github.com/ZH1ZHI/ValleyServer-macOS/releases/tag/lan-v0.1.0-alpha.1) · [独立服源码](https://github.com/ZH1ZHI/ValleyServer-macOS/tree/2af24e3) · [记录反馈](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/new)

Apple Silicon 上的独立 CLI，玩家使用原版 1.6.15。此节只描述 `2af24e3`，下方报告保留各自版本和环境。Test the extracted CLI with a fresh farm. Keep the game's own saves separate.

- [x] 匿名下载 ZIP 与校验文件，逐字节对照，校验 SHA-256。Anonymous downloads match the original package.
- [x] 本机建档、停服、重开、恢复到新目录与场景档隔离。Local launch, clean restart, restore and practice save isolation.
- [x] 本机无窗口双人和四人复测，包含逆序重连、居民交互、选舍和最后一格竞争。Local headless sessions cover reverse joins, NPCs and the last available stall.
- [ ] 同一 ZIP 在另一台 Mac 开服，复测建造、买动物、过夜、重连与恢复。Repeat with a second Mac hosting this exact ZIP.
- [ ] 真人核对原版菜单、选址、中文输入和实际模组组合。Check the visible menus, placement, text input and client mods.
- [ ] [#5](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/5) 同一普通新档实玩到首航返程。Play one fresh farm through the island round trip.
- [ ] [#9](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/9) 正式签名、公证、干净 Mac 下载与升级。Verify the signed builds on a clean Mac and during upgrades.

Alpha 1 的主程序使用临时签名，本机 Gatekeeper 分发评估为 `rejected`。请保留系统安全设置。This ad hoc build failed Gatekeeper assessment. Keep default security settings.

### 2026-12-26 · 牧场交互双机验收

[双机报告](ranch-lan-verification.md)和[脱敏数据](evidence/ranch-mini.json)记录了同一个解压包在 Mac mini 上的 48 项联机回归、2 项居民日程、两轮八人过夜、两人普通开荒、旧档和进程占用。见[双机从零建鸡舍](#双机从零建鸡舍)复测步骤。

### 2026-12-26 · 牧场交互本机验收

[牧场报告](ranch-verification.md)与[脱敏记录](evidence/ranch-local.json)覆盖解压包常规和模拟弱网各 48 项、原版商店和动物交互、双人第 1 至 57 天、旧档副本、八人连续 112 晚与异常退出恢复。该阶段只用一台 Mac。同一包的跨机结果见上方双机报告。

### 2026-12-26 · P1 玩法验收

[完整报告](p1-verification.md)记录了 14 个专项在三种环境中的结果、八人连续 112 晚、双人普通新档、旧档升级和首轮失败原因。[分组回归](#p1-分组回归)可以单测一个场景，也可以批量运行全部 P1 玩法。以下早期记录保留当时的版本和数字。

### 2026-12-13 · #5 普通新档

[普通新档实测进度](fresh-farm.md)记录了从空目录开始的两人采集、剧情请求、献祭、出货、公交、六室修复、修船、首航返程和重启核对。实验使用本机两个无窗口会话。独立引擎 300 项、LAN 205 项、Python 验收工具 39 项、普通回环 30 项、模拟弱网 30 项和居民日程 2 项通过。下方 #4 的两台 Mac 图形验收使用了另一批世界，不能代替 #5 的实机验收。

### 2026-12-13 · #4 合并验收

使用 [`abd7ae3`](https://github.com/ZH1ZHI/ValleyServer-macOS/commit/abd7ae3939f9d51b14db0d64e84eb738a9023835) 的服务端和测试代码。Mac mini（M4）运行独立包，MacBook Pro 使用本机 1.6.15.24356 的程序集驱动客户端。测试档、运行日志和客户端资源都在仓库外。表内各行有重叠。

| 环境 | 结果 | 验收内容 |
| --- | --- | --- |
| 两台 Mac 各自执行 | 引擎 294/294，LAN 178/178 | Mac mini 使用自包含测试工具，涉及服务端子进程的用例启动解压包。交通专项 20 项已计入 LAN |
| MacBook 普通回环 | 23/23，另有居民日程 2/2 | 四个会话连续同步过夜 112 次。第 2 年春 1 日逆序重连，除修订号外状态一致 |
| MacBook 模拟弱网 | 23/23，工具测试 3/3 | 四人场景过一晚。丢弃 283 个包，另发 375 个副本，458 个原包增加延迟 |
| Mac mini 跨机无窗口 | 11/11 | 多格锄地与浇水、36 格箱和旧 8 格箱、地图替换、农场采集、跨图采集和重启、播种收获、木牌和重启共 10 项，另有四人同步过夜 |
| Mac mini 跨机图形 | 5/5 | 沙漠公交往返、姜岛首航往返、社区中心重连、连续四次献祭、双人强制过夜。客户端由脚本操作 |
| #3 测试档升级 | 两份副本，四次核对 | 各取连续献祭、双人过夜存档一份，先正常启动，停服后再带 `--extend-maps` 重启。校验两代快照摘要，当前世界所有持久化字段与原档一致 |

普通和模拟弱网两轮对照了 16 个固定起点的世界。按位置排列物件，给每轮生成的 ID 一致编号，保留 ID 之间的引用关系，再对照全部字段，结果一致。四人随机新档分别核对每轮的过夜、重启和角色状态。另在修复公交前的同一分支上用图形客户端通过了双人下矿与重连、箱子互斥、购物与停服续购，这些未计入最终包的五项图形结果。

**回归修复**

- 社区中心在收到主机资料后恢复完整可互动地图，按访问者的场景版本重发当前卷轴占用。断开后重新进入、离开期间错过解锁信息、旧请求延迟到达，都有独立检查。
- 玩家进商店后，留在农场的同伴无需收到店内的选中物变更。赠礼测试改为验证重聚时同时收到正确位置和单件手持物，背包数量与好感记录保持私有。
- 从沙漠返回时，一度在巴士站再次弹出返程问题。与 #3 对照后确认，原版上车时会把角色暂时移至画面外。服务端只在对应站点忽略这一动画坐标，继续处理同帧朝向和普通越界纠正。实测带 1,000g 出发，沙漠与回程到站余额均为 500g，角色在巴士站 (22, 10) 恢复行动。

**复测范围**　下方[无窗口复测](#无窗口复测)的普通回环使用 `--days 112`，另跑 `--impaired` 和 `--npc-network`。两台 Mac 在同一局域网。四人验证使用四个无窗口网络会话。公网 FRP、真实弱网、四个图形客户端、长期在线和 [#5 的普通新档开荒](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/5) 仍待验收。

**Test scope in English**　Both Macs passed 294 engine and 178 LAN checks each. The extracted build passed 23 normal loopback cases, the same 23 with simulated packet loss, delay and duplicates, and two additional NPC schedule cases. Four sessions advanced through 112 nights and rejoined in reverse order. The Mac mini hosted 11 headless and five automated graphical cases. Two copied #3 saves retained every persisted field after normal startup and a second run with `--extend-maps`. The bus round trip charged 500g once and restored control on return. Real WAN play, four simultaneous graphical clients and a fresh farm playthrough without supplied materials remain open.

- `ValleyServer-Lan-osx-arm64.zip` · 30,229,697 bytes · 202 entries · SHA-256 `5572b68a116c3560c706bb3a3f7f3fe931c795825e973119249c23ffba6ce697`

### 两个分支合并前的验收记录

2026-12-12 至 13 日，测试环境为 Apple Silicon macOS、.NET 10 和本机游戏 1.6.15.24356。以下数据来自不同提交，部分用例重叠。各分支结果分开记录。

| 分支和构建 | 引擎 | LAN | 原版托管库无窗口回环 | 补充验证 |
| --- | --- | --- | --- | --- |
| [#3 玩法](https://github.com/ZH1ZHI/ValleyServer-macOS/pull/3) · [矿井阶段](mine-combat.md) | 279 | 143 | 14 个场景，含 2 个居民日程用例 | Mac mini 矿井 4 项，覆盖双人命中、争抢击败与拾取、跨层和重启。商店与钱包见[第六项报告](stage-6-report.md) |
| #3 · [合并前复验](transport.md) `5accce3` | 288 | 152 | 14/14 | Mac mini 单独复跑 LAN 中 18 个交通检查，跨机图形复验连续献祭和双人强制过夜 |
| [#4 多人同步](https://github.com/ZH1ZHI/ValleyServer-macOS/pull/4) · `ff5f549` | 281 | 132 | 解压包 21/21，四人连续过夜 1,120 晚 | [模拟弱网](../tests/ValleyServer.Lan.GameTests/impair.py) 21/21，四人用例过一晚。此构建未运行图形联测 |

[引擎测试](../tests/ValleyServer.Standalone.Tests)检查世界状态、事件、存档迁移和恢复。[LAN 测试](../tests/ValleyServer.Lan.Tests)覆盖帧读写、错误输入、多会话、过夜与重启。[原版类型读写](../tests/ValleyServer.Lan.GameTests/Contracts.cs)校验场景、宿主、团队、背包及场景物件。[无窗口联测](../tests/ValleyServer.Lan.GameTests)经独立 UDP 会话检查双方收到的对象和落盘状态。

独立引擎的 [S0–S11 计划](implementation-roadmap.md)按事件类型统计。某个事件进入目录，不能据此判断原版客户端已经能触发它。下表按客户端交互列出已接入的功能和仍待验证的内容。 表内 P0–P5 沿用早期联机协议的优先级。「P1 玩家」指角色同步。[本轮 P1 玩法](p1-verification.md)覆盖农场、牧场、加工和矿井，单独记录验收结果。

| 优先级 | 已接入 | 后续验证重点 |
| --- | --- | --- |
| P0 连接与一致性 | 服务发现、选角、身份绑定、消息长度和压缩校验、场景基线、按连接区分对象版本、断开释放、移动与装备同帧、旧操作纠正、重同步时恢复当前视野 | 更多混合字段、连续切图时的在途操作、跨机时延与丢包 |
| P1 玩家 | 同场景互见、移动和朝向、穿越关闭的门及栅栏时回退、背包、手持、装备、体力、技能经验、钱包、进食、制作、聊天、表情、赠礼和邀请恢复 | 生命值实时更新、更多角色属性与未映射物品 |
| P2 农场互动 | 成组锄地、浇水、施肥、播种、采收、补水、再生、室内外箱子批量存取与整理、每日采集、掉落、木牌图标、罐头瓶、栅栏和门、共享与个人出货、附近音效 | 更多工具与物品、多人争用和完整菜单行为 |
| P3 时间 | 预报、分区天气、运气、睡眠投票、强制日界限、四人同步、存档失败重试、唤醒、按服务端价格结算 | 夜间额外事件、出货结算界面及取消睡眠时的菜单状态 |
| P4 地图 | 新世界 27 个非矿层场景、120 层矿井、门和步行通路、进入视野、分区天气切换、八张室外地图采集、缓存地图补发和重启预载 | 屋内布局、地形碰撞、更多地图、跨建筑通勤、任务和活动 |
| P5 运维 | 自动存档、离线保存、目录独占、坏档回退、进程恢复、独立压缩包、可选私网绑定与同子网筛选 | 长时间运行和多版本互通 |

## 下一阶段的多人兼容与稳定性目标

目标是让原版 1.6.15 客户端从普通农场进入所有多人玩法。服务端独立保存权威世界状态，客户端负责界面、动画和声音。按客户端能完成的操作验收，区分协议读写、无窗口联测和实际游戏流程。单独记录测试指令、预先解锁及直接传送覆盖的步骤。

| 顺序 | 从原版客户端验收的操作 | 多人场景与失败条件 |
| --- | --- | --- |
| 1. 连接和恢复 | 选角、移动、手持与装备、共用容器、连续切图、睡眠和结算 | 同帧操作、同格争用、夜间退出、换序重连。旧地图的包不能影响当前对象，旁观者不能收到私有物品 |
| 2. 从农场出发 | 走到城镇触发剧情，按进度解锁地点、购票并往返 | 只允许已满足前置的玩家通行。等待、被拒、同行者离线后核对各自位置、票款和团队标记 |
| 3. 居民与经济 | 按日程找居民、对话和赠礼，在柜台买卖或升级工具 | 两人同时买下最后一件货，分别核对共享与独立钱包。切图、取消或断线后不得继续未提交的交易 |
| 4. 矿洞与战斗 | 正常进出矿层、攻击、受伤、拾取、昏倒和获救 | 两人命中同一目标只触发一次死亡和掉落。中途进入、最后一人离开、跨天后按规则恢复楼层与玩家 |
| 5. 农场与探索 | 更多作物、工具、加工、采集、钓鱼、技能与专精 | 工具蓄力后中断、争用同一采集点、机器跨天完工。核对消耗、品质、经验、图鉴和产物唯一归属 |
| 6. 建筑与养殖 | 建造、搬迁、扩建、住所分配、家具、动物照料与产出 | 核对占地冲突、室内人员、门口落点、动物归属、夜间计时和跨天产出 |
| 7. 长期共同进度 | 任务、订单、邮件、献祭、收集、岛屿、婚姻与家庭 | 分开核对个人与团队进度。重复交付、离线成员重入和恢复存档时奖励只能领取一次 |
| 8. 剧情与活动 | 节庆、特殊事件、独立和多人剧情、活动结束归位 | 参与者不同步入场、中途退出、跳过、取消或被迫过夜后，检查操作权、时间、位置与奖励 |

[Issue #2](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/2) 已完成出行、居民、商店和矿洞的阶段验收。交通解锁测试使用已备材料的农场。[Issue #5](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/5) 单独跟踪材料来源和从普通新档开始的实机验收。每条记录注明客户端与服务端版本、起始存档、入口、操作、两边实际看到的变化、重启后结果和仍缺的步骤。只有在普通农场实际走通的路径才计入玩法覆盖，单独列出还依赖测试指令、预解锁或模拟请求的步骤。

稳定性随各项玩法一起验收。双人和四人分别核对正常操作、重复与迟到请求、资源不足、换图重入、过夜和重启。检查物品与金钱的来源和去向、权限隔离、奖励只入账一次以及存档可恢复。异常退出与坏档测试只用可丢弃的世界副本。

发布前另测跨机图形客户端、延迟与丢包、持续在线和频繁进出。记录构建版本、并发人数、时长、异常断开、内存变化和存档校验结果。加速跨天只覆盖日界限与结算，不能推断真实在线时长。详细事件依赖见[实施路线图](implementation-roadmap.md)。

## 跨机图形复测

[Mac mini 场景报告](mac-mini-scenes.md)记录了 M4 主机的资源采样、11 项图形用例和 1 项四人无窗口用例。图形测试使用独立临时驱动和 UDP 24643。下方的常规四人无窗口命令仍使用 UDP 24642。

## 合并前的专项回归测试

- 连续开垦和平地共 101 次，验证工具仍然可用且消耗体力。旧档中耐久为零的基础工具也能继续使用。两把同等级水壶分别为空和满时，浇水使用当前所选的壶，入箱要匹配服务端记录的水量。选中的壶只有一格水时，浇两格地整组回滚。切换到有水的壶后重试只扣两格水，基础工具的耐久事件与库存相符。
- 在旧世界中从巴士站返回被栅栏占据的落点，验证玩家留在线上并收到附近可通行的位置。新摆放的物件不能占用农场的固定入口。
- 过夜同步每次进入下一阶段或等待锁确认时重新计时。额外的本机双连接测试让一人不响应直至 60 秒超时。另一人等到第 63 秒仍能提交下一阶段的确认。
- 删除测试存档的清单但保留快照，验证加载和写入都会拒绝隐式新建世界。恢复匹配的清单后可读回原世界。另验证关闭 100 个会话后引擎只保留最近 64 条关闭记录。
- 在安装了 Homebrew .NET SDK 10.0.403 的 Apple Silicon Mac 上，运行 `sh tests/lan-package.sh` 可从空的 NuGet 包目录开始构建、检查许可文件、核对 SHA-256 并运行解压后的启动脚本。首次还原依赖需要可用的包源。

## 早期双客户端用例

早期同机双客户端分批通过 11 个场景。前 10 项使用当时的解压包，聊天用例使用后续开发版。新增的单窗口测试和复测方法见[场景测试](scene-testing.md)。

每个进程使用临时个人目录，测试驱动只通过文件协调步骤。断言读取各自游戏进程中的对象。进服经过原版局域网客户端和角色选择界面。工具、放置、过夜、移动和场景切换由脚本调用游戏交互接口，部分场景将人物放在出口附近再移动。没有模拟完整的鼠标和键盘操作，也没有进行两台电脑间的联网测试。

| 用例 | 判定条件 |
| --- | --- |
| `cultivate` | 两人各开垦、施肥、种植，再给对方的地浇水。地块所有者、湿度、物品、体力与水量均正确 |
| `rejoin` | 重启后重用同一世界，检查两人的地块、作物、物品及消耗 |
| `chest` | 着色、上锁、存取和释放。10 份木材从第一人转给第二人，箱子最终为空 |
| `drop` | 双端看到同一落点。拾取后木材分配为 7 和 13，地面记录清空 |
| `overnight` | 连续两晚投票、同步、起床。两人继续在雨天开垦，检查湿度和体力 |
| `harvest` | 当前新档按防风草四晚、青豆十晚验收，采得 1 个银星根菜、2 个豆子，耕种经验分别为 8 和 9，再生作物保留 |
| `forced` | 两人到日界限后均回家获救，第二天体力恢复 |
| `mixed` | 一人准备睡眠，另一人到达日界限，两人完成同一次结算 |
| `travel` | 双人通过小屋门和 20 次室外切图回到农场，检查落点、互见和天气 |
| `machines` | 木牌回收、开垦、罐头瓶投料、另一人取货。核对产物和同批次的物品流水 |
| `chat` | 中文团队消息与私聊各显示一次，两人能看到对方的不同表情。第三人的私聊隔离单独用协议会话验证 |

脚本还检查两个客户端返回标题、关键网络异常、服务端正常退出以及当前代快照的 SHA-256。可复现的测试入口在 [run.py](../tests/ValleyServer.Lan.GameTests/run.py)。日志保留在本机 `dist/lan-game-tests/`，不会打包发送游戏文件或个人存档。

## 无窗口联测

[P1 功能说明](p1-gameplay.md)涵盖农场、牧场、加工和矿井。测试项目 `ValleyServer.Lan.Tests` 支持 `--p1` 和 `--persistence`。将环境变量 `VALLEY_SERVER_EXECUTABLE` 设为解压包内 `app/ValleyServer.Lan` 的绝对路径，可在没有 SDK 的机器上用自包含测试程序复测进程恢复和只读报告。

每个场景的测试进程中有两套或四套独立的 Netcode 根对象和 UDP 客户端。[公共会话和过夜测试](../tests/ValleyServer.Lan.GameTests/Pair.cs)、[耕种和采集](../tests/ValleyServer.Lan.GameTests/Pair.Farming.cs)、[物件和箱子](../tests/ValleyServer.Lan.GameTests/Pair.Objects.cs)共享相同的登录和收发流程。脚本使用临时用户目录、低进程优先级和回环临时端口，按步骤发出请求和夜间确认。测试会读回服务端的快照并核验摘要。此方式覆盖实际网络收发与序列化，未运行游戏主循环，不判断动画、声音、菜单或操作手感。室外采集测试直接请求各地图的落点，步行路线由切图用例单独验证。

| 用例 | 判定条件 |
| --- | --- |
| `pair` | 第二人水壶从 0 补到 40，浇水后为 39。第一人投递 3 木材、撤回再投递。检查开垦附带的预测掉落和音效消息、进食后体力从 268 回升到 270、过夜后地面变干、共同钱包收入 6 |
| `resume` | 重启独立进程，按相反顺序加入，核对世界 ID、日期、耕地、物品和余额 |
| `separate` | 两人分别投递、撤回重投，个人出货相互隔离，过夜各得 4 和 12 |
| `gift` | 第一人赠送 1 木材，双方库存分别为 9 和 11，关系增加 10，当天再次赠送被拒绝 |
| `resident`、`resident-resume` | 核对对话、赠礼、个人好感记录及重启后状态，另一位玩家不会收到该角色的好感数据 |
| `four` | 新建四人世界，核对四张床和 12 个队友引用。每晚完成睡眠表决、21 个夜间步骤与唤醒。逐日比对服务端开始、结束和客户端起床记录，检查跨季、跨年、最后一次结算与快照轮换 |
| `four-resume` | 四人逆序重新登录后退出，存档仅版本号增长。逐字段核对世界 ID、日历、玩家、库存和上一次结算等数据 |
| `cabin` | 第一人存入 3 份木材，第二人取走 3 份。箱子只向持锁者展示库存，改色后双方可见。小屋内再丢弃并拾取 2 份石头，室外无掉落 |
| `workshop` | 小屋内放置并回收木牌，用罐头瓶投料。客户端预测的 1 分钟被纠正为 30 分钟，双方看到相同倒计时，第二人领取一份产物 |
| `craft` | 以临时存档的 95 份木材制作木栅栏、栅栏门、箱子和木牌共 8 件。检查分包、批量、满包、材料不足和 5 笔事务的 10 条物品流水 |
| `craft-resume` | 重启后核对背包与四项制作次数，客户端回报过期次数时纠正计数，物品数量不变 |
| `barriers` | 两人分别制作和摆放栅栏与门，关门阻挡、跨格穿越被纠正、开门通行、占用时拒绝关门，过夜后两端的耐久从 7 降为 6 |
| `rebase` | 拒绝超距开垦和从小屋返回时各替换一次农场地图。两次均拒绝旧图迟到的操作。旧图未完成的丢弃请求不能与新背包变化拼接，10 份木材全部保留。只有两次有效开垦消耗体力，锄头耐久保持不变 |
| `rows` | 一次开垦三格，另一人一次浇水三格，再移除两格。检查水量、耐久、体力、剩余湿地与切图后的视野 |
| `field` | 一人为三格湿地施保湿土，另一人播种。三晚后同时采收，核对背包增加 3 份、耕种经验增加 24、9 条物品流水和地块状态 |
| `forage` | 两人采集木材、石头和两种种子。核对服务端纠正客户端的预测数量、四条流水、双方看到物资消失和次日补充 |
| `outdoors` | 两人用原版交互方法在七张室外地图轮流采集。核对七条流水、巴士站缓存补发、两人各 7 点采集经验和客户端上报 999 点时的纠正 |
| `outdoors-resume` | 逆序登录后预载森林，已采过的物资当天没有重现。一起过夜，分别使用缓存地图和全图返回，二者都只看到一份新物资 |
| `dock-pair`、`sail-pair` | 备料档双人校验六室标记、三项修船扣料、跨日开航、每人一张船票、免费返程和原版确认选项。与空目录测试分开统计 |
| `spring`、`spring-resume`、`spring-market` | 空目录新档，春季四项各采一次、银星品质、逆序重连、出货入账 195g 和次日刷新。完整开荒使用 [`--forage-journey`](fresh-farm.md#复测) |
| `storage` | 36 格箱子批量存取、拆堆超过十组、按客户端整理规则重排、拒绝虚增和换人开箱。检查物品守恒及最终布局 |
| `legacy` | 用旧版布局创建临时世界，放入第 9 格时整批回滚。恰好放满 8 格、整理、取出与换人开箱成功。保存后没有新增采集点 |
| `sign` | 两人依次用木材、石头和箱子更新同一木牌。图标变化三次，背包数量不变 |
| `sign-resume` | 重启后两人看到上次设置的箱子图标，没有额外物品流水 |

另用 `--npc-network` 运行 `npc-day` 和 `npc-resume`，检查两人看到的[居民日程](resident-schedule.md)以及重启、逆序登录后的状态。

### 合并前的 #4 解压包测试

从 `ff5f549` 的干净源码构建自带运行时的独立服，在解压目录内运行全部 21 个无窗口回环场景。其中四人连续 1,120 晚加速测试通过。服务端开始过夜、恢复白天和客户端起床各有 1,120 条记录，逐日对应第 2–1,121 天。最终进入第 11 年春季第 1 天 06:00，最后结算为第 1,120 天，11 个未采集的物资点仍是首日生成的原记录。首个进程停服后保留 16 代快照，重启逆序登录退出又写入 1 代，原 16 代未被删除。该测试连续触发过夜，未测量同等时长的真实在线稳定性。

1.6.15.24356 原版托管库在城镇和森林采集时会把空的 `BuffManager` 列表和背包、技能经验放在同一条玩家增量里。适配器只接受实测空列表的结构，拒绝列表长度、类型、引用版本和内容不匹配的包。农场和城镇用例分别把背包预测和地图变化拆开发送。在收到地图变化之前不能多出物品，城镇用例额外检查客户端报来的 999 点经验被纠正。采集成功后再核对实际奖励和另一名玩家看到的物资变化。

独立协议回归还覆盖同一帧中的移动与背包变更、跨场景隐藏手持物、重同步时清空旧装备、过期清肥、多人争用采集点和整组操作失败回滚。开箱期间连续两次替换地图，原持锁者仍可使用箱子，其他人看不到库存。来自旧地图的取物请求会被拒绝。

另用前一版 `b377c38` 产生的双人测试存档副本启动新版解压包，逆序重连后原有 8 格箱子、地图、地块、物品流水、钱包和上次结算均保留，没有补发物资或增设采集点。

在临时存档副本中分别移除当前快照、破坏摘要、将采集经验改为负数并重新计算摘要，解压包均能回退到上一代。两代快照同时损坏时，启动失败，存档和索引保持原样。

测试模拟夜间写盘失败和玩家离线，验证重试期间仍能处理断开，恢复时只提交原结算一次。命令行回归同时检查非法参数不会写盘、重启不会覆盖既有角色数量和钱包模式。

## 无窗口复测

在仓库根目录执行。前两项只需要 .NET 10 SDK 和可用的 NuGet 依赖。

```sh
dotnet run --project tests/ValleyServer.Standalone.Tests -c Release
dotnet run --project tests/ValleyServer.Lan.Tests -c Release
python3 tests/ValleyServer.Lan.GameTests/run.py --network
```

第三项还需要 macOS 的 Xcode 命令行工具、可运行 x86_64 代码的环境及本机游戏安装。不带参数时只在隔离目录进行数据类型读写。两种模式均不启动图形主循环或音频，不连接平台或使用实际玩家存档。可用 `--game` 指定本机游戏的 `Contents/MacOS`。编译和测试生成的帧会在退出时清理。

联测单独记录客户端准备时间和联机时间。先等待测试运行库和本机数据加载完成，再开始场景计时。遇到超时时，查看脚本输出的 `Evidence` 目录中对应场景的 `server.log` 和 `pair.log`。后者在运行时写入，包含 `READY network client` 标记和已收到的消息。

合并前的 #4 低优先级运行中，曾有一次测试进程超过原总时限，另一次在握手时等待消息 9 超时。重新分开记录客户端准备与会话用时后，准备阶段最多等待 90 秒，进入联机阶段后仍沿用原来的场景和逐包时限。复测时四次独立连接均收到角色列表，完整回环套件随后通过。尚未确定握手超时的原因。

可以重复指定 `--network-case`，脚本会自动带上对应的重启检查。四人测试默认过一晚，`--days` 可指定 1–1120 晚。以下四行分别测试耕种与箱子、地图切换与采集、四人连续一整年和居民日程。

```sh
python3 tests/ValleyServer.Lan.GameTests/run.py --network-case field --network-case storage --network-case legacy
python3 tests/ValleyServer.Lan.GameTests/run.py --network-case rebase --network-case outdoors
python3 tests/ValleyServer.Lan.GameTests/run.py --network-case four --days 112
python3 tests/ValleyServer.Lan.GameTests/run.py --npc-network
```

可用以下命令验收新解压的自带运行时版本。脚本给服务端单独设置 HOME 和系统 PATH，清空游戏运行库搜索路径。下例与本轮验收相同，四人场景连续过夜 112 次。快速复测可去掉 `--days 112`，复现原分支的十年压力测试可改用 `--days 1120`。

```sh
./scripts/build-lan.sh
(cd dist && shasum -a 256 -c ValleyServer-Lan-osx-arm64.zip.sha256)
trial=$(mktemp -d)
ditto -x -k dist/ValleyServer-Lan-osx-arm64.zip "$trial"
python3 tests/ValleyServer.Lan.GameTests/run.py --server "$trial/ValleyServer-Lan-osx-arm64/启动独立服.command" --days 112
python3 tests/ValleyServer.Lan.GameTests/run.py --server "$trial/ValleyServer-Lan-osx-arm64/启动独立服.command" --npc-network
```

### P1 分组回归

在装有游戏的开发机上，可以先点名运行修改过的用例。下列命令从仓库根目录执行，`server` 指向解压目录内的启动脚本。第二、三条分别运行开发版的 28 个 P1 专项，每项使用独立测试档。

```sh
runner=tests/ValleyServer.Lan.GameTests/run.py
server="/path/to/ValleyServer-Lan-osx-arm64/start.sh"
python3 -B "$runner" --server "$server" --network-case orchard
python3 -B "$runner" --server "$server" --network-case p1
python3 -B "$runner" --server "$server" --network-case p1 --impaired
```

| 分组 | 用例 |
| --- | --- |
| 农场 | `field`、`orchard`、`woodlot`、`greenhouse` 和 9 个 `cut-` 开头的收割用例 |
| 牧场 | `ranch`、`buy-animal`、`pasture`、`grass-starter`、`grass-bag`、`scythe` |
| 加工 | `workshop`、`smelting`、`preserves`、`passive` |
| 矿井 | `elevator`、`combat`、`sword`、`pursuit`、`mining` |

`--network-case p1` 会去除重复选择。完整的 `--network` 也包含这些用例。另见[普通双人开荒](fresh-farm.md)，其中 `--forage-journey coop` 从第 1 天开始，不预置鸡舍或资金。

### 本机牧场回归

开发版的 `ranch-controls` 运行 11 个双人场景、6 次重启和一次额外过夜。它与 `p1` 共用 6 个场景。两组可一起选，重复的用例只跑一次。完整的 `--network` 也会检查下方场景。

| 场景 | 检查内容 | 后续运行 |
| --- | --- | --- |
| `ranch` | 原版动物门、干草、抚摸、两人争抢一枚鸡蛋及经验归属 | 反序重登 |
| `buy-animal` | 用 `!animal` 买鸡、同步住户和共享余额 | 无 |
| `pasture`、`grass-starter`、`grass-bag`、`scythe` | 放牧、铺草和镰刀 | 无 |
| `barn-tools` | 奶桶、剪刀、三种品质和三笔唯一产物 | 反序重登 |
| `ranch-supplies` | 罗宾和玛妮的原版菜单、建材分格、两人共用钱包、个人工具限购 | 反序重登，再过一夜 |
| `layout` | 带动物搬迁、门口更新和确认拆除 | 反序重登 |
| `breeding` | 动物信息页开关、出生、亲子关系和栏位 | 反序重登 |
| `well-layout` | 搬井、确认拆除、拒绝旧井址的补水请求 | 反序重登 |

水井下单另在 `menus` 组。`well-menu` 从罗宾柜台开始，核对金币和石头，两人一起过夜两次，检查施工期间不能取水、完工后第二名玩家的空壶补满并反序重登。只测水井可用下列第一条，末尾加 `--impaired` 可模拟弱网。

```sh
python3 -B "$runner" --server "$server" --network-case well-menu --network-case well-layout
python3 -B "$runner" --server "$server" --network-case ranch-controls
python3 -B "$runner" --server "$server" --network-case ranch-controls --impaired
python3 -B "$runner" --server "$server" --forage-journey coop --impaired
python3 -B "$runner" --server "$server" --forage-journey well
```

前三条使用专用存档。最后两条各自从普通农场第 1 天开始。所有命令都在本机用临时端口运行，不会打开游戏窗口。游戏库只参与客户端测试。

**普通新档建井**　两人采集并出货，在第 50 天带着 10,290g 到罗宾柜台。购买 75 个石头与原有 5 个合并，再通过水井蓝图支付 75 个石头和 1,000g。施工第一晚后停服重启，第二晚后核对井址、5 个余料和 7,790g。第 52 天两人开垦两格地并反序重连。查看 `well-ready/pair.log` 中的 `CHECK well refill 38 -> 40`。若新地已被雨水浇湿，日志会注明只检查了井的取水范围，另用 `well-menu` 确认空壶补满。

**Fresh well run.** Use `--forage-journey well` to earn the money, buy stone and place a well through Robin’s menu. The server restarts halfway through construction and again on day 52. Verify 7,790g and five stones left in the buyer’s bag. Rain may leave the second player’s can full. The separate `well-menu` test always starts with an empty can.

### 在另一台 Mac 上复测 P1 用例

先在开发机生成要测的专用存档。以下以 `field` 为例。这套测试会实际改动世界和角色，请使用一次性目录。不要指向日常游玩的服务器。

```sh
trial=$(mktemp -d)
dotnet run --project tests/ValleyServer.Lan.GameTests/Fixtures -c Release -- field "$trial/field"
printf '%s\n' "$trial/field"
```

将生成的 `field` 目录复制到开服 Mac 上的新测试目录。下面假设开服 Mac 的局域网地址为 `192.168.1.20`，存档副本为 `~/Documents/ValleyTests/field`。在开服 Mac 的解压包目录执行

```sh
./start.sh --bind 192.168.1.20 --port 24761 --data "$HOME/Documents/ValleyTests/field"
```

看到服务端开始监听后，在开发机的仓库根目录运行

```sh
python3 -B tests/ValleyServer.Lan.GameTests/run.py --lan-p1 192.168.1.20:24761 --network-case field
```

两端使用相同地址、端口和场景名。`--lan-p1` 只连接当前这一份测试档，要求明确指定私网 IPv4 地址、UDP 端口和上表中的单个用例。对于已经跑完并停服保存的牧场用例，重开同一目录后可单独指定 对应的 `-resume` 用例，例如 `ranch-resume`、`well-menu-resume` 或 `well-layout-resume`。

要验证玛妮次日的工具限购，请依次运行 `ranch-supplies`、`ranch-supplies-resume`、`ranch-supplies-dawn`。每段结束后正常停服保存，再用**同一测试档**重新开服。最后一段推进到第 5 天，核对限购已清空、工具仍在、余额为 4,850g。本机 `--network-case ranch-supplies` 已自动串起这三段。

`--lan-p1` 不会传输文件、创建服务端、注入网络故障或自动重启。开发机保留 `pair.log`，通过时会打印 `PASS LAN field`。在开服 Mac 按 Ctrl+C 等待保存完成，重开同一目录，核对世界 ID 与修订号。短场景可能在两次在线人数采样之间完成，需同时核对服务端两位玩家的入场和离开顺序、两端收到的队友信息。批量准备时可以一次传输所有用例的目录，按场景轮换存档，复用同一个解压包。

### 双机从零建鸡舍

`--lan-p1` 还可以搭配 `--coop-step`，每次只连两名无窗口客户端，完成普通农场的一段操作。它与 `--network-case` 互斥。请用**新建的双人共享钱包测试档**，不要对日常存档运行。本流程实际跨过 56 晚，改变背包、资金和建筑。

在开服 Mac 的解压目录里只创建一次测试目录。把示例地址换成这台 Mac 的局域网地址。

```sh
trial=$(mktemp -d "$HOME/Documents/coop-test.XXXXXXXX")
printf '%s\n' "$trial"
./start.sh --bind 192.168.1.20 --port 24767 --data "$trial" --new-players 2
```

在安装了游戏的开发机上，从仓库根目录运行第一段。两台 Mac 的端口必须一致。

```sh
python3 -B tests/ValleyServer.Lan.GameTests/run.py \
  --lan-p1 192.168.1.20:24767 --coop-step spring
```

每段都等开发机打印 `PASS LAN` 和对应阶段名。客户端退出后，在开服 Mac 用 Ctrl+C 正常停服，等到 `Shutdown saved revision`。下一段只重跑同一个 `./start.sh` 命令，沿用原目录。再把开发机命令末尾的阶段名换成下一行。不要重新创建目录，也不要让其他玩家进入这份测试档。

| 阶段 | 操作 | 结束时的游戏日 | 共享余额 |
| --- | --- | ---: | ---: |
| `spring` | 第一轮采集 | 1 | 0g |
| `spring-resume` | 反序重连 | 1 | 0g |
| `spring-market` | 第一笔出货结算 | 2 | 195g |
| `ranch-funds` | 继续筹款 | 4 | 585g |
| `income-0` | 采集出货 25 晚 | 29 | 5,460g |
| `income-1` | 采集出货 21 晚 | 50 | 10,290g |
| `coop-store` | 等罗宾开门 | 50 | 10,290g |
| `coop-build` | 菜单买料，使用 `!build` | 50 | 1,390g |
| `coop-ready` | 等完工，到玛妮柜台 | 53 | 1,390g |
| `coop-stock` | 使用 `!animal` 买鸡，菜单买干草 | 53 | 340g |
| `coop-care` | 喂食、抚摸、拾蛋和出货 | 57 | 390g |
| `coop-confirm` | 重登核对首枚鸡蛋收入 | 57 | 390g |

日期或共享余额不匹配时，测试客户端会在操作前退出。连接和断开本身会推进存档修订号。相同日期和余额可能对应多个阶段，仍需按顺序执行。中断后先核对开发机的 `pair.log` 和服务端存档，避免重复购买。仅在本机复测时，用上方的 `--forage-journey coop` 一次跑完。

**Two-Mac coop test.** Start a new shared-wallet farm with two slots. Use the same private IPv4 address and UDP port on both Macs. Run the steps in table order, one per client command. Wait for the matching `PASS LAN` marker and client exit, stop the host with Ctrl+C, wait for the shutdown save, then relaunch it with the same data directory. The day and balance columns show the expected end state. A mismatch before a step stops the scripted actions. These two values alone cannot identify the right save or step. Use a disposable farm and check the logs before retrying.

### 双机从零建井

用新的双人共享钱包测试档。以下命令会实际花钱、消耗材料和推进日期。将两端的示例地址换成开服 Mac 的局域网 IPv4 地址。只在首次开服时创建目录，之后每段重启都沿用这份存档。

在开服 Mac 的解压目录下运行

```sh
trial=$(mktemp -d "$HOME/Documents/well-test.XXXXXXXX")
printf '%s\n' "$trial"
./start.sh --bind 192.168.1.20 --port 24768 --data "$trial" --new-players 2
```

在装有游戏的开发机上，从仓库根目录运行

```sh
python3 -B tests/ValleyServer.Lan.GameTests/run.py \
  --lan-p1 192.168.1.20:24768 --well-step spring
```

每次只传一个阶段名。按上表前七行依次执行 `spring`、`spring-resume`、`spring-market`、`ranch-funds`、`income-0`、`income-1`、`coop-store`。最后一步是两条路线共用的整理背包和前往木匠柜台。全程使用 `--well-step`，抵达柜台后按下表继续。

| 阶段 | 结束时的游戏日 | 共享余额 | 两名玩家要核对的状态 |
| --- | ---: | ---: | --- |
| `well-build` | 51 | 7,790g | 余料 5 个石头，施工剩一晚，井尚不能取水 |
| `well-ready` | 52 | 7,790g | 井已完工，浇地后取水。雨天若水壶仍满，只记录取水范围 |
| `well-confirm` | 52 | 7,790g | 反序重登，井仍在且工期为零 |

每段等客户端打印对应的 `PASS LAN` 并退出，再在开服端按 Ctrl+C，看到 `Shutdown saved revision` 后用原目录重启。阶段开始时检查日期和余额。二者不能单独确定存档或步骤，重试前请核对双方日志。只在本机测试可用 `--forage-journey well`，本机结果与跨机结果分开记录。

**Two-Mac well test.** Start a fresh two-slot shared farm. Use `--well-step` for all ten stages, including the seven shared steps through `coop-store`. Continue with `well-build`, `well-ready` and `well-confirm`. Check each named LAN result and the shutdown save before restarting the same farm. A full can on a rainy day only verifies the well tiles. Use the separate `well-menu` fixture for an empty-can check.

### 本机模拟延迟、丢包和重复包

合并前的 #4 解压包以默认一天的四人用例复跑 21 个场景，全部通过。当时双向共收到 8,108 个 UDP 数据报，丢弃 269 个，转发 7,839 个原包，另发 356 个副本，438 个原包增加了额外延迟。重传和调度会影响总包数。这些计数来自本机模拟，真实跨机弱网尚未验证。

额外比对了两轮的 15 个固定初始世界。按场景与位置排列物件，以一致的编号替代每轮新生成的实例和操作 ID，并保留相互引用关系。两轮的最终存档字段一致，覆盖钱包、出货、结算、物品流水、采集和农场实体。四人新档的世界 ID 和过夜天数不同，按各轮内部的重启前后状态单独校验。

下面第一条命令只依赖 Python 标准库，检查四个客户端的独立路由、双向包计数、异常退出清理和空流量误报。第二条使用本机游戏托管库与刚解压的独立服。可加 `--network-case four --network-case rebase` 缩小范围，四人用例会自动复测重启。

```sh
python3 tests/ValleyServer.Lan.GameTests/test_impair.py
python3 tests/ValleyServer.Lan.GameTests/run.py --server "$trial/ValleyServer-Lan-osx-arm64/启动独立服.command" --impaired
```

`--impaired` 仅限本机无窗口测试，不能与 `--lan-p1`、`--lan-four` 或 `--windowed` 合用。每个玩家独立使用一个本地 UDP 端口，上下行分别从 1 开始计数。第 13 个数据报起每 31 个丢弃一个。其余数据报单程至少延迟 12 毫秒，第 7 个起每 17 个额外延迟 26 毫秒，第 11 个起每 23 个在 3 毫秒后再发一个副本。接收顺序可能变化。脚本不修改系统网络设置或放宽协议超时。

每个弱网场景的 `network.json` 按连接顺序保存 `up` 和 `down` 统计。检查原始包数等于转发数加丢弃数，副本另计。每名玩家都须有双向流量，整场必须实际触发丢包、复制和额外延迟三种情况，否则测试会报错。原有存档、物品守恒、隐私与重启断言保持启用。

背包预测与场景操作可能落在两个服务端更新周期。批量存取用例先单独发送客户端预测的背包扣减，等待服务端纠正并核对库存未变，再发送箱子更新。采集用例允许先收到一次恢复原数量的纠正，随后必须收到场景结算的准确奖励，并核对另一人的视野和落盘记录。

## 可选四人跨机测试

2026-12-12 早期构建验证通过。Mac mini 运行解压后的 Apple Silicon 独立服。另一台 MacBook 使用本机游戏 1.6.15.24356 的网络库，建立四个独立 UDP 会话。四人同晚过夜后，服务端存档的世界 ID 保持不变，当前代为春 2 日 06:00，结算日为第 1 天，四人的恢复位置都在小屋。当前代和上一代的 SHA-256 均与清单相符。此项使用两台机器，共四个无窗口会话。

仅在可信局域网使用，测试客户端会占用四个角色并将农场推进一天。请在服务端使用全新的临时目录，勿使用正式存档。将以下两条命令里的示例 IP 换成开服 Mac 的私网 IPv4 地址。

在已解压的服务端目录执行

```sh
./启动独立服.command --bind 192.168.1.20 --new-players 4 --data "$(mktemp -d)"
```

在同一子网上装有游戏和测试工具的另一台 Mac 的仓库根目录执行

```sh
python3 tests/ValleyServer.Lan.GameTests/run.py --lan-four 192.168.1.20
```

该命令直接连接指定主机的 UDP 24642，不会启动本机服务端。四个无窗口客户端使用本机原版网络库，检查角色、四张床、12 个队友引用、移动、睡眠和第二天同步。通过时显示 `PASS LAN four`。测试结束后在开服 Mac 按 Ctrl+C，等待停服保存完成。此用例不涉及 Steam 邀请或图形界面。

## 可选图形实测

只有在桌面空闲且能接受一个或两个游戏窗口和声音时才使用 `--windowed`。该模式可能改变键盘焦点，需先释放 UDP 24642。可重复传入 `--case` 选择场景，省略时执行全部。选择 `rejoin` 会自动先运行 `cultivate`，选择 `store-resume` 会自动先运行 `store`。新增的 8 个单窗口场景和双窗口旅行用例见[场景测试报告](scene-testing.md)。使用 `--server` 可指定解压后的独立服启动脚本。

```sh
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case cultivate --case rejoin
```

## 已知限制

- 服务器采用正整数角色 ID 和连接绑定。默认仅限回环地址。显式指定本机私网 IPv4 可接入同一子网，[MP-1 两台 Mac](mp1-acceptance.md) 已验证四人、八人及原版和 SMAPI 混合图形窗口。真实弱网和公网转发仍待实测。没有 Steam 身份认证、好友邀请或公网安全保障。
- 普通新档默认四个角色，可选 1–8 人和两种钱包模式。旧版独立世界保留原有位置、道具和地图，未自动补齐新世界所有演示内容。原版存档不能直接导入。
- 制作和栅栏已验证网络对象同步，尚未实测制作菜单、鼠标拖拽、栅栏修复和联动门。普通新档的采集点与材料来源见[新档说明](fresh-farm.md)。部分材料需要等旅行货车，不能指定次日货单。
- 只解析已映射的消息与字段组合。联机行为仍受本机游戏版本影响。未识别的组合、过期版本及并发写入可能需要下一次同步或重连。
- 新建示例世界配置东侧池塘补水点和可见出货箱。共享和个人出货只处理已映射且有定价的物品，每箱最多 36 条。仅原投递者能撤回最后一条，服务端在结算后更新余额。已用原版共享出货箱菜单无窗口验证整叠投递。个人出货菜单、收入明细页和图形操作待实测。
- 当前没有完成原版全部多人内容。商店、钓鱼、动物、战斗、矿洞、人物关系、剧情与节庆等仍需逐条接入原版协议并验收。

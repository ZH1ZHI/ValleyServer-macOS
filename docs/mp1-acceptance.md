# MP-1 · 四人与八人联机验收

[English](#english) · [Issue #6](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/6) · [新建、扩容与回退](player-capacity.md)

**2026-12-25，局域网验收通过。** 独立服 `8ccdf40` 的八个位置都能由玩家使用。新建默认四人，可选 1–8 人。打开旧档保留原人数。要给两人或四人档增加角色，先安全停服，再按 2 → 4 → 8 逐级备份扩容。

## 实测环境

Mac mini（Apple Silicon，32 GiB，macOS 15.8.3）运行解压包中的 arm64 服务端。另一台 M1 Pro MacBook Pro（16 GiB）通过局域网 UDP 直连，使用本机游戏 1.6.15 build 24356。每轮使用独立测试档。服务端无需 Steam、游戏文件或 SMAPI。

图形测试在一台 Mac 上并行启动多个独立进程，各自运行游戏的原版程序集、窗口、渲染循环和网络客户端。脚本在隔离的用户目录中关闭失焦暂停，驱动选角菜单、切图、移动和睡觉对话。无窗口测试使用游戏的网络库，可精确控制抢位、额外连接和连续结算。两类测试均未使用 Steam 账号。

## 结果

| 客户端 | 操作与观察 | 存档修订号（首次停服 → 重启复测后停服） |
| --- | --- | --- |
| 原版图形 4/4 | 成对选角，4 → 3 → 4，四人步行进床并确认睡觉，16 次醒来位置核对，返回农场，重进第 2 天 | 88 → 99 |
| 原版图形 8/8 | 成对选角，8 → 7 → 8，八人各自步行进床并确认睡觉，64 次醒来位置核对，全部走回过道，返回农场，重进第 2 天 | 171 → 197 |
| 原版图形 4 + SMAPI 图形 4 | 偶数角色加载本地 HUD 模组，8 号退出再接回，全员过夜。核对 64 个醒来位置，重启后八人重进第 2 天 | 174 → 201 |
| 无窗口 4/4 | 两人抢最后一位仅一人成功，拒绝第 5 个连接。释放并补位，过夜后核对 12 个同伴位置，重启逆序登录 | 29 → 37 |
| 无窗口 8/8 | 同样的抢位与补位，拒绝第 9 个连接，原有玩家继续在线。过夜后核对 56 个同伴位置，重启逆序登录 | 53 → 69 |
| 从旧版共享档扩至 8/8，原版图形 | 用管理器内置服务程序扩容。八个窗口补位、切图、过夜、走回过道、返回农场，重启后再次满员 | 173 → 202 |
| 定向丢包 8/8，无窗口 | 首次拒绝、8 号退出和最终离开通知各丢一次。席位自动释放，补位后继续四夜。重启后逆序重连，回到第 5 天 | 115 → 132 |
| 从旧版分账档扩至 8/8，无窗口 | 每级备份都能用旧版打开副本。连续结算 112 夜，核对 6,272 个同伴位置，逆序登录时为第二年春 1 日 | 2053 → 2069 |

表中八组测试都等到了在线数归零。逐组比较停服前的最后一条状态与重启后的就绪记录，除事件名称外所有字段均一致，包括修订号、日期、时间、角色和钱包。另行核对角色位置。图形窗口还各自检查了背包中的 10 个木材。扩容专项另行比较共享与分账档中的背包、日历、余额和世界进度。拒绝占用中、跳级、床位或通道受阻、当前快照损坏以及世界 ID 不符的请求。解压包的 `start.sh` 也已用含空格的路径验证新建与重启。

**实测发现的缺陷**　早期八人布局让 6、8 号床的角色无法走回过道。修复后，五至八人布局预留两条过道，还修正了缺少起床位置更新时靠西墙床位的落点。一至四人布局保持不变。若用过修复前的五至八人开发测试档，请新建测试档，或用原两人、四人备份的副本重新扩容。

### 原版与 SMAPI 混合联机

2、4、6、8 号使用 SMAPI 4.5.2 和本地测试模组 Roster Overlay 1.0.0。每个窗口都使用独立工作目录和用户配置。首次加入、8 号接回原角色以及重启后再次加入，共 9 份 SMAPI 日志与对应窗口记录均确认加载了模组并实际绘制了 HUD。8 号离开时，其余 7 人保持在线。

前一轮测试中，4 号窗口在服务端记录连接前超时。驱动改为等到标题菜单就绪且至少运行 120 帧后再发起连接。完整复测通过。该结果仅覆盖测试模组使用的本地界面功能。

### 同时抢位与意外断线

在测试机上对与专用测试服之间的双向流量注入延迟、重复和丢包。两人同时抢最后一个角色时，旧版本只发一次拒绝提示。测试中第 13 个数据报正好被丢弃，落选方 6 秒内未收到提示。服务端现在对这种有效请求额外发一次拒绝提示。复测时第 13 个数据报丢失，第 14 个送达，获胜方保持在线。两份提示同时丢失时仍可能超时。

另一次定向丢包模拟 8 号突然断网。服务端沿用约 25 秒的连接超时，七名玩家都收到离线通知，8 号可重选原角色。这次专项把观察掉线的时间设为 30 秒，抢位提示的检查仍为 6 秒。最后一人的退出包丢失时，农场继续走时到 6 点 30 分才暂停。停服报告、重启后的服务端和首位重连客户端读数一致。首次运行与重启复测共丢弃 401 次、重复 528 次、延迟 693 次。此项使用专门的测试转发器，默认复测命令直接连接，不注入故障。

另有一次四人图形测试，四个窗口均回到标题页，但 15 秒后仍有两个角色在线。测试脚本在连接超时前安全停服，保存修订号 90。这次无法判定两个角色是否会自然释放。重启后四人均成功重进第 2 天，原世界、钱包、角色及位置一致，退出并停服后为修订号 101。表中列出的是另一个新档的完整复测，给足 30 秒观察时间，两轮均在窗口结束后一秒内观察到在线数归零。

用独立诊断副本跟踪四个测试窗口退回标题页的过程。含补位在内，五次都收到了游戏的 19 号退出通知。该版本只在传输连接关闭时释放角色。提前停服的那一轮没有记录通知内容，无法据此判定当时哪些包送达。

**资源采样**　八个原版图形窗口满员期间，按最近一次服务端在线状态筛选 Mac mini 上约每秒一次的 `ps` 读数，共 19 个样本。服务端进程 RSS 中位数 143.2 MiB，采样最高 148.3 MiB。CPU 中位数 7.2%，采样最高 47.8%。仅覆盖此次短时会话，未计客户端，也不能据此推算长时间运行的内存上限。

**回归**　引擎 300/300、LAN 224/224、管理器 47/47、验收脚本 42/42。解压包在本机常规回环 30/30、模拟弱网 30/30、居民日程 2/2。弱网代理记录丢弃 536 次、重复 704 次、延迟 893 次。回环套件与八人跨机弱网专项分开运行。[SMAPI 专项](smapi-client.md)另有四个模拟 SMAPI 上下文与四个普通连接同服的测试。

## 复测方法

只用全新的临时农场，测试会推进日期并改写存档。开服机在独立包目录运行首条命令，替换为自己的局域网地址。测试机在仓库根目录执行第二条命令，需要 macOS、游戏本体、.NET 10 SDK、Clang 和运行游戏 x64 组件所需的 Rosetta。等客户端退出且在线数归零后安全停服，再用同一条命令启动同一农场，执行第三条命令。

```sh
# Host
./start.sh --data ./mp1-gui-8 --bind 192.168.1.20 --port 24642 --new-players 8

# Client
python3 -B tests/ValleyServer.Lan.GameTests/capacity.py --address 192.168.1.20 --port 24642 --players 8 --windowed

# Client, after restarting the same host and save
python3 -B tests/ValleyServer.Lan.GameTests/capacity.py --address 192.168.1.20 --port 24642 --players 8 --windowed --resume
```

四人复测换一个空目录，把三条命令的人数都改为 4。无窗口复测再换一个空目录，去掉两条客户端命令中的 `--windowed`。长测时两条客户端命令都加 `--days 112`。无窗口重启测试默认从早上 6 点整开始。若停服报告中的 `Calendar.TimeOfDay` 为 630，在重连命令后加 `--resume-time 630`。图形模式固定一夜。旧档扩容长测从未游玩的第一天标准分账测试档开始。不要混用不同组的农场。

混合复测另开新档，给两条图形客户端命令都加上 `--smapi-installer ~/Downloads/SMAPI-4.5.2-installer.zip`。使用 [SMAPI 4.5.2 官方发布页](https://github.com/Pathoschild/SMAPI/releases/tag/4.5.2)的单层 ZIP 包。脚本核对 SHA-256 后只读取 macOS 组件，在临时目录编译测试模组。不会执行安装器、加载个人模组或更改本机游戏安装。隔离环境关闭在线更新并省略 Steam 平台库，因此 SMAPI 日志中只允许预期的 `Error connecting to Steam.` 错误。

## English

**LAN acceptance passed on 2026-12-25.** All eight slots are playable on standalone build `8ccdf40`. New farms default to four and support 1–8 players. Existing farms retain their roster. See [offline expansion and recovery](player-capacity.md#english).

An Apple Silicon Mac mini with 32 GiB running macOS 15.8.3 hosted the extracted arm64 package. A single M1 Pro MacBook Pro with 16 GiB ran the clients over UDP using game 1.6.15 build 24356. Each graphical process used a separate profile, window and vanilla game loop. A driver kept unfocused windows active, selected characters in pairs, changed maps and controlled movement and sleep through the game. The headless driver used the game's network libraries for controlled slot races and repeated nights.

- **Four and eight vanilla windows** filled both farms. The last player left and reclaimed the same slot while the others stayed online. Everyone walked to a bed, confirmed sleep, checked all wake positions (16 and 64 observations), walked back to the aisle and returned to the farm. Both groups rejoined on day 2 after the host restarted.
- **Four vanilla and four SMAPI windows** filled a separate farm. Slots 2, 4, 6 and 8 used SMAPI 4.5.2 with Roster Overlay 1.0.0. Nine sets of logs confirmed the mod loaded and drew a HUD marker across the first join, slot 8's return and four more joins after restart. All eight slept, checked 64 wake positions and rejoined on day 2. An earlier run timed out in window 4 before the host saw a connection. The driver now waits at least 120 frames and requires a ready title menu in each isolated working directory. The full rerun passed.
- **Four and eight headless clients** raced two requests for the final slot. Exactly one succeeded. A further connection was refused without displacing anyone. After reclaiming a slot and sleeping, all peers verified each other's positions and rejoined in reverse order after restart.
- **An older shared-wallet farm** expanded in two steps using the server bundled with Valley Manager. All eight vanilla windows completed the overnight cycle and rejoined on day 2. This run exercised the embedded executable over SSH. The manager UI was covered by the Swift tests.
- **An impaired LAN run** dropped the first refusal of a contested slot. A redundant notice reached the losing client within six seconds. If both packets are lost the client can still time out. Dropping the eighth player's exit packet kept the slot busy until the normal transport timeout of about 25 seconds. Seven peers saw the departure and the player reclaimed the slot. The test allowed 30 seconds to observe this timeout. After four nights, a lost final exit advanced the game clock to 06:30 before it paused. The save, restarted host and first rejoining client agreed on that time. This separate test forwarder recorded 401 drops, 528 duplicates and 693 delays. The commands above use a direct link.
- **An older split-wallet farm** expanded from two to four to eight players. The previous host opened copies of both backups. Eight headless clients completed 112 nights and 6,272 peer position checks, then rejoined in reverse order on Spring 1, year 2. In all eight completed scenarios the last status and the next ready event matched in every field except the event name, including the save revision, time, world ID, roster and wallet. The player positions matched. Each test waited for zero players online.
- **An additional early shutdown** occurred with two slots still online 15 seconds after four windows returned to title. The driver stopped the host before the transport timeout, so this attempt could not establish whether both slots would clear naturally. The host saved revision 90. All four rejoined on day 2 and exited cleanly at revision 101. The world, wallet, players and positions matched. The fresh four-player rerun in the table allowed 30 seconds for release and observed zero online within one second of client exit on both visits.
- **A separate diagnostic build** saw a game-level type 19 leave notice on all five returns to title in a four-window run including the replacement. This build releases slots on transport disconnect. The earlier interrupted run did not capture the notifications, so it cannot establish which packets arrived.
- **A blocked exit for beds 6 and 8** surfaced during graphical testing. The corrected layout for five to eight players keeps two aisles open and fixes the west-wall wake position when the client sends no landing update. Use a new farm or expand a copy of the earlier two- or four-player backup if you tested an intermediate build with the old five- to eight-bed layout.
- **Host measurements** used 19 samples of the server process at roughly one-second intervals with eight vanilla windows online. Median RSS was 143.2 MiB and the highest sample was 148.3 MiB. Median CPU was 7.2% and the highest sample was 47.8%. These short observations exclude the clients and do not bound long-term usage.
- **Regression** passed 300 engine, 224 LAN, 47 manager and 42 acceptance-driver tests. The package passed 30 ordinary and 30 impaired loopback cases plus two NPC schedule cases. Fault injection ran separately from the eight-player LAN sessions. [SMAPI tests](smapi-client.md#english) also exercised four simulated mod contexts alongside four regular clients.

To reproduce, use a disposable day-one farm. The tests advance and save the world. Replace the example host IP in the commands above. Run the first line from the extracted package and the second from the repository on a Mac with the game, .NET 10 SDK, Clang and Rosetta for x64 game components. Wait for zero players online, then safely stop and restart the host using the same directory before the third command. For four players, use a fresh directory and set all three counts to 4. For headless tests, use another fresh directory and omit `--windowed` on both client runs. Add `--days 112` to both for a full year. A headless restart expects 06:00 by default. If the saved `Calendar.TimeOfDay` is 630, add `--resume-time 630` to the resume command. Graphical runs cover one night.

For a mixed run, use a fresh farm and add `--smapi-installer ~/Downloads/SMAPI-4.5.2-installer.zip` to both graphical client commands. Use the single ZIP from the [official SMAPI 4.5.2 release](https://github.com/Pathoschild/SMAPI/releases/tag/4.5.2). The driver verifies its SHA-256, reads the macOS payload and builds the HUD test mod in temporary directories. It leaves the original game and personal mods untouched and never runs the installer. These isolated profiles disable online updates and omit Steam platform libraries. The only permitted SMAPI log error is the expected `Error connecting to Steam.`.

**范围 / Scope**　未验证八台独立设备、Steam 邀请、FRP 公网链路、长时间挂机或任意第三方模组组合。Eight physical client devices, Steam invites, public FRP links, long-term uptime and arbitrary third-party mod combinations remain untested.

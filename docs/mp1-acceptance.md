# MP-1 · 四人与八人联机验收

[English](#english) · [Issue #6](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/6) · [新建、扩容与回退](player-capacity.md)

**2026-12-25，局域网验收通过。** 独立服 [`01dfc1e`](https://github.com/ZH1ZHI/ValleyServer-macOS/commit/01dfc1e90bb69c3592dee5b0d16eaf41dca00d44) 的八个位置都能由玩家使用。新建默认四人，可选 1–8 人。打开旧档保留原人数。要给两人或四人档增加角色，先安全停服，再按 2 → 4 → 8 逐级备份扩容。

## 实测环境

Mac mini（Apple Silicon，32 GiB，macOS 15.8.3）运行解压包中的 arm64 服务端。另一台 M1 Pro MacBook Pro（16 GiB）通过局域网 UDP 直连，使用本机游戏 1.6.15 build 24356。每轮使用独立测试档。服务端无需 Steam、游戏文件或 SMAPI。

图形测试在一台 Mac 上并行启动多个独立进程，各自运行游戏的原版程序集、窗口、渲染循环和网络客户端。脚本在隔离的用户目录中关闭失焦暂停，驱动选角菜单、切图、移动和睡觉对话。无窗口测试使用游戏的网络库，可精确控制抢位、额外连接和连续结算。两类测试均未使用 Steam 账号。

## 结果

| 客户端 | 操作与观察 | 存档修订号（首次停服 → 重启复测后停服） |
| --- | --- | --- |
| 原版图形 4/4 | 成对选角，4 → 3 → 4，四人步行进床并确认睡觉，16 次醒来位置核对，返回农场，重进第 2 天 | 87 → 98 |
| 原版图形 8/8 | 成对选角，8 → 7 → 8，八人各自步行进床并确认睡觉，64 次醒来位置核对，全部走回过道，返回农场，重进第 2 天 | 172 → 198 |
| 原版图形 4 + SMAPI 图形 4 | 偶数角色加载本地 HUD 模组，8 号退出再接回，全员过夜。核对 64 个醒来位置，重启后八人重进第 2 天 | 174 → 201 |
| 无窗口 4/4 | 两人抢最后一位仅一人成功，拒绝第 5 个连接。释放并补位，过夜后核对 12 个同伴位置，重启逆序登录 | 29 → 37 |
| 无窗口 8/8 | 同样的抢位与补位，拒绝第 9 个连接，原有玩家继续在线。过夜后核对 56 个同伴位置，重启逆序登录 | 53 → 69 |
| 从旧版共享档扩至 8/8，原版图形 | 用管理器内置服务程序扩容。八个窗口补位、切图、过夜、走回过道、返回农场，重启后再次满员 | 172 → 198 |
| 定向丢包 8/8，无窗口 | 分别丢弃一次抢位拒绝、8 号退出和最后一人离开的通知。席位自动释放，补位后继续四夜。重启后逆序重连，回到第 5 天 | 115 → 132 |
| 从旧版分账档扩至 8/8，无窗口 | 每级备份都能用旧版打开副本。连续结算 112 夜，核对 6,272 个同伴位置，逆序登录时为第二年春 1 日 | 2053 → 2069 |

每个测试档独立计数，修订号可以重复。表中八组测试都等到了在线数归零。逐组比较停服前的最后一条状态与重启后的就绪记录，除事件名称外的 22 个字段均一致，包括修订号、日期、时间、角色和钱包。另行核对角色位置。图形窗口还各自检查了背包中的 10 个木材。扩容专项另行比较共享与分账档中的背包、日历、余额和世界进度。拒绝占用中、跳级、床位或通道受阻、当前快照损坏以及世界 ID 不符的请求。解压包的 `start.sh` 也已用含空格的路径验证新建与重启。

**实测发现的缺陷**　早期八人布局让 6、8 号床的角色无法走回过道。修复后，五至八人布局预留两条过道，还修正了缺少起床位置更新时靠西墙床位的落点。一至四人布局保持不变。若用过修复前的五至八人开发测试档，请新建测试档，或用原两人、四人备份的副本重新扩容。

### 原版与 SMAPI 混合联机

2、4、6、8 号使用 SMAPI 4.5.2 和本地测试模组 Roster Overlay 1.0.0。每个窗口都使用独立工作目录和用户配置。首次加入、8 号接回原角色以及重启后再次加入，共 9 份 SMAPI 日志与对应窗口记录均确认加载了模组并实际绘制了 HUD。8 号离开时，其余 7 人保持在线。

前一轮测试中，4 号窗口在服务端记录连接前超时。驱动改为等到标题菜单就绪且至少运行 120 帧后再发起连接。完整复测通过。该结果仅覆盖测试模组使用的本地界面功能。

### 同时抢位与意外断线

测试机上的转发器只处理本轮专用测试服的流量，模拟双向延迟、重复和丢包。两人同时抢最后一个角色时，旧版本只发一次拒绝提示。测试中第 13 个数据报正好被丢弃，落选方 6 秒内未收到提示。服务端现在对这种有效请求额外发一次拒绝提示。复测时第 13 个数据报丢失，第 14 个送达，获胜方保持在线。两份提示同时丢失时仍可能超时。

另一次定向丢包模拟 8 号突然断网。服务端沿用约 25 秒的连接超时，七名玩家都收到离线通知，8 号可重选原角色。这次专项把观察掉线的时间设为 30 秒，抢位提示的检查仍为 6 秒。最后一人的退出包丢失时，农场继续走时到 6 点 30 分才暂停。停服报告、重启后的服务端和首位重连客户端读数一致。首次运行与重启复测共丢弃 393 次、重复 515 次、延迟 675 次。此项使用专门的测试转发器，默认复测命令直接连接，不注入故障。

### 退回标题页与连接中断

在修复前的 `8ccdf40` 上有一次四人图形测试，四个窗口均回到标题页，但 15 秒后仍有两个角色在线。测试脚本在连接超时前安全停服，保存修订号 90。这次无法判定两个角色是否会自然释放。重启后四人均成功重进第 2 天，原世界、钱包、角色及位置一致，退出并停服后为修订号 101。该次提前停服仅用于验证恢复，未计入表中八组。

另一次四人诊断含补位，共五次退回标题页，均收到游戏的 19 号退出通知。提前停服的那轮没有记录通知内容，无法断定当时哪些包送达。旧版仅在底层连接关闭时释放角色。新版也接收来自当前角色、格式完整且内容为空的可靠有序退出通知，两个事件只清理一次。写盘暂时受阻时也可离开，重试后只结算一次。

用相同的八人无窗口驱动在 Mac mini 对比新旧版本。8 号只发送游戏的退出通知，等其余七人看到离开后再关闭连接。旧版第一个观察者等了 6 秒仍未收到通知。新版这次实测 28 毫秒内七人都收到，8 号补位后八人顺利过夜。这个读数来自单次局域网对照。两种通知都未送达时仍需等待连接超时。新版四人与八人原版窗口各运行两轮，四轮均在客户端脚本结束后一秒内观察到在线人数归零。

### 服务端占用与回归

**资源采样**　八个原版图形窗口满员期间，按最近一次服务端在线状态筛选 Mac mini 上约每秒一次的 `ps` 读数，共 19 个样本。服务端进程 RSS 中位数 141.6 MiB，采样最高 142.8 MiB。CPU 中位数 6.0%，采样最高 39.0%。仅覆盖此次短时会话，未计客户端，也不能据此推算长时间运行的内存上限。

**回归**　引擎 300/300、LAN 226/226、管理器 47/47、验收脚本 42/42。解压包在本机常规回环 30/30、模拟弱网 30/30、居民日程 2/2。弱网代理记录丢弃 533 次、重复 698 次、延迟 888 次。回环套件与八人跨机弱网专项分开运行。[SMAPI 专项](smapi-client.md)另有四个模拟 SMAPI 上下文与四个普通连接同服的测试。

## 本地测试包 / Local packages tested

以下摘要仅标识本轮使用的两个压缩包。管理器采用本地临时签名，未通过 Apple 公证。本轮未发布 GitHub Release。

These SHA-256 values identify the local test archives only. The manager is ad hoc signed and has not been notarized. These packages have not been published as a GitHub Release.

| 入口 / Package | SHA-256 |
| --- | --- |
| CLI · arm64 | `26575603966ea1b3c1e89d807c8be3d932641ac52894f79b74d5b24c149bc5e6` |
| Valley Manager 0.4.0 · arm64 | `f02a12cb7aad47f4ad39ca1135a824b738c8a7384dced307a4c905bcebd37431` |

## 单机无窗口长测

在装有本地游戏、.NET 10 SDK 和命令行开发工具的测试 Mac 上，从源码根目录运行。将路径换成已解压的服务端。日常快速检查可改用 `--days 1`，也能用 `--players 4` 复测四人。

```sh
python3 -B tests/ValleyServer.Lan.GameTests/local_capacity.py \
  --server ./dist/ValleyServer-Lan-osx-arm64/start.sh --players 8 --days 112 --impaired
```

脚本在新目录建档，只监听回环地址。它检查抢位、拒绝超员、断线补位、同步起床和离线清理，再安全停服，用同一存档重启并逆序重连。两次停服都校验存档摘要，比较世界 ID、角色住处、背包、钱包和任务等状态。输出目录保留两次日志、测试档与服务端进程资源记录。客户端临时目录会自动清理。

去掉 `--impaired` 可直接走本机 UDP。启用时，转发器为每个来源端口的两个方向分别注入延迟、丢包和重复包，写入 `network.json`。最多 11 个来源端口，包括 8 个玩家、抢位失败者、满员拒绝和补位。服务端仍为八人上限。此项不验证图形界面、真实跨机线路或长期在线内存占用。

另跑 `--days 1 --abrupt` 可模拟满员时所有客户端进程意外退出。测试在一次正常停服重启后，仅终止持有全部模拟玩家套接字的测试子进程。必须先有满员心跳，再看到所有大厅关闭且在线归零，随后对同一个服务端逆序重连，核对角色、住处、交易和库存。此选项与 `--impaired` 分开运行。

### 服务端资源采样

加上 `--days 112 --pace-seconds 10` 可以让每个模拟夜晚之前留出 10 秒在线活动时间。每隔约 5 秒用 macOS 的 `ps` 读取本次服务端子进程的 RSS，`play/samples.jsonl` 每行依次是已运行秒数、常驻内存字节、最近一次心跳人数。停服后 `play/summary.json` 只对满员采样计算内存指标。样本至少 9 个时，比较头尾各三分之一的中位数。CPU 百分比取整个服务端进程的用户态与内核态用时之和除以墙钟时间，100% 表示占满一个核心。样本短或内存上升都不足以单独判断泄漏。

### 旧档恢复与扩容

用停服的独立服测试档演练恢复。角色可以在农场、小屋、木匠店或威利的船坞，人数为 2、4 或 8。下面的路径指向双人姜岛长档，将它换成自己的测试目录。命令只在本机回环地址运行。

```sh
python3 -B tests/ValleyServer.Lan.GameTests/local_migration.py \
  --server ./dist/ValleyServer-Lan-osx-arm64/start.sh \
  --source /path/to/journey/spring/world --players 8 --impaired
```

脚本先复制清单引用的快照并校验摘要。恢复、逐级扩容、开服和登录都使用新目录。它检查每级备份、原有角色和背包，再让所有角色逆序加入，逐人核对入场地图、位置、水壶和其他角色。满员后还要拒绝额外连接，并检查停服存档。去掉 `--impaired` 可使用正常网络。扩容不会自动更新旧水壶容量。

开发分支还在每名玩家的农场地图上核对鸡舍与畜棚的住户数、水井位置、剩余工期和取水状态。可分别用 `well-menu/world/auto-backup` 和 `well-menu/world` 复测施工和完工，先用 `--snapshot-report` 确认自动备份仍是下单时的进度。小屋使用默认出生信息，其他玩家的视角仍需匹配存档位置。

输出含存档副本和日志，仅保存在本机。可用 `--output` 指定一个不存在的目录，避免放在任何农场内。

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

四人复测换一个空目录，把三条命令的人数都改为 4。无窗口复测再换一个空目录，去掉两条客户端命令中的 `--windowed`。长测时两条客户端命令都加 `--days 112`。无窗口重启测试默认从早上 6 点整开始。若停服报告中的 `Calendar.TimeOfDay` 为 630，在重连命令后加 `--resume-time 630`。图形模式固定一夜。旧档扩容长测从未游玩的第一天标准分账测试档开始。不要混用不同组的农场。用 `dotnet run --project tests/ValleyServer.Lan.Tests -c Release -- --capacity` 单独复测退出通知、其他角色保护、抢位丢包和过夜保存重试。

混合复测另开新档，给两条图形客户端命令都加上 `--smapi-installer ~/Downloads/SMAPI-4.5.2-installer.zip`。使用 [SMAPI 4.5.2 官方发布页](https://github.com/Pathoschild/SMAPI/releases/tag/4.5.2)的单层 ZIP 包。脚本核对 SHA-256 后只读取 macOS 组件，在临时目录编译测试模组。不会执行安装器、加载个人模组或更改本机游戏安装。隔离环境关闭在线更新并省略 Steam 平台库，因此 SMAPI 日志中只允许预期的 `Error connecting to Steam.` 错误。

## English

**LAN acceptance passed on 2026-12-25.** All eight slots are playable on standalone build [`01dfc1e`](https://github.com/ZH1ZHI/ValleyServer-macOS/commit/01dfc1e90bb69c3592dee5b0d16eaf41dca00d44). New farms default to four and support 1–8 players. Existing farms retain their roster. See [offline expansion and recovery](player-capacity.md#english).

An Apple Silicon Mac mini with 32 GiB running macOS 15.8.3 hosted the extracted arm64 package. A single M1 Pro MacBook Pro with 16 GiB ran the clients over UDP using game 1.6.15 build 24356. Each graphical process used a separate profile, window and vanilla game loop. A driver kept unfocused windows active, selected characters in pairs, changed maps and controlled movement and sleep through the game. The headless driver used the game's network libraries for controlled slot races and repeated nights.

- **Four and eight vanilla windows** filled both farms. The last player left and reclaimed the same slot while the others stayed online. Everyone walked to a bed, confirmed sleep, checked all wake positions (16 and 64 observations), walked back to the aisle and returned to the farm. Both groups rejoined on day 2 after the host restarted.
- **Four vanilla and four SMAPI windows** filled a separate farm. Slots 2, 4, 6 and 8 used SMAPI 4.5.2 with Roster Overlay 1.0.0. Nine sets of logs confirmed the mod loaded and drew a HUD marker across the first join, slot 8's return and four more joins after restart. All eight slept, checked 64 wake positions and rejoined on day 2. An earlier run timed out in window 4 before the host saw a connection. The driver now waits at least 120 frames and requires a ready title menu in each isolated working directory. The full rerun passed.
- **Four and eight headless clients** raced two requests for the final slot. Exactly one succeeded. A further connection was refused without displacing anyone. After reclaiming a slot and sleeping, all peers verified each other's positions and rejoined in reverse order after restart.
- **An older shared-wallet farm** expanded in two steps using the server bundled with Valley Manager. All eight vanilla windows completed the overnight cycle and rejoined on day 2. This run exercised the embedded executable over SSH. The manager UI was covered by the Swift tests.
- **An impaired LAN run** dropped the first refusal of a contested slot. A redundant notice reached the losing client within six seconds. If both packets are lost the client can still time out. Dropping the eighth player's exit packet kept the slot busy until the normal transport timeout of about 25 seconds. Seven peers saw the departure and the player reclaimed the slot. The test allowed 30 seconds to observe this timeout. After four nights, a lost final exit advanced the game clock to 06:30 before it paused. The save, restarted host and first rejoining client agreed on that time. This separate test forwarder recorded 393 drops, 515 duplicates and 675 delays. The commands above use a direct link.
- **An older split-wallet farm** expanded from two to four to eight players. The previous host opened copies of both backups. Eight headless clients completed 112 nights and 6,272 peer position checks, then rejoined in reverse order on Spring 1, year 2. In all eight completed scenarios the last status and the next ready event matched in all 22 fields other than the event name, including the save revision, time, world ID, roster and wallet. The player positions matched. Each test waited for zero players online.
- **An additional early shutdown on `8ccdf40`** occurred with two slots still online 15 seconds after four windows returned to title. The driver stopped the host before the transport timeout, so this attempt could not establish whether both slots would clear naturally. The host saved revision 90. All four rejoined on day 2 and exited cleanly at revision 101. The world, wallet, players and positions matched. This separate recovery case is excluded from the eight completed scenarios.
- **A separate diagnostic build** saw a game-level type 19 leave notice on all five returns to title in a four-window run including the replacement. The earlier interrupted run did not record the messages. The new host handles a reliable ordered empty departure from its own player as well as transport disconnects, releasing the slot only once. A blocked overnight save can retry and settle once while a player exits.
- **A controlled comparison** kept the eighth client's socket open after sending the game leave message. The first observer on the older host timed out after six seconds. On the updated host, all seven peers saw the departure within 28 ms in this run. The eighth player reclaimed the slot and everyone slept. This single LAN observation provides no latency guarantee. Losing both notices still requires the transport timeout. In both visits with four and eight vanilla windows, the host reported zero online within one second of the client driver completing.
- **A blocked exit for beds 6 and 8** surfaced during graphical testing. The corrected layout for five to eight players keeps two aisles open and fixes the west-wall wake position when the client sends no landing update. Use a new farm or expand a copy of the earlier two- or four-player backup if you tested an intermediate build with the old five- to eight-bed layout.
- **Host measurements** used 19 samples of the server process at roughly one-second intervals with eight vanilla windows online. Median RSS was 141.6 MiB and the highest sample was 142.8 MiB. Median CPU was 6.0% and the highest sample was 39.0%. These short observations exclude the clients and do not bound long-term usage.
- **Regression** passed 300 engine, 226 LAN, 47 manager and 42 acceptance-driver tests. The package passed 30 ordinary and 30 impaired loopback cases plus two NPC schedule cases. The impaired loopback tests recorded 533 drops, 698 duplicates and 888 delays. Fault injection ran separately from the eight-player LAN sessions. [SMAPI tests](smapi-client.md#english) also exercised four simulated mod contexts alongside four regular clients.

To reproduce, use a disposable day-one farm. The tests advance and save the world. Replace the example host IP in the commands above. Run the first line from the extracted package and the second from the repository on a Mac with the game, .NET 10 SDK, Clang and Rosetta for x64 game components. Wait for zero players online, then safely stop and restart the host using the same directory before the third command. For four players, use a fresh directory and set all three counts to 4. For headless tests, use another fresh directory and omit `--windowed` on both client runs. Add `--days 112` to both for a full year. A headless restart expects 06:00 by default. If the saved `Calendar.TimeOfDay` is 630, add `--resume-time 630` to the resume command. Graphical runs cover one night. Use `dotnet run --project tests/ValleyServer.Lan.Tests -c Release -- --capacity` for isolated checks of departure messages, unaffected peers, lost slot refusals and retries during overnight saves.

For a mixed run, use a fresh farm and add `--smapi-installer ~/Downloads/SMAPI-4.5.2-installer.zip` to both graphical client commands. Use the single ZIP from the [official SMAPI 4.5.2 release](https://github.com/Pathoschild/SMAPI/releases/tag/4.5.2). The driver verifies its SHA-256, reads the macOS payload and builds the HUD test mod in temporary directories. It leaves the original game and personal mods untouched and never runs the installer. These isolated profiles disable online updates and omit Steam platform libraries. The only permitted SMAPI log error is the expected `Error connecting to Steam.`.

**范围 / Scope**　未验证八台独立设备、Steam 邀请、FRP 公网链路、长时间挂机或任意第三方模组组合。Eight physical client devices, Steam invites, public FRP links, long-term uptime and arbitrary third-party mod combinations remain untested.

### Single-Mac headless soak

Use the [local command](#单机无窗口长测) from a source checkout on a test Mac with an installed game, .NET 10 SDK and command line developer tools. Point `--server` at the extracted release. Set `--days 1` for a quick check or `--players 4` for a smaller roster.

The runner creates a fresh farm, binds only to loopback, exercises slot contention, excess join denial, replacement and synchronized mornings, and waits for all lobbies to close. It restarts the same farm and rejoins in reverse order. It checks both saved generations and compares the world ID, homes, inventories, wallet and progression. The output directory retains the farm, logs and host process usage. The staged clients are temporary.

Omit `--impaired` for direct UDP. With faults enabled, the relay records delays, losses and duplicates by source port and direction in `network.json`. Up to eleven source ports cover eight players, a failed claim, a full-farm denial and a reconnect. Capacity remains eight. These accelerated checks leave graphical play, real networks and long-term memory use to separate tests.

Run `--days 1 --abrupt` separately to terminate the disposable client process with the farm full. The runner checks a full heartbeat followed by closed lobbies and zero online players, then reconnects to the same running host. Introduction order may change after timeouts. Each expected player ID must occur exactly once and match the ID in its associated root.

With `--pace-seconds 10`, each simulated night includes ten seconds of connected time. On macOS, `play/samples.jsonl` records elapsed seconds, resident bytes and the latest online count approximately every five seconds. The summary compares the first and last thirds of full-roster samples when at least nine exist. CPU uses the whole server process lifetime, with 100% equivalent to one core. No client or compiler usage is included.

### Rehearse a restored farm

Run the `local_migration.py` command above with a stopped 2, 4 or 8 player test farm. Players can resume on the farm, in the cabin, at the carpenter’s shop or in the boat tunnel. The script copies only the referenced generations and checks their digests. It restores into a new folder, verifies a backup for each expansion step and reconnects the entire roster in reverse order on loopback. It checks each farm map for animal home rosters, well locations, remaining construction time and water availability. A cabin uses the default home spawn for the returning player. Peers must still see the saved position. It compares each arrival, peer position and watering can with the saved roles, tests an extra connection and verifies the stopped farm. Omit `--impaired` for a regular run. Keep the output private. It includes copies of the farm.

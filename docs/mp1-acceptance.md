# MP-1 · 四人与八人联机验收

[English](#english) · [Issue #6](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/6) · [新建、扩容与回退](player-capacity.md)

**2026-12-25，局域网验收通过。** 独立服 `cfa9dde` 的八个位置都能由玩家使用。新建默认四人，可选 1–8 人。打开旧档保留原人数。要给两人或四人档增加角色，先安全停服，再按 2 → 4 → 8 逐级备份扩容。

## 实测环境

Mac mini（Apple Silicon，32 GiB，macOS 15.8.3）运行解压包中的 arm64 服务端。另一台 M1 Pro MacBook Pro（16 GiB）通过局域网 UDP 直连，使用本机游戏 1.6.15 build 24356。每轮使用独立测试档。服务端无需 Steam、游戏文件或 SMAPI。

图形测试在一台 Mac 上并行启动多个独立进程，各自运行游戏的原版程序集、窗口、渲染循环和网络客户端。脚本在隔离的用户目录中关闭失焦暂停，驱动选角菜单、切图、移动和睡觉对话。无窗口测试使用游戏的网络库，可精确控制抢位、额外连接和连续结算。两类测试均未使用 Steam 账号。

## 结果

| 客户端 | 操作与观察 | 首次停服 → 重启复测后停服的存档修订号 |
| --- | --- | --- |
| 原版图形 4/4 | 成对选角，4 → 3 → 4，四人步行进床并确认睡觉，16 次醒来位置核对，返回农场，重进第 2 天 | 87 → 98 |
| 原版图形 8/8 | 成对选角，8 → 7 → 8，八人各自步行进床并确认睡觉，64 次醒来位置核对，全部走回过道，返回农场，重进第 2 天 | 170 → 194 |
| 无窗口 4/4 | 两人抢最后一位仅一人成功，拒绝第 5 个连接。释放并补位，过夜后核对 12 个同伴位置，重启逆序登录 | 29 → 37 |
| 无窗口 8/8 | 同样的抢位与补位，拒绝第 9 个连接，原有玩家继续在线。过夜后核对 56 个同伴位置，重启逆序登录 | 53 → 69 |
| 从旧版分账档扩至 8/8，无窗口 | 每级备份都能用旧版打开副本。连续结算 112 夜，核对 6,272 个同伴位置，逆序登录时为第二年春 1 日 | 2053 → 2069 |

每次重启都加载了上次停服的修订号。核对世界 ID、角色与位置、钱包，并确认所有人离开后在线数归零。图形窗口还各自检查了背包中的 10 个木材。扩容专项另行比较共享与分账档中的背包、日历、余额和世界进度。拒绝占用中、跳级、床位或通道受阻、当前快照损坏以及世界 ID 不符的请求。解压包的 `start.sh` 也已用含空格的路径验证新建与重启。

**实测发现的缺陷**　早期八人布局让 6、8 号床的角色无法走回过道。修复后，五至八人布局预留两条过道，还修正了缺少起床位置更新时靠西墙床位的落点。一至四人布局保持不变。若用过修复前的五至八人开发测试档，请新建测试档，或用原两人、四人备份的副本重新扩容。

**资源采样**　八个原版图形窗口满员期间，按最近一次服务端在线状态筛选 Mac mini 上约每秒一次的 `ps` 读数，共 21 个样本。服务端进程 RSS 中位数 136.2 MiB，采样最高 136.5 MiB。CPU 中位数 4.9%，采样最高 49.2%。仅覆盖此次短时会话，未计客户端，也不能据此推算长时间运行的内存上限。

**回归**　引擎 300/300、LAN 223/223、管理器 47/47。解压包在本机常规回环 30/30、模拟弱网 30/30、居民日程 2/2。弱网代理记录丢弃 534 次、重复 701 次、延迟 896 次。弱网套件与八人跨机测试分开运行。[SMAPI 专项](smapi-client.md)另有四个模拟 SMAPI 上下文与四个普通连接同服的测试。

## 复测方法

只用全新的临时农场，测试会推进日期并改写存档。开服机在独立包目录运行首条命令，替换为自己的局域网地址。测试机在仓库根目录执行第二条命令，需要 macOS、游戏本体、.NET 10 SDK、Clang 和运行游戏 x64 组件所需的 Rosetta。等待退出后安全停服，再用同一条命令启动同一农场，执行第三条命令。

```sh
# Host
./start.sh --data ./mp1-gui-8 --bind 192.168.1.20 --port 24642 --new-players 8

# Client
python3 -B tests/ValleyServer.Lan.GameTests/capacity.py --address 192.168.1.20 --port 24642 --players 8 --windowed

# Client, after restarting the same host and save
python3 -B tests/ValleyServer.Lan.GameTests/capacity.py --address 192.168.1.20 --port 24642 --players 8 --windowed --resume
```

四人复测换一个空目录，把三条命令的人数都改为 4。无窗口复测再换一个空目录，去掉两条客户端命令中的 `--windowed`。长测时两条客户端命令都加 `--days 112`。图形模式固定一夜。旧档扩容长测从未游玩的第一天标准分账测试档开始。不要混用不同组的农场。

## English

**LAN acceptance passed on 2026-12-25.** All eight slots are playable on standalone build `cfa9dde`. New farms default to four and support 1–8 players. Existing farms retain their roster. See [offline expansion and recovery](player-capacity.md#english).

An Apple Silicon Mac mini with 32 GiB running macOS 15.8.3 hosted the extracted arm64 package. A single M1 Pro MacBook Pro with 16 GiB ran the clients over UDP using game 1.6.15 build 24356. Each graphical process used a separate profile, window and vanilla game loop. A driver kept unfocused windows active, selected characters in pairs, changed maps and controlled movement and sleep through the game. The headless driver used the game's network libraries for controlled slot races and repeated nights.

- **Four and eight vanilla windows** filled both farms. The last player left and reclaimed the same slot while the others stayed online. Everyone walked to a bed, confirmed sleep, checked all wake positions (16 and 64 observations), walked back to the aisle and returned to the farm. Both groups rejoined on day 2 after the host restarted.
- **Four and eight headless clients** raced two requests for the final slot. Exactly one succeeded. A further connection was refused without displacing anyone. After reclaiming a slot and sleeping, all peers verified each other's positions and rejoined in reverse order after restart.
- **An older split-wallet farm** expanded from two to four to eight players. The previous host opened copies of both backups. Eight headless clients completed 112 nights and 6,272 peer position checks, then rejoined in reverse order on Spring 1, year 2. Each restart loaded the exact previous shutdown revision. The world ID, player positions and wallet matched. All runs ended with zero players online.
- **A blocked exit for beds 6 and 8** surfaced during graphical testing. The corrected layout for five to eight players keeps two aisles open and fixes the west-wall wake position when the client sends no landing update. Use a new farm or expand a copy of the earlier two- or four-player backup if you tested an intermediate build with the old five- to eight-bed layout.
- **Host measurements** used 21 samples of the server process at roughly one-second intervals with eight vanilla windows online. Median RSS was 136.2 MiB and the highest sample was 136.5 MiB. Median CPU was 4.9% and the highest sample was 49.2%. These short observations exclude the clients and do not bound long-term usage.
- **Regression** passed 300 engine, 223 LAN and 47 manager tests. The package passed 30 ordinary and 30 impaired loopback cases plus two NPC schedule cases. Fault injection ran separately from the eight-player LAN sessions. [SMAPI tests](smapi-client.md#english) also exercised four simulated mod contexts alongside four regular clients.

To reproduce, use a disposable day-one farm. The tests advance and save the world. Replace the example host IP in the commands above. Run the first line from the extracted package and the second from the repository on a Mac with the game, .NET 10 SDK, Clang and Rosetta for x64 game components. Stop and restart the host safely using the same directory before the third command. For four players, use a fresh directory and set all three counts to 4. For headless tests, use another fresh directory and omit `--windowed` on both client runs. Add `--days 112` to both for a full year. Graphical runs cover one night.

**范围 / Scope**　未验证八台独立设备、Steam 邀请、FRP 公网链路、长时间挂机或任意第三方模组组合。Eight physical client devices, Steam invites, public FRP links, long-term uptime and arbitrary third-party mod combinations remain untested.

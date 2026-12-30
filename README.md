# ValleyServer for macOS · 星露谷物语 macOS 服务端

**Apple Silicon · Stardew Valley 1.6.15 · UDP 24642 · 测试中 / In testing**

[简体中文](#简体中文) · [English](#english) · [联机验收记录 / Test results](docs/lan-acceptance.md)

## 简体中文

**[下载独立服 Alpha 1 · 30.5 MB](https://github.com/ZH1ZHI/ValleyServer-macOS/releases/download/lan-v0.1.0-alpha.1/ValleyServer-Lan-2af24e3-osx-arm64.zip)** · [SHA-256](https://github.com/ZH1ZHI/ValleyServer-macOS/releases/download/lan-v0.1.0-alpha.1/ValleyServer-Lan-2af24e3-osx-arm64.zip.sha256) · [发布说明](https://github.com/ZH1ZHI/ValleyServer-macOS/releases/tag/lan-v0.1.0-alpha.1) · [测试反馈](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/new)

开服请解压上面的 ZIP，双击包内的 `启动独立服.command`。根目录的 `start.sh` 属于游戏依赖版。Alpha 1 仅含命令行独立服，新档默认四人，适合可信局域网。未通过 Apple 公证，如被拦截请保留安全设置并反馈提示。

[Alpha 1 的玩法](https://github.com/ZH1ZHI/ValleyServer-macOS/blob/2af24e3/docs/p1-gameplay.md#zh)包括柜台建造、购买和命名动物、放牧与蓄力农具。下方构建步骤和功能描述对应当前源码。测试前请阅读[验收清单](docs/lan-acceptance.md#alpha-1)。

两版都在 Apple Silicon Mac 上运行，开服无需挂游戏窗口、登录 Steam 或运行 Docker。玩家用原版《星露谷物语》1.6.15，在 **合作 → 加入局域网游戏** 中输入服务器地址。

| 选择版本 | 开服机需要什么 | 启动方式 | 默认存档 |
| --- | --- | --- | --- |
| [独立联机测试版](#独立联机测试版) | 无需安装游戏，适合新建 1–8 人示例农场 | 解压独立包，运行 `启动独立服.command` 或 `./start.sh` | `lan-data/` |
| [游戏依赖版](#游戏依赖版) | 自己持有的 Mac 版游戏文件，适合继续运行已有的 ValleyServer 农场 | [下载 3.1.1 ARM64 包](packages/ValleyServer-3.1.1-macos-arm64.zip)，解压后运行 `启动服务器.command` 或 `./start.sh` | `saves/` |

**两版存档不互通。** 两版默认都使用 UDP 24642，切换版本前请先停服。IP 直连不验证 Steam 身份，请仅在可信网络中开放。

### 独立联机测试版

**可选图形界面**　[Valley Manager 本机预览版](macOS/README.md)可从菜单栏启停农场、复制地址，关窗后仍能联机。主窗口展示角色位置、钱包、日期、天气与存档进度。可同时管理多个独立服农场，批量停服时可逐个核对保存结果。支持在线立即保存、查看存档占用、停服后备份和恢复到新目录。可在仓库根目录执行 `./macOS/build-app.sh` 构建。命令行与 SSH 部署保持独立。

独立服使用自己的世界规则和存档。新农场支持 50 种播种配置、8 种果树、温室、三级鸡舍和畜棚、9 类动物、白天放牧与傍晚回舍、11 种机器和 120 层共享矿井。参见 [P1 玩法与指令](docs/p1-gameplay.md#zh)，包括各类材料来源、建造费用和旧档升级步骤。可用原版菜单购买木石、草籽、干草、奶桶和剪刀，在农场铺草，在舍内直接喂食、抚摸、拾蛋、挤奶和剪毛。可在木匠柜台新建或升级鸡舍、畜棚，在牧场柜台选购动物、选舍并命名。原有聊天指令仍可用。开发分支新增[矿井追击和救援](docs/mine-combat.md)、可选的畜棚繁殖、鸡舍孵化和可供全员补水的水井。在大型或豪华鸡舍中可用鸡蛋或鸭蛋孵化幼崽，输入 `!help coop` 查看方法。这些功能尚未包含在 Alpha 1 里。齐豆任务和完整剧情仍未开放。

普通农场有 31 个常驻点、21 个[季节采集点](docs/fresh-farm.md)和 36 格普通箱。玩家可以在 27 个非矿层场景间移动，遇见 11 名[室内居民](docs/resident-schedule.md)，与居民[对话、过生日、赠礼并用 `!friends` 查看好感](docs/resident-interactions.md)，在[店铺和旅行货车](docs/retail.md)购买部分商品，用竹鱼竿钓 19 种鱼，以及共同耕作、出货和过夜。旧档保留已有采集点和箱子容量，暂不支持原版存档导入。

游戏里在公共聊天输入 `!help` 查看指令分类，用 `!help ranch` 查看牧场用法，用 `!where` 确认脚下的地图格坐标。`!today` 和 `!tomorrow` 查天气与日程，`!shops` 查营业时间，`!find 皮埃尔` 查居民位置和店门坐标，`!me` 查个人状态。回复只发给自己。

**任务与订单（测试中）**　原版任务日志可查看进行中的任务和团队进度。聊天框输入 `!quest` 查看个人任务，`!order` 查看团队订单。支持木材交付、作物收获、钓鱼和矿井战斗。队友寄来的物资次日送达，可点击小屋右侧的邮箱或使用 `!mail` 收取。限时、领奖和寄件规则见[任务指南](docs/task-board.md#zh)。

**客户端模组（实验性）**　已实测四个原版窗口与四个 SMAPI 4.5.2 窗口同时加入独立服。仅限不改变联机数据的本地功能。服务端不加载模组，也不转发模组消息。见[混合联机测试和限制](docs/smapi-client.md)。

**快速试场景**　解压后双击 `启动场景测试.command`，在游戏里连接 `127.0.0.1`。首次创建的独立测试档位于 `scene-test-data/`，春季第 2 天 12:30 从杂货店门外开始。四名玩家各有 100g。普通启动器仍使用 `lan-data/`。两个启动器默认共用一个端口，请先停服再切换。[测试路线与已知限制](docs/scene-testing.md)

**普通农场的出行限制**　新建农场默认锁定社区中心、沙漠和姜岛南部。未解锁时会收到私聊提示，角色留在原地图。春 5 日起，非雨天 08:00–13:00 从巴士站步行进镇可触发社区中心开场，完成后全队可进入。查看工艺室卷轴，次日到法师塔学习识读，就可以在原版菜单[提交献祭](docs/transport.md)。标准材料包都有至少一组可取得的组合。部分物品要等周五或周日的旅行货车，进度可跨多个游戏年。新建场景测试档能直接试走三条路线。补图和重开旧档不会自动解锁，完成四个收集包后交齐金库四笔款项，过夜修好巴士。乘车去沙漠 500g，返程免费。修复六个房间后到鱼店后门，捐齐三项修船材料并过夜，开航后去姜岛 1,000g，返程免费。[访问条件与复测](docs/travel-access.md)

**已有独立包**　将下载的独立服 ZIP 完整解压到可写目录，即可选择下方的启动方式。仓库 `packages/` 中的 3.1.1 是游戏依赖版。

**从源码构建**　在装有 .NET 10 SDK 和 Xcode 命令行工具的 Apple Silicon Mac 上，从仓库根目录运行以下命令。首次构建从 NuGet 还原运行时。打包前脚本用 `otool` 检查原生库是否依赖构建机的本地文件。

```sh
./scripts/build-lan.sh
(cd dist && shasum -a 256 -c ValleyServer-Lan-osx-arm64.zip.sha256)
```

将 `dist/ValleyServer-Lan-osx-arm64.zip` 复制到开服 Mac 并完整解压。包内自带 .NET 10 运行时，开服机无需安装 SDK。只想从源码本机试玩，也可以在仓库根目录直接运行 `dotnet run --project src/ValleyServer.Lan -c Release -- --data ./lan-data`。

**从解压目录启动**

- **同机试玩**　双击 `启动独立服.command`。看到 `UDP 127.0.0.1:24642` 后，在同一台 Mac 的游戏里输入 `127.0.0.1`。新世界默认有四个角色，其他设备无法通过这个地址加入。
- **另一台 Mac 开服**　在解压目录打开终端，把下方示例地址换成开服 Mac 的私网 IPv4 地址。启动后，同一子网内的玩家在游戏里输入这个地址。

```sh
./启动独立服.command --bind 192.168.1.20 --new-players 4 --data ./lan-four
```

这条命令把农场保存在 `lan-four/`。续玩时用同一条命令。新建世界时可用 `--new-players` 选择 1–8 人，默认四人共用钱包，添加 `--new-wallet separate` 可分账。已有世界沿用存档中的人数和钱包设置。两人档和四人档可在停服后[备份并扩容](docs/player-capacity.md)。

**停服和备份**　用 [快照报告](docs/snapshot-history.md) 只读检查存档占用。按 Ctrl+C，等到出现 `Shutdown saved revision` 后再复制整个存档目录。请保留 `current.json` 及配套快照。如果只剩快照缺少清单，服务端会停止启动，请从同一份备份恢复。

[独立服参数与玩法](src/ValleyServer.Lan/README.md) · [四人跨机测试步骤](docs/lan-acceptance.md#可选四人跨机测试) · [引擎路线图](docs/implementation-roadmap.md)

### 游戏依赖版

1. 完整解压 [ValleyServer 3.1.1 ARM64](packages/ValleyServer-3.1.1-macos-arm64.zip)，包内自带 .NET 10 运行时。在解压目录双击 `启动服务器.command`，或运行 `./start.sh`。
2. 首次启动时，启动器会搜索 Steam 游戏库、`~/Applications` 和 `/Applications`，将匹配的 Mac 版游戏复制到 `runtime/`。找不到时，选择包含 `Contents/` 的游戏目录。通过 SSH 运行时可按提示输入路径。
3. 输入 `n` 新建农场，或输入已有存档的序号。看到 `Server is ready` 后保持窗口开启。同机玩家连接 `127.0.0.1`，局域网玩家连接开服 Mac 的私网 IPv4 地址。
4. 输入 `status` 查看在线玩家，输入 `stop` 保存并停服。升级前备份 `config.json` 和 `saves/`。迁移到另一台自用的 Apple Silicon Mac 时，可在停服后连同 `runtime/` 一起复制整个目录。

<details>
<summary>游戏路径、源码构建与 FRP</summary>

后续启动会复用 `runtime/`。Steam 更新不会同步到这个副本。服务端会检查游戏程序集版本，当前适配 `1.6.15.24356`。更新游戏后，请先确认兼容性并备份存档。

- 用 `VALLEY_GAME_PATH="/absolute/path/to/Stardew Valley" ./start.sh` 直接读取现有游戏，跳过复制。该设置优先于 `runtime/`。旧版平铺目录仍可使用，DLL 和 `liblwjgl_lz4.dylib` 位于 `runtime/`，资源位于 `runtime/Content/`。游戏资源在其他目录时可指定 `VALLEY_CONTENT_PATH`。
- 仅供本机使用时可运行 `VALLEY_BIND_ADDRESS=127.0.0.1 ./start.sh`。可用 `VALLEY_CONFIG_PATH` 和 `VALLEY_SAVES_PATH` 指定配置与存档位置，建议使用绝对路径。
- 从源码构建需要 .NET 10 SDK、Python 3 及匹配的游戏程序集。在仓库根目录运行 `./scripts/build.sh`，解压 `dist/ValleyServer-macos-arm64.zip`，从解压目录启动。
- **FRP 尚未实测。** 当 `frpc` 与游戏依赖版运行在同一台 Mac 时，可配置 UDP 代理，设置 `localIP = "127.0.0.1"`、`localPort = 24642` 和 `remotePort = 24642`。在 `frps` 端仅允许可信来源访问 UDP 24642，玩家填写 `frps` 的地址。

</details>

### 验证范围

[第六项验收报告](docs/stage-6-report.md)记录了两台 Mac 的库存争抢、订单重试与存档核对。[第七、八项报告](docs/mine-combat.md)记录了双人下矿、争抢最后一击、拾取和重启复验。[Issue #2](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/2) 的 8 项验收已完成。[交通测试](docs/transport.md)从备好材料的存档开始。[普通新档](docs/fresh-farm.md)已通过双人无窗口回环，完整双机图形实测仍在 [Issue #5](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/5) 跟踪。

需要断线后重试时，可在柜台用带唯一订单号的命令，如 `!buy 472 1 spring-001`。普通菜单没有跨连接订单号，重连后请先核对背包和余额。

| 截至 2026-12-26 | 已验证 |
| --- | --- |
| [牧场交互双机验收](docs/ranch-lan-verification.md) | 两台 Mac 各通过引擎 329/329、LAN 252/252。跨机 48/48，居民日程 2/2。双人普通新档第 57 天收到首枚鸡蛋的货款，八人两轮各 112 晚。真人与外网待验收 |
| [牧场交互本机验收](docs/ranch-verification.md) | 普通回环与模拟弱网各 48/48。最新版 Python 验收工具 52/52，含[双人开荒分段命令](docs/lan-acceptance.md#双机从零建鸡舍) |
| [P1 玩法验收](docs/p1-verification.md) | 14 个专项分别通过常规回环、模拟弱网和 Mac mini 跨机复测。双人新档建成鸡舍并出售首枚鸡蛋。另一份[双人开荒档](docs/evidence/p1-island.json)完成六室、修船和姜岛往返。八个无窗口客户端连续过夜 112 次，逆序重连后仅修订号变化 |
| P1 基线自动化测试 | 两台 Mac 各通过引擎 326/326、LAN 245/245。管理器 47/47、验收脚本 48/48。解压包常规回环 42/42、模拟弱网 42/42、居民日程 2/2。Mac mini 跨机 44 项均有通过记录，含修船复测 |
| [MP-1 四人与八人验收](docs/mp1-acceptance.md) | Mac mini 开服，另一台 Mac 分别运行 4 个和 8 个原版图形窗口，实测满员、补位、切图、过夜和重启。旧档扩至八人后，八个无窗口客户端连续过夜 112 次并逆序重连 |
| 独立版场景测试 | [8 个单窗口用例和 1 个双窗口用例通过](docs/scene-testing.md)，含新增 14 处往返、9 位 NPC 对话和两种种子跨重启购买 |
| 独立版双机联测 | [Mac mini 验收报告](docs/lan-acceptance.md)记录了 11 项无窗口联机和 5 项图形联机。两份 #3 测试档分别正常启动、补图重启，存档字段均保持一致 |
| 游戏依赖版 | M1 Pro 上原版客户端同机加入、保存、重启、同一角色重连 |

[Mac mini 跨机复测](docs/mac-mini-scenes.md)另有 11 项图形用例通过，含双窗口同店购买、连续切图和意外断线重连。八台独立玩家设备、真实公网弱网、长时间运行、Intel Mac、其他游戏版本及游戏依赖版的第三方模组兼容性仍待验证。两个测试包均未经 Apple 公证。

## English

**[Download standalone Alpha 1 · 30.5 MB](https://github.com/ZH1ZHI/ValleyServer-macOS/releases/download/lan-v0.1.0-alpha.1/ValleyServer-Lan-2af24e3-osx-arm64.zip)** · [SHA-256](https://github.com/ZH1ZHI/ValleyServer-macOS/releases/download/lan-v0.1.0-alpha.1/ValleyServer-Lan-2af24e3-osx-arm64.zip.sha256) · [Release notes](https://github.com/ZH1ZHI/ValleyServer-macOS/releases/tag/lan-v0.1.0-alpha.1) · [Report a result](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/new)

Extract the ZIP above and open `启动独立服.command` inside it. The repository's root `start.sh` runs the game-dependent edition. Alpha 1 includes the CLI only. Start on a trusted LAN with a fresh farm (four slots by default). This build is not notarized. If macOS blocks it, leave security settings in place and report the warning.

[Alpha 1 gameplay](https://github.com/ZH1ZHI/ValleyServer-macOS/blob/2af24e3/docs/p1-gameplay.md#en) includes construction and livestock menus, naming, grazing and charged tools. The build instructions and feature list below describe the checked-out source. See the [test checklist](docs/lan-acceptance.md#alpha-1).

Host a farm on Apple Silicon without keeping a game window open, signing in to Steam or running Docker. Players use the unmodified Stardew Valley 1.6.15 client and enter the server address under **Co-op → Join LAN Game**.

| Edition | Host requirements | Launcher in the extracted ZIP | Default saves |
| --- | --- | --- | --- |
| [Standalone LAN preview](#standalone-lan-preview) | No game installation. Start a sample farm for 1–8 players. | `启动独立服.command` or `./start.sh` | `lan-data/` |
| [Game-dependent server](#game-dependent-server) | Your own Mac game files. Choose this to continue an existing ValleyServer farm. | [Download 3.1.1 for ARM64](packages/ValleyServer-3.1.1-macos-arm64.zip) and run `启动服务器.command` or `./start.sh` | `saves/` |

**The two editions use incompatible save formats.** Both default to UDP 24642. Stop one before starting the other on the same port. Direct IP connections do not verify Steam identities. Use a trusted network.

### Standalone LAN preview

**Optional desktop manager**　[Valley Manager](macOS/README.md#english) is a local SwiftUI preview. Run multiple standalone farms concurrently and check each save when stopping them together. Save while players are online, check storage usage, back up stopped farms and restore to new folders. Start or stop each farm and copy its address from the menu bar. Close the window to keep hosting, then reopen it to see players, locations, balances, weather and save progress. Run `./macOS/build-app.sh` from the repository root to build it. Existing CLI and SSH deployments work independently.

The standalone host uses its own world rules and save format. New farms include 50 planting profiles, eight fruit trees, the greenhouse, three tiers of coops and barns, nine animal types, plantable grass, daytime grazing and evening returns, 11 machines and 120 shared mine floors. See the [P1 guide](docs/p1-gameplay.md#en) for supplies, building costs, commands and upgrades. Use the vanilla menus for building materials, hay, the Milk Pail and Shears. Feed, pet, pick up eggs, milk and shear directly. Build and upgrade coops and barns at the carpenter’s counter. Buy, place and name animals at the ranch. Chat commands remain available. The development branch adds [mine pursuit and rescue](docs/mine-combat.md), opt-in barn births, coop incubation and shared wells. Use chicken or duck eggs in a Big or Deluxe Coop and type `!help coop` for instructions. Alpha 1 predates these features. Qi's bean quest and the full story are still pending.

New worlds have 31 year-round and 21 [seasonal forage sites](docs/fresh-farm.md), 36-slot chests and 27 locations outside the mine floors. Players can [meet eleven indoor residents](docs/resident-schedule.md#english), [talk, give birthday gifts and check friendships with `!friends`](docs/resident-interactions.md#english), [shop for selected goods](docs/retail.md), catch 19 fish species with a Bamboo Pole, tend crops, ship goods and sleep together. Existing saves keep their sites and chest sizes. Vanilla save imports are unsupported.

Type `!help` in game chat to see the command topics, `!help ranch` for ranch examples and `!where` for your current map tile. Check weather and events with `!today` or `!tomorrow`, counter hours with `!shops`, resident locations and entrances with `!find Pierre`, and personal stats with `!me`. Only you receive the replies.

**Quests and orders (experimental)** — Track active tasks in the vanilla journal. Use `!quest` for personal work or `!order` for team deliveries, harvesting, fishing and mine combat. Collect next-day parcels at the cabin mailbox or with `!mail`. See the [task guide](docs/task-board.md#en) for deadlines, rewards and mailing instructions.

**Client mods (experimental)** — Four vanilla and four SMAPI 4.5.2 windows joined the same standalone farm in testing. Support is limited to client-only changes that preserve the vanilla protocol. The host does not load mods or relay their messages. See [tested combinations and limits](docs/smapi-client.md#english).

**Try the new locations** by running `启动场景测试.command` and joining `127.0.0.1`. A new practice world in `scene-test-data/` starts outside the general store on Spring 2 at 12:30 with four separate 100g purses. The usual launcher still uses `lan-data/`. Stop one before starting the other. To add missing maps to a backup copy of an older standalone world, start with `./启动独立服.command --data ./farm-copy --extend-maps`. [Scene notes](docs/scene-testing.md#english)

**Travel on regular farms** starts with the Community Center, Desert and Island South locked. A private message explains a denied trip and the player stays on the original map. From Spring 5, walking into Town from the Bus Stop between 8 AM and 1 PM on a non-rainy day can trigger the introduction. Completing it opens the Community Center for the team. Inspect the Crafts Room scroll and visit the Wizard the next day to [contribute items](docs/transport.md). All standard material bundles have an obtainable combination. Some depend on the Friday and Sunday traveling cart and may take several game years. New practice worlds allow all three test routes. Restarting an older world or adding missing maps keeps its access rules. Complete four bundles, pay all four Vault installments and sleep to restore the bus. The desert trip costs 500g with a free return. After all six rooms are restored, use the back door in the Fish Shop, supply all three repairs and sleep. A trip to Ginger Island costs 1,000g with a free return. [Tests and limitations](docs/travel-access.md#english)

If you **already have the standalone ZIP**, extract the downloaded standalone archive to a writable folder and skip to the launch options below. The 3.1.1 ZIP in `packages/` is the game-dependent edition.

To **build from source**, run these commands from the repository root on an Apple Silicon Mac with the .NET 10 SDK and Xcode Command Line Tools. The build restores the runtime from NuGet and checks native dependencies with `otool` before creating the ZIP.

```sh
./scripts/build-lan.sh
(cd dist && shasum -a 256 -c ValleyServer-Lan-osx-arm64.zip.sha256)
```

Copy `dist/ValleyServer-Lan-osx-arm64.zip` to the host and extract it fully. The ZIP includes the .NET 10 runtime, so the host does not need the SDK. For a quick local trial from source, run `dotnet run --project src/ValleyServer.Lan -c Release -- --data ./lan-data` from the repository root.

**Launch from the extracted folder**

- To **play on the host Mac**, double-click `启动独立服.command`. Wait for `UDP 127.0.0.1:24642`, then join at `127.0.0.1`. This starts a four-player world by default and accepts local connections only.
- To **host on a separate Mac**, open Terminal in the extracted folder. Replace the example IP below with the host Mac’s private IPv4 address. Players on the same subnet join using that address.

```sh
./启动独立服.command --bind 192.168.1.20 --new-players 4 --data ./lan-four
```

This example saves the farm in `lan-four/`. Run the same command to resume it. For a new world, choose 1–8 slots (default 4) with `--new-players` and add `--new-wallet separate` for individual earnings. The default is a shared wallet. Existing worlds keep their saved player count and wallet settings. See [offline expansion and recovery](docs/player-capacity.md#english) for the 2 → 4 → 8 upgrade path.

Use the [snapshot report](docs/snapshot-history.md#english) to check save sizes. To back up the farm, press Ctrl+C and wait for `Shutdown saved revision`. Copy the entire save directory, including `current.json` and its snapshots. If snapshots remain but the manifest is missing, startup stops. Restore the matching files from the same backup.

[Server options and gameplay](src/ValleyServer.Lan/README.md) · [Two-Mac test procedure](docs/lan-acceptance.md#可选四人跨机测试) · [Engine roadmap](docs/implementation-roadmap.md)

### Game-dependent server

1. Extract [ValleyServer 3.1.1 for ARM64](packages/ValleyServer-3.1.1-macos-arm64.zip), which includes the .NET 10 runtime. In the extracted folder, double-click `启动服务器.command` or run `./start.sh`.
2. On first launch, the importer searches Steam libraries, `~/Applications` and `/Applications`. It copies a matching Mac installation into `runtime/`. If prompted, select the game folder containing `Contents/` or enter its path in an interactive SSH session.
3. Enter `n` to create a farm or select an existing save by number. Wait for `Server is ready` and leave the console open. Join at `127.0.0.1` on the host or use its private IPv4 address from another LAN device.
4. Type `status` to list players and `stop` to save and shut down. Back up `config.json` and `saves/` before upgrading. To move to another Apple Silicon Mac you own, stop the server and copy the entire folder, including `runtime/`.

<details>
<summary>Game paths, building from source and FRP</summary>

Subsequent launches reuse `runtime/`. Steam updates leave that copy unchanged. The server checks for game assembly `1.6.15.24356`. Check compatibility and back up your saves before using a newer game build.

- Run `VALLEY_GAME_PATH="/absolute/path/to/Stardew Valley" ./start.sh` to use an installation directly. This takes precedence over `runtime/` and skips the import. Older flat layouts still work with the DLLs and `liblwjgl_lz4.dylib` in `runtime/` and assets in `runtime/Content/`. Set `VALLEY_CONTENT_PATH` if your assets are elsewhere.
- To accept local connections only, use `VALLEY_BIND_ADDRESS=127.0.0.1 ./start.sh`. For custom configuration and save locations, use absolute paths with `VALLEY_CONFIG_PATH` and `VALLEY_SAVES_PATH`.
- Building from source requires the .NET 10 SDK, Python 3 and the matching game assemblies. Run `./scripts/build.sh` from the repository root, extract `dist/ValleyServer-macos-arm64.zip` and launch from the extracted folder.
- **FRP is untested.** When `frpc` runs on the same Mac as the game-dependent server, configure a UDP proxy with `localIP = "127.0.0.1"`, `localPort = 24642` and `remotePort = 24642`. Restrict UDP 24642 on the `frps` host to trusted sources. Players join using the `frps` address.

</details>

### Verification

The [stage 6 report](docs/stage-6-report.md#english) covers last-unit races, retries and saved balances on two Macs. The [mine report](docs/mine-combat.md#english) covers two players competing for a kill, a shared pickup and a restart. All eight checks in [issue #2](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/2) are complete within the agreed scope. The [travel tests](docs/transport.md) supplied materials. [Issue #5](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/5) tracks the [ordinary farm run](docs/fresh-farm.md#english). The headless run reached the island. The two-Mac graphical check is pending.

At a counter, use a unique order ID such as `!buy 472 1 spring-001` for safe retries. Menu clicks have no persistent request ID. Check your wallet and bag before repeating a purchase after reconnecting.

| As of 2026-12-26 | Verified |
| --- | --- |
| [Two-Mac ranch tests](docs/ranch-lan-verification.md#english) | Each Mac passed 329/329 engine and 252/252 LAN tests. The private network passed 48/48 cases and 2/2 NPC schedule checks. Two players earned their first egg payment on day 57. Eight players completed 112 nights twice. Human and WAN tests remain open. |
| [Local ranch tests](docs/ranch-verification.md#english) | Loopback passed 48/48 cases with and without simulated faults. The current driver passed 52/52 Python tests, including the [step-by-step LAN coop test](docs/lan-acceptance.md#双机从零建鸡舍). |
| [P1 gameplay tests](docs/p1-verification.md#english) | 14 cases passed on loopback, with simulated network faults and on a Mac mini LAN host. Two players built a coop and shipped the first egg. A [separate new farm](docs/evidence/p1-island.json) completed all six rooms, repaired the boat and returned from the island. Eight headless clients completed 112 nights. Only the revision changed on reverse-order rejoin. |
| P1 baseline tests | Each Mac passed 326/326 engine and 245/245 LAN tests. The manager passed 47/47 and the test tools passed 48/48. The extracted package passed 42/42 loopback cases, 42/42 with network faults and 2/2 NPC cases. All 44 LAN cases passed, including the dock retest. |
| [MP-1 four- and eight-player tests](docs/mp1-acceptance.md#english) | A Mac mini hosted groups of four and eight scripted vanilla windows on another Mac. Both groups filled the farm, reclaimed a slot, changed maps, slept and rejoined after restart. Eight headless clients also played 112 nights on an expanded save and rejoined in reverse order. |
| Standalone scene tests | [8 single-window cases and 1 two-window route passed](docs/scene-testing.md#english), including 14 new destinations, 9 NPC dialogues and two seed purchases across a restart |
| Standalone LAN test | The [Mac mini report](docs/lan-acceptance.md) covers 11 headless and five graphical cases. Two copied #3 saves retained all fields across regular startup and a restart with `--extend-maps`. |
| Game-dependent server | On an M1 Pro, a vanilla client joined locally and reconnected with the same farmhand after the server saved and restarted. |

[Mac mini follow-up tests](docs/mac-mini-scenes.md#english) also passed 11 graphical cases, including two simultaneous purchases, map transitions and recovery after an abrupt client exit. Eight separate player devices, real-world WAN impairments, extended uptime, Intel Macs, other game versions and third-party mods on the game-dependent edition remain unverified. Neither test package is notarized by Apple.

## 致谢与许可 · Credits and license

游戏依赖版移植自 [Lixeer/ValleyServer v3.1.1](https://github.com/Lixeer/ValleyServer/tree/v3.1.1)。两个服务端包均不包含游戏本体。《星露谷物语》归 ConcernedApe 所有。

The game-dependent edition is a port of [Lixeer/ValleyServer v3.1.1](https://github.com/Lixeer/ValleyServer/tree/v3.1.1). Neither server package includes the game. Stardew Valley belongs to ConcernedApe.

[Apache License 2.0](LICENSE) · [第三方许可 / Third-party notices](licenses/)

# ValleyServer 独立联机测试版

适用 Apple Silicon Mac。压缩包包含 .NET 10 运行时。服务端不读取游戏安装目录。加入游戏的玩家需使用本机已安装的 1.6.15 客户端。

**[P1 玩法与指令 / Gameplay and commands](../../docs/p1-gameplay.md)** · [中文](../../docs/p1-gameplay.md#zh) · [English](../../docs/p1-gameplay.md#en)

**游戏内帮助 / In-game help** · `!help` 分类 / Topics · `!where` 脚下坐标 / Current tile · `!shops` 营业时间 / Shop hours · `!find 罗宾` 或 `!find Robin` 居民位置 / Resident location

**[任务与订单 / Quests and orders](../../docs/task-board.md)** · `!quest` 个人任务 / Personal · `!order` 团队订单 / Team · `!mail` 邮件 / Mail

普通开服双击 `启动独立服.command` 或运行 `./start.sh`。新档可种植、建造鸡舍和畜棚、饲养动物、加工物品并下到矿井第 120 层。下方场景测试档另存。

建材和牧场物资可从罗宾和玛妮的柜台菜单购买。原版客户端可直接开关动物门、放置干草、抚摸动物、拾蛋、挤奶和剪毛。在罗宾的柜台新建或升级鸡舍、畜棚，在玛妮的柜台购买动物、选舍并命名。用 `!help layout` 查看搬迁和拆除确认。大型、豪华畜棚中，主人可在成年动物的信息页开启繁殖，或用 `!breed ID on/off`。在大型或豪华鸡舍中，手持鸡蛋或鸭蛋使用孵化器，也可以靠近后输入 `!incubate 1` 投入背包第 1 格的蛋。用 `!incubate` 查时间，`!help coop` 查出壳和命名方法。详见[牧场操作](../../docs/p1-gameplay.md#zh)。

**客户端模组（实验性）**　原版可直接加入。使用 SMAPI 时，先只开本地界面类模组，用相同的局域网地址加入。服务端不需要安装 SMAPI，也不支持同步自定义物品、地图或模组消息。遇到异常时，请先用原版复测。

## 想先逛地图、找人对话或买种子？

双击 **启动场景测试.command**，等终端显示 UDP 监听地址。在本机原版游戏中选择「合作 → 加入局域网游戏」，输入 `127.0.0.1`。新测试农场从春 2 日 12:30 开始，四个角色各有 100g，出生在镇上的杂货店门口。存档放在 `scene-test-data/`，后续启动会续玩。两个启动器默认使用同一端口，使用另一个前请先停服。

停服后用 `./启动场景测试.command --farm-report` 检查场景档，用 `./启动场景测试.command --snapshot-report` 检查它的快照。若要核对普通档，改用 `./start.sh` 加相同选项。

- 和店主交谈后，在柜台前打开购买菜单。支持防风草种子 20g、青豆种子 60g。把商品放进背包后结算。也可在柜台前输入 `!buy 472 4` 批量购买，或用 `!sell 24 2` 卖出两个普通防风草。每单限一种物品，可跨多个格子。
- 杂货店另收青豆，第 15 天起售初级肥料。铁匠铺交易铜矿石，鱼店交易鱼饵，购买鱼饵需要钓鱼 2 级。柜台 09:00 开始结算，铁匠铺和牧场 16:00 截止，杂货店和鱼店 17:00 截止。原版菜单可能会显示未接入的商品。
- 有 11 名室内居民，其中 9 名按日期、时段和天气换位，玛妮和罗宾按各自的营业时间到岗。对话和礼物按玩家单独保存，每位居民每天最多收一件，每周两件。若本周已送两件，生日当天可多送一次。用 `!friends` 查看近期生日，`!friends Pierre` 查看自己的好感和建议礼物。`!find 皮埃尔` 会给出当前站位、门外坐标和当天柜台营业时间。
- 在矿洞入口 (18,13) 附近，聊天框发送 `!attack` 可命中练习目标。两次攻击需间隔至少 0.8 秒。目标没有反击或掉落，重启服务后恢复。测试角色已跳过矿洞初次剧情。
- 矿井大厅 (23,9) 的梯子通往第一层。靠近目标会受伤，用锄头击中两次可将其击败，从入口上方的梯子返回。目标状态按游戏日保存，同层玩家通过聊天提示看到受击后的生命值。
- 从 (11,6) 可以下到第二层。战斗层每天一只固定敌人，类型、血量、经验和掉落随楼层变化。用 `!mine` 查状态，在大厅用 `!sword` 和 `!pickaxe` 领取工具。队伍每深入五层解锁一站电梯，最深第 120 层。接触伤害保留 1 HP，死亡和救援流程仍在开发。
- 特殊区域有步行测试入口。从巴士站 (29,16) 向北到沙漠，返回向北走。从海滩 (12,37) 向南到姜岛南部，返回向南走。从镇上 (53,22) 向北到社区中心，返回向南走。

### 交易中断时

站在柜台前，输入 `!buy 472 1 spring-001` 或 `!sell 24 2 sale-001`。为每笔交易选一个新订单号。掉线或提示待保存时，回到同一柜台，使用原角色重发完全相同的命令。已完成的同号交易不会再次结算。菜单和无号命令没有跨连接订单号，重连后先核对余额和背包。待保存期间请避免强制退出。

## 普通农场的出行权限

查看社区中心工艺室卷轴，次日拜访法师后可以提交标准收集包材料。普通新档的 26 个材料包各有一组满足数量和品质要求的组合。动物产品、工匠物品、铱锭和电池组有新的自产途径。一些材料仍依赖旅行货车的轮换。

普通新档默认锁定社区中心、沙漠和姜岛南部。尝试进入时，服务端私聊提示缺少的条件，并让玩家留在上一个有效位置。解锁进度由世界保存。已在目的地内的旧角色仍可以离开。补地图不会授予访问权限。

新建场景测试档自带独立的通行标记。之前创建的无标记存档不会被自动改成测试档。需要保留旧档并体验全部入口时，在解压目录下用新的空目录启动，例如 `./启动场景测试.command --data ./another-trial`。普通档完成四个收集包开放金库，四笔共 42,500g，睡一晚修复巴士。司机在岗时用车站售票机购票，去程 500g，回程免费。社区中心六个房间修复后，从鱼店后门进入船坞。交 5 个电池组、200 个硬木和 5 个铱锭，再过一夜开航。普通日 08:00 至 17:00 前可买船票，去姜岛 1,000g，回程免费。普通档不会因完成引擎示例捐赠或会员升级而开放三条测试路线。仅设置线路已开通也不能代替购票。

## 普通农场与旧档

杂货店在 09:00 至 17:00 前受理交易。春季可用 `!buy 474 1` 和 `!buy 475 1` 买花椰菜和土豆种子，分别需要 80g 和 50g。夏季有甜瓜、番茄、蓝莓、辣椒和虞美人，秋季有茄子、南瓜和山药，玉米和小麦横跨夏秋两季。红叶卷心菜种子从第二年夏天起出售。可以直接用商店菜单，也可在柜台前用物品编号下单。

独立服按实际生长日计算品质。每个生长日都有初级或高级肥料可得银星，全程高级肥料可得金星。第 15 天起出售初级肥料和初级保湿土，各 100g。第二年起出售高级肥料，150g。再生作物每次采收后重新计算。旧世界可在备份副本上运行 `--extend-maps` 补种子和肥料定义。这个操作不改变已有采集点。

1. 完整解压到可写目录。双击「启动独立服.command」或在终端运行 `./start.sh`。本地构建未经 Apple 公证。
2. 看到 `UDP 127.0.0.1:24642` 后，在游戏中选择「合作 → 加入局域网游戏」，输入 `127.0.0.1`。默认只接受本机回环连接，新档默认提供四个角色。
3. 新角色出生在农场东北区域。新档的基础水壶装满时可浇 40 格。在东侧池塘 (71, 28) 北岸或已完工的水井旁补水。水井需 3×3 空地、1,000g 和 75 个石头，在罗宾柜台选水井蓝图或输入 `!build well X Y`，过两晚即可使用。出货箱在 (64, 18) 和 (65, 18)。小屋门口在 (42, 23)，每人有一张床。正常过夜需要所有在线玩家确认睡眠。凌晨两点会强制结算。
4. 窗口中按 Ctrl+C 停服，看到 `Shutdown saved revision` 后再移动或备份文件。默认存档位于解压目录的 `lan-data`。升级前应停服并单独备份整个目录。

任务日志显示进行中的个人任务和团队订单。队友寄来的物资次日到达，站在共享小屋旁 (44, 23) 面朝上方点击邮箱即可收取。背包满了可稍后再领。

在农场用 `!scythe` 免费领取一次普通镰刀。用 `!smith 4` 查询背包第 4 格农具的升级报价，询价不扣款。在农场用 `!axe` 领取斧头，在矿井大厅或铁匠铺用 `!pickaxe` 领取十字镐。锄头、水壶、斧头和十字镐可在铁匠铺选择「升级工具」，两晚后再和柜台互动取回。也可用 `!smith take`。详见[农具与蓄力](../../docs/p1-gameplay.md#zh)。

### 核对普通新档进度

在解压目录里运行 `./启动独立服.command --farm-report`，也可加 `--data /存档目录`。正常停服后执行能看到最后一次存档的结果。这个命令读取已提交的存档，不开服，不建档，不补地图。当前一代损坏时会报错，避免把旧进度当成最新记录。

报告保留世界编号、日期、修订号、钱包、材料槽、角色的识读进度与位置，以及船坞维修和乘客记录。角色以编号显示。`Center.Contributed` 和 `Center.Withdrawals` 分别表示已计入的槽数和有物品扣除的流水条数。`Boat.Withdrawals` 显示每种材料实际扣了多少。报告里的 `Reader` 标识读取工具，验收时另记开服版本和客户端版本。要确认乘车付款与免费返程，保留出发前、抵达后和返程后的余额与落点。

### 新世界的常用操作

- 出生点西南侧有四个拾取点。上排 (56, 20) 和 (57, 20) 分别提供 5 份木材和 3 份石头，下排 (56, 22) 和 (57, 22) 分别提供 3 份防风草种子和 1 份青豆种子。物品由所有人共享。已取走的物品在次日空地上重新出现。
- 室外地图也有共享物资。巴士站 (13, 23)、偏僻森林 (15, 36) 和铁路 (30, 60) 有木材，山区 (16, 37) 和海滩 (39, 3) 有石头。城镇 (3, 53) 的防风草和森林 (70, 3) 的青豆可用于进食，拾取时各得 7 点采集经验。
- 工艺室四季包有 15 个季节采集点，夏季启用 3 个，其余季节各 4 个。山里的是银星，其余是普通品质。每次拾取 1 件，采集经验增加 7 点。可献祭或出货。春季从森林 (68, 3)、巴士站 (11, 23)、山区 (14, 37)、偏僻森林 (13, 36) 集齐第一包。
- 秘密森林 (54, 14) 每天提供 2 份硬木。春天在 (52, 16) 找羊肚菌，夏天在 (53, 13) 找红蘑菇。矿井入口 (17, 10) 有山洞萝卜，沙漠 (16, 31) 和 (20, 31) 有椰子与仙人掌果。矿井一、二层另有 6 个矿物拾取点。
- 周五和周日 06:00 至 20:00 前，在森林 (27, 11) 打开旅行货车。货架余量由所有玩家共享，售罄后等下次到访。周三至周日 09:00 至 16:00 前，在牧场 (12, 15) 与玛妮的柜台交互，选择购买物资。干草每份 50g，布告栏要 10 份。鱼店出售 500g 竹鱼竿。
- 连续采集前建议多留一格。客户端可能临时按不同品质判断能否入包。换季时过季采集物从地面消失，背包和箱中已入库的物品保留。
- 小屋初始箱在 (3, 3)。新建世界的普通箱有 36 格。开箱者可以整理或一次存入、取出多组物品。一次同时存入和取出不同物品时，服务端会退回操作并刷新库存。
- 手持物品与木牌互动可以更换图标。展示不消耗手里的物品，回收木牌只会取回木牌。
- 原有独立存档保留原先的箱子容量和采集点。想体验全部新配置，可以另选空目录开服。

### 自定义启动

用终端可在不同目录创建 1–8 人世界。下面的示例提供四个角色，分开记录各自的出货和收益。省略 `--new-wallet separate` 时共用钱包。已有存档保留原人数和钱包类型。

扩容前请安全停服。两人档运行 `./start.sh --data ./farm --expand-players 4`，四人档运行 `./start.sh --data ./farm --expand-players 8`。将 `./farm` 换成实际存档目录。每步在原目录旁保存并验证一个 `ValleyBackup-…` 当前快照。若要回退，把该备份复制到新目录，再用 `--data` 打开副本。

```sh
./启动独立服.command --data "$HOME/ValleyServer-Worlds/demo" --new-players 4 --new-wallet separate
```

仅在可信的局域网内，可以加上 `--bind` 和这台 Mac 的实际私网 IPv4 地址。玩家需在同一子网，使用这个地址加入。未提供账户认证，任何能连接的人都可以选用空闲角色。此前 MP-1 版本已验证 Mac mini 开服、另一台 Mac 用四个和八个图形窗口联机。P1 新玩法的多人图形验收与长期运行仍待验证。

默认每 60 秒检查一次有改动的世界，最后一人下线、过夜和正常停服也会保存。`--autosave-seconds 0` 可关闭定期检查。跨重启保留最近 16 份已登记快照，首次和此后每 8 次保存更新 `auto-backup/`，保留两代。遇到备份或校验失败会暂停轮换，旧版和来源不明的文件保留。见[检查与恢复](../../docs/snapshot-history.md)。请勿使用原版存档或让另一进程同时打开此世界。

本版使用独立的示例世界与配方，仅实现部分联机操作。可以测试行走切图、双人耕作和过夜、箱子存取、丢弃拾取、木牌、罐头瓶、聊天和表情。补水、进食、赠礼、共享与个人出货、四人过夜、小屋内箱子与加工、物品制作、栅栏门、多格耕作、批量存取、木牌展示和八张室外地图的每日采集已做无窗口协议测试，游戏界面待确认。新世界已学会木栅栏、栅栏门、木牌和箱子四种制作配方。请勿把正式农场存档交给此版本。没有 Steam 身份验证或平台邀请。完整兼容情况和验收说明见源码中的 `src/ValleyServer.Lan/README.md`。


### 给旧的独立服存档补充地图

停服后完整备份原目录，把副本放在解压目录下并命名为 `farm-copy`。在解压目录的终端里运行下方命令。如需同时追加铁路、森林和姜岛南部的采集点，请把 `--extend-maps` 换成 `--extend-farm`。两种操作都会保留原有作物生长天数和已占用的采集点。

**旧档水壶**　正常启动、扩容和 `--extend-maps` 保留原容量。`--extend-farm` 会把旧版基础水壶容量从 6 提高到 40，当前余量不变。升级后需要去水边补满。

```sh
./启动独立服.command --data ./farm-copy --extend-maps
```

`--extend-maps` 补入缺少的地图与物品定义。两种选项均保留原位置、钱包和物品。后续使用相同的 `--data` 路径即可。请使用独立服的快照目录，原版游戏和游戏依赖版存档格式不兼容。

## Start a regular farm

On an Apple Silicon Mac, extract the entire ZIP into a writable folder. Double-click `启动独立服.command` or run `./start.sh`. The host includes .NET 10 and runs without a game installation. This local build has no Apple notarization. When you see `UDP 127.0.0.1:24642`, open Co-op → Join LAN Game in the local 1.6.15 client and enter `127.0.0.1`. Press Ctrl+C to stop the server. Wait for `Shutdown saved revision` before backing up or moving `lan-data/`.

The default address accepts local connections only. On a trusted LAN, use `--bind` with the Mac’s private IPv4 address. Anyone who can connect can choose a free character. This build has no account authentication.

### New farms

Use the vanilla shop menus for building materials and ranch supplies. Right-click the animal door, place hay, pet livestock, collect eggs, milk and shear with the usual controls. Build or upgrade coops and barns at Robin’s counter. Buy animals, choose a home and name them at Marnie’s counter. Use `!help layout` for relocation and demolition. Owners can enable reproduction for adult animals in Big and Deluxe Barns from the animal menu or with `!breed ID on/off`. Use a chicken or duck egg on the incubator in a Big or Deluxe Coop, or stand nearby and type `!incubate 1` to use slot 1. Type `!incubate` for the timer and `!help coop` for hatching and naming. The [ranch guide](../../docs/p1-gameplay.md#en) also covers the chat commands.

New farms default to four playable slots. Use `./start.sh --new-players 8 --data ./farm-eight` to create an eight-player farm. Valid counts are 1–8. The host takes no slot. Existing saves retain their original capacity.

The journal shows active personal and team tasks. To collect next-day supplies, stand at (44, 23) beside the cabin, face north and use the mailbox. If your bag is full, make space and try again.

New farmers start with a full 40-charge watering can. Refill it on the north bank of the eastern pond at (71, 28) or at a completed well. For a well, bring 1,000g and 75 stone to Robin, then choose the blueprint or type `!build well X Y`. Allow a 3×3 site and two nights. Use `!scythe` on the farm to claim a basic scythe once. Try `!smith 4` for a free quote on the tool in slot 4. Use `!axe` on the farm and `!pickaxe` at the mine entrance or blacksmith. Choose **Upgrade Tools** at the blacksmith to hand over your hoe, watering can, axe or pickaxe. Return two nights later and use the counter or `!smith take`. See the [tool guide](../../docs/p1-gameplay.md#en) for prices and charged actions.

Older farms retain their can capacity on startup, roster expansion and `--extend-maps`. After backing up, use `--extend-farm` on a copy to raise the old base capacity from 6 to 40. The remaining water stays the same until you refill.

The LAN host keeps 16 tracked snapshots across restarts plus two local backup generations in `auto-backup/`. Legacy and unrelated files are left alone. If backup verification fails, rotation pauses. See [snapshot inspection and recovery](../../docs/snapshot-history.md#english).

Stop safely. For a two-player farm run `./start.sh --data ./farm --expand-players 4`. For a four-player farm use `--expand-players 8`. Substitute the real farm path. Each step verifies a separate `ValleyBackup-…` snapshot beside the farm before updating it. To roll back, copy the desired backup into a fresh directory and open the copy with `--data`.

**Client mods (experimental)** — Vanilla clients can join directly. SMAPI clients can try the same LAN address with local interface mods. The host requires no SMAPI installation and does not sync custom items, maps, or mod messages. If joining fails, retry with a vanilla client.

At the general store between 09:00 and 17:00, use the menu or buy spring cauliflower and potato seeds with `!buy 474 1` and `!buy 475 1` for 80g and 50g. The counter also offers summer and fall crops. Corn and wheat span both seasons. Red cabbage seeds start in the second summer. Basic fertilizer and retaining soil cost 100g from day 15. Quality fertilizer costs 150g from year two. On this host, fertilizing every growth day earns silver, or gold if every growth day used quality fertilizer. Regrowth starts a new count. Run `--extend-maps` on a backup copy to add the new definitions to an older world.

Seasonal sites supply all four seasonal Crafts Room bundles. Three are active in summer and four in each other season. For the spring bundle, visit Forest (68, 3), BusStop (11, 23), Mountain (14, 37) and Backwoods (13, 36). Each pickup grants one item and 7 XP. Mountain items have silver quality. Keep a spare inventory slot for client predictions. Items can be offered or shipped. A season change clears uncollected seasonal items on the ground and preserves stored stacks.

New worlds have 31 year-round sites, including six mineral pickups in the first two mine floors. The Woods add spring morels and summer red mushrooms. Four seasonal seed sites at the Railroad bring the total to 21 seasonal sites. All players share these items. Empty sites refill the next morning if the tile is free. Regular chests have 36 slots and support sorting and batch transfers. Older standalone saves keep their own chest sizes and forage sites. Back up the entire data directory before upgrading. Use `--extend-farm` on a copy to add missing definitions, maps and eligible supply sites.

## Scene test in English

Run `启动场景测试.command` and join `127.0.0.1` from Co-op → Join LAN Game. A new test world starts at the general store on Spring 2 at 12:30 with four separate 100g purses. It uses `scene-test-data/`. Stop with Ctrl+C before switching to the normal launcher. Once stopped, use `./启动场景测试.command --farm-report` or `./启动场景测试.command --snapshot-report` to inspect the practice farm. Use `./start.sh` with the same options for the regular farm. At the general store, try `!buy 472 4` for parsnip seeds or `!sell 24 2` to sell two normal parsnips. Each order can span multiple slots for one product. Blacksmith trades include copper ore. Fish shop purchases of bait require Fishing level 2. The menu may show unsupported items. Eleven indoor residents support dialogue. Friendship records are per player, with one gift per villager per day and two per week. A birthday allows one more if the week is full. Use `!friends` for birthdays and `!friends Pierre` for your status and a gift suggestion. `!find Pierre` shows the current location, the front entrance and today's counter hours. The training encounter at the mine entrance uses `!attack` twice, at least 0.8 seconds apart. It resets on restart. Take the ladder at (23, 9) to enter the first floor. Team elevator stops unlock every five floors, down to 120. The [P1 guide](../../docs/p1-gameplay.md#en) covers mining, combat and smelting. Full combat, death and rescue are pending.

Inspect the Crafts Room scroll and visit the Wizard the following day to contribute items. Each of the 26 material bundles has a valid combination. Some ingredients depend on the shared traveling cart at Forest (27, 11) on Fridays and Sundays from 06:00 until 20:00. Stock varies. Allow multiple game years.

New regular farms start with the community center, desert and south island locked. A denied trip keeps your location, bag and wallet intact. Only newly created practice farms get free test access. Older worlds keep their progress, including when started with `--new-scenes` or `--extend-maps`. Choose a fresh folder with `--data` for a new practice world. The sample community projects do not open these shortcuts on regular farms. Complete four bundles to open the Vault, pay 42,500g in four installments and sleep. Use the ticket machine while the driver is present. The bus costs 500g with a free return. After all six rooms have been restored, enter the dock behind the Fish Shop. Donate 5 battery packs, 200 hardwood and 5 iridium bars, then sleep. On ordinary days buy a 1,000g ticket from 8 AM until 5 PM. The return is free.


### Read-only farm report

After a clean shutdown run `./start.sh --farm-report` with the same optional `--data` directory. The command reads only the latest committed save and refuses fallback to an older generation. Compare the world ID, date, positions, balances, materials, reader IDs, credited slots and actual repair withdrawals. Record the server build and client version separately. The report alone cannot establish how a farm was created or whether a player boarded the bus.

### Terminal startup and interrupted trades

Run `./start.sh` from the extracted directory. It uses the same farm as `启动独立服.command`. Each purchase or sale saves a checkpoint before confirmation. For retryable chat orders use a new ID, such as `!buy 472 1 spring-001`. If the response is lost, return to that counter with the same player and send the same command. Before repeating menu clicks or commands without an ID, check the balance and inventory. Forced shutdown can lose a transaction which is still pending a successful save.

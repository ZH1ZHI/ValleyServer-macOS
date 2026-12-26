# Shop counters / 柜台交易

The standalone server supports the following subset of trades. The menu and
chat commands use the same server prices. Stock and per-player limits are
server rules, refreshed daily. A sale does not replenish stock.

独立服的菜单和聊天交易使用同一份价格表。库存和个人限购为服务端规则，
每天刷新。卖出不补货。下表中的售价对应普通品质，金额单位为金币。

| Counter / 柜台 | Product / 商品 | ID | Buy / 买入 | Sell / 卖出 | Daily per farm, per player / 每日全服、个人 |
| --- | --- | --- | --- | --- | --- |
| SeedShop | Parsnip Seeds / 防风草种子 | 472 | 20 | 10 | 20, 12 |
| SeedShop | Bean Starter / 青豆种子 | 473 | 60 | 30 | 12, 8 |
| SeedShop | Grass Starter / 草籽 | 297 | 100 | 50 | 999, 999 |
| SeedShop | Basic Fertilizer / 初级肥料 | 368 | 100 (day 15+ / 第 15 天起) | 2 | 10, 6 |
| SeedShop | Quality Fertilizer / 高级肥料 | 369 | 150 (year 2+ / 第 2 年起) | 10 | 10, 6 |
| SeedShop | Basic Retaining Soil / 初级保湿土 | 370 | 100 (day 15+ / 第 15 天起) | 4 | 6, 3 |
| SeedShop | Parsnip / 防风草 | 24 | — | 35 | — |
| SeedShop | Green Bean / 青豆 | 188 | — | 40 | — |
| Blacksmith | Copper Ore / 铜矿石 | 378 | 75 (150 from year 2 / 第 2 年起 150) | 5 | 20, 12 |
| FishShop | Bait / 鱼饵 | 685 | 5 (Fishing 2+ / 钓鱼 2 级起) | 1 | 20, 12 |
| FishShop | Bamboo Pole / 竹鱼竿 | `(T)BambooPole` | 500 | — | 4, 1 |
| ScienceHouse | Wood / 木材 | 388 | 10 (50 from year 2 / 第 2 年起 50) | — | 9999, 999 |
| ScienceHouse | Stone / 石头 | 390 | 20 (100 from year 2 / 第 2 年起 100) | — | 9999, 999 |
| AnimalShop | Hay / 干草 | 178 | 50 | — | 999, 999 |
| AnimalShop | Milk Pail / 奶桶 | `(T)MilkPail` | 1,000 | — | 8, 1 |
| AnimalShop | Shears / 剪刀 | `(T)Shears` | 1,000 | — | 8, 1 |

### 季节种子 / Seasonal seeds

下列种子在杂货店按季出售，每种每天全服 20 包，每人 12 包。种子回收价为买入价的一半。产物可在店内卖出或投入出货箱。下表按普通品质列价，银星乘 1.25，金星乘 1.5，每件向下取整。独立服按湿润的生长日计算成熟和再生，蓝莓每株每次产出 3 件，表内其他作物产出 1 件。售价、产量和生长规则由服务端决定。旧世界先在备份上运行 `--extend-maps` 补定义。

The SeedShop sells up to 20 packs of each seasonal seed per day, with a limit of 12 per player. Selling a seed returns half its purchase price. The produce column lists normal quality prices for the counter and shipping bin. Blueberries yield three items per harvest. Other entries here yield one. Growth and regrowth count watered days.

| 作物 / Crop | 季节 / Season | 种子 ID | 价格 / Buy | 产物 ID | 单价 / Sell | 成熟 / Days | 再生 / Regrow |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 花椰菜 / Cauliflower | 春 Spring | 474 | 80 | 190 | 175 | 12 | — |
| 土豆 / Potato | 春 Spring | 475 | 50 | 192 | 80 | 6 | — |
| 甜瓜 / Melon | 夏 Summer | 479 | 80 | 254 | 250 | 12 | — |
| 西红柿 / Tomato | 夏 Summer | 480 | 50 | 256 | 60 | 11 | 4 |
| 蓝莓 / Blueberry | 夏 Summer | 481 | 80 | 258 | 50 | 13 | 4 |
| 辣椒 / Hot Pepper | 夏 Summer | 482 | 40 | 260 | 40 | 5 | 3 |
| 虞美人花 / Poppy | 夏 Summer | 453 | 100 | 376 | 140 | 7 | — |
| 红叶卷心菜 / Red Cabbage | 第 2 年起，夏 Summer from year 2 | 485 | 100 | 266 | 260 | 9 | — |
| 玉米 / Corn | 夏秋 Summer, Fall | 487 | 150 | 270 | 50 | 14 | 4 |
| 小麦 / Wheat | 夏秋 Summer, Fall | 483 | 10 | 262 | 25 | 4 | — |
| 茄子 / Eggplant | 秋 Fall | 488 | 20 | 272 | 60 | 5 | 5 |
| 南瓜 / Pumpkin | 秋 Fall | 490 | 100 | 276 | 320 | 13 | — |
| 山药 / Yam | 秋 Fall | 492 | 60 | 280 | 160 | 10 | — |

独立服每个生长日都施初级或高级肥时得到银星，全部使用高级肥时得到金星。保湿土本身不提高品质。实际长过的天数会保存在作物上，收获后再生周期从零开始。详情见[普通新档材料表](fresh-farm.md#材料核对)。

### 旅行货车与柜台时间 / Traveling cart and opening hours

周五和周日 06:00 至 20:00 前，玩家可在森林 (27, 11) 打开旅行货车菜单。支持 73 种候选商品，包含动物产品、鱼、苹果、铱锭和电池组。货品、价格和数量按世界与日期确定。每次仅出售当天菜单中受支持的项目。一个货架有 1 或 5 件，全队共用。部分购买、售罄和同日重连都会保留余量，过夜清空旧记录。未支持的商品仍可能出现在客户端菜单中。

连续选购同一货架的商品可以叠在光标上。背包接收成功后才正式扣款。独立服已用原版菜单复测[一次购买 4 个电池组](fresh-farm.md#失败记录和复测边界)，核对了两人所见余量、钱包和背包。

On Friday and Sunday the cart opens at Forest (27, 11) from 06:00 until 20:00. The host supports 73 possible items. Prices and stock depend on the world and day. Shelf limits of one or five units are shared across players and survive reconnects until the next day.

Robin sells wood and stone from 09:00 until 17:00 except Tuesdays. A large purchase fills the selected slot, matching stacks and then empty slots, up to 99 per stack. The entire order must fit before you pay.

The ranch sells hay and tools Wednesday through Sunday. One farmer buying a tool leaves the other farmers’ limits intact. Limits survive a reconnect and reset at dawn. The ranch and smith take orders from 09:00 until 16:00.
The general store and fish shop accept orders from 09:00 until 17:00. The closing minute is excluded. Entering a building, the
shopkeeper's schedule, events, season-specific menus, professions and
special prices can differ in the original client. Only the listed trades
are supported. The client may display additional products.

除周二外 09:00 至 17:00 前，罗宾出售木材和石头。批量购买时先填选中的格子，再补同类物品，最后用空格，每格最多 99 个。放不下整笔订单时不会扣款。

服务端检查玩家与柜台的距离。牧场周三至周日售卖干草、奶桶和剪刀。每人每天可买一个奶桶和一把剪刀，重登保留限购记录，次日刷新。站在 (12, 16) 面向柜台，选择玛妮的物资选项。布告栏一次需要 10 份，共 500g。牧场和铁匠铺 09:00 开始交易，16:00 起拒单。杂货店和鱼店从 09:00 到 17:00 前可交易。店铺入口、店主日程、事件、季节菜单、职业
加成和特殊售价尚未全量对齐。客户端可能显示表格以外的商品。

At the counter, try `!buy 472 4` or `!sell 24 2` in public chat.
These commands trade normal quality items and send the result privately.
Each order covers one product and can fill or consume multiple stacks.
Menu purchases require the exact predicted debit and an inventory increase.
After the first debit you have 30 seconds to put the stack in your backpack.
If the inventory update arrives first, the debit must follow within 500 ms.
The original client's sale prediction needs a matching item decrease and
gold increase in the same session within 500 ms. Mixed products in one
request are unsupported. Use separate orders if necessary.

站在柜台前，在公共聊天输入 `!buy 472 4` 或 `!sell 24 2`，结果只发给本人。
命令按普通品质交易，一单一种商品，可跨格处理。菜单购买需同时核对预计
扣款和背包增量。首次点选商品后请在 30 秒内放入背包。若背包消息先到，
需在 500 毫秒内收到对应扣款。原版菜单卖出时需在同一
连接 500 毫秒内收齐物品减少和金币增加两条匹配的消息。多个品种请分单。

## 第五项复测 / Stage 5 checks

```sh
dotnet run -c Release --project tests/ValleyServer.Lan.Tests
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case retail --case retail-separate --case store-resume
```

Mac mini M4 运行解压包，MacBook Pro 使用本机 1.6.15.24356 图形客户端。共享和独立钱包分别从 500g 开始，用杂货店菜单购买一包种子后为 480g，卖出两个普通防风草后为 550g。两次都检查了客户端、背包、钱包和两笔流水。另在 100g 农场购买种子、重启再购买，最终余额 20g，存档版本从 14 变为 17。

The M4 Mac mini hosted the packaged server. The MacBook Pro graphical client tested a 20g purchase and a 70g sale under each wallet mode. Both saves ended at 550g with two receipts and the expected items. In a separate 100g world, buying seeds before and after a restart left 20g.

本机另测 `--windowed --case fish-counter --case smith-counter`。测试档预置春 2 日中午的柜台位置，鱼店用钓鱼 2 级的测试角色。鱼店营业时将店主移至柜台后，原版菜单可买到 1 个鱼饵，剩余 495g。铁匠铺通过原版柜台的对话选项打开商店，购买 1 个铜矿石，剩余 425g。两处均核对了存档中的物品及交易记录。未验证从零练到钓鱼 2 级的流程。

Local graphical runs put the buyer at each counter on Spring 2 at noon. A test player with Fishing 2 bought one bait and retained 495g. Selecting the shop response at the blacksmith bought one copper ore and left 425g. Both receipts and inventories were verified. Leveling Fishing from a new farm was outside this test.

Price references / 价格参考
[Blacksmith](https://stardewvalleywiki.com/Blacksmith),
[Basic Fertilizer](https://stardewvalleywiki.com/Basic_Fertilizer),
[Bait](https://stardewvalleywiki.com/Bait_%28item%29).

## Retrying an interrupted order / 断线重试

For a retryable chat order, add an ID, e.g. `!buy 473 1 bean-001` or
`!sell 473 1 sale-001`. Use 1–32 ASCII letters, digits, hyphens or
underscores. IDs are case-sensitive and scoped to this farm and farmhand.
Use a fresh ID for each new order. Keep personal information out of the ID.

A successful counter trade commits gold, inventory, stock and the receipt
in one snapshot before the server confirms the transaction. This applies
to menu trades and chat. Storage latency can delay the response. On write
failure the change remains in memory, a private pending-save notice is sent,
and the server requests another checkpoint. Losing power before a successful
save can roll back this pending transaction.

For a keyed order, on a lost reply or a pending-save message, return to the same counter and
resend the identical command. A matching receipt returns “Already processed”
without changing gold, stock, or items. Reusing an accepted ID for a
different order is rejected. A rejected order does not reserve an ID.
This guarantee applies while the receipt is in the loaded save. Restoring
an older backup also restores its earlier ledger.

Ordinary menu clicks and chat without an ID have no stable cross-session
request key. Check your wallet and bag before trying again after reconnecting.
The UDP tests simulate menu deltas separately from the explicit retry tests.

需要断线重试时可加订单号，如 `!buy 473 1 bean-001` 或
`!sell 473 1 sale-001`。订单号由 1 至 32 个英文字母、数字、短横线或
下划线组成，区分大小写，按农场和角色隔离。每笔新交易使用新号，
请勿在订单号中包含个人信息。

菜单和聊天交易都将钱、货、库存及交易记录一起写入快照，保存成功后再确认。
磁盘写入耗时会影响响应速度。写入出错时交易留在内存，服务端私信提示
待保存并安排重试，此时强停可能回滚尚未保存的交易。

带订单号的交易未收到回执或收到待保存提示时，
回到同一柜台重发原命令。已成交会回复“Already processed”，不会重复扣款、
扣库存或发货。已成交的号码不能改作另一笔订单，被拒订单不占用号码。
回滚到旧备份也会回滚交易记录。

普通菜单和不带号的聊天命令没有跨连接订单号，重连后请先核对背包和余额。
模拟菜单数据包与带号重试由不同的 UDP 用例验证。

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
| SeedShop | Basic Fertilizer / 初级肥料 | 368 | 100 (day 15+ / 第 15 天起) | 2 | 10, 6 |
| SeedShop | Parsnip / 防风草 | 24 | — | 35 | — |
| SeedShop | Green Bean / 青豆 | 188 | — | 40 | — |
| Blacksmith | Copper Ore / 铜矿石 | 378 | 75 (150 from year 2 / 第 2 年起 150) | 5 | 20, 12 |
| FishShop | Bait / 鱼饵 | 685 | 5 (Fishing 2+ / 钓鱼 2 级起) | 1 | 20, 12 |

The server checks proximity and time from 09:00 until 16:00 at the smith,
17:00 elsewhere. The closing minute is excluded. Entering a building, the
shopkeeper's schedule, events, season-specific menus, professions and
special prices can differ in the original client. Only the listed trades
are supported. The client may display additional products.

服务端检查玩家与柜台的距离。铁匠铺 09:00 开门，16:00 起拒单，其他两家
从 09:00 到 17:00 前可交易。店铺入口、店主日程、事件、季节菜单、职业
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

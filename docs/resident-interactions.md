# 独立服居民互动 · Issue #2 第四项

服务端按角色和居民分别保存最近一次问候、好感、上次送礼日期和本周礼物数。十一位室内居民沿用[日程中的身份和站位](resident-schedule.md)。互动时会检查玩家所在场景、与居民的距离、角色状态和当前日期。赠礼还需要核对手持物品、背包版本和同一次操作中减少的一件物品。游戏文本由玩家本机客户端显示。

在游戏聊天里输入 `!friends`，查看接下来三位过生日的居民。输入 `!friends Pierre`，查看你和皮埃尔的好感、今日是否已送礼、建议礼物和生日。也可以输入 `!friends 皮埃尔`。英文名不区分大小写，`!friends list` 可列出姓名。回复仅自己可见。

在公共聊天输入 `!find` 列出可查询的居民。`!find 皮埃尔` 和 `!find Pierre` 都会给出当前室内位置、门外的地图和坐标。查店主时还会显示当天柜台营业时间或休息提示。例如，白天的皮埃尔位于 `SeedShop 4,17`，店外是 `Town 43,57`。用 `!where` 核对自己的位置。居民在室内不代表柜台正在营业。

| 互动 | 独立服规则 |
| --- | --- |
| 每日首次问候 | +2 分 |
| 有效礼物 | 通常 +10 分。每位居民支持一种指定礼物，可获得 15 或 20 分 |
| 品质 | 银星额外 +1，金星 +2，铱星 +3 |
| 生日 | 当日赠礼分数含品质加分后翻倍 |
| 上限 | 同一居民每天一份，每周两份。生日当天已用完本周额度仍可送一次。下一周从第 8、15、22 日等开始 |

例如，春 26 日给皮埃尔一颗金星防风草，获得 34 分。独立服保存 0 到 100 分，每 10 分对应一颗心。仅开放朋友关系，可恋爱居民的客户端最多显示八颗心，其他居民最多十颗。重复请求不会额外扣物或加分。客户端提交的分数不会写入存档。旧档继续沿用原分数。

## 复测

在安装了 .NET 10 和本机游戏 1.6.15 的 Apple Silicon Mac 上，从仓库根目录运行。

```sh
dotnet run -c Release --project tests/ValleyServer.Lan.Tests -- --residents
python3 -B tests/ValleyServer.Lan.GameTests/run.py --network-case resident --network-case birthday --impaired
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case resident-gift-resume
```

- LAN 测试覆盖越界和无效输入、错图、距离过远、失效的物品版本、两位玩家的独立记录、重复赠礼、每日重置和次周恢复。
- 原版无窗口用例 `resident` 让两位玩家连入同一世界，其中一位通过测试切图请求进入杂货店。原版程序集调用 `NPC.checkAction` 打开对话，并使用手持木材送礼。断开并停服后，`resident-resume` 在同一存档重启，核对对话、好感、礼物和背包。
- `birthday` 从春 26 日、本周已送两次的测试档开始。两位客户端分别检查自己的记录，原版交互送出金星防风草。停服重启后检查礼物数量和好感。客户端库另行校验 11 名居民的生日和每人一种建议礼物。
- 最后一条命令会打开图形窗口。旧版图形回归只覆盖杂货店问候和木材。生日、好感显示更新还需真人确认。完整偏好表、厌恶惩罚、好感衰减、心事件、恋爱与婚姻均不在本次联机支持范围。

## English

The server records the last greeting, friendship points, last gift date and weekly count separately for each player and indoor resident. It checks reach against the current schedule and requires an exact one-item change to the held stack for a gift. Type `!friends` for the next three birthdays, `!friends list` for names or `!friends Pierre` for a private summary of your score, gift status, suggestion and birthday. English names are case insensitive. Chinese names work too.

Use `!find` to list residents and `!find Pierre` or `!find 皮埃尔` for the current spot and the tile outside the front door. During the day, Pierre is at `SeedShop 4,17` and the store exits to `Town 43,57`. Use `!where` to check your position. Shopkeepers also show today's counter hours or a closure notice. Finding a resident indoors does not guarantee the counter is open.

The first daily greeting adds two points. A gift usually adds ten, with one suggested item per resident worth 15 or 20. Silver, gold and iridium add one, two and three points respectively. A birthday doubles the total gift score. A gold parsnip for Pierre on Spring 26 adds 34. The daily limit is one per player and resident. Each week permits two, starting on days 1, 8, 15 and 22 of each season. An extra gift is possible on a birthday if the weekly allowance has already been used.

Saves retain their existing scores on a 100-point scale. Every ten points display as one heart. The current friends-only projection caps romance candidates at eight hearts and other residents at ten.

The headless `resident` and `birthday` checks exercise a real client conversation and gift, private queries, inventory costs and a restart. The latter starts with two gifts already given that week. The game library checks the eleven birthdays and one suggested item per resident. The final command opens a window. Graphical confirmation of the new heart scale and birthday interaction remains pending. Full preferences, negative reactions, decay, heart events and romance are outside this LAN implementation.

## 早期版本实测 / Earlier build observations

本阶段 LAN 回归 125/125。Mac mini M4 开服，MacBook Pro 上两个无窗口客户端验证对话、赠礼、个人记录隔离与重启，存档版本 9 → 11。另在本机解压包中用图形客户端进入杂货店、对话、赠送木材，停服后读取同一存档再尝试送礼。两个检查点均为 12 分、9 块木材，存档只有一笔赠礼，版本 14 → 16。同日重复操作可能由客户端先拦截，服务端的重复请求由 LAN 测试单独核验。

The two-Mac headless run verified separate player records before and after restarting the host. In the local graphical run, talking to the shopkeeper and offering wood left 12 points, nine wood and one gift record. Another same-day offer after a restart left all three unchanged. The client may refuse a repeated gift locally, so the LAN suite also exercises the server's rejection path.

# 独立服居民互动 · Issue #2 第四项

服务端按角色和居民分别保存最近一次问候、好感、上次送礼日期和本周礼物数。十一位室内居民沿用[日程中的身份和站位](resident-schedule.md)。互动时会检查玩家所在场景、与居民的距离、角色状态和当前日期。赠礼还需要核对手持物品、背包版本和同一次操作中减少的一件物品。游戏文本由玩家本机客户端显示。

沿用独立服现有关系模型，每天首次问候加 2 分，每件有效礼物加 10 分，上限 100 分。每名玩家给同一位居民每天最多送一件，每七个游戏日最多两件。第一周为第 1 至 7 日。重复操作不会再次记分或扣物。客户端提交的分数不会记入存档。

## 复测

在安装了 .NET 10 和本机游戏 1.6.15 的 Apple Silicon Mac 上，从仓库根目录运行。

```sh
dotnet run -c Release --project tests/ValleyServer.Lan.Tests
python3 tests/ValleyServer.Lan.GameTests/run.py --network
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case resident-gift-resume
```

- LAN 测试覆盖越界和无效输入、错图、距离过远、失效的物品版本、两位玩家的独立记录、重复赠礼、每日重置和次周恢复。
- 原版无窗口用例 `resident` 让两位玩家连入同一世界，其中一位通过测试切图请求进入杂货店。原版程序集调用 `NPC.checkAction` 打开对话，并使用手持木材送礼。断开并停服后，`resident-resume` 在同一存档重启，核对对话、好感、礼物和背包。
- 图形用例只覆盖杂货店对话和木材赠礼。尚未验证原版礼物偏好和生日加成、好感衰减、心事件、恋爱和婚姻。跨天和每周限制由服务端测试直接推进世界日期验证。

## English

The server records the last greeting, friendship points, last gift date and weekly count separately for each player and indoor resident. It checks reach against the current schedule and requires an exact one-item change to the held stack for a gift. The existing standalone score scale grants two points for the first daily greeting and ten per gift, capped at 100. The limit is one gift per day and two per seven-day week, starting on day one.

The commands above cover invalid input, role isolation, retries and day and week boundaries. The two headless UDP clients use locally installed game libraries. The `resident` case uses a test warp, calls `NPC.checkAction` for a conversation and a gift of wood, then checks the owner's authoritative score and bag. The `resident-resume` case reloads that save after a process restart. Day and week tests advance time through the server. Original preferences, birthdays, friendship decay, heart events and romance remain outside this coverage.


## 实测 / Observations

本阶段 LAN 回归 125/125。Mac mini M4 开服，MacBook Pro 上两个无窗口客户端验证对话、赠礼、个人记录隔离与重启，存档版本 9 → 11。另在本机解压包中用图形客户端进入杂货店、对话、赠送木材，停服后读取同一存档再尝试送礼。两个检查点均为 12 分、9 块木材，存档只有一笔赠礼，版本 14 → 16。同日重复操作可能由客户端先拦截，服务端的重复请求由 LAN 测试单独核验。

The two-Mac headless run verified separate player records before and after restarting the host. In the local graphical run, talking to the shopkeeper and offering wood left 12 points, nine wood and one gift record. Another same-day offer after a restart left all three unchanged. The client may refuse a repeated gift locally, so the LAN suite also exercises the server's rejection path.

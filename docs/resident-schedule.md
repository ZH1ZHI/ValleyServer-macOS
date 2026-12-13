# 独立服居民日程 · Issue #2 第三项

九位居民使用服务端的室内站位规则。09:00 至 17:00 前采用日间对话和营业位置。早间和傍晚按世界日期、时段及所在地区的实际天气切换位置，雨、雷暴和雪会改变选点。修改次日预报不会提前移动角色。角色身份保持不变。

普通农场的牧场增加第十位居民玛妮。周三至周日 09:00 至 16:00 前她在 (12, 14)，其余时间在 (16, 17)。谢恩保留原有日程。两人在同一房间时各有独立的身份和位置。柜台只在玛妮到岗时提供干草。位置变更和进入缓存地图分别按角色同步。无窗口测试核对了两位玩家同时在店和其中一人离店再返回的场景。

地图首次加载、进门、恢复失败的切图和重连都从世界快照计算站位。房间内发生时段或天气变化时，服务端只更新该房间中原有角色的位置。每个客户端分别记录房间版本，玩家回到缓存房间时也会补上离开期间的变化。存档已经保存日期、时钟和地区天气，无需额外保存站位。

**覆盖边界**　这里只做独立服的室内站位切换。NPC 不会沿路行走或跨建筑通勤，未移植原版日程表。语音、动画、实机图形画面和玩家地图碰撞不在这组无窗口验证范围内。

## 复测

在安装了 .NET 10 和本机游戏 1.6.15 的 Apple Silicon Mac 上，从仓库根目录运行。

```sh
dotnet run -c Release --project tests/ValleyServer.Lan.Tests
python3 tests/ValleyServer.Lan.GameTests/run.py
python3 tests/ValleyServer.Lan.GameTests/run.py --npc-network
```

1. LAN 套件验证九个稳定身份以及日期、时段、地区天气分支。两名玩家在杂货店接收天气导致的位置更新，再让一人离开，修改当天的天气，核对其返回缓存房间后收到的版本与位置。
2. 单机协议测试使用本机原版程序集反序列化九张场景及相应位置更新。每名居民在清晨和日间分别打开一次对话，核对仍为同一角色。
3. `--npc-network` 启动独立服务端进程和两个不同的 UDP 客户端。两人分别在 08:50 进入杂货店，等待 09:00 换位，回小屋过夜，第二天再进店。停服重启后按相反顺序选择角色，核对两个客户端的店主身份、坐标、日期及存档。使用 `--server` 可复测已解压的独立包。

## English

Nine residents switch indoor positions according to the world date, time and local weather. Their daytime positions stay in effect from 09:00 until 17:00. A tenth resident, Marnie, works at the ranch counter from Wednesday through Sunday, 09:00 to 16:00. She and Shane have separate identities in the same shop. Identity survives position updates, map changes and reconnects. The server derives positions from saved world conditions. It does not reproduce the original timetables, walking animations or travel between buildings.

The commands above cover weather and cached rooms, dialogue before and after position changes, and two separate UDP clients joining a store, observing its opening, sleeping overnight and rejoining after a server restart. The headless cases use the locally installed client libraries. They do not verify graphics or movement collision.

## 跨机结果 / Two-Mac result

Mac mini M4 运行解压后的服务端。MacBook Pro 的两个无窗口客户端观察到 09:00 换位并同步过夜，次日停服的存档版本为 18。重启后逆序重连，最终版本为 22。世界、日期、钱包与团队权限校验通过。此阶段 LAN 回归 122/122。

Both headless clients saw the same opening and next morning on the M4 Mac mini. After a restart they rejoined in reverse order. Revisions 18 and 22 belonged to the same world and retained the expected date, wallet and permissions.

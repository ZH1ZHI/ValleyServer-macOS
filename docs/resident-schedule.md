# 独立服居民日程 · Issue #2 第三项

九位居民使用服务端的室内站位规则。09:00 至 17:00 前采用日间对话和营业位置。早间和傍晚按世界日期、时段及所在地区的实际天气切换位置，雨、雷暴和雪会改变选点。修改次日预报不会提前移动角色。角色身份保持不变。

另外两位店主按营业时间换位。她们和同一房间的其他居民各有固定身份，单独保存好感。

| 店主 | 营业时间 | 在岗坐标 | 其他时段 | 同室居民 |
| --- | --- | --- | --- | --- |
| 玛妮 | 周三至周日 09:00–16:00 | (12, 14) | (16, 17) | 谢恩 |
| 罗宾 | 除周二外 09:00–17:00 | (8, 18) | (12, 21) | 德米特里厄斯 |

到岗后从玩家一侧点击[柜台](retail.md)。玛妮售卖干草、奶桶和剪刀，罗宾售卖木材和石头。

地图首次加载、进门、恢复失败的切图和重连都从世界快照计算站位。房间内发生时段或天气变化时，服务端只更新该房间中原有角色的位置。每个客户端分别记录房间版本，玩家回到缓存房间时也会补上离开期间的变化。存档已经保存日期、时钟和地区天气，无需额外保存站位。

**覆盖边界**　这里只做独立服的室内站位切换。NPC 不会沿路行走或跨建筑通勤，未移植原版日程表。语音、动画、实机图形画面和玩家地图碰撞不在这组无窗口验证范围内。

## 复测

在安装了 .NET 10 和本机游戏 1.6.15 的 Apple Silicon Mac 上，从仓库根目录运行。

```sh
dotnet run -c Release --project tests/ValleyServer.Lan.Tests
python3 tests/ValleyServer.Lan.GameTests/run.py
python3 tests/ValleyServer.Lan.GameTests/run.py --npc-network
```

1. LAN 套件验证十一位居民的身份、日期、时段、地区天气和两家店的休息日。两名玩家在杂货店接收天气导致的位置更新，再让一人离开，修改当天的天气，核对其返回缓存房间后收到的版本与位置。
2. 单机协议测试使用本机原版程序集反序列化九张场景及相应位置更新。核对九名常驻居民在换位前后的身份和对话，再验证两位店主的对话、柜台营业和打烊。
3. `--npc-network` 启动独立服务端进程和两个不同的 UDP 客户端。两人分别在 08:50 进入杂货店，等待 09:00 换位，回小屋过夜，第二天再进店。停服重启后按相反顺序选择角色，核对两个客户端的店主身份、坐标、日期及存档。使用 `--server` 可复测已解压的独立包。

## English

Nine residents switch indoor positions according to the world date, time and local weather. Their daytime positions stay in effect from 09:00 until 17:00. Two more residents work behind counters. Marnie sells supplies from Wednesday through Sunday, 09:00 to 16:00. Robin sells wood and stone from 09:00 to 17:00 except Tuesdays. The host tracks them separately from Shane and Demetrius in the same rooms. Identity survives position updates, map changes and reconnects. The server derives positions from saved world conditions. It does not reproduce the original timetables, walking animations or travel between buildings.

The commands above cover weather and cached rooms, dialogue before and after position changes, and two separate UDP clients joining a store, observing its opening, sleeping overnight and rejoining after a server restart. The headless cases use the locally installed client libraries. They do not verify graphics or movement collision.

## 早期跨机结果 / Earlier two-Mac result

Mac mini M4 运行解压后的服务端。MacBook Pro 的两个无窗口客户端观察到 09:00 换位并同步过夜，次日停服的存档版本为 18。重启后逆序重连，最终版本为 22。世界、日期、钱包与团队权限校验通过。此阶段 LAN 回归 122/122。

Both headless clients saw the same opening and next morning on the M4 Mac mini. After a restart they rejoined in reverse order. Revisions 18 and 22 belonged to the same world and retained the expected date, wallet and permissions.

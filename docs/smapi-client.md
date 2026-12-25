# 原版与 SMAPI 混合联机（实验性）

[English](#english)

本功能适用于 **1.6.15 独立联机版**。开服机不需要安装游戏或 SMAPI。原版玩家无需改动客户端。SMAPI 玩家可以先试只在本机绘制信息的界面模组。

1. 解压新版独立服，运行 `./start.sh`。同机连接默认用 `127.0.0.1`。跨机测试时，在可信局域网内用 `./start.sh --bind 192.168.1.20`，将示例地址换成开服机自己的局域网 IPv4。默认端口为 UDP 24642。直连不验证账号，任何能访问服务的玩家都能选用空闲角色。
2. 两名玩家分别启动原版和 SMAPI，选择「合作 → 加入局域网游戏」，输入同一个服务器地址，选择不同角色。用同一台电脑开服兼游玩时，也可使用绑定的局域网地址。
3. 一人保持在线，另一人退回标题页再连接，检查能否选回原角色。遇到问题时依次用原版、只装 SMAPI、逐个启用模组复测，记录游戏和模组版本及失败步骤。

服务端不加载模组，不转发模组消息，也不提供自定义物品、地图或多人玩法同步。依赖房主安装的模组不在支持范围内。新农场为 1–8 人，默认四人。混合联机的图形验证覆盖双人和八人测试。人数扩展另见 [#6](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/6)。

## 测试与实现

2026-12-25，Mac mini 上运行独立服，另一台 Mac 同时运行四个原版窗口和四个 SMAPI 4.5.2 窗口。偶数角色使用本地测试模组 Roster Overlay 1.0.0，各自的独立日志确认已加载，并在游戏中画出标记。8 号退回标题页，再由 SMAPI 窗口接回原角色。所有人进屋、步行到各自床位、确认睡觉，次日回到农场。停服再启动后，两类客户端都成功重进第 2 天，8 个位置再次满员。见[八人验收与限制](mp1-acceptance.md)。

2026-12-14，LAN 回归共 215 项通过。跨机测试由 Apple Silicon Mac mini 运行解压后的独立服，另一台 Mac 同时运行两个隔离的图形客户端。自动脚本通过游戏菜单选人，两端均使用游戏 1.6.15 build 24356。其中一端使用原版程序集，另一端使用 [SMAPI 4.5.2](https://github.com/Pathoschild/SMAPI/releases/tag/4.5.2) 和测试用的本地界面模组 Local Overlay 1.0.0。

| 顺序 | 结果 |
| --- | --- |
| 原版先加入 | 原版使用 1 号角色，SMAPI 使用 2 号。SMAPI 退出并重新连接同一角色，原版保持在线，在线人数依次为 2、1、2。 |
| SMAPI 先加入 | SMAPI 使用 1 号角色，原版使用 2 号，两人同时进入农场。 |

两轮退出时均回到标题页，测试脚本没有强制终止客户端。在线人数归零后，服务端保存并正常停服。`--farm-report` 读回的两份存档版本分别为 12 和 7，与各自的停服记录一致。

测试只使用局域网直连，客户端未连接 Steam。未验证 Steam 邀请、第三方模组组合或从零通关。

SMAPI 4.5.2 会在标准选人消息前[发送客户端信息](https://github.com/Pathoschild/SMAPI/blob/4.5.2/src/SMAPI/Framework/SMultiplayer.cs#L136-L147)。独立服接受一次可选的 [ModContext 消息](https://github.com/Pathoschild/SMAPI/blob/4.5.2/src/SMAPI/Framework/Networking/MessageType.cs#L10-L15)。服务端只记住本次连接选中的角色 ID，不保存或广播模组清单。只有随后的标准选人消息通过校验且 ID 一致，服务端才会预留角色。解压后的消息上限为 128 KiB。

[MP-1 八人专项](mp1-acceptance.md)模拟四个 SMAPI 上下文和四个普通连接同时在线，验证压缩重连、聊天和模组消息隔离。

专项测试覆盖两种客户端、压缩重连、聊天、模组消息隔离，以及重复、损坏或角色不匹配的请求。运行时需要 .NET 10 SDK 和本机 UDP 权限。

```sh
dotnet run --project tests/ValleyServer.Lan.Tests -c Release -- --smapi
```

## English

**Experimental support for the standalone 1.6.15 LAN host.** The server needs neither the game nor SMAPI. Vanilla players can join normally. SMAPI players should start with a local HUD overlay.

1. Extract the updated LAN package and run `./start.sh` for loopback play at `127.0.0.1`. For a trusted LAN, run `./start.sh --bind 192.168.1.20`, replacing the example with the host's LAN IPv4 address. The default port is UDP 24642. Anyone who can connect may claim a free character without account verification.
2. Launch one vanilla client and one SMAPI client. Use **Co-op → Join LAN Game**, enter the same host address and select different characters.
3. Keep one player online while the other returns to the title screen and rejoins the same character. To isolate a failure, try vanilla, then SMAPI alone, then enable one mod at a time. Record the versions and the step that failed.

The host accepts one optional SMAPI context before the standard selection. It checks the offered character ID against the selection and discards the mod list. Only a valid selection can reserve a character. The decompressed packet limit is 128 KiB.

The host does not run mods or relay mod messages. Custom items, maps and mods requiring host participation are outside this test. New farms support 1–8 players, with four by default. The graphical tests cover mixed groups of two and eight. See [#6](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/6) for capacity work.

Run the command above with .NET 10 and local UDP access to check mixed joins, compressed reconnects, chat, message isolation and rejection of invalid selections.

**2026-12-25.** Four vanilla windows and four SMAPI 4.5.2 windows played together on the Mac mini host. Each even-numbered slot loaded the local Roster Overlay 1.0.0 test mod and rendered a HUD marker. The SMAPI player in slot 8 left and rejoined while the other seven stayed online. Everyone walked to a bed, confirmed sleep and returned to the farm the next morning. Both groups rejoined on day 2, filling all eight slots after restart. See [eight-player results and limits](mp1-acceptance.md#english).

**Tested on 2026-12-14.** All 215 LAN checks passed. An Apple Silicon Mac mini ran the extracted host package. A second Mac ran two isolated graphical clients with automated menu selection, both on 1.6.15 build 24356. One used the vanilla game assemblies and the other used SMAPI 4.5.2 with a local HUD test mod, Local Overlay 1.0.0.

Both join orders reached the farm together. With vanilla still online, the SMAPI player left and reclaimed slot 2. Both runs ended with zero players online and clean server shutdowns. Reading the saves with `--farm-report` confirmed revisions 12 and 7 matched the shutdown records. This was direct LAN play without Steam. Steam invitations, third-party mod combinations and a full playthrough remain unverified.

[MP-1](mp1-acceptance.md#english) adds an eight-slot protocol test with four simulated SMAPI contexts and four regular connections, including compressed rejoin, chat delivery and mod message isolation.

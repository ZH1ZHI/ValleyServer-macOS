# MP-2 · 第九位原版玩家入场验收

[English](#english) · [Issue #6](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/6) · [PR #12](https://github.com/ZH1ZHI/ValleyServer-macOS/pull/12) · [MP-1 八人对照](mp1-acceptance.md)

**2026-12-26 · 第九位玩家通过局域网入场验收。** 八个角色已在线时，原版 1.6.15 的第九个图形客户端能选中唯一空位、进入农场、看到另外八人移动、切换地图并重连。重启后，该角色在前八位全部上线后也能加入。第十个连接在九人满员时被拒绝。

**支持范围仍为 1–8 人。** 只有测试程序能创建这个九人世界。正式 CLI 和管理器仍默认四人，现有存档不会扩容。实验中的第九位有独立的角色、背包和落点。存档格式要求有床位坐标，测试档使用家具范围外的占位坐标，小屋仍只显示八张床。九人过夜未验收。

测试主机使用 [`f0fdfc5`](https://github.com/ZH1ZHI/ValleyServer-macOS/commit/f0fdfc507228f3ff0882a3474d2cd58b93727b3a)，图形驱动使用 [`c55cab8`](https://github.com/ZH1ZHI/ValleyServer-macOS/commit/c55cab802c19da18e01c5ed0714ca5f694e9cfde)。合入 #10 和 #11 后，已比对 `main` 的文件树与八人验收版一致。

## 两台 Mac 分别做了什么

- **服务端**　Mac mini，Apple Silicon，32 GiB，macOS 15.8.3。运行独立 arm64 测试程序，使用项目原有的网络服务、引擎和快照存储。服务端未运行游戏、Steam 或 SMAPI。
- **客户端**　M1 Pro MacBook Pro，16 GiB，使用本机安装的 1.6.15.24356。每个窗口有独立进程、游戏循环、配置目录和网络连接。只在隔离测试目录使用本机程序集，没有改动安装目录。
- **图形验收**　测试驱动分四对启动前八个角色。等它们全部进场，才启动第九个。第九位通过游戏的 `CoopMenu` 局域网选项、`TitleTextInputMenu` 地址处理和 `FarmhandMenu` 选角。初次进入、单人重连和重启后重进均检查上述顺序。默认端口只填 IP，另用 UDP 24762 验证带端口地址。
- **未验证**　单独启动零售版时，桌面自动操作未打开标题画面的「合作」，主机没有收到额外请求。图形结果来自测试驱动，未覆盖玩家从 Steam 启动并手动点击的完整路径。也未覆盖九台物理设备、九人过夜、10–16 人、扩容模组或公网转发。

## 跨机验收结果

| 场景 | 关键证据 | 存档修订号 |
| --- | --- | --- |
| 九个原版窗口，默认 UDP 24642 | 八人先到，第九人加入、单独返回标题、再次加入。全员进小屋后回到农场。重启后再度满员。两轮 19 个进程均返回标题 | 72 → 120 |
| 九个独立网络会话 | 争抢第九位只接受一人。拒绝额外连接，释放再补位。重启后按 9 → 1 顺序重进 | 30 → 57 |
| 八个观察连接加一个窗口 | 两次访问各开一个窗口。第九人从第 68 列走到第 66 列，重连保留位置和 10 个木材，再走回第 68 列。主机记录 8 → 9 → 8 → 9 → 8，保存后重启并恢复八个观察连接 | 31 → 47 |
| MP-1 正式包对照 | 四人和八人均完成最后一位争抢、满员拒绝、补位、过夜、重启和逆序加入。八人档拒绝第九位。新建九人参数被拒，未创建存档目录 | 四人 29 → 37，八人 53 → 69 |

### 证据核对

1. 图形窗口从游戏内读取九人的位置。首次入场、向西移动、第九人重进、返回农场四次检查各有九个窗口通过。重启后恢复原位置并向东移动，两次检查也各有九个窗口通过。
2. 无窗口测试加载游戏的网络库。九人各观察其余八人，每轮核对 72 个初始位置和 72 次新移动。重启前后共 144 次新移动，覆盖所有发送人与接收人组合。首次设计南移路线碰到出货箱，改用出生行向西走，再向东复测。
3. 正常停服时等在线数归零并完成保存。图形和无窗口两组的最后状态与下次就绪记录除事件名外的 22 个字段全部一致。另有一轮在最后一次自动保存进行中停服。该轮重启后 `saving` 从真变为假，`savedRevision` 从 1 更新到 30，与停服回执一致，其余 20 个状态字段相同。
4. 缺少世界 ID、传错 ID、用正式包启动实验档这三次都被拒绝，存档清单摘要未变。连续三次在第一个观察连接刚占位时发出 SIGTERM，每次都收到最终保存回执。本机另配的测试脚本会在端口已占用时拒绝重复启动。
5. 本地LAN 回归 230 项，额外八轮容量检查共 56 项，客户端工具 47 项。Mac mini 上的九人、容量与 SMAPI 三组专项共 14 项通过。修复了测试客户端发起连接的并发问题和观察连接初始化时取消导致的保存问题。

## 复测方法

仅在可信局域网内操作，直连不验证玩家身份。以下用 `192.168.1.20` 举例，替换成开服机实际的局域网 IPv4。操作会写入测试档。请使用全新目录，保留正式档和备份。

### 准备测试程序

在检出本 PR 的 Mac 上安装 .NET 10 SDK，从仓库根目录构建。可以把整个输出目录复制到没有 SDK 和游戏的 Apple Silicon Mac 上。

```sh
dotnet publish tests/ValleyServer.Lan.Tests -c Release -r osx-arm64 \
  --self-contained true -o "$HOME/mp2-host"
```

在开服机执行下列命令，保持终端打开。目录 `visit` 会自动创建。看到 `READY eight UDP observers` 再连。

```sh
cd "$HOME/mp2-host"
host=./ValleyServer.Lan.Tests
ip=192.168.1.20
"$host" --ninth-host ./visit "$ip" 24642 --hold-eight
```

- **手动复测**　在装有原版游戏的另一台电脑选择「合作 → 加入局域网游戏」，输入开服机 IP。选唯一角色 `Farmhand 9`，移动几格，返回标题再加入。观察主机上的 `VISIT 9 joined`、`moved`、`left` 和重进位置。切勿睡觉。
- **单窗口自动复测**　换用一份尚未接待过玩家的新测试档。在装有游戏、.NET 10 SDK、Python 3、Clang 和 Rosetta 的 Mac 上从仓库根目录运行下方命令。游戏安装位置不同时用 `--game` 指定 `Contents/MacOS`。

```sh
driver=tests/ValleyServer.Lan.GameTests/capacity.py
ip=192.168.1.20
python3 -B "$driver" --address "$ip" --visit-ninth
```

此模式下第九位离开后仍有八个观察连接。按 Ctrl+C 结束，等到 `"event":"saved"` 再关闭终端。每次从头测试都换新路径。不要将原始控制台日志公开，里面可能出现目录、地址和会话标识。

### 九个图形窗口与重启

另开一个全新世界，不加 `--hold-eight`。以下命令分两台机器执行，请在两台机器上都替换示例 IP，并在重启前保留各自的终端。图形模式会打开九个窗口。

```sh
# 开服机 / Host
cd "$HOME/mp2-host"
host=./ValleyServer.Lan.Tests
ip=192.168.1.20
"$host" --ninth-host ./windows "$ip" 24760

# 客户端 / Client
driver=tests/ValleyServer.Lan.GameTests/capacity.py
ip=192.168.1.20
python3 -B "$driver" --address "$ip" --port 24760 --ninth-join --windowed
```

等在线数归零、`saving` 为 `false`、`savedRevision` 等于 `revision`，记下最后一条状态的 `worldId`、`revision` 和 `time`，Ctrl+C 并等待保存。将下面的 UUID 换成刚才同一世界的 `worldId`，保留该目录。

```sh
# 开服机 / Host
world_id='REPLACE_WITH_WORLD_ID'
"$host" --ninth-host ./windows "$ip" 24760 "$world_id"
# 客户端 / Client
python3 -B "$driver" --address "$ip" --port 24760 --ninth-join --windowed --resume
```

重启后检查就绪记录中的世界 ID、时间和修订号与上次停服状态一致，客户端结束后再次安全停服。**无窗口网络测试**换独立目录 `./wire`，两个客户端命令都去掉 `--windowed`。如果首次停服时间是 06:10，第二次加 `--resume-time 610`。只对无窗口重启指定此选项。测试程序另有 `--ninth`、`--capacity`、`--smapi` 三组独立回归。

这些开关仅用于测试程序。[正式独立服的人数和扩容方式](player-capacity.md)维持原状。

## English

**The ninth vanilla LAN client joined successfully with eight players already online.** This result applies to the ninth-player admission probe on game build 1.6.15.24356. The standard host and manager still support one to eight players and default to four. A ninth starter has a separate inventory and spawn point. Its required bed coordinate is outside the furnished area and only eight usable beds appear. Keep the probe separate from real saves.

An Apple Silicon Mac mini with 32 GiB of memory and macOS 15.8.3 ran a self-contained arm64 test host. It used the normal server, game-state engine and snapshot store, without Steam, SMAPI or a running game on the server. An M1 Pro MacBook Pro with 16 GiB ran the clients on the same LAN. Each graphical process used its own temporary profile and the installed game libraries. No game files or personal saves are included.

| Run | What passed | Saved revisions |
| --- | --- | --- |
| Nine graphical clients | Eight entered in pairs. The ninth used the game's Join LAN Game entry, address callback and sole farmhand choice on initial join, rejoin and after restarting the host. All 19 processes returned to title. | 72 → 120 |
| Nine independent network clients | One winner for the final slot, extra connection rejected, ninth reclaimed, then reverse-order entry after restarting. Each run checked 72 initial peer positions and 72 subsequent movements. | 30 → 57 |
| One graphical visitor | The host kept eight UDP sessions connected. The visitor walked west, left, resumed at the same position with its inventory and walked east. | 31 → 47 |
| Stable four and eight player controls | Both rejected the next connection, handled last-slot contention and reentry, advanced one night and reopened successfully. | 29 → 37 and 53 → 69 |

All nine windows checked positions on entry, after moving west, after reclaiming the last slot and after returning from the cabin. All nine also checked restored positions and eastward movement after the restart. Both clean restarts preserved all 22 status fields apart from the event name. A separate shutdown during autosave restored the revision on the final receipt. Only the two save-progress fields changed in addition to the event name. Three early termination tests during observer setup also saved successfully.

The graphics driver exercises the in-game menu callbacks. A separate launch of the stock executable remained on the title screen during desktop automation and sent no join request. Manual navigation from the Steam launcher, nine physical computers, overnight play with nine, 10–16 players, limit-changing mods and Internet hosting remain unverified.

**Reproduction** uses the [commands above](#复测方法). Use a trusted LAN, a fresh directory per scenario and the host’s actual private IPv4 address. Build with the .NET 10 SDK and copy the complete output to the Apple Silicon host. The client Mac needs its own game installation, the .NET 10 SDK, Python 3, Clang and Rosetta for the x64 game runtime. Use `--game` for a non-default `Contents/MacOS` path.

1. For one visitor, start the host with `--hold-eight`. Wait for `READY eight UDP observers`. Enter the host IP in Co-op → Join LAN Game or run `--visit-ninth` on a fresh probe. Leave and rejoin the ninth slot. The eight observers remain online until shutdown. Skip sleep.
2. For nine windows, omit `--hold-eight` and start a new directory. Run `--ninth-join --windowed`. Once everyone has left and `saving` is false, record the world ID, revision and clock. Stop with Ctrl+C and wait for the saved event. Restart with the same directory and exact world ID. Add `--resume` on the client. Stop safely after the second run.
3. For network-only testing, repeat with a third directory and omit `--windowed` from both commands. Add `--resume-time 610` to the second command if the first run saved at 06:10. Avoid sharing raw logs, which can contain addresses, local paths and session IDs.

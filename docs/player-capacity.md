# 独立服人数与扩容

[English](#english)

新档默认四人，支持 1–8 名玩家。服务端不占床位。这里的人数是可同时操作的角色数，同一角色不能同时登录两次。适用于本项目的独立服存档，不接受游戏本体的 XML 存档。SMAPI 和多人模组都不是扩容的前提。

第九位原版玩家已完成[独立实验档的入场测试](mp2-ninth-join.md)。实验档只有八张床，请勿用于日常联机。

## 新建与扩容

- 新建八人档可在管理器中选「8 人」，或在独立包目录运行 `./start.sh --new-players 8 --data ./farm`。默认仅本机可连。局域网开服时另加 `--bind` 和主机的局域网 IPv4 地址。
- 打开旧档时忽略 `--new-players` 和 `--new-wallet`。只有单独执行扩容才会改变已保存的人数。
- 等所有玩家退出，安全停服并等到保存成功。管理器的「存档管理」会读取当前快照，选择「扩至 4 人…」或「扩至 8 人…」，核对后点「备份并扩容」。用命令行则在解压目录执行下面的对应步骤。把 `./farm` 换成原有存档目录，默认目录是 `./lan-data`。

```sh
./start.sh --data ./farm --farm-report
# 仅两人档执行
./start.sh --data ./farm --expand-players 4
# 仅四人档执行
./start.sh --data ./farm --expand-players 8
./start.sh --data ./farm --farm-report
```

每次成功会输出世界 ID、修订号、原人数、新人数和备份路径。核对两份报告中的 `WorldId`、`Players`、`Calendar` 与 `Wallet`，再用原命令开服。扩容时会重新排列部分床位，为房门和两侧的床留出过道。保留原有角色、位置、背包和经营进度。新角色有自己的工具，分账时初始余额为零，共享时沿用原来的团队余额。

仅支持标准的 2 → 4 → 8 路径。不支持跳级、缩容、替换已退役角色或在过夜结算中扩容。目录正被使用、当前一代损坏、床位、过道或新角色出生点被堵住时，先解决提示的问题。旧版本存档如需升级，先另存一份，再用当前版本打开副本并正常停服。

## 同时选角与掉线

两个人在选角页看到同一个空位时，先通过服务端校验的人会拿到这个角色。另一人可退出选角页再加入，选择其他空位。若已满员，需要等玩家离开。

正常退回标题页时，服务端收到游戏退出通知或连接断开事件就会释放原角色。突然断网或两种通知都没送达时，原角色可能仍显示在线。等约 25 秒再连接同一地址，选择原角色即可。若最后一人的连接意外中断，等待超时的这段时间里农场仍会走时。

## 回退

每一步在存档旁创建一个独立的 `ValleyBackup-…` 目录，内含扩容前的当前快照原件与对应的 `current.json`。服务端重新读取并校验备份后才提交新人数。需要额外文件和历史快照时，先用「备份整个目录」。

恢复时，选择「恢复此备份」或「从备份恢复…」创建新农场。命令行用户可将完整的备份目录复制到一个全新路径，再用 `--data` 打开该副本。保留原档，确认日期、余额和人数后再让玩家加入。回退副本不包含扩容后的进度。

## English

A new standalone farm defaults to four playable slots. Choose 1–8 when creating it. The server takes no slot and each character can be claimed once. This feature uses this project's own saves. It does not import vanilla XML saves or require multiplayer mods.

The [ninth-player LAN probe](mp2-ninth-join.md#english) passed on a separate experimental save. It has eight usable beds and covers admission only.

Create an eight-player farm with `./start.sh --new-players 8 --data ./farm`. For a LAN host add `--bind` followed by the host's private IPv4 address. The default listener is loopback. Creation flags preserve the roster and wallet of an existing farm.

Stop the host safely and wait for its final save. In **存档管理** select the next capacity and confirm **备份并扩容**. Alternatively use the commands above with the correct data directory (default `./lan-data`). Run the 4-slot command only for a two-player farm, then the 8-slot command only for a four-player farm. Compare the world ID, roster, calendar and wallet in the reports before restarting normally.

Expansion adds characters and tools, repositions beds to keep the aisles open, and preserves existing inventory, balances and progress. New personal wallets start empty. The shared balance stays unchanged. No skipping, shrinking or reusing retired IDs. Finish the night and clear obstructions before upgrading. Resolve any lock or damaged snapshot before retrying.

If two players see the same slot, the first valid claim wins. Reopen the selection screen to pick a different character, or wait for a vacancy. On return to title, the host frees the slot on either the game's leave message or a transport disconnect. An abrupt loss with neither notification may leave the character online for about 25 seconds. Reconnect to the same address and reclaim that character after the timeout. The farm clock can keep advancing during this interval even if the last player has lost connectivity.

Each step first verifies an independent `ValleyBackup-…` directory beside the farm. It contains the exact latest committed snapshot and its manifest. Use the full-directory backup feature for extra files and older generations. Restore the desired backup into a **new** farm with the manager or copy the backup to a fresh directory and pass that copy to `--data`. Keep the original. The restored farm does not include later progress.

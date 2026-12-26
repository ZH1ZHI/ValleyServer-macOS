# 独立服快照与恢复 / LAN snapshot history

[English](#english)

## 只读检查

在发行包目录执行。把 `./lan-data` 换成实际的独立服农场目录。发行包中的 `./启动独立服.command` 接受相同参数。

```sh
./start.sh --data ./lan-data --snapshot-report
```

服务端校验 `current.json` 引用的每一代快照的 SHA-256、世界 ID 和模型，返回一行 JSON。不会开服、创建锁、改写存档或自动回退。清单变化时请停服再试。输出不含角色名、存档路径或聊天。

| 字段 | 含义 |
| --- | --- |
| WorldId / Revision / PreviousRevision | 世界 ID、当前修订号、上一代修订号。只有一代时最后一项为 null |
| Snapshots | 目录顶层的 `snapshot-*.json` 数量 |
| ReferencedBytes | 当前及上一代快照合计的逻辑字节数 |
| UnreferencedBytes | 其他顶层快照的逻辑字节数，可能包含手动保留的历史 |
| RotationState / ManagedSnapshots | 轮换状态和已登记快照数。`Legacy` 代表未登记，`Managed` 为有轮换记录，`Invalid` 为登记或摘要异常，`Archive` 为自动备份 |
| UntrackedBytes | 未被两代清单引用且未通过登记校验的顶层快照字节数，是 UnreferencedBytes 的一部分 |
| Backup | 自动备份的状态、修订号和已引用字节数。`Verified` 已验证，`Missing` 未找到，`Blocked` 无法验证，`ReadOnly` 表示正在查看备份本身 |

顶层统计不计清单、其他文件、子目录或磁盘压缩。单独列出的备份字节数也只包含所引用的快照。未引用的文件也可能是旧服写入的备份，不能仅凭大小或文件名决定删除。

## 日常保存

独立服在 `current.json` 里登记新写入的快照。正常情况下，跨重启保留最近 16 份已登记快照。首次成功保存时建立 `auto-backup/`，此后每 8 次成功保存更新，保留最近两代备份。这里计算实际保存次数，同一修订号可以对应多份快照。自动备份可落后于当前进度，和主存档在同一磁盘。重要存档请另做异盘备份。

服务端先提交主存档，再检查自动备份、当前及上一代和待移除快照的归属、摘要及模型。备份路径被占用、备份损坏、快照被改写或检查失败时，控制台会提示暂停维护，已提交的主存档仍然有效。先停服、复制完整目录，再核对报告。不要直接清空 `auto-backup/`。出现问题的目录可以保留，另起新副本续玩。

旧版未登记的快照、手动备份和未发布的临时文件不会被扫描删除。索引丢失或格式未知时，会从新写入的快照重新登记。连续失败时最多记住 64 份额外待处理快照，超出的旧文件留在原处。因此 16 份是正常轮换目标，磁盘占用可能更高。

## 复制到新目录

先正常停服，等到出现 `Shutdown saved revision`。也可从完整的独立服备份开始。父目录要存在，目标目录必须尚未创建，且位于所有农场之外。

```sh
./start.sh --data ./lan-data --restore-to ./farm-copy
./start.sh --data ./farm-copy --snapshot-report
./start.sh --data ./farm-copy
```

默认只复制清单引用的两代原始字节，只有一代就复制一代。写入后重读校验再发布。原目录、旧快照和其他附件不变，不会自动清理旧档或替换启动路径。可以用 `--expect-world UUID` 核对世界 ID。需要保留全部历史时请另行备份完整目录。

任何一代损坏时默认拒绝复制。先确认要保留哪一代，再显式选择。例如，当前代损坏时可以使用下面的命令，接受回到上一代的进度。如果仅上一代损坏，改用 `--generation current`。两个选项都只复制一代。缺少清单或两代都损坏时请换完整备份。

```sh
./start.sh --data ./lan-data --restore-to ./recovered --generation previous
```

### 从自动备份恢复

先停服，再恢复到全新目录。自动备份不能直接作为运行目录。

```sh
./start.sh --data ./lan-data/auto-backup --snapshot-report
./start.sh --data ./lan-data/auto-backup --restore-to ./farm-rescue
./start.sh --data ./farm-rescue
```

## English

From an extracted LAN release, run `./start.sh --data ./lan-data --snapshot-report` with your own standalone farm directory. The command verifies SHA-256, world identity and the model of each generation in `current.json`. It prints one JSON object without opening the server, creating a lock or falling back to an older state. If the manifest changes during inspection, stop the host and retry.

`Snapshots` counts top-level `snapshot-*.json` files. `ReferencedBytes` sums the current and optional previous snapshot. `UnreferencedBytes` sums all other matching files, including possible manual archives. These are logical byte counts. They exclude subdirectories, manifests and filesystem compression. Never use size or file names alone to decide what to remove.

### Retention and automatic backup

`RotationState` indicates a legacy farm, managed history, an invalid index or an archive. `ManagedSnapshots` counts verified tracked generations. `UntrackedBytes` is the subset of unreferenced bytes outside verified ownership. `Backup` shows the status, revisions and logical snapshot size of the separate backup. Check for `Verified`, `Missing`, `Blocked` or `ReadOnly` when inspecting the archive itself.

The host normally retains the 16 most recent tracked generations across restarts. It creates `auto-backup/` on the first save and updates it every eight successful saves, keeping two generations. Saves can share a revision. Backups can lag behind live play. Keep an additional copy on another disk.

A failure to verify the backup or a retirement candidate pauses cleanup after the primary commit. Watch for warnings and inspect a stopped copy. A damaged or unknown index starts a fresh tracking period. Up to 64 extra pending entries can be retried. Older untracked files stay in place. Legacy snapshots, manual backups and interrupted files can make disk usage exceed the normal target.

After shutdown, use `./start.sh --data ./lan-data/auto-backup --restore-to ./farm-rescue` to recover from the read-only automatic archive. Then start the new directory with `./start.sh --data ./farm-rescue`.

### Restore into a new directory

After a clean shutdown, run `./start.sh --data ./lan-data --restore-to ./farm-copy`. The parent must exist and the destination must be new and outside existing farms. Use `--expect-world UUID` to guard against selecting the wrong farm. The host copies the manifest's one or two snapshots byte for byte, verifies them again and publishes a new directory. The source keeps its history, metadata and unrelated files. Back up the whole directory separately if you need them. Inspect the copy and explicitly switch to `./start.sh --data ./farm-copy`.

If either generation is damaged, the default operation fails. Add `--generation current` or `--generation previous` to copy only that generation. Selecting the previous one rolls back progress **in the copy**. A missing manifest or two damaged generations require another backup.


## 无窗口验收记录 / Headless checks

> 以下数据仅对应历史版本。验证手头的压缩包时请使用与它同名的 `.sha256` 文件。原始报告位于源码仓库的 `docs/evidence/` 目录。
> The results below cover an earlier build. Verify your ZIP against its own `.sha256` file. The source repository keeps the historical reports under `docs/evidence/`.

服务端构建 `89c52c6`，管理器恢复修正 `3353aca`。当时的独立服压缩包 SHA-256 为 `cbb56a216843d10893686cbbc0e4d88af5598c43c141c94bde8241964c4a5bd0`。测试使用自建隔离农场。人工图形操作留待实测。

- 本机和另一台 Apple Silicon Mac 上的发行版分别通过 329 项引擎、258 项 LAN 检查，两端通过项逐条相同。两端均通过 30 次进出与强制结束测试进程后重连、22 次正常进程启停。另有本机 39 项无窗口管理器测试、53 项 Python 测试和 48 个使用已安装客户端程序集的本机联机场景。
- 旧版第 2,499 天的测试档有 1,459 个顶层快照，共 3,186,333,146 字节。在新目录中恢复两代只需 5,916,480 字节快照。两代逐字节相同，农场报告一致。原目录不变。126 个阶段的独立压缩证据共 19,122,243 字节，离线复核结果与原报告 `p1-island.json` 一致。
- Mac mini 主持普通双人农场，另一台 Mac 上的两名无窗口协议测试玩家使用 1.6.15.24356 客户端程序集。每阶段均正常停服并校验备份。各阶段的日期、余额、过夜次数和物品流水均与此前的双人农场记录 `ranch-local.json` 一致。使用当时已有的建造和购买动物指令。未验证真人菜单。
- 最后分别从主目录、自动备份恢复到新目录。两份 `--farm-report` 各自与其来源一致。此例两种来源恰好同为修订号 13,209。自动备份在其他阶段可以落后于当前修订号。

The same ARM64 release passed 22 clean process restarts on each Mac plus interruption and reconnect checks. A pair of headless peers on a separate Mac ran the 12 stages below against the Mac mini. All stages verified the backup. Both final restores matched the source farm reports. These checks use the existing construction and livestock commands and leave human UI testing open.

| 阶段 / Stage | 天 / Day | 金币 / Gold | 修订 / Revision | 主快照数 / Live files | 最新备份修订 / Backup revision |
| --- | ---: | ---: | ---: | ---: | ---: |
| spring | 1 | 0 | 220 | 2 | 1 |
| spring-resume | 1 | 0 | 224 | 3 | 1 |
| spring-market | 2 | 195 | 342 | 5 | 1 |
| ranch-funds | 4 | 585 | 950 | 8 | 1 |
| income-0 | 29 | 5460 | 7940 | 16 | 7347 |
| income-1 | 50 | 10290 | 12448 | 16 | 11987 |
| coop-store | 50 | 10290 | 12582 | 16 | 11987 |
| coop-build | 50 | 1390 | 12674 | 16 | 12586 |
| coop-ready | 53 | 1390 | 12804 | 16 | 12804 |
| coop-stock | 53 | 340 | 12892 | 16 | 12804 |
| coop-care | 57 | 390 | 13205 | 16 | 13003 |
| coop-confirm | 57 | 390 | 13209 | 16 | 13209 |

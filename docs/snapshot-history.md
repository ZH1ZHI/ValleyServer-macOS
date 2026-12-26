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

这两个字节数都不计清单、其他文件、子目录或磁盘压缩。未引用的文件也可能是旧服写入的备份，不能仅凭大小或文件名决定删除。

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

## English

From an extracted LAN release, run `./start.sh --data ./lan-data --snapshot-report` with your own standalone farm directory. The command verifies SHA-256, world identity and the model of each generation in `current.json`. It prints one JSON object without opening the server, creating a lock or falling back to an older state. If the manifest changes during inspection, stop the host and retry.

`Snapshots` counts top-level `snapshot-*.json` files. `ReferencedBytes` sums the current and optional previous snapshot. `UnreferencedBytes` sums all other matching files, including possible manual archives. These are logical byte counts. They exclude subdirectories, manifests and filesystem compression. Never use size or file names alone to decide what to remove.

### Restore into a new directory

After a clean shutdown, run `./start.sh --data ./lan-data --restore-to ./farm-copy`. The parent must exist and the destination must be new and outside existing farms. Use `--expect-world UUID` to guard against selecting the wrong farm. The host copies the manifest's one or two snapshots byte for byte, verifies them again and publishes a new directory. The source keeps its history, metadata and unrelated files. Back up the whole directory separately if you need them. Inspect the copy and explicitly switch to `./start.sh --data ./farm-copy`.

If either generation is damaged, the default operation fails. Add `--generation current` or `--generation previous` to copy only that generation. Selecting the previous one rolls back progress **in the copy**. A missing manifest or two damaged generations require another backup.

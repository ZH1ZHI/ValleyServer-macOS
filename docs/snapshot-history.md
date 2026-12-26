# 独立服快照与恢复 / LAN snapshot history

[English](#english)

## 只读检查

在发行包目录执行。把 `./lan-data` 换成实际的独立服农场目录。源码中的 `./启动独立服.command` 接受相同参数。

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

## English

From an extracted LAN release, run `./start.sh --data ./lan-data --snapshot-report` with your own standalone farm directory. The command verifies SHA-256, world identity and the model of each generation in `current.json`. It prints one JSON object without opening the server, creating a lock or falling back to an older state. If the manifest changes during inspection, stop the host and retry.

`Snapshots` counts top-level `snapshot-*.json` files. `ReferencedBytes` sums the current and optional previous snapshot. `UnreferencedBytes` sums all other matching files, including possible manual archives. These are logical byte counts. They exclude subdirectories, manifests and filesystem compression. Never use size or file names alone to decide what to remove.

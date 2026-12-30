# Mac mini 独立部署与原版重连 · UI-4.2

2026-12-13 · [Issue #6](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/6) · [草稿 PR #8](https://github.com/ZH1ZHI/ValleyServer-macOS/pull/8)

**局域网双机验收通过，公开分发仍待验证。** Mac mini 上的管理器能创建普通农场，MacBook 的原版客户端能加入、退出并在服务端重启后继续游戏。升级、重连和纯 CLI 使用了不同的测试档，结果分别记录。

## 环境与分发限制

- 服务端为 Apple M4 Mac mini，macOS 15.8.3 arm64。常规安装位置未见 Steam、游戏本体、Xcode 或 .NET SDK。机器上已有 Apple Command Line Tools。
- 客户端为 M1 Pro MacBook Pro，macOS 26.4.1。普通档由用户使用 Steam 原版 1.6.15 手动操作。购物档使用本机 1.6.15.24356 游戏程序集和测试组件驱动，独立于手动验收。
- 管理器 0.3.2 对应 `ecf8092`，0.3.3 对应 `dfeace1`。截至 `1482ff8`，其后只新增测试与文档。三个包均经 SSH 传输，两端 SHA-256 一致。未向开服机复制游戏本体。
- 两版应用都通过 `codesign --verify --deep --strict`。两版均为 ad hoc 签名，无 Team ID，未公证。开启系统评估时，`spctl --assess --type execute` 均返回 `rejected`。通过 SSH 复制的 0.3.3 能正常打开。此结果不涵盖带下载隔离标记的浏览器下载。保留系统安全设置。
- 本轮没有在完全未安装开发工具的新系统上测试。另一次测试仅对部署脚本及其子进程限制开发目录的读取和执行，确认读取已安装的 clang 被拒绝后，内置服务端和独立 CLI 仍通过。图形应用按常规方式启动，未套用这层限制。

## 普通农场与原版直连

| 操作 | 存档版本 | 春 1 日 | 观察结果 |
| --- | ---: | ---: | --- |
| Mac mini 用 0.3.3 创建普通双人共享档 | 1 | 06:00 | 管理器子进程绑定所选局域网 IPv4 和 UDP 24642 |
| MacBook 选第一个角色，走动后退回标题 | 26 | 06:50 | 用户确认界面从 1/2 回到 0/2，位置与初始值不同 |
| 通过界面安全停服，同一农场重新启动 | 26 | 06:50 | 旧进程退出，新进程重新绑定原端口，保存内容与首次退出一致 |
| 原版重连同一角色，再次走动并退出 | 80 | 07:10 | 角色位置再次变化，世界标识、两名玩家的背包及共享钱包与首次退出一致 |

用户未记录第二次的具体物品和余额。比对依据为服务端两次提交的完整库存和钱包字段，普通档未发生交易。逐代核对了清单中的 SHA-256。最后一次客户端退出后服务端仍在监听。核对父进程、程序路径、端口和存档后，向测试子进程发送管理器同样使用的 SIGTERM。最终保存生成新快照，内容与版本 80 的退出快照逐字节一致。三个测试端口均已释放。

复验时在可信局域网选择实际网卡，保持普通双人共享档和默认端口。客户端在「合作 → 加入局域网游戏」输入管理器显示的地址。每次退出后先留存清单和对应快照，等安全停服完成再启动同一档。确认版本、角色位置和时间推进，同时核对世界标识、库存和余额。请勿将个人存档、日志或设备地址提交到仓库。

## 带交易的跨版本重连

单独使用仓库的 [商店场景](../tests/ValleyServer.Lan.GameTests/Scenes.cs) 和测试档。两次从命令行启动对应应用内的服务端，在同一局域网接口和 UDP 24648 上依次运行。此项验证存档兼容性，未覆盖替换应用后的最近列表迁移。

| 步骤 | 存档版本 | 共享余额 | turnip-seed | bean-seed | 购买记录 |
| --- | ---: | ---: | ---: | ---: | ---: |
| 初始商店测试档 | 1 | 100 | 10 | 3 | 0 |
| 0.3.2 进店、对话、购买、退出 | 14 | 80 | 11 | 3 | 1 |
| 0.3.3 恢复并在店内重连 | 14 | 80 | 11 | 3 | 1 |
| 再购买一次并退出 | 17 | 20 | 11 | 4 | 2 |

两轮都记录到 0 → 1 → 0 人和最终保存回执。客户端在第二次交易前验证了重连地点、余额和两种种子的数量。服务端快照确认同一世界的两笔购买各计一次。

## 复测内置服务端与纯 CLI

将两个可信预览包和独立 CLI 包解压到不同目录，先与可信来源核对摘要。以下命令从仓库根目录执行，或将 [部署测试脚本](../macOS/Tests/deployment-smoke.sh) 单独复制到开服机后调整路径。需要空闲的本机 UDP 24649。

```sh
/bin/sh macOS/Tests/deployment-smoke.sh \
  v032/ValleyManager.app v033/ValleyManager.app cli/ValleyServer-Lan-osx-arm64
```

脚本在临时目录创建三人分账档，依次使用旧版内置服务端、新版内置服务端和独立包的 `start.sh`。使用隔离的 HOME、系统 PATH 和不存在的 DOTNET_ROOT。每轮等待心跳，正常停服，核对实际路径、世界标识、角色数、钱包模式、保存回执、快照文件名和 SHA-256。无人加入时三次保存的完整快照一致。脚本不启动 GUI，也不会复用 CLI 目录里的存档。

## Release status

A vanilla 1.6.15 client joined the M4 Mac mini, disconnected, rejoined after a host restart and advanced the same farm. The server-side inventories and wallet matched. A separate instrumented shop test retained a purchase across 0.3.2 → 0.3.3 and saved another purchase after reconnecting. The standalone CLI reopened an unchanged three-slot farm.

The Mac mini had Apple Command Line Tools installed. A second host and CLI run passed with access to the developer directories denied. Both ad hoc builds failed the Gatekeeper distribution assessment. A clean Mac without developer tools and a downloaded, Developer ID signed and notarized build still need first-launch verification.

## 单机交易档升级演练 / Local upgrade rehearsal

在有 .NET 10 SDK、编译工具和本机客户端的开发 Mac 上执行。给出两个可信版本中实际的服务端路径，以及新版 CLI 的启动脚本。只使用全新的临时目录和本机回环端口，禁止将个人存档作为输入。脚本会打印独立证据目录。

```sh
python3 -B tests/ValleyServer.Lan.GameTests/local_upgrade.py \
  --old "/path/to/old.app/Contents/Resources/Server/ValleyServer.Lan" \
  --new "/path/to/new.app/Contents/Resources/Server/ValleyServer.Lan" \
  --cli "/path/to/ValleyServer-Lan-osx-arm64/start.sh"
```

旧端从两人共享档第一天开始，采集、出货、结算到 195g 后停服。新版和原版分别从该备份的独立副本继续，到第 4 天核对 585g、出货、背包和原有交易记录。回滚会回到升级前的进度。第三份副本故意损坏当前快照，检查默认拒绝恢复、指定上一代时逐字节恢复，并核对原备份没有变化。

The older and newer hosts advance independent copies of a paid, stopped two-player farm. Rolling back uses the pre-upgrade backup. Progress earned after that backup stays in the upgraded copy. This test does not establish downgrade compatibility, GUI behavior or multi-device connectivity.

# Valley Manager · 0.4.0 预览版

[Issue #6](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/6) 的原生管理窗口，适用于 Apple Silicon、macOS 13 或更高版本。同一窗口可并行管理多个独立联机版农场。只使用命令行或 SSH 时无需安装本应用。

## 在另一台 Mac 上部署

在开服机上完整解压经过校验的预览包，打开 `ValleyManager.app`。内置服务端自带运行时，开服机无需安装 Steam、游戏本体或 .NET SDK。要升级，先安全停服、退出并备份整个存档目录，再换用新应用。也可使用[独立 CLI 包](../README.md#独立联机测试版)，在解压目录运行 `./start.sh`。CLI 默认使用自己的 `lan-data/`。使用同一存档前，先停掉管理器中的农场，再用「复制启动命令」或给 CLI 指定 `--data` 绝对路径。

[Mac mini 双机实测](../docs/manager-deployment.md)已验证局域网原版重连和旧存档升级。当前预览包只有临时签名，Gatekeeper 分发评估未通过。通过 SSH 传输的本地测试包能运行，浏览器下载后首次启动仍待签名、公证和复验。

## 本机试用

1. 打开 `dist/ValleyManager.app`。首次使用选「新建农场」，设置本机显示名称、1–8 个角色位（默认四人）和钱包。默认仅本机，从 UDP 24642 起建议空闲端口。需要同一子网联机时再选择实际网卡。独立服没有 Steam 身份校验，仅在可信网络中启用。
2. 点击「创建并启动」。显示「运行中」后才可复制地址。在原版客户端选择「合作 → 加入局域网游戏」，输入管理器显示的完整地址。无人在线时世界时间暂停，服务器仍在监听。
3. 关窗后农场继续运行，从菜单栏、程序坞或 ⌘1 重新打开主窗口。使用「安全停服」保留管理器，按 ⌘Q 则可选择保存停服后退出或取消。应用收到最终保存回执并确认进程正常退出后才显示「已安全停服」。失联或保存失败时请检查日志，避免强制退出。
4. 续玩时从最近列表选择，或用「打开农场」选择包含 `current.json` 的独立服目录。角色位、钱包和场景预设仅新建时生效。应用内名称不改变客户端看到的农场名。

默认存档在 `~/Library/Application Support/ValleyServer/Farms/`，可以在新建时另选空文件夹。场景测试预设在「高级设置」里。不要删除 `.lan.lock` 或让两个进程写同一个目录。备份时先停服，保留整个目录。不能导入游戏本体或游戏依赖版的存档。

「复制启动命令」生成指向当前应用内服务端的绝对路径。停服后可直接在这台 Mac 的终端运行。移动应用后需重新复制。管理器不接管终端进程。可选的本机状态流见 [LAN 接口说明](../src/ValleyServer.Lan/README.md)。

## 导出脱敏诊断

1. 在主窗口选中需要排查的农场，点侧栏「导出诊断…」。即使还未启动、启动失败或已停服，也能预览。报告固定在打开时的状态，重新打开可获取最新状态。
2. 核对完整 JSON 后，点「保存 JSON…」，选择存放报告的文件夹。保存后可点「在访达中显示」。取消预览不会生成文件。管理器不会自动发送报告，请在分享前自行检查。
3. 文件名为 `ValleyManager-Diagnostics.json`，重名时依次尝试 `-2` 至 `-100`，不覆盖已有文件。含 `current.json` 或 `.lan.lock` 的农场目录不能作为保存位置。

报告包含管理器、macOS 主次版本、协议版本、受管进程数以及所选农场的状态。网络和端口只显示类别。仅运行中且人数有效时提供 `live`，包括在线人数、容量、运行阶段、保存状态和是否有未保存进度。`finalSaveConfirmed` 仅在已确认安全停服时为真。`problem` 仅提供配置、启动、异常退出、心跳超时或手动保存失败等类别。

发现配置、启动、异常退出、心跳或保存问题时，预览会给出本机排查建议。建议与预览同时生成，切换农场不会改变已打开的报告。建议不会写入 JSON。

报告不包含农场名、玩家名、世界标识、路径、IP、具体端口、日志、错误原文或存档内容。界面里的「最近日志」仍是原始日志，请避免直接公开。

## 同时运行多个农场

启动第一座农场后，点「新建农场」或「打开农场…」，为第二座选择不同的目录和端口。新建时会跳过其他农场已经选用的端口，包括仍在启动的农场。按左侧列表切换，右侧概览只显示选中的农场。菜单栏可逐行复制地址、启动和停服，关闭窗口不影响后台运行。

在同一台 Mac 上用原版 1.6.15 客户端实测，默认 UDP 24642 只填 `127.0.0.1`，进入春 1 日的双人档。输入 `127.0.0.1:24643`（英文冒号）可进入春 2 日的四人档。两座农场同时运行，客户端依次加入。其他设备不能使用这个回环地址。跨机时请先选择局域网网卡，再复制对应农场的地址。

安全停服后，打开「存档管理」查看实际角色数。两人档可扩至四人，四人档可扩至八人。确认后先备份再写入，详见[扩容与回退](../docs/player-capacity.md)。

按 ⌘Q 会列出本次退出涉及的所有农场、端口和在线人数。取消后保持运行。确认后分别等待最终存档和退出结果，如有失败则保留管理器并选中异常农场。命令行或其他管理器启动的进程不受影响。

## 存档管理

- **立即保存**　运行中在「已保存版本」旁点击。看到「手动保存已确认」后，该版本已写入存档，玩家可以继续在线。回执版本必须达到点击时已知的进度。等待期间产生的新进度留待下次保存。世界没有新进度时版本号可以不变。跨日结算或正在保存时请稍候。退出时仍须安全停服。最终回执若落后于本次运行已知的最高版本，管理器会提示未确认最终存档。
- **查看占用**　选中农场，打开侧栏「存档管理」。显示目录所有普通文件的总字节数，包括隐藏文件和子目录。点刷新重新统计。APFS 共享数据块可能使实际磁盘用量不同。
- **自动备份**　同版本独立服首次保存和此后每 8 次成功保存会更新农场内的 `auto-backup/`，最多两代。停服后用「从备份恢复」选择这个子目录，管理器会创建可启动的新副本。请保留原目录。见[轮换、占用与恢复](../docs/snapshot-history.md)。
- **备份**　先安全停服，再点「备份整个目录」。管理器在 `~/Library/Application Support/ValleyServer/Backups/` 创建含农场名和 UTC 时间的新目录。点蓝色目录名可在访达定位。备份包含目录内的附加文件，请只选择专用存档目录。建议另存一份到其他磁盘。
- **恢复**　「恢复此备份」使用本次会话刚生成的副本。「从备份恢复…」可另选含 `current.json` 的完整目录。管理器复制到临时目录，校验清单、目标快照 SHA-256 和世界模型。成功后在 `Farms/Restored-…` 创建并选中新农场，不自动开服。原档和备份保持原样。
- **回退**　如果当前快照损坏，只有上一代通过校验时才会提示「从上一代恢复」。确认后会缺少上一代之后的进度。清单无法解析或两代都无效时，改选其他完整备份。取消或校验失败不会添加农场。备份和恢复拒绝符号链接、特殊文件及被服务端锁定的目录。

## 全部安全停服

1. 在侧栏或菜单栏选择「全部安全停服…」。核对农场名、UDP 端口和在线人数。人数待确认时，仍可能有玩家在线。取消会保留连接。
2. 点击「保存并全部停服」会断开这些农场的玩家。管理器保持打开，逐个显示结果。只有收到有效的最终保存回执并确认进程正常退出，才会显示绿色的快照版本。
3. 选择「后台继续」后，可从侧栏查看进度或「上次停服结果」。只保留本次打开管理器期间最近一批的结果。重新启动一座农场不会修改上次结果。

如果出现「未确认保存」，点「查看农场」检查错误和最近日志。若等待超时，进程可能仍在运行，请先确认状态，勿重复启动或覆盖目录。其他已确认保存的农场可以独立重启。

## 端口和存档目录

新农场会从 UDP 24642 起检查至多 256 个候选端口。换网卡后可点「查找空闲端口」重新选择，也可以手动填写。打开已有农场会保留原配置。检查只在所选本机地址短暂绑定端口，不发送网络数据，也不预留端口。

启动时会检查存档绝对路径、目录锁和端口。若已有服务占用，管理器会提示并阻止重复启动。最终以服务端实际获取目录锁和监听成功为准。若其他程序在检查后抢占端口，初始存档可能已经写入。此时保留原目录，点「查找空闲端口」再启动即可。管理器会按旧档读取，避免重新创建世界。

## 菜单栏和实时概览

- 点菜单栏的叶子查看农场列表。数字表示正在监听的农场数，空服暂停仍计入总数。沙漏表示启动或停服中。部分失联时显示已确认的数量和问号，并隐藏失联农场的实时人数和地址，避免误用旧状态。
- 点「启动」或「停服」操作对应农场，点复制图标获取当前地址。有人在线或状态失联时会要求确认停服。点「新建」进入主窗口设置新档。切换农场不会中断其他联机。
- 主窗口显示活跃端口和最近成功保存的版本。每秒更新在线人数和实际角色位，离线时不显示上次位置。共享钱包只显示一次总额，分账显示每个角色的余额。今天和明天的天气均指农场所在区域。
- 关闭窗口会释放概览视图，菜单栏仍可操作。管理器只控制自己启动的进程，退出应用前需要先停服。

[查看 M1 Pro 实测报告](../docs/manager-performance.md)，对比纯 CLI、菜单栏常驻和主窗口展开时的 CPU 与内存，并查看空服、反复进出和中断恢复测试。

## 开发与验证

安装 Xcode（Swift 5.9+）和 .NET 10 SDK，在仓库根目录执行以下命令。首次构建需要可用的 NuGet 包源。

```sh
./macOS/build-app.sh
./macOS/Tests/bundle-smoke.sh
./macOS/Tests/bundle-dependencies.sh
VALLEY_SERVER_EXECUTABLE="$PWD/dist/ValleyManager.app/Contents/Resources/Server/ValleyServer.Lan" \
  swift test --package-path macOS
```

仅修改 Swift 时可用 `./macOS/build-app.sh --reuse-lan` 复用已验证摘要且支持 `--status-json`、`--manager-input` 和 `--farm-report` 的 LAN 包。即使 ZIP 摘要正确，构建也会在替换应用前检查包内 ARM64 依赖。如果出现 Homebrew 等外部库路径，请去掉 `--reuse-lan` 重新构建。依赖回归测试只对临时副本加入测试库。可用 Xcode 打开 `macOS/Package.swift`，未打包调试时在运行配置中指定同一环境变量。未提供变量时，Swift 测试会跳过真实服务端联测。

应用使用本地 ad hoc 签名，尚未公证。请在停服、退出后重新构建。安装包不包含游戏资源、SDK、用户配置或存档。远程管理仍待开发。

## English

The optional SwiftUI manager can run multiple standalone LAN farms concurrently on Apple Silicon with macOS 13 or later. The preview UI is in Chinese. Build from the repository root using the commands above. The local ad hoc build is not notarized. The bundled host needs no separately installed .NET runtime or game.

With `--reuse-lan`, the build verifies both the ZIP checksum and the embedded host’s ARM64 dependencies before replacing the app. If a dependency points to Homebrew, rebuild without this flag. The regression test adds a library only to a temporary copy.

See the [Mac mini deployment and reconnect report](../docs/manager-deployment.md). Stop the farm, quit and back up the entire save directory before upgrading. The separate CLI package uses `./start.sh` and defaults to its own `lan-data/`. To reuse a stopped farm, pass its absolute path with `--data`. Both ad hoc builds failed the Gatekeeper distribution assessment. First launch after a browser download remains unverified.

Use **新建农场** to create a farm or **打开农场** to select a standalone save directory containing `current.json`. New farms allow 1–8 players and default to four. The default listener is loopback. Select a private network interface only on a trusted subnet. Use **安全停服** and wait for the confirmed save before switching to a copied CLI command. Closing the window keeps an active farm running. Reopen it from the menu bar or Dock, or press ⌘1 while the app is active. Quit with ⌘Q to save and stop or cancel. The manager only controls its own child processes. Existing CLI and SSH deployments remain independent.

In **Co-op → Join LAN Game**, enter the full address displayed by the manager. In a same-Mac test with the vanilla 1.6.15 client, `127.0.0.1` joined the two-slot farm on UDP 24642 (Spring 1). Entering `127.0.0.1:24643` joined the four-slot farm (Spring 2). Both farms were running concurrently. For players on other devices, select a LAN interface and share that farm’s LAN address. Loopback only works on the host Mac.

The menu bar counts listening farms, including a paused, empty farm. Click it to start or stop a recent farm, copy the live address, or open the new farm form. If status updates time out, a question mark replaces the count and the address is hidden. Switching the selected farm leaves other processes running. Each farm has its own save directory, UDP port and shutdown receipt. Quit prompts for all active farms, even while editing a new one.

### Export diagnostics

Select a farm and choose **导出诊断…** in the sidebar. Review the complete JSON, then use **保存 JSON…** to choose a folder. Reopen the preview for a fresh sample. The manager saves locally, numbers duplicate filenames and rejects folders containing `current.json` or `.lan.lock`. Nothing is uploaded automatically. Configuration, startup, exit, heartbeat and save errors show local troubleshooting tips in the preview. Tips use the same frozen snapshot and stay out of the exported JSON.

The report includes version information, the managed process count and the selected host’s state, network and port categories, save indicators and error category. Live counts appear only while running with valid occupancy. It omits names, identifiers, paths, IP addresses, port numbers, raw logs, error messages and saved game data. The on-screen log still contains raw text.

### Save, back up and restore

After a confirmed stop, **存档管理** offers the next supported roster size. See [offline expansion and recovery](../docs/player-capacity.md#english).

Use **立即保存** to save without disconnecting players. Wait for **手动保存已确认**. The receipt must cover the progress known when you clicked. The revision may stay the same if nothing changed. Progress made while waiting may need another save. Always stop the server safely before quitting. The manager requires the final receipt to cover the highest revision seen during this run.

Open **存档管理…** to check the total size of regular files, including hidden files and subfolders. Stop the farm safely before choosing **备份整个目录**. Each copy includes all extra files and goes under `~/Library/Application Support/ValleyServer/Backups/`. Use a dedicated world folder. Keep an additional copy on another disk.

Select **恢复此备份** for the latest copy made in this session or **从备份恢复…** to pick a folder containing `current.json`. The manager checks the manifest, selected snapshot SHA-256 and world model in a staging directory. A successful restore creates a separate `Farms/Restored-…` folder and selects it without starting the host. The original and backup remain unchanged. If the current snapshot fails validation, **从上一代恢复** requires confirmation and loses progress since that earlier generation. Cancel or choose another backup if the manifest or both generations are unusable. Locked folders, symlinks and special files are rejected.

### Performance and recovery

The [M1 Pro test report](../docs/manager-performance.md) compares host and manager CPU and memory with the CLI, menu bar only and dashboard open. It also covers idle hosting, repeated joins and recovery from a forced host exit.

### Managing multiple hosts

Choose **全部安全停服…** in the sidebar or menu bar to review the affected farms, ports and player counts. An unknown count may include connected players. Cancel to keep hosting, or select **保存并全部停服** to disconnect those players and stop the listed farms while keeping the manager open. Each confirmed save shows its snapshot revision after the host exits normally.

Choose **后台继续** to finish in the background. The sidebar keeps the latest batch report for this app session, even after a farm restarts. If a save is unconfirmed, select **查看农场** to inspect its logs. A timed-out process may still be running. Check its state before retrying or changing its files. Other farms with confirmed saves can restart independently.

The dashboard shows the active UDP port, last confirmed save, in-game date and time, farm weather, forecast and luck. Each slot lists the player and their current location while online. Shared gold appears once. Separate balances appear next to each character. The app follows the system light or dark appearance.

New farms suggest an available UDP port starting at 24642, checking up to 256 candidates. Existing farms keep their configured port. Use **查找空闲端口** to pick another port on the selected interface. Launch checks the absolute save path, directory lock and port without reserving them. The host makes the final decision. If another process takes the port after this check, the host may already have written the first snapshot. Keep that directory and retry with a different port to resume the same world.

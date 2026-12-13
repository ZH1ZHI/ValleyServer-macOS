# Valley Manager · 单农场预览版

[Issue #6](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/6) 的原生管理窗口，适用于 Apple Silicon、macOS 13 或更高版本。每次管理一个独立联机版农场。只使用命令行或 SSH 时无需安装本应用。

## 本机试用

1. 打开 `dist/ValleyManager.app`。首次使用选「新建农场」，设置本机显示名称、1–4 个角色位和钱包。默认仅本机，使用 UDP 24642。需要同一子网联机时再选择实际网卡。独立服没有 Steam 身份校验，仅在可信网络中启用。
2. 点击「创建并启动」。显示「运行中」后才可复制地址。原版客户端选择「合作 → 加入局域网游戏」。无人在线时世界时间暂停，服务器仍在监听。非默认端口的原版菜单连接方式待实测。
3. 关窗后农场继续运行，从程序坞重新打开。使用「安全停服」或 ⌘Q 退出。应用收到最终保存回执并确认进程正常退出后才显示「已安全停服」。失联或保存失败时请检查日志，避免强制退出。
4. 续玩时从最近列表选择，或用「打开农场」选择包含 `current.json` 的独立服目录。角色位、钱包和场景预设仅新建时生效。应用内名称不改变客户端看到的农场名。

默认存档在 `~/Library/Application Support/ValleyServer/Farms/`，可以在新建时另选空文件夹。场景测试预设在「高级设置」里。端口冲突时可能已经创建好存档，调整端口后使用原目录重试。不要删除 `.lan.lock` 或让两个进程写同一个目录。备份时先停服，保留整个目录。不能导入游戏本体或游戏依赖版的存档。

「复制启动命令」生成指向当前应用内服务端的绝对路径。停服后可直接在这台 Mac 的终端运行。移动应用后需重新复制。管理器不接管终端进程。可选的本机状态流见 [LAN 接口说明](../src/ValleyServer.Lan/README.md)。

## 开发与验证

安装 Xcode（Swift 5.9+）和 .NET 10 SDK，在仓库根目录执行以下命令。首次构建需要可用的 NuGet 包源。

```sh
./macOS/build-app.sh
./macOS/Tests/bundle-smoke.sh
VALLEY_SERVER_EXECUTABLE="$PWD/dist/ValleyManager.app/Contents/Resources/Server/ValleyServer.Lan" \
  swift test --package-path macOS
```

仅修改 Swift 时可用 `./macOS/build-app.sh --reuse-lan` 复用已验证摘要且支持 `--status-json` 的 LAN 包。可用 Xcode 打开 `macOS/Package.swift`，未打包调试时在运行配置中指定同一环境变量。未提供变量时，Swift 测试会跳过真实服务端联测。

应用使用本地 ad hoc 签名，尚未公证。请在停服、退出后重新构建。安装包不包含游戏资源、SDK、用户配置或存档。菜单栏、同时管理多个运行中的农场、自动备份与远程管理仍待开发。

## English

The optional SwiftUI manager runs one standalone LAN farm at a time on Apple Silicon with macOS 13 or later. The preview UI is in Chinese. Build from the repository root using the commands above. The local ad hoc build is not notarized. The bundled host needs no separately installed .NET runtime or game.

Use **新建农场** to create a farm or **打开农场** to select a standalone save directory containing `current.json`. The default listener is loopback. Select a private network interface only on a trusted subnet. Use **安全停服** and wait for the confirmed save before switching to a copied CLI command. Closing the window keeps an active farm running. Reopen it from the Dock. The existing headless workflow remains available independently.

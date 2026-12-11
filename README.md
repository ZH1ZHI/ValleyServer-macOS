# ValleyServer for macOS · 星露谷物语 macOS 服务端

[English](#english) · [简体中文](#简体中文)

> **In testing · 项目测试中**
>
> On an M1 Pro running Stardew Valley 1.6.15, we verified that a vanilla client can join locally, the server can save and restart, and a player can reconnect with the same farmhand. Joining over the internet via FRP, playing through multiple in-game days with several players, and compatibility with third-party SMAPI mods still need testing.
>
> 已在 M1 Pro 和星露谷 1.6.15 上验证原版客户端本机加入、服务端存档与重启，以及使用同一角色重连。通过 FRP 从外网加入、多人连续游玩多个游戏日、第三方 SMAPI Mod 兼容性仍待实测。

## English

Run a Stardew Valley farm as a native Apple Silicon process. Players join with their regular game client. The server runs independently of the game's window, Steam login and Docker. This build targets **Stardew Valley 1.6.15 (assembly 1.6.15.24356)** and includes the .NET 10 runtime.

### Start a farm

1. Use an existing Mac game installation or prepare a portable copy as described under **Game files on the host**. [Download the ARM64 server ZIP](packages/ValleyServer-3.1.1-macos-arm64.zip).
2. Extract the entire ZIP. In the extracted folder, double-click **启动服务器.command** or run `./start.sh` in Terminal. This private build has no Apple Developer ID signature or notarization, so macOS may prompt when opening a downloaded copy.
3. At the world picker, type `n` to create a farm or enter the number of an existing one. Wait for **Server is ready** and keep the console open.
4. In the game, choose **Co-op → Join LAN Game**. On the host Mac, enter `127.0.0.1`. On another computer on the same LAN, enter the host Mac's LAN IPv4 address. The default game port is **UDP 24642**.
5. Type `status` to see connected players. Type `stop` to save and shut down, then wait for the process to exit.

The launcher creates `config.json` and `saves/` beside `start.sh`. To move or upgrade a farm, stop the server, back up both, extract the new version into a fresh directory, then copy the configuration and saves into it.

### Game files on the host

The GitHub release package contains the server and its .NET runtime. Supply the game files from your own licensed Mac copy of Stardew Valley 1.6.15.

**To host without installing Steam**, copy the entire Mac game folder that contains `Contents/` into the extracted server folder. Rename the copy to `runtime` and place it beside `start.sh`. Check that `runtime/Contents/MacOS/Stardew Valley.dll` and `runtime/Contents/Resources/Content/Maps/Farm.xnb` exist. Double-click **启动服务器.command** or run `./start.sh`. You can move the whole folder to another Apple Silicon Mac.

The launcher uses an explicit `VALLEY_GAME_PATH` first, then `runtime/`, then the default Steam installation at `~/Library/Application Support/Steam/steamapps/common/Stardew Valley`. For a custom library, run `VALLEY_GAME_PATH="/absolute/path/to/Stardew Valley" ./start.sh`. The flat layout also works with the game DLLs and `liblwjgl_lz4.dylib` directly in `runtime/` and the assets under `runtime/Content/`. Set `VALLEY_CONTENT_PATH` if the assets are elsewhere.

The server checks the game assembly version at startup. After a game update, confirm that a compatible server build supports the new version before opening your regular farm.

### Connecting through FRP

When `frpc` runs on the Mac hosting the farm, configure a UDP proxy with `localIP = "127.0.0.1"`, `localPort = 24642` and `remotePort = 24642`. Allow **inbound UDP 24642** on the `frps` host and its cloud firewall. Players enter the `frps` public address in **Join LAN Game**. Direct IP connections do not authenticate Steam accounts. Restrict access to trusted players, for example with a private VPN or source-IP firewall rules.

### Build, compatibility and credits

From a source checkout on an Apple Silicon Mac, install the .NET 10 SDK, make the matching game's assemblies available and run `./scripts/build.sh`. The script produces `dist/ValleyServer-macos-arm64.zip`. The SDK is only needed to build the server.

Local protocol tests covered UDP discovery, farmhand selection and the join handshake. Intel Macs and other game versions remain untested.

Based on [Lixeer/ValleyServer v3.1.1](https://github.com/Lixeer/ValleyServer/tree/v3.1.1) under [Apache License 2.0](LICENSE). The port adapts the loader for ARM64 and reads the local game files without modifying them. Bundled runtime notices are in [licenses/](licenses/). Stardew Valley belongs to ConcernedApe.

## 简体中文

在 Apple Silicon Mac 上用独立进程运行星露谷农场，朋友用原版客户端加入。开服无需挂游戏窗口、登录 Steam 或安装 Docker。当前版本适配 **Steam 版星露谷 1.6.15（程序集 1.6.15.24356）**，压缩包自带 .NET 10 运行时。

### 开服与关服

1. 可以使用已有的 Mac 版游戏，也可以按下文「开服机上的游戏文件」准备便携副本。[下载 ARM64 服务端压缩包](packages/ValleyServer-3.1.1-macos-arm64.zip)。
2. 完整解压，在解压目录里双击 **启动服务器.command**，或在终端运行 `./start.sh`。这个私人测试包尚未经 Apple Developer ID 签名和公证，从网络下载后首次打开时，macOS 可能提示确认。
3. 在选档界面输入 `n` 创建农场，或输入已有存档的序号。看到 **Server is ready** 后保持控制台开启。
4. 在游戏中打开 **合作 → 加入局域网游戏**。同一台 Mac 填 `127.0.0.1`，同一局域网内的朋友填开服 Mac 的局域网 IPv4 地址。默认端口为 **UDP 24642**。
5. 在控制台输入 `status` 可查看在线玩家。关服时输入 `stop`，等待存档完成、进程退出。

服务端会在 `start.sh` 同级目录生成 `config.json` 和 `saves/`。迁移或升级时，先停服并备份这两项，把新版解压到新目录，再复制配置和存档。

### 开服机上的游戏文件

GitHub 上的发布包提供服务端和 .NET 运行时。游戏本体由开服者从自己合法持有的 Mac 版星露谷 1.6.15 中复制。

**开服机无需安装 Steam。** 将包含 `Contents/` 的整个 Mac 版游戏目录复制到解压后的服务端目录，将副本改名为 `runtime`，与 `start.sh` 并排。确认能找到 `runtime/Contents/MacOS/Stardew Valley.dll` 和 `runtime/Contents/Resources/Content/Maps/Farm.xnb`，即可双击 **启动服务器.command** 或运行 `./start.sh`。以后可以把整个目录一起迁移到另一台 Apple Silicon Mac。

启动器优先使用显式设置的 `VALLEY_GAME_PATH`，其次查找同目录的 `runtime/`，最后查找默认 Steam 安装位置 `~/Library/Application Support/Steam/steamapps/common/Stardew Valley`。若要指定其他游戏库，可运行 `VALLEY_GAME_PATH="/游戏绝对路径/Stardew Valley" ./start.sh`。原有平铺布局也可继续使用，将游戏 DLL 和 `liblwjgl_lz4.dylib` 直接放在 `runtime/`，资源放在 `runtime/Content/`。若资源另存他处，可显式设置 `VALLEY_CONTENT_PATH`。

启动时会检查游戏程序集版本。游戏更新后，先确认有兼容新版的服务端，再打开长期使用的农场存档。

### 通过 FRP 联机

`frpc` 运行在开服 Mac 上时，建立 UDP 代理，设置 `localIP = "127.0.0.1"`、`localPort = 24642` 和 `remotePort = 24642`。在 `frps` 公网服务器的防火墙和云安全组放行 **入站 UDP 24642**。朋友在「加入局域网游戏」中填 `frps` 的公网地址。IP 直连不验证玩家的 Steam 身份，建议通过私有 VPN 或来源 IP 白名单限制可访问的玩家。

### 编译、兼容性与致谢

在 Apple Silicon Mac 安装 .NET 10 SDK，准备好对应版本的游戏程序集，在源码仓库根目录执行 `./scripts/build.sh`。产物为 `dist/ValleyServer-macos-arm64.zip`。直接使用已打包版本开服无需安装 SDK。

本机协议测试覆盖了 UDP 发现、角色选择和入场握手。Intel Mac 和其他游戏版本仍待验证。

基于 [Lixeer/ValleyServer v3.1.1](https://github.com/Lixeer/ValleyServer/tree/v3.1.1)，沿用 [Apache License 2.0](LICENSE)。移植版适配 ARM64 加载流程，以只读方式使用本机游戏文件。运行时的许可说明见 [licenses/](licenses/)。星露谷物语归 ConcernedApe 所有。

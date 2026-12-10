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

1. Install the matching Mac game through Steam, or prepare the game files as described below. [Download the ARM64 server ZIP](packages/ValleyServer-3.1.1-macos-arm64.zip).
2. Extract the entire ZIP. In the extracted folder, double-click **启动服务器.command** or run `./start.sh` in Terminal. This private build has no Apple Developer ID signature or notarization, so macOS may prompt when opening a downloaded copy.
3. At the world picker, type `n` to create a farm or enter the number of an existing one. Wait for **Server is ready** and keep the console open.
4. In the game, choose **Co-op → Join LAN Game**. On the host Mac, enter `127.0.0.1`. On another computer on the same LAN, enter the host Mac's LAN IPv4 address. The default game port is **UDP 24642**.
5. Type `status` to see connected players. Type `stop` to save and shut down, then wait for the process to exit.

The launcher creates `config.json` and `saves/` beside `start.sh`. To move or upgrade a farm, stop the server, back up both, extract the new version into a fresh directory, then copy the configuration and saves into it.

### Game files on the host

By default the launcher reads the game in `~/Library/Application Support/Steam/steamapps/common/Stardew Valley`. For another Steam library, run `VALLEY_GAME_PATH="/absolute/path/to/Stardew Valley" ./start.sh`.

The host can also run without a Steam installation when it has the matching game assemblies, native LZ4 library and content from a copy you are authorized to use. For a portable layout with the DLLs and `liblwjgl_lz4.dylib` under `runtime/`, and the game data under `runtime/Content/`, run the following inside the extracted server directory. The ZIP and source repository omit the game's proprietary files.

```sh
VALLEY_GAME_PATH="$PWD/runtime" VALLEY_CONTENT_PATH="$PWD/runtime/Content" ./start.sh
```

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

1. 在 Mac 上通过 Steam 安装对应版本的游戏，或按下文准备游戏文件。[下载 ARM64 服务端压缩包](packages/ValleyServer-3.1.1-macos-arm64.zip)。
2. 完整解压，在解压目录里双击 **启动服务器.command**，或在终端运行 `./start.sh`。这个私人测试包尚未经 Apple Developer ID 签名和公证，从网络下载后首次打开时，macOS 可能提示确认。
3. 在选档界面输入 `n` 创建农场，或输入已有存档的序号。看到 **Server is ready** 后保持控制台开启。
4. 在游戏中打开 **合作 → 加入局域网游戏**。同一台 Mac 填 `127.0.0.1`，同一局域网内的朋友填开服 Mac 的局域网 IPv4 地址。默认端口为 **UDP 24642**。
5. 在控制台输入 `status` 可查看在线玩家。关服时输入 `stop`，等待存档完成、进程退出。

服务端会在 `start.sh` 同级目录生成 `config.json` 和 `saves/`。迁移或升级时，先停服并备份这两项，把新版解压到新目录，再复制配置和存档。

### 开服机上的游戏文件

启动器默认读取 `~/Library/Application Support/Steam/steamapps/common/Stardew Valley`。若使用其他 Steam 游戏库，可运行 `VALLEY_GAME_PATH="/游戏绝对路径/Stardew Valley" ./start.sh`。

开服机也可以不安装 Steam，直接使用你有权使用的对应版本游戏程序集、LZ4 动态库和游戏资源。在便携目录下，把游戏 DLL 和 `liblwjgl_lz4.dylib` 放入 `runtime/`，游戏数据放入 `runtime/Content/`，然后在服务端目录执行下列命令。发布包和源码仓库均不包含原版游戏的专有文件。

```sh
VALLEY_GAME_PATH="$PWD/runtime" VALLEY_CONTENT_PATH="$PWD/runtime/Content" ./start.sh
```

启动时会检查游戏程序集版本。游戏更新后，先确认有兼容新版的服务端，再打开长期使用的农场存档。

### 通过 FRP 联机

`frpc` 运行在开服 Mac 上时，建立 UDP 代理，设置 `localIP = "127.0.0.1"`、`localPort = 24642` 和 `remotePort = 24642`。在 `frps` 公网服务器的防火墙和云安全组放行 **入站 UDP 24642**。朋友在「加入局域网游戏」中填 `frps` 的公网地址。IP 直连不验证玩家的 Steam 身份，建议通过私有 VPN 或来源 IP 白名单限制可访问的玩家。

### 编译、兼容性与致谢

在 Apple Silicon Mac 安装 .NET 10 SDK，准备好对应版本的游戏程序集，在源码仓库根目录执行 `./scripts/build.sh`。产物为 `dist/ValleyServer-macos-arm64.zip`。直接使用已打包版本开服无需安装 SDK。

本机协议测试覆盖了 UDP 发现、角色选择和入场握手。Intel Mac 和其他游戏版本仍待验证。

基于 [Lixeer/ValleyServer v3.1.1](https://github.com/Lixeer/ValleyServer/tree/v3.1.1)，沿用 [Apache License 2.0](LICENSE)。移植版适配 ARM64 加载流程，以只读方式使用本机游戏文件。运行时的许可说明见 [licenses/](licenses/)。星露谷物语归 ConcernedApe 所有。

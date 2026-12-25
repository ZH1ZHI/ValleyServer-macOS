# Valley Manager 性能与稳定性实测 · UI-4.1

2026-12-13 · 0.3.3 · Apple M1 Pro · [Issue #6](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/6) · [草稿 PR #8](https://github.com/ZH1ZHI/ValleyServer-macOS/pull/8)

## 单座农场的实际占用

按纯 CLI、菜单栏常驻、主窗口展开的顺序，一人在线时总 CPU 均值为 **4.95% / 6.91% / 6.04%**，内存均值为 **80.2 / 133.7 / 139.3 MiB**。每组测量 180 秒，100% 代表一个逻辑核心。空服时游戏时钟暂停，服务端仍在监听连接。

内存单位为 MiB，主指标为物理内存占用（physical footprint）。最后两列只看管理器，已经包含在前面的合计值中。[每分钟数据](evidence/ui4-usage.csv) 另列服务端子进程与管理器的占用。

| 负载 | 模式 | 平均 CPU | CPU P95 | 平均内存 | 峰值内存 | 平均 RSS | 管理器 CPU | 管理器内存 |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 空服 | 纯 CLI | 3.68% | 4.99% | 55.1 | 56.6 | 44.5 | — | — |
| 空服 | 菜单栏常驻 | 5.57% | 6.35% | 116.5 | 118.1 | 146.9 | 0.083% | 48.5 |
| 空服 | 主窗口展开 | 5.34% | 5.62% | 114.6 | 116.5 | 218.7 | 0.068% | 49.4 |
| 一人在线 | 纯 CLI | 4.95% | 6.54% | 80.2 | 84.1 | 85.9 | — | — |
| 一人在线 | 菜单栏常驻 | 6.91% | 7.78% | 133.7 | 137.6 | 190.4 | 0.097% | 52.0 |
| 一人在线 | 主窗口展开 | 6.04% | 7.70% | 139.3 | 144.5 | 195.2 | 0.377% | 51.9 |

仅看本轮，一人在线时关窗后管理器自身的 CPU 均值从 0.377% 降到 0.097%，内存都在 52 MiB 左右。两轮服务端子进程的 CPU 则分别为 5.67% 和 6.82%，所以菜单栏组的总 CPU 更高。优先节省内存可以直接用 CLI。需要图形管理时，关窗可以减少概览刷新，但无法据此保证进程合计更省 CPU。

## 稳定性

- **空服 30 分钟**。独立的发布版服务端启用状态流，收到 1,800 次心跳，最长间隔 1.024 秒。在线数保持为 0，世界标识、版本 1、春 1 日 06:00 均未变。发送 SIGTERM 后收到保存回执，正常退出，重新读取快照并核对 SHA-256。
- **空服内存趋势**。上述进程在约第 390 至 1,590 秒期间，平均 CPU 3.45%，平均内存 60.1 MiB，采样峰值 61.2 MiB。连续四个五分钟段的平均内存为 59.2、59.5、60.6、61.2 MiB。末段比首段高约 2.0 MiB。需更长时间和重复测试才能判断是否会持续增长。
- **反复进出 30 次**。另开临时农场，关闭定时自动保存，使用同一个角色交替切换到公交站和农场。每次都确认在线人数从 1 回到 0，保存版本增加，当前快照可校验，世界标识、地图和坐标与预期一致。
- **中断后重启**。第 31 次加入后，确认玩家已到公交站且尚未保存，强制结束测试服务端。在同一端口和目录重启，恢复到最近保存的农场位置，未保存的移动丢失。再次加入、前往公交站并退出后，新位置成功保存。没有模拟写盘中断或整机断电。
- **范围**。三组在线测试均持续连接 215 秒，游戏时间从 06:00 到 11:00，退出后均核对到版本 33。测试只覆盖本机回环和一个协议客户端。多名玩家持续操作、双机原版客户端和全天运行仍需另测。

## English summary

On an M1 Pro, the CLI, menu bar only and open dashboard averaged **3.68% / 5.57% / 5.34%** of one core and **55.1 / 116.5 / 114.6 MiB** while empty. With one idle protocol client the means were **4.95% / 6.91% / 6.04%** and **80.2 / 133.7 / 139.3 MiB** in the same order. Each measurement lasted 180 seconds after warm-up. Totals include the manager where applicable. One sequential trial per condition establishes a light-load baseline.

An empty host completed 30 minutes with 1,800 heartbeats. Its footprint rose by about 2 MiB between the first and last five-minute averages of a 20-minute sample. Thirty join, warp and leave cycles saved correctly. After a forced exit, the same world reopened on the same port at the last committed position. The unsaved move was lost. Longer sessions, active multiplayer and a two-Mac vanilla client run remain open.

## 采样口径

- 2026-12-13，MacBook Pro，M1 Pro，10 个逻辑核心，16 GiB 统一内存，macOS 26.4.1。测的是 [dfeace1](https://github.com/ZH1ZHI/ValleyServer-macOS/commit/dfeace12b661e98f4edcab4805f841d3544de065) 的 0.3.3 arm64 发布构建。管理器使用独立应用标识的测试副本，避免读写平时使用的农场列表。逐字节核对了三种模式中的服务端可执行文件、LAN DLL 和引擎 DLL。
- 从同一份春 1 日 06:00、双角色、共享钱包的普通新档复制三个目录。每轮重新启动，绑定本机 UDP 24642，自动保存间隔为 60 秒。采用的三轮依次为纯命令行、管理器主窗口保持在农场概览、管理器关窗且菜单未展开。CLI 不开状态流。管理器使用发行版默认的状态流和本地保存管道。
- 每种模式先测空服，再让协议测试客户端连续在线 215 秒。每段预热 30 秒，正式记录 180 秒，进服握手和退出操作均在采样区间外。玩家选择第一个角色，在农场原地等待并接收世界更新。没有循环操作、切图或四人同时在线。这是轻负载基线。
- 菜单栏复测使用主窗口的关闭按钮，关窗后只核对应用仍在运行、父子进程和 UDP 绑定。为避免重新激活窗口，采样中不再读取管理器的辅助功能树。先前因读取界面可能重开窗口而无法确认的一轮已剔除。未持续录屏，也没有测量展开菜单弹窗时的负载。
- 每组有 181 个累计读数，构成 180 个一秒区间。用 macOS `proc_pid_rusage` 的用户态和内核态 CPU 时间增量除以实际经过时间，100% 代表一个逻辑核心。P95 使用各秒总 CPU 排序后的第 171 个数。内存以各区间末尾的 `ri_phys_footprint` 计，峰值取同一时刻进程之和的最大值。RSS 为 `ri_resident_size` 的均值。单位 MiB，1 MiB = 1,048,576 字节。
- 管理器两种模式均计入服务端子进程和管理器进程。测试客户端、采样器、WindowServer 和另一座独立空服均不计入。RSS 可能重复计算共享页，也受系统压缩和回收影响。测试期间机器有其他应用和内存压缩，三种模式按顺序各测一轮，不能把整组差值都归因于 UI 绘制。每秒采样可能错过更短的峰值。

## 复现方法

在 Apple Silicon Mac 上从仓库根目录运行以下命令。需要 .NET 10 SDK、Xcode 命令行工具和 Python 3。测试工具不随应用分发。

```sh
./macOS/build-app.sh
export VALLEY_SERVER_EXECUTABLE="$PWD/dist/ValleyManager.app/Contents/Resources/Server/ValleyServer.Lan"
dotnet build tests/ValleyServer.Lan.Tests -c Release
SUITE="$PWD/tests/ValleyServer.Lan.Tests/bin/Release/net10.0/ValleyServer.Lan.Tests.dll"
RUN=$(mktemp -d)
echo "$RUN"
clang -std=c11 -O2 -Wall -Wextra -Werror macOS/Tools/SampleUsage.c -o "$RUN/sample"
```

### 准备同一份起始存档

确认 UDP 24642 空闲。在新目录启动普通双人档，打印监听地址后按 Ctrl+C 安全停服，等待最终保存回执。

```sh
"$VALLEY_SERVER_EXECUTABLE" --data "$RUN/seed" --new-players 2 --bind 127.0.0.1 --port 24642
```

给临时档加上测试标记，复制成三份。请勿在游玩的农场内添加此标记。测试玩家会占用第一个角色位，推进游戏时间并触发存档。

```sh
touch "$RUN/seed/.valley-benchmark"
for mode in cli tray window; do
  cp -R "$RUN/seed" "$RUN/$mode"
done
```

### 分别测三种模式

每轮只启动一个目标农场，自动保存间隔为 60 秒。上一轮安全停服并退出后再开始下一轮。比较两种图形界面状态时，每轮重新启动管理器。

1. 纯 CLI 使用 `"$VALLEY_SERVER_EXECUTABLE" --data "$RUN/cli" --bind 127.0.0.1 --port 24642 --autosave-seconds 60`。不启用状态流。
2. 菜单栏常驻时，用管理器打开 `$RUN/tray`，在仅本机模式启动。关闭主窗口，保留菜单栏图标，不展开弹窗。
3. 主窗口展开时，打开 `$RUN/window`，在仅本机模式启动，保持概览可见，不操作窗口。

用 `lsof -nP -iUDP:24642` 确认目标服务端 PID。用 `ps -p "$HOST" -o ppid=,comm=` 确认它的父进程。图形界面模式下将管理器 PID 作为采样器最后一个参数，纯 CLI 省略。采样器核对进程名、父子关系和启动时间。不要把独立空服监测进程的 PID 或测试玩家 PID 填进去。

下面以图形模式为例。先在采样终端设置 `HOST`、`MANAGER` 和 `mode`（对应上面的目录名）。如果另开终端，请沿用原来的 `RUN` 和 `SUITE`。预热计时从确认状态后开始。

```sh
sleep 30
"$RUN/sample" 180 "$HOST" "$MANAGER" > "$RUN/$mode-empty.csv"
dotnet "$SUITE" --perf-local 24642 "$RUN/$mode" 215 &
player=$!
```

看到 `READY player 1` 后立即执行下一段。若启动采样过晚、客户端异常退出或提前掉线，丢弃这轮，换新副本重测。

```sh
sleep 30
"$RUN/sample" 180 "$HOST" "$MANAGER" > "$RUN/$mode-online.csv"
wait "$player"
python3 macOS/Tools/SummarizeUsage.py "$RUN/$mode-"*.csv
python3 macOS/Tools/SummarizeUsage.py --block 60 "$RUN/$mode-"*.csv
```

### 独立稳定性测试

两条命令都只在临时目录生成存档。第一条会有意中断自己创建的服务端进程。第二条打印空服 PID，可在另一终端对它采样，等待自然结束。

```sh
dotnet "$SUITE" --stability-local
python3 macOS/Tools/IdleSoak.py "$VALLEY_SERVER_EXECUTABLE" --seconds 1800
```

# 牧场交互双机验收 / Two-Mac ranch verification

2026-12-26 · [English](#english) · [逐项数据](evidence/ranch-mini.json) · [同包本机测试](ranch-verification.md) · [双机复测步骤](lan-acceptance.md#双机从零建鸡舍)

**本轮自动化双机验收通过。** Mac mini 运行解压后的 [8ad455a 独立服](https://github.com/ZH1ZHI/ValleyServer-macOS/commit/8ad455a8caa9a1721cee228431f7a582b1c8799d)，MacBook 上的无窗口客户端通过局域网 UDP 连接。两台机器核对了相同的 ZIP 和两份服务端程序集的 SHA-256。本轮修改只涉及验收工具和文档，开服包没有变化。

> 本页记录旧版指令流程。本机新版菜单的支持范围见[玩法指南](p1-gameplay.md#zh)。
> This report covers the earlier chat flow. The [gameplay guide](p1-gameplay.md#en) describes the new menus.

## 联机结果

| 范围 | 结果 | 核对方式 |
| --- | --- | --- |
| Mac mini 自带运行时测试 | 引擎 329/329，LAN 252/252 | 测试使用包内的程序集，通过项与本机一致。运行时的 PATH 中没有 .NET SDK |
| 恢复 | 2/2 | 30 轮加入、换图和离开后核对存档。中断一次在线测试进程，同端口重启、恢复位置并再次保存 |
| 双机联机回归 | 48/48 | 含 14 个 P1 基础场景、牧场交互、加工、采矿、码头和乘船。四人连续过夜 112 次并反序重连 |
| 居民日程 | 2/2 | 清晨、开店、换日，重启后反序登录。居民对话与赠礼另在联机场景中检查 |
| 八人容量 | 两次各 112 晚 | 争抢第八席仅一人成功，满员拒绝额外加入，断线后可以补位。两轮均在第 113 天逆序重登 |
| 开荒与存档 | 两份普通新档和一份旧版测试档副本 | 两份新档分别从第 1 天跑 12 段，旧档从第 50 天跑 5 段。最终均为 390g、208 条物品流水 |
| 验收脚本 | 52/52 | 本机还复跑了模拟弱网牧场 8 项和完整双人开荒 |

**怎样确认确实跨机。** 共核对 50 次场景运行。20 次直接使用 `--lan-p1 --network-case`。其余 30 次使用临时测试客户端，只把默认 UDP 目标改成 Mac mini，保留了原脚本输出中的 `loopback` 字样。每一次都核对 Mac mini 监听地址、服务端引入的角色顺序、客户端收到角色列表的顺序、会话释放、关服修订号和取回的存档。12 次短场景未采到完整在线峰值，其中 6 次采样值一直为零。记录里保留原始峰值，入场顺序另列。

**八人上限保持不变。** 客户端使用同一台 MacBook 上安装的 1.6.15.24356 程序集。每晚逐日比对服务端开始过夜、恢复白天、客户端收到清晨三份记录。两轮八人测试都从修订号 2051 变为 2067，其他存档字段完全一致。首进程留下的 16 份快照在重启后哈希不变。

## 交易和新档

- 罗宾和玛妮两家店合计五笔交易。买入 300 木材、95 石头、奶桶、剪刀和 5 份干草，共支付 7,150g。反序重登后再过夜，第 5 天个人限购清空，工具和 4,850g 保留。
- 旅行货车另用一份普通新档。第 5 天两人看到同一货架有 5 件，一人花 200g 买走 1 件，两端都剩 4 件。重启后保持 4 件，第 6 天刷新时没有重复扣款。
- 两组普通新档先后用临时测试客户端和仓库的 `--lan-p1 … --coop-step` 跑通。每段的日期、共享余额、过夜次数、出货操作数与物品流水数都与本机一致。第 50 天攒到 10,290g，购买建材并支付建造费后余 1,390g。第 53 天鸡舍完工，买鸡和干草后余 340g。三次照料后，首枚鸡蛋出货获得 50g。
- 旧版独立服测试档使用副本。建造后的日期、余额、玩家和背包与旧版对照档一致，原档文件哈希不变。另用两份副本分别试错日期和错余额，测试在行动前退出，只有连接修订号改变。日期和余额无法唯一识别存档，复测仍须使用隔离目录。
- 首次汇总新档时，外部统计脚本直接读取空钱包中尚不存在的键。已按存档规则将未写入的余额读为 0，重建空档后完整复跑。服务端存档格式未改动。

## M4 Mac mini 进程占用

服务端为 Apple M4，32 GiB 内存，macOS 15.8.3。约每秒读取一次服务端进程的常驻内存和累计 CPU 时间。CPU 按累计 CPU 时间增量除以实际经过时间计算，单个逻辑核心满载计为 100%。

| 场景 | 采样区间 | 样本数 | 常驻内存中位数 | 常驻内存采样峰值 | 平均 CPU |
| --- | ---: | ---: | ---: | ---: | ---: |
| 八人档空服，略过最初 30 个样本 | 62 秒 | 61 | 85.0 MiB | 85.6 MiB | 3.9% |
| 8 人同时在线，快速过夜 | 183 秒 | 179 | 155.5 MiB | 161.9 MiB | 11.1% |

这些数据只统计该服务端进程。客户端在另一台机器上。满员数据取本轮最长的连续满员区间，短时峰值可能未被采到。快速过夜不能预测八名真人在不同地图同时战斗、安装模组或长期开服的负载。

**当前边界**　建造、升级和购买动物仍走聊天指令。此次普通新档使用 `!build` 和 `!animal`。真人游玩、图形客户端、Finder 首次双击、SMAPI 组合和 FRP 外网没有在本轮验收。仅测试了两台 Mac。八个测试会话来自同一台客户机。

## English

**Automated two-Mac verification passed.** An Apple M4 Mac mini ran the same self-contained archive as the local test. One MacBook ran scripted headless clients using installed 1.6.15.24356 libraries. No server binaries changed.

- The host passed 329 engine checks, 252 LAN checks and two stability scenarios, including 30 join and departure cycles and recovery on the same port. The clients passed 48 network cases and two NPC schedule cases. The test driver passed 52 Python checks.
- Twenty runs used the explicit P1 LAN option. The other 30 used a disposable test peer with the default destination set to the Mac mini. Its original success messages still say `loopback`. We verified the actual host binding, client and server join order, closed sessions, saved revisions and downloaded snapshots. Twelve runs ended too quickly to sample every connected player, including six with no nonzero online sample.
- Four players completed 112 nights. Eight players completed two independent 112-night runs. The final slot had one winner, a full farm rejected another join, and disconnecting released the slot. Reverse-order reconnect changed only the revision. Capacity remains eight.
- Two new farms matched the local record across all 12 steps, including the run with `--coop-step`. A copy of an older standalone save joined the route on day 50. All three reached day 57 with 390g and 208 item records. Wrong-day and wrong-balance tests exited before gameplay actions. A separate cart purchase reduced shared stock from five to four and survived restart.
- The Mac mini host used a median 85.0 MiB RSS when empty and 155.5 MiB with eight scripted players. The sampled peak was 161.9 MiB. Mean CPU was 3.9% and 11.1% of one logical core respectively. The full-roster measurement covers 183 seconds of accelerated overnight synchronization.

Construction, upgrades and animal purchases still use chat. Human play, graphical clients, Finder prompts, SMAPI combinations and WAN forwarding remain unverified for this build. See the [case results](evidence/ranch-mini.json), [local baseline](ranch-verification.md#english) and [reproduction steps](lan-acceptance.md#双机从零建鸡舍).

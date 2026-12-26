# P1 独立服验收 / Standalone P1 verification

2026-12-26 · Apple Silicon · 1.6.15.24356 · [English](#english) · [玩法和指令](p1-gameplay.md) · [脱敏记录](evidence/p1-lan.json)

## 结论

农场、牧场、加工和矿井的 14 个专项在本机常规、模拟弱网和 Mac mini 跨机三轮均通过。八个无窗口客户端连续过夜 112 次，第 113 天逆序重连后，存档只有修订号改变。可以在可信局域网试用，建议先用新档或旧档副本。

玩家端运行在另一台 Mac 上，使用本机安装的 1.6.15.24356 网络库和菜单代码。Mac mini 运行自带 .NET 的独立服。测试无需打开图形窗口。此次八人测试来自一台客户机，未覆盖八台设备、手动游玩、SMAPI 模组组合、外网 FRP 或长期无人值守。[双机图形开荒](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/5)仍单独跟踪。

| 范围 | 结果 | 口径 |
| --- | --- | --- |
| 两台 Mac 各自运行 | 引擎 326/326，LAN 245/245 | 其中包含 P1 引擎 33 项和 LAN 30 项 |
| 管理器与测试工具 | 管理器 47/47，Python 48/48 | 管理器使用解压包。Python 覆盖验收脚本、证据核对和参数检查 |
| 解压部署 | 11/11 项进程与存档验证 | 干净缓存构建另验启动。发布包可独立保存、恢复、拒绝冲突参数并读取报告 |
| 本机完整网络回归 | 常规 42/42，模拟弱网 42/42，居民日程 2/2 | 常规包含四人连续 112 晚和逆序重连。弱网共 19,166 个数据报，丢弃 633 个，额外发送 838 份副本，延迟 1,063 个 |
| Mac mini 跨机 | 44/44 个场景有通过记录 | 首轮 43/44，双人修船失败。修正验收端后复测修船及乘船。14 个 P1 场景已包含在 42 个常规场景中 |
| Mac mini 稳定性 | 连续 30 轮加入、切换地图、离开、校验存档 | 在线时中断测试进程，原端口重启，角色从已提交位置恢复并再次保存 |

### 双机 P1 场景

每项从专用测试档开始。两位玩家都收到对方的角色信息。服务端在两人均加入后才记录到首次离开。极短的用例可能在两次状态采样之间结束。每个场景停服后重新启动一次，核对世界编号与修订号。再将快照取回开发机，复查物品或进度。不同测试档可能复用同一测试世界编号，以下修订号只在各自目录内比较。林木长成所需天数随存档变化。

| 用例 | 核对内容 | 游戏日 | 重启修订号 |
| --- | --- | ---: | ---: |
| `field` | 施肥、播种、四次过夜、清除作物和收获入账 | 5 | 43 |
| `orchard` | 摇树获得三枚苹果，只入账一次，两端同步新果树 | 59 | 70 |
| `woodlot` | 收取松焦油、开始下一周期、种橡树 | 26 | 64 |
| `greenhouse` | 双人进入同一温室，种植仙人掌 | 127 | 205 |
| `ranch` | 共享鸡舍、工具、喂食、抚摸、收蛋及进出 | 4 | 209 |
| `buy-animal` | 买入幼鸡，核对归属、栏位和团队余额 | 4 | 205 |
| `workshop` | 放置木牌、罐头计时、另一人收取 | 1 | 16 |
| `smelting` | 合成熔炉，核对投料、燃料、计时和跨玩家取货 | 1 | 13 |
| `preserves` | 保留原料信息，同步收成和个人背包 | 8 | 27 |
| `passive` | 蜂房和避雷针放置、生产、共享收取与背包归属 | 5 | 21 |
| `elevator` | 共享电梯、第 100 层休息区、进入第 101 层再返回 | 1 | 18 |
| `combat` | 深层战斗和经验结算，另一位玩家拾取蝙蝠翅膀 | 1 | 10 |
| `sword` | 新手剑、攻击、同步血量和梯子出现 | 1 | 10 |
| `mining` | 敲碎矿石，清除石块并拾取矿石和煤 | 1 | 12 |

八人另起新档，争抢最后一个名额时只有一人成功。满员后额外连接被拒绝，释放名额后能补位。八端建立 56 条队友引用，服务端和客户端依次记录第 2 至 113 天的早晨。停服时保留 16 代快照，重启前后修订号为 2051、2067。逆序重连后逐字段比较，日期、余额、背包、位置和世界进度均保留。

另用四个模拟玩家在引擎层走完 120 层，核对 378 次命中、108 次战斗和掉落、870 点战斗经验及从磁盘恢复。该测试覆盖引擎规则。上表中的电梯、怪物、武器和矿石用例覆盖选定楼层的双人网络读写。

### 普通新档和旧档

- [双人养鸡](fresh-farm.md#双人合建鸡舍)从第 1 天开始采集出货，第 50 天攒到 10,290g，其中 8,900g 用于采购木石和建造鸡舍，第 53 天买鸡与干草。另一名玩家喂养三天，鸡主人收取首枚鸡蛋并出货。第 57 天重登时共享余额 390g，还剩 2 份干草。常规与弱网各自从新档跑完 12 个阶段、56 晚、16 次出货操作与 208 笔物品流水。弱网这轮丢弃 2,548 个数据报，注入 3,332 份副本并延迟 4,470 个原包。最后交换两人的登录顺序，修订号从 13162 变到 13166，其他字段不变。
- 另外三份新档分别完成矿井六种物资拾取、刷新与重连（第 3 天），购入 10 份干草后重连（第 4 天），以及建筑收集包（第 22 天）。
- [同一构建的双人长档](evidence/p1-island.json)完成六室、修船、首航、返程和重连。共 126 个阶段，最后为第 2,499 天，余额 51,213g。逐次核对 86 次购买、101 次出货操作和 15 次交通对话确认。另见[106 项献祭和三笔修船物资](evidence/p1-materials.csv)。

第 1,401 天修复六室，重启后两位玩家都有邀请。此路线在秘密森林采齐 200 份硬木，从旅行货车买齐 5 份电池组和 5 个铱锭。第 2,497 天买到最后一个铱锭，第 2,498 天重登时材料齐全，与六室修复相隔 1,097 个游戏日。这个等待时间取决于货车的随机库存。避雷针、采矿和冶炼在独立场景验证，这次长档没有靠它们取得修船物资。

**长档资金核对**　出货 177,428g，减去购物 79,715g、金库 42,500g、公交 2,000g 和船票 2,000g，余额 51,213g。两名玩家返程均免费。

[重登记录](evidence/p1-rejoin.json)显示两人都在船坞 (6, 9.25)，已乘船标记、个人识读和 2,993 条物品流水均保留。返程后重启，修订号从 281428 增至 281432。将重启前后的快照逐字段比较，除修订号外完全一致。读取报告前后的存档清单也相同。

旧档来自 MP-1 服务端实际运行的双人测试农场。用三份副本分别启动两次，再让两人重连。原始档保持不变。三份副本都保留第 4 天的玩家、85g、10 份干草和旧物品记录。升级只在第一次执行时追加内容。原版游戏存档不能直接导入独立服。

| 启动方式 | 场景 | 采集点 | 物品定义 | 播种配置 |
| --- | ---: | ---: | ---: | ---: |
| 默认 | 27 | 38 | 167 | 15 |
| `--extend-maps` | 147 | 38 | 371 | 50 |
| `--extend-farm` | 147 | 52 | 371 | 50 |

### 失败记录与边界

- P1 首轮普通新档长测沿用三晚收获防风草的旧断言，第 340 天未成熟。修正后用副本复测，再从第一天新建农场，确认第 337 天种植的五株防风草在第 341 天达到金星品质并完成献祭。
- 首轮跨机及弱网修船时，验收客户端把较早的背包同步当成了本次请求回执。失败档的电池与硬木分别扣除一次，尚未扣铱锭。延迟 180 毫秒可复现。验收客户端按确认版本等待，0、110、180、320 毫秒均复测通过。重新检查三笔扣料和隔日通航。
- 建成鸡舍后，测试客户端按小屋标识定位床位，并处理两人回到同一地图时的双向同步。检查幼鸡时允许尚无产蛋日期，成年后仍需确认首次产蛋日。首次指定局域网测试地址时，原生测试启动器拒绝新增参数，服务端无人加入。调整后全部 14 项重新运行并重启校验。
- 部分建造、照料和机器操作使用聊天指令。当前动物使用固定栏位，战斗层使用固定敌人。尚未覆盖动物自由活动和繁殖、敌人追击、齐豆特殊任务及全部原版界面。服务器没有账号认证，默认仅监听本机。

### 如何复测

按[分组命令](lan-acceptance.md#p1-分组回归)在本机选择受影响的场景，阶段结束后用同一个发布包集中运行跨机验收。每个场景使用独立存档。可用 `--network-case p1` 运行本机整组，用 `--lan-p1 私网地址:端口 --network-case 场景名` 连接已启动的单个测试档。跨机时由测试人员准备目录、切换存档和重启。本轮复用了开服端的解压包，14 份测试档通过 SSH 一次传完，仓库不保存主机地址或凭据。开服玩家无需配置 SSH。

本次本地候选包为 `ValleyServer-Lan-P1-osx-arm64.zip`，SHA-256 为 `c176cf99653b92fc6fa20d11b9677bc6809d6f1f9f429786c380254885cd6f18`。与早期验收包逐条比较了 203 个条目，仅 README 和玩法指南有调整。服务端程序、启动脚本和文件权限相同。两个服务端程序集的构建提交为 `e7a836662d9e`。长档各阶段记录的程序集摘要均与本包一致。复测以程序摘要和场景结果为准，重新打包的时间戳可能不同。

## English

The P1 preview passed all 14 farm, ranch, machine and mine cases in normal loopback, simulated network faults and a Mac mini LAN run. Each LAN case used its own fixture and a restart. The [evidence](evidence/p1-lan.json) lists the case, player count, day and revision. Each Mac passed 326 engine and 245 LAN checks. On the development Mac, 47 manager checks, 48 Python checks and 11 persistence checks passed.

The full LAN suite passed 43 of 44 cases initially. The dock test mistook an earlier inventory update for the current debit. Waiting for the matching acknowledgment fixed the test client. Repair and sailing then passed on the LAN and under simulated faults. All 42 local network cases passed in both modes, plus two resident schedule cases.

Eight independent headless clients on one Mac connected to the Mac mini. Two competed for the final slot. Only one got it. The host refused an extra connection, let another player reclaim a released slot and completed 112 synchronized nights. All eight rejoined in reverse order on day 113. Only the save revision changed.

Two players earned enough to build a coop, bought a chick, shared care and shipped the first egg on two fresh farms. One run included simulated network faults. Both retained 390g and two hay on day 57. Three copies of an MP-1 save retained their existing inventories and 85g across restart, with the original left untouched. The [single-build farm](evidence/p1-island.json) completed all six rooms, repaired the boat and brought both players back from the island on day 2499. The [material ledger](evidence/p1-materials.csv) covers all 106 bundle deliveries and the three dock payments. The [final rejoin record](evidence/p1-rejoin.json) shows both players back at the dock with a shared 51,213g. The two snapshots bracketing this restart differ only in revision.

For a local batch use `--network-case p1`, optionally with `--impaired`. For a disposable LAN fixture, use `--lan-p1 PRIVATE_IP:PORT --network-case field` with the matching farm running on the host. [Commands](lan-acceptance.md#p1-分组回归) and [fresh-farm runs](fresh-farm.md#english) are documented separately.

The clients used locally installed 1.6.15.24356 libraries. The server runs independently. Use a trusted LAN. Manual graphical playthroughs, eight separate devices, FRP, the full set of mod combinations and extended uptime are outside this run. See the [guide](p1-gameplay.md#en) for gameplay limitations.

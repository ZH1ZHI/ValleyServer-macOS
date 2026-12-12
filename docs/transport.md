# 普通农场交通进度 / Travel on regular farms

2026-12-13 · [Issue #2](https://github.com/ZH1ZHI/ValleyServer-macOS/issues/2) · 1.6.15.24356

## 社区中心 / Community Center

按[开场条件](travel-access.md)进入社区中心后，每名玩家各自查看工艺室的金色卷轴。次日到法师塔看完剧情，返回中心就能打开献祭菜单。识读进度跟随角色，贡献记录全队共享。初始只有工艺室，完成 1 个收集包开放茶水间和鱼缸，2 个开放锅炉房，3 个开放布告栏，4 个开放金库。

Each player inspects the Crafts Room scroll and visits the Wizard the following day. Reading is personal. Bundle contributions are shared. Completing one bundle reveals the Pantry and Fish Tank. The Boiler Room, Bulletin Board and Vault appear at two, three and four completed bundles respectively.

- 用本机原版校对了 30 个[标准收集包](https://stardewvalleywiki.com/Bundles)，涵盖 125 个候选材料槽、数量、品质、必选数和四笔金库价格。菜单和本地化由玩家自己的客户端加载。
- 服务端核对读者、距离、房间锁、背包版本和已有槽位，再扣物品。房间进度随世界存盘。当前没有混搭包、废弃超市包及收集包奖励领取。独立服尚缺部分材料的正常产出途径。
- The server validates position, reader, room access, inventory revision and slot eligibility. The client supplies its own menus and localization. Remixed bundles, the Missing Bundle, reward collection and some ingredient sources remain outside this build.

### 复测 / Reproduce

图形测试使用本机安装的游戏和隔离测试档。剧情用例分别从查看卷轴前、次日已获邀请开始。建设收集包用例从已识读、有 109 个木材的测试档开始，重启后复用同一份存档。

The tests use an installed client and isolated fixtures. The scroll, next-day visit and contribution start at separate checkpoints. The restart case reopens the actual donation save.

```sh
dotnet run -c Release --project tests/ValleyServer.Standalone.Tests
dotnet run -c Release --project tests/ValleyServer.Lan.Tests
python3 tests/ValleyServer.Lan.GameTests/run.py --windowed --case center-scroll --case wizard-visit --case center-build --case center-return
```

### 2a 验收 / Verification

Mac mini 运行独立服务端，MacBook 运行隔离的原版游戏程序集。下列图形操作由测试脚本驱动。每项都核对了关服后的快照。并行启动图形窗口时出现过选角后未进图的超时，这些尝试未计入通过数。重试使用同一构建、独立测试目录。

The Mac mini served the world. A MacBook drove the installed game assemblies through their normal menus. Checks included the shutdown snapshot. Some attempts timed out after character selection with concurrent windows. Only successful, verified attempts are counted.

| 场景 / Case | 结果 / Result |
| --- | --- |
| `center-scroll` | 首次查看后存下日期，尚未识读 / Inspection date saved, reading still locked |
| `wizard-visit` | 次日触发 112，剧情结束后存下个人识读能力 / Event 112 completed and reading persisted |
| `center-offer` → `center-return` | 109 个木材扣 99，重启仍余 10，只完成一格 / One slot survived restart with 10 wood left |
| `center-build` | 同一窗口连续献祭木材 99、木材 99、石头 99、硬木 10，存档有四条对应扣料记录 / All four slots filled and charged exactly once |
| 引擎与联机 / Regression | Mac mini 引擎 281/281，MacBook 联机 145 项通过 / 281 engine and 145 LAN checks passed |

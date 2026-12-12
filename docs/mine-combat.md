# 矿井联机测试

2026-12-13，Apple Silicon，独立服务端。Mac mini 运行解压包，MacBook Pro 上的图形测试程序使用本机安装的 1.6.15.24356 客户端程序集，经局域网 UDP 24643 直连。安装包默认端口仍是 UDP 24642。原版地图、贴图、游戏程序集均由玩家本机提供。

## 第 7 项 · 下矿、受击、攻击和离开

从山区 (54,5) 进入矿井大厅，在 (23,9) 使用梯子。第一层落点为 (10,4)，目标在 (10,6)。接触会受伤，使用锄头命中两次可击败目标。在 (10,3) 使用梯子并选择离开，可返回大厅 (23,8)。大厅的 `!attack` 仍是独立练习，不能改变地下目标。

| 用例 | 核对内容 |
| --- | --- |
| `mine-floor` | 一名玩家从 100 HP 降到 99，连续两击清场，离开并正常停服。存档保留伤害、击败状态及返回位置。 |
| `mine-duo` | 两名玩家在同一层轮流出手。双方都看到目标从 2 HP 降至 1，随后消失。仅玩家 1 受伤，两人都收到确认消息。返回大厅后存档为 99 和 100 HP。 |

首次跨机双人测试暴露了临时落点覆盖问题。客户端加载途中上报的 (6,6.25) 会导致下一步被距离检查拒绝。现在只在刚进层时忽略这个临时位置，其余输入和原有移动距离限制保持不变。回归用例先复现失败，修复后同一序列通过。引擎 277 项、LAN 142 项和原版网络库读写检查通过。

### 范围

图形程序将测试角色定位在交互点，调用安装版的地图动作、工具和对话框，检查真实客户端对象和停服快照。没有手动操作两个 Steam 账号。自动化未覆盖从农场步行到此、外网 FRP、不同游戏版本或长期运行。

服务端核对房间、距离、工具、冷却和输入版本。接触依赖客户端发出的受击提示，最多等待 300 毫秒匹配移动。目标血量按楼层和游戏日保存。玩家自己的界面显示本地血量，同层玩家通过聊天看到服务器核实的数值。服务端最低留 1 HP。仅验证固定目标和锄头，未实现完整追击、武器伤害、死亡和救援。旧独立服存档需要先备份，在副本上用 `--extend-maps` 添加缺少的场景。

## English

On December 13, 2026 the Mac mini hosted a standalone build on a private LAN. A MacBook Pro ran graphical tests using a locally installed 1.6.15.24356 client. The harness positions players and invokes the game's own map, hoe and dialog actions. It checks client objects and the saved world. Manual Steam play, internet forwarding and long sessions remain untested.

Use the ladder at (23,9) in the mine lobby. Contact with the target at (10,6) costs one HP. Two hoe hits defeat it. Use (10,3) and select Leave to return. The solo and paired cases check hit replication, room membership, individual HP and saved positions. Other players see validated HP in chat. Contact depends on a client hint. The host stops at 1 HP. Full combat, pursuit, death and rescue remain outside this test.

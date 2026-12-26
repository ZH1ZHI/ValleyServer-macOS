# 个人任务和团队订单 / Personal quests and farm orders

[中文](#zh) · [English](#en)

<a id="zh"></a>
## 中文

加入独立服后按回车，在普通聊天框输入 `!quest` 查看个人任务，或输入 `!order` 查看团队订单。服务端只把回复发给你。同一农场的其他人可以查看团队订单的进度。原版任务日志暂不展示这些任务，客户端无需安装模组。

### 先试一次木材任务

1. 输入 `!quest take wood`，接取个人任务。
2. 确保可见背包中有一叠至少 3 个普通品质的木材。输入 `!quest submit wood`，服务端会从同一个槽扣除 3 个木材。
3. 输入 `!quest claim wood`，领取 1 个美洲大树莓。背包满时，先腾出位置再执行同一条领取指令。再次交材料会被拒绝。

把上述指令中的 `!quest` 换成 `!order`，就能接取、交付和领取团队订单。**团队木材订单要求同一名玩家一次交 6 个木材。奖励只有一份，最先成功领取的玩家得到 2 个铜矿石。** 若第一个人的背包满了，其他队友仍可领取。

| 类型 | 计入进度的操作 | 个人目标 | 团队目标 |
| --- | --- | ---: | ---: |
| `wood` | 使用 `submit wood` 交付木材 | 3 | 6 |
| `harvest` | 收获计入统计的作物 | 2 | 4 |
| `fish` | 钓到鱼 | 2 | 4 |
| `hunt` | 击败矿井怪物 | 1 | 2 |

后三种在接取后自动计数。例如，输入 `!order take harvest` 后，队友收获的作物也会增加团队进度。再次输入 `!order` 查看状态，达到 `ready` 时输入 `!order claim harvest`。

- `open` 可接，`active` 进行中，`ready` 可领奖，`claimed` 已领取，`cancelled` 已取消。表中 D 为从开档起累加的游戏日，进行中的任务会标出最后一天。
- 个人任务包含接取当天及次日，团队订单包含接取当天及后两日。到期只关闭未完成的任务。已完成的奖励跨天、重连或重启后仍可领取。
- 同一类别每天只能新接一次。有未完成或未领奖的同类任务时，先处理旧任务。可用 `!quest cancel fish` 取消进行中的个人钓鱼任务。团队订单不能取消。
- 任务以独立服自己的规则结算。游戏客户端所显示的本地日程、原版任务板、限时特别订单和剧情任务不在本功能范围内。

<a id="en"></a>
## English

Press Enter in the vanilla client. Type `!quest` for your personal board or `!order` for work shared by the farm. The server sends each reply only to the requester. These tasks use chat and do not appear in the vanilla quest log. No mod is required.

### Try a delivery

1. Use `!quest take wood` to start a personal delivery.
2. Use `!quest submit wood` with at least three pieces of normal wood in one visible stack. This spends three wood.
3. Use `!quest claim wood` to receive one Salmonberry. If the bag is full, make space and retry the claim. A second submission cannot spend more wood.

Replace `!quest` with `!order` for team work. **One farmer must submit the full stack of six wood. The first successful claimant gets the farm's single reward of two Copper Ore.** Another player can claim if the first bag is full.

| Type | Action | Personal goal | Farm goal |
| --- | --- | ---: | ---: |
| `wood` | Deliver wood with `submit wood` | 3 | 6 |
| `harvest` | Harvest crops that count towards farm stats | 2 | 4 |
| `fish` | Land fish | 2 | 4 |
| `hunt` | Defeat mine monsters | 1 | 2 |

The last three types count actions automatically after acceptance. Use `!order take harvest`, collect crops with friends and check `!order`. At `ready`, enter `!order claim harvest`.

- `open` means available. An `active` row displays the last eligible game day, counted from day one. Personal quests last two days and team orders last three, including the day of acceptance. A `ready` reward survives expiry, reconnects and restarts.
- Each type allows one start per day. Complete and claim earlier work before starting a new task of the same type. To cancel an active personal fishing quest, use `!quest cancel fish`. Team orders cannot be cancelled.
- The standalone host runs its own objectives. This feature does not import the client's bulletin board, special orders or story quests.

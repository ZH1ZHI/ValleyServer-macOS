# 任务、订单和邮件 / Quests, orders and mail

[中文](#zh) · [English](#en)

<a id="zh"></a>
## 中文

加入独立服后按回车，在普通聊天框输入 `!quest` 查看个人任务，或输入 `!order` 查看团队订单。服务端只把回复发给你。同一农场的其他人可以查看团队订单的进度。客户端无需安装模组。

接取后打开原版任务日志。标题中的 `Personal` 表示自己的任务，`Farm` 表示农场共享订单。条目显示数量、期限和操作提示，其他玩家看不到你的个人任务。进度变更后可重新打开日志查看。

任务完成、取消或过期后从日志移除。收获、钓鱼和战斗完成时会收到私人领奖提示，木材交付成功后提示在提交回复里。用 `!quest` 或 `!order` 查看仍可领取的 `ready` 奖励。接取、交付、领奖和取消仍使用聊天指令。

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

### 给离线队友寄物资

这是独立服的可选功能，附件有单独的寄出和领取记录。信件属于收件角色，使用同一角色登录的人可以查看和领取。

1. 输入 `!mail players` 确认队友的角色编号。角色名称只显示前八个字符，编号才是投递依据。
2. 例如 `!mail send 2 wood 3` 会**立即从你的一叠木材中扣除 3 个**，寄给 2 号角色。寄出后不能撤回。每个游戏日可向同一位队友寄一次。对方无需在线。
3. 次日走到农场共享小屋右侧的邮箱，站在 (44, 23) 面朝上方，与 (44, 22) 的邮箱互动。一次打开一封信并尝试领取附件。包裹内容与领取结果通过私人聊天提示显示。收件人背包已满时，先腾出空间再点邮箱，重启也能补领。未读信件优先于暂未领取的包裹。
4. 也可使用聊天指令。收件人输入 `!mail` 查看自己的收件箱，`!mail 2` 查看第二页。按列表上的编号输入 `!mail read 1` 阅读第 1 封，再输入 `!mail claim 1` 领取附件。新信到达时，旧信的编号不会改变。
5. 邮箱和指令共用同一份记录。已成功领取的附件无法再次领取。

仅限 1 至 99 个同一叠中的普通品质物资。可用 `wood` 木材、`stone` 石头、`ore` 铜矿石、`bait` 鱼饵、`hay` 干草和 `grass` 草籽。寄件角色需要聊天和容器权限。不能寄工具、金钱或任意文本。

<a id="en"></a>
## English

Press Enter in the vanilla client. Type `!quest` for your personal board or `!order` for work shared by the farm. The server sends each reply only to the requester. No mod is required.

Open the vanilla journal after accepting a task. A `Personal` entry belongs to your farmer. A `Farm` entry tracks a shared order. Reopen the journal to see updated counts, deadlines and the next command. Other farmers cannot see your personal tasks.

Completion, cancellation and expiry remove the active entry. Harvests, catches and combat send a private claim hint on completion. The wood submission reply includes the hint. Use `!quest` or `!order` to find unclaimed `ready` rewards. Accept, submit, claim and cancel through chat.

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

### Send supplies to an offline farmhand

The standalone server records each debit and each claim. Mail belongs to the farmhand slot, so anyone who can play as that farmhand can read the inbox.

1. Use `!mail players` to check the recipient's slot number. Names show at most eight characters. Delivery uses the number.
2. For example, `!mail send 2 wood 3` **immediately spends three wood** from one of your stacks. It sends them to slot 2, even if that farmer is offline. Sending cannot be undone. You may send one parcel per recipient per game day.
3. On the next game day, stand at (44, 23) on the farm and face north. Use the mailbox at (44, 22) on the right side of the shared cabin. Each click opens one letter and tries to collect its attachment. A private chat notice shows the contents and result. If the bag is full, make room and click again, even after restarting the server. Unread letters take priority over deferred parcels.
4. Alternatively, the recipient checks `!mail`, or `!mail 2` for the second page. Read a letter by its stable number with `!mail read 1`, then use `!mail claim 1`.
5. If the bag is full, make room and retry. A failed claim keeps the attachment available. A successful claim cannot be repeated.

Choose 1–99 normal items from a single stack of `wood`, `stone`, `ore` (copper), `bait`, `hay` or `grass` (starter). Senders need chat and container permissions. Tools, money and free text are unsupported.

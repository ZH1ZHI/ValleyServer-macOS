# P1 · 农场、牧场与矿井 / Farm, ranch and mine

独立联机测试版 · Standalone multiplayer preview · 1.6.15

[中文](#zh) · [English](#en) · [指令与配方 / Reference](#reference)

<a id="zh"></a>
## 从普通农场开始

解压后在下列方式中选择一种。玩家从「合作 → 加入局域网游戏」连接，默认端口为 UDP 24642。新档默认四个角色，最多八个。服务端无需 Steam、游戏文件、SMAPI、Docker 或另装 .NET。

- **在同一台 Mac 玩**　双击 `启动独立服.command` 或运行 `./start.sh`。默认仅监听本机，游戏里填 `127.0.0.1`。
- **在另一台设备玩**　在解压目录运行 `./start.sh --bind 192.168.1.20`，把示例地址换成开服 Mac 的实际局域网 IPv4 地址。同一子网的玩家填这个地址。没有账号认证，请只在可信的局域网开放。

在**游戏内公共聊天**输入 `!help` 查看分类，输入 `!help farm` 查看农场用法。用 `!where` 查当前地图和脚下的 X Y 坐标。向右一格 X 加 1，向下一格 Y 加 1。例如站在 (8, 7) 时，右侧是 `9 7`。查询结果仅自己可见。私聊里的指令保留为普通消息。

输入 `!find` 查看居民名单。例如 `!find 罗宾` 或 `!find Robin` 会显示木匠店内的当前站位、门外坐标和当天的柜台营业时间。进屋后可以用 `!where` 对照站位。

用 `!help day` 查看日程指令。日期按这座农场的游戏时间计算。

| 公共聊天指令 | 仅自己可见的结果 |
| --- | --- |
| `!today` | 日期、时钟、农场和小镇的天气、今日运气、当日生日及限时摊位 |
| `!tomorrow` | 次日预报、生日和摊位。次日运气要等过夜后才能查看 |
| `!shops`、`!shops tomorrow` | 当天或次日有营业的柜台。星号表示现在营业，关门时刻起不能再买。仍需满足交通解锁、技能和库存条件 |
| `!me` | 本人的编号、生命、体力、钱包类型与余额、五项技能和最深矿层。受伤后可在这里核对服务端血量 |

先在目标附近站好。商店操作要在营业时间靠近对应柜台，交易和箱子界面不要同时打开。生产设备和地面物品由全队共享，收取前留一个空背包格。

### 1. 种植和树木

- 新档每人有一把装满 40 份水的基础水壶。在农场东侧池塘 (71, 28) 的北岸补水，温室内可在 (10, 7) 附近补水，也可在农场使用已完工的水井。普通浇水每格消耗一份。
- 春季开垦、播种、浇水。新档防风草需要四个生长日，青豆需要十个，之后每三天再收。小麦、甘蓝、未碾米和种植的纤维可直接挥镰收割，也可站在作物旁输入 `!harvest X Y`。再生作物每轮重新计算施肥天数。
- 50 种播种配置包含季节作物、四季野种、特殊种子和 1.6 新增种子。杂货店按季节与年份供货。另有沙漠绿洲、春 13 日镇上摊位、春夏旅行货车、姜岛兑换和 [采集点](#reference)。远古种子可由种子生产器低概率产出，咖啡豆可由灰尘精灵掉落。齐豆有种植数据，尚未开放获取它的任务。每次播种野种时，服务端从对应季节的采集物中选定产物，重登后保持不变。
- 在杂货店买树苗，例如 `!buy 633 1` 买苹果树。用手中树苗在农场种下，周围八格保持空旷，两棵果树中心至少沿一个方向相隔三格。正常生长 28 晚后按季结果，最多挂三枚，摇树收取。支持樱桃、杏、橙、桃、石榴、苹果、香蕉和芒果。
- 茶水间修复后从农场 (30, 16) 附近进入温室。温室作物能跨季生长，室外降雨不会浇到室内。仙人掌种在温室，果树种在农场。
- 从森林 (68, 6)、(70, 6)、(72, 6) 取得橡实、枫树种子、松果。用原版操作或 `!plant oak X Y` 种植，另可选 `maple`、`pine`。采集 4 级后用 40 木材和 2 铜锭 `!craft tapper`，在成熟树旁用 `!tap X Y` 安装、查询或收取，`!untap X Y` 拆下。松焦油、橡树树脂、枫糖浆分别需 5、7、9 晚。

### 铁匠铺升级农具

在农场输入 `!axe` 领取斧头，在矿井大厅或铁匠铺输入 `!pickaxe` 领取十字镐。每个角色每种限领一次。旧档缺少斧头定义时，先停服备份，在副本上运行 `--extend-farm`。本次新增两种工具的领取与升级，树木砍伐和矿点产量没有变化。

1. 带上锄头、水壶、斧头或十字镐，以及五个对应等级的金属锭。金属锭可分放多格。09:00 起、16:00 前到铁匠铺柜台 (3, 15)，选择「升级工具」，点击要升级的工具。原版菜单中其他工具暂未接入。
2. 每人限一件在修。服务端同时收走原工具、金属锭和金币，按钱包模式从团队或本人扣费。用 `!smith` 可查取件日。
3. 两晚后留一个空格，再和柜台互动取回。水壶保留送修前的水量。背包已满可腾出空间再取。
4. 也可用聊天指令。新档锄头在第 3 格，水壶在第 4 格。`!smith 4` 免费查看报价，`!smith 4 copper` 确认升级成铜水壶，`!smith take` 到期后在柜台取回。两种操作共用一个订单。

| 确认用词 | 所需材料 | 费用 | 升级后的满水量 |
| --- | --- | ---: | ---: |
| `copper` | 5 铜锭 | 2,000g | 55 |
| `steel` | 5 铁锭 | 5,000g | 70 |
| `gold` | 5 金锭 | 10,000g | 85 |
| `iridium` | 5 铱锭 | 25,000g | 100 |

装备升级后的工具，面向田地，按住使用键蓄力后放开。铜、钢、金、铱的最大范围依次为正前方 3 格、5 格、3×3 和 3×6。完整蓄力浇水分别消耗 2、3、4、5 份水。站位可用 `!where` 查看。

服务端根据实际变化的地块推断档位。超出近身范围时，整组地块必须落在同一方向、同一档位内，按能覆盖它们的最低档位结算一次。仅收到近身地块时沿用逐格结算。客户端临时显示的挖掘掉落物不计入背包。

### 2. 建造和照料

**在木匠柜台建造水井，或新建和升级鸡舍、畜棚。** 以下示例使用左上角为 (60, 40) 的空地。

1. 除周二外，09:00 至 17:00 前到木匠店 (8, 19)。在罗宾的商店菜单买齐木材和石头。每格最多 99 个，服务端会把大额订单分到多格。背包放不下整笔订单时不扣款。也可用 `!buy 388 10` 或 `!buy 390 10`。
2. 在柜台选择「建造农场建筑」，切换到水井、鸡舍或畜棚蓝图并在农场预览中选址。升级时选择对应的大型或豪华蓝图，再点原建筑。只有鸡舍和畜棚可以升级。服务端核对费用、材料和位置后才下单。可以用 `!ranch` 确认工期。也可在柜台使用 `!build coop 60 40`、`!build barn 60 40` 或 `!upgrade 60 40`。
3. 鸡舍或畜棚完工后，周三至周日 09:00 至 16:00 前到牧场 (12, 15)。选择购买动物，在农场预览中点有空位的鸡舍或畜棚，填入本场未用的名字，再确认。名字最多 24 个字符，可用中文、字母、数字、空格和常用连接符。买鸡和牛时毛色由客户端决定。用 `!animals` 在舍内确认登记结果，也可在牧场柜台用 `!animal chicken 60 40` 买白鸡。在玛妮的物资菜单买干草（50g）、奶桶或剪刀（各 1,000g）。两种工具每人每天各限购一件，重登不重置。也可用 `!buy 178 5`、`!buy pail 1`、`!buy shears 1`。

**水井**　留出 3×3 格空地，准备 1,000g 和 75 个石头。可用上面的蓝图或在柜台输入 `!build well 60 40`，两种方式选一种即可。过两晚后，任何玩家都能站到井边，选中水壶，朝井使用工具补满。施工期间无法取水。搬迁后只能在新井址取水，拆除后该水源消失。

**搬迁和拆除**　用 `!ranch` 查看建筑左上角坐标，站到建筑旁，在公共聊天输入 `!ranch move 60 40 59 40` 可把建筑向左移一格。室内的动物、未拾的蛋和食槽随建筑一起保留。施工中、有人在屋里、动物尚在室外或目标地块被占用时不能搬迁。

仅空建筑可拆。`!ranch demolish 60 44` 会私发完整的确认指令。确认坐标后，在 30 秒内原样输入一次。再次请求、换图或建筑版本变化会使原确认失效。**拆除不退款、不返材料。** 这些操作使用聊天指令，输入 `!help layout` 可查看格式。

**日常照料可以直接操作。** 走近目标，在原版客户端按下表操作。想用指令时，先在舍内输入 `!animals` 查看编号与栏位，再将 ID 换成动物编号。

| 目标 | 原版操作 | 备用指令 |
| --- | --- | --- |
| 动物门 | 站在建筑外，右键点击动物进出的小门 | `!door 60 40 open` 或 `!door 60 40 close` |
| 喂食 | 手持干草点击舍内食槽的空格，每次放一份 | `!feed ID` |
| 抚摸 | 靠近并点击动物，每只每天计一次 | `!pet ID` |
| 鸡蛋等地面产物 | 点击栏位旁的产物，背包留出空间 | `!collect ID` |
| 牛奶、羊奶和绵羊毛 | 选中奶桶对牛或山羊使用，选中剪刀对绵羊使用 | `!collect ID`，背包里需有对应工具 |

一份干草会分给舍内一只尚未喂食的动物，食槽占用保留至次日。动物成熟度、心情、喂食和生产间隔都会影响产出。未收的产物会保留，多人同时拾取时只有一人获得物品和采集奖励。猪产松露还需开动物门，并且是非冬季的晴天或有风天气。

**铺草**　在皮埃尔的杂货店买 100g 的草籽（物品 297），走到农场动物门附近，选中后在相邻空地上使用一次。1,000g 的同名配方暂未接入。非冬季每个原有草丛每夜最多向相邻空格扩散一格。联机农场最多保留 256 格牧草，铺设失败会同步服务端背包。旧档缺少物品定义时，先按下文说明在副本上执行 `--extend-farm`。

**镰刀**　在农场输入 `!scythe` 领取一把普通镰刀，每位玩家限领一次，需要一个空槽。装备后在草旁使用，同一次挥动可削减多格草的密度。完整草丛需割四次，重启后保留剩余密度。清理牧草不产干草或纤维。

**收割**　在农场或温室里选中镰刀，走到成熟的小麦、甘蓝、未碾米或纤维旁挥动。每次可收多格。服务端按实际作物和施肥记录结算，产物直接进背包。小麦、甘蓝、未碾米每格一份，纤维每格四份。客户端可能临时画出干草或混合种子，独立服不会发放这些随机副产物。同一刀也能削减旁边的牧草。背包容纳不下整次收成时，作物和牧草都保留原状，腾出空间后再试。

**放牧**　在非冬季的晴天或有风天气打开动物门。08:00 至 17:00 前，未施工的鸡舍和畜棚会依次放出动物。每过十个游戏分钟，动物在门前六格范围内走一步，绕开建筑、玩家、作物和障碍物，寻找可达的牧草。吃掉一格即算当天已进食，已吃过干草的动物不再消耗牧草。站在舍内输入 `!animals` 可查室外位置。室外可以抚摸，产蛋和食槽仍留在舍内。

17:00 开始回舍。动物仍在外时不能关门。若回程被堵，19:00 将其送回栏位。换天或重启同样回舍，保存的进食和地块状态照常生效。尚未覆盖全图漫游或连续行走动画。

**畜棚繁殖**　大型或豪华畜棚中的成年牛、山羊、绵羊和猪可以繁殖。靠近自己的动物，打开原版动物信息页，勾选允许繁殖。也可在舍内用 `!animals` 查编号和当前设置，再用 `!breed ID on` 或 `!breed ID off`。新购、出生及旧档未设置的动物默认关闭。

独立服采用自己的概率规则。当天吃过饲料或牧草、已开启繁殖的成年动物才参与。每栋有空位且已完工的畜棚每晚有 5% 的机会迎来一只幼崽。同一晚重试存档不会改变结果。幼崽沿用母畜的品种和主人，自动使用空栏位，不弹出取名窗口。主人可在舍内用 `!animals` 找到编号，靠近尚未命名的后代后输入 `!name 编号 Blue 小牛`。每只只能命名一次，不区分大小写查重，最多 24 个字符。

**鸡舍孵化**　大型和豪华鸡舍各有一台孵化器，位于舍内的 (2, 3)。输入 `!help coop` 查看简明操作。

1. 站在孵化器旁，手持白色或褐色鸡蛋、大鸡蛋或鸭蛋，直接对设备使用。也可以输入 `!incubate 9`，从背包第 9 格投入一枚。格号从 1 开始。每台一次只收一枚蛋。
2. 在舍内输入 `!incubate` 查询剩余时间。孵化需要 9,000 游戏分钟，计入夜晚。停服时计时暂停，重启继续。蛋在设备中时不能拆掉鸡舍。
3. 时间到了，任意玩家进入已完工且有空位的鸡舍即可让幼崽出壳。满员时蛋会保留，腾出位置后重新进门即可。幼崽归投蛋者。白蛋孵白鸡，褐蛋孵褐鸡，鸭蛋孵鸭。
4. 主人输入 `!animals` 查编号，走到幼崽旁，输入 `!name 编号 金羽` 命名一次。使用实际编号替换“编号”。目前没有弹窗命名和职业加速。

### 3. 采矿、冶炼和加工

1. 在矿井大厅用 `!sword` 和 `!pickaxe` 分别领取新手剑和十字镐。每个角色每件限一次，丢弃后不会补发。十字镐也可在铁匠铺领取。
2. 从 (23, 9) 梯子进入。靠近敌人，选中剑或锄头攻击，也可用 `!attack`。用 `!mine` 查看敌人或矿点，手持十字镐直接挥动或用 `!mine X Y`。别忘记拾取掉落。队伍每深入五层解锁电梯站点，大厅电梯在 (17, 3)。
3. 两个起始层保留原有矿物拾取点。第 3 层起，符合条件的楼层按 1–40、41–80、81–119 分区提供铜、铁、金，第 119 层提供铱。每十层休息，最深第 120 层。矿点次日刷新。每个战斗层有一名敌人，共 12 种。开发版支持[近距离追击与昏倒救援](mine-combat.md)，用 `!me` 查看服务端生命值。
4. 备齐 20 铜矿石和 25 石头，输入 `!craft furnace`。在农场空地或小屋放置，例如 `!place furnace 61 18`。把 5 铜矿石放到背包第 10 格并带 1 煤，站在旁边发 `!load 61 18 10`。30 游戏分钟后用 `!take 61 18` 取铜锭。背包格从 **1** 起算。
5. `!machine X Y` 查状态，`!pickup X Y` 收回机器。先收成品再搬运，加工中的投料不能直接拆走。蜂房和避雷针仅放在农场，自动生产。蜂房累计四个非冬季夜晚产一份野蜂蜜，暂不区分花蜜。独立服每个雷雨日最多给一根空杆充电，已消耗在作物上的雷击不会再充电。两者都可直接点击收取。

### 旧独立服存档

停服并完整备份整个数据目录。将副本放在解压目录下，首次升级副本时运行 `./start.sh --data ./farm-copy --extend-farm`，之后用 `./start.sh --data ./farm-copy`。该操作把旧版默认水壶容量从 6 提到 40，保留原有剩余水量，下次在水源补满即可。它还会追加缺少的定义、地图和可用采集点，不修改原有生长周期，不解锁社区中心、温室、沙漠或姜岛。只想补定义和地图可改用 `--extend-maps`。原版游戏存档与独立服不通用。

<a id="reference"></a>
## 指令与配方 / Reference

### 物资与种子 / Supplies and seeds

| 地点 / Location | 操作 / Action |
| --- | --- |
| 铁路 / Railroad | 春夏秋冬依次 / Spring to winter · (27, 58) carrot · (28, 58) summer squash · (30, 58) broccoli · (31, 58) powdermelon |
| 森林 + 铁路 / Forest + Railroad | (72, 4) mixed seeds · (70, 5) sap · (29, 56) clay · `!craft fiber-seeds` |
| 季节野种 / Wild seeds | `!craft spring-seeds` / `summer-seeds` / `fall-seeds` / `winter-seeds` · 采集 / Foraging 1, 4, 6, 7 |
| 杂货店 / General store | 树苗 / Saplings · `!buy 628 1` cherry · 629 apricot · 630 orange · 631 peach · 632 pomegranate · 633 apple |
| 镇上 / Town (43, 57) | 春 13 日 / Spring 13 · 09:00–14:00 · `!buy 745 1` strawberry |
| 旅行货车 / Traveling cart (27, 11) | 春夏周五及周日 / Fri & Sun in spring and summer · `!buy 347 1` rare seed |
| 绿洲 / Oasis (2, 6) | `!buy 478 1` rhubarb · 486 starfruit · 494 beet · 802 cactus |
| 姜岛南部 / Island South | `!trade 69` banana sapling · `!trade 835` mango sapling · `!trade 831` taro · `!trade 833` pineapple |
| 岛上物资 / Island supplies | (24, 27) dragon tooth · (18, 27) mussel · (19, 29) bone fragment · (22, 29) magma cap |

### 牧场 / Ranch

水井 / Well · 3×3 · 1,000g + 75 石 / stone · 2 晚 / nights · `!build well X Y`

| 建筑 / Building | 普通 / Basic | 大型 / Big | 豪华 / Deluxe |
| --- | --- | --- | --- |
| 容量 / Capacity | 4 | 8 | 12 |
| 工期 / Nights | 3 | 2 | 2 |
| 鸡舍 / Coop · g + 木 / wood + 石 / stone | 4,000 + 300 + 100 | 10,000 + 400 + 150 | 20,000 + 500 + 200 |
| 畜棚 / Barn · g + 木 / wood + 石 / stone | 6,000 + 350 + 150 | 12,000 + 450 + 200 | 25,000 + 550 + 300 |
| 新增鸡舍动物 / Coop unlocks | `chicken`, `brown-chicken` | `duck` | `rabbit` |
| 新增畜棚动物 / Barn unlocks | `cow`, `brown-cow` | `goat` | `sheep`, `pig` |

| 动物 / Animal | 价格 / Cost (g) | 成熟天数 / Maturity (days) | 产出间隔 / Days between products | 产物 / Produce |
| --- | ---: | ---: | ---: | --- |
| 鸡 / Chicken (white or brown) | 800 | 3 | 1 | 鸡蛋或大鸡蛋 / Egg or large egg |
| 鸭 / Duck | 1,200 | 5 | 2 | 鸭蛋或鸭毛 / Duck egg or feather |
| 兔 / Rabbit | 8,000 | 6 | 4 | 羊毛或兔子的脚 / Wool or rabbit’s foot |
| 牛 / Cow (white or brown) | 1,500 | 5 | 1 | 牛奶或大壶牛奶 / Milk or large milk |
| 山羊 / Goat | 4,000 | 5 | 2 | 羊奶或大壶羊奶 / Goat milk or large goat milk |
| 绵羊 / Sheep | 8,000 | 4 | 3 | 羊毛 / Wool |
| 猪 / Pig | 16,000 | 10 | 1 | 松露 / Truffle |

产出间隔是满足照料条件且上次产物已收取时的最短天数。
The intervals are minimums. Keep animals fed and collect previous products first.

### 机器 / Machines

用 `!craft TYPE` 制作，用 `!place TYPE X Y` 放置。输入下表的英文名称。
Use the key in the first column with `!craft TYPE` and `!place TYPE X Y`.

| 类型 / Key | 技能 / Skill | 用途 / Use | 制作材料 / Materials |
| --- | --- | --- | --- |
| `furnace` | 采矿 / Mining 0 | 矿石或石英 + 煤 / Ore or quartz + coal | 20 铜矿石 + 25 石头 / 20 copper ore + 25 stone |
| `kiln` | 采集 / Foraging 2 | 木材制煤 / Wood to coal | 20 木材 + 2 铜锭 / 20 wood + 2 copper bars |
| `mayo` | 耕种 / Farming 2 | 蛋黄酱 / Mayonnaise | 15 木材 + 15 石头 + 1 地晶 + 1 铜锭 / 15 wood + 15 stone + 1 earth crystal + 1 copper bar |
| `bee-house` | 耕种 / Farming 3 | 野蜂蜜 / Wild honey | 40 木材 + 8 煤 + 1 铁锭 + 1 枫糖浆 / 40 wood + 8 coal + 1 iron bar + 1 maple syrup |
| `jar` | 耕种 / Farming 4 | 果酱和腌菜 / Jelly and pickles | 50 木材 + 40 石头 + 8 煤 / 50 wood + 40 stone + 8 coal |
| `press` | 耕种 / Farming 6 | 奶酪 / Cheese | 45 木材 + 45 石头 + 10 硬木 + 1 铜锭 / 45 wood + 45 stone + 10 hardwood + 1 copper bar |
| `lightning-rod` | 采集 / Foraging 6 | 电池组 / Battery pack | 1 铁锭 + 1 精炼石英 + 5 蝙蝠翅膀 / 1 iron bar + 1 refined quartz + 5 bat wings |
| `loom` | 耕种 / Farming 7 | 布 / Cloth | 60 木材 + 30 纤维 + 1 松焦油 / 60 wood + 30 fiber + 1 pine tar |
| `keg` | 耕种 / Farming 8 | 果酒、蔬菜汁、啤酒、咖啡等 / Wine, juice, beer, coffee and more | 30 木材 + 1 铜锭 + 1 铁锭 + 1 橡树树脂 / 30 wood + 1 copper bar + 1 iron bar + 1 oak resin |
| `oil-maker` | 耕种 / Farming 8 | 油和松露油 / Oil and truffle oil | 50 史莱姆泥 + 20 硬木 + 1 金锭 / 50 slime + 20 hardwood + 1 gold bar |
| `seed-maker` | 耕种 / Farming 9 | 种子 / Seeds | 25 木材 + 10 煤 + 1 金锭 / 25 wood + 10 coal + 1 gold bar |

硬木可在秘密森林 (54, 14) 拾取。矿井第 1 层 (8, 7) 有地晶，(9, 5) 有石英。用熔炉加工一份石英需要一份煤。

Find hardwood in the Secret Woods at (54, 14). Mine floor 1 has an earth crystal at (8, 7) and quartz at (9, 5). Smelting one quartz requires one coal.

<a id="en"></a>
## Starting an ordinary farm

Extract the archive and choose one of the options below. In the game select **Co-op → Join LAN Game**. The default port is UDP 24642. New farms start with four playable slots and support up to eight. The host needs no game installation, Steam, SMAPI, Docker or separate .NET runtime.

- **Play on the host Mac**　Double-click `启动独立服.command` or run `./start.sh`. The default listener accepts local connections only. Join at `127.0.0.1`.
- **Play on another device**　Run `./start.sh --bind 192.168.1.20` from the extracted directory. Use the host Mac’s actual private IPv4 address in place of the example. Players on the same subnet join at that address. Use a trusted LAN because players are unauthenticated.

Type `!help` in **public game chat** to see topics. Try `!help farm` or `!where` to see your current map and tile. Moving one tile right adds 1 to X. Moving down adds 1 to Y. At (8, 7), the tile on your right is `9 7`. Only you see the replies. Direct messages remain ordinary messages.

Type `!find` to list residents. For example, `!find Robin` or `!find 罗宾` shows her current tile in the carpenter's shop, the front entrance and today's counter hours. Compare with `!where` once inside.

Use `!help day` for the farm calendar. Dates follow the in-game clock.

| Public chat command | Private reply |
| --- | --- |
| `!today` | Date, time, farm and town weather, today's luck, birthdays and visiting stalls |
| `!tomorrow` | Next day's forecast, birthdays and stalls. Luck is available after sleeping |
| `!shops`, `!shops tomorrow` | Today's or tomorrow's counter hours. An asterisk means open now. Trading stops at the closing time. Travel, skill and stock requirements still apply |
| `!me` | Your ID, server health, energy, wallet type and balance, five skill levels and deepest mine floor |

Stand near the target or the open shop counter. Finish inventory or shop transactions first and keep a free backpack slot. Machines, their outputs and ground pickups are shared. See the [reference tables](#reference) for seed sources, animal keys, building costs and machine types.

### 1. Crops, fruit and tappers

- Each player on a new farm starts with a full 40-use watering can. Refill at a completed farm well, on the north bank of the eastern pond at (71, 28) or by the water at (10, 7) in the greenhouse. Regular watering uses one unit per tile.
- Till, plant and water in spring. A new farm needs four growing days for parsnips and ten for beans, then three per bean regrowth. Use the scythe on wheat, kale, unmilled rice and planted fiber. You can also stand next to a crop and enter `!harvest X Y`. Fertilizer coverage starts over for each regrowth cycle.
- The 50 planting profiles include wild seeds, specialist crops and the four seasonal additions from 1.6. Shop availability depends on the season and year. Other sources include the Oasis, the spring 13 stall, the traveling cart, island trades and ground pickups. The seed maker can occasionally produce an ancient seed. Dust sprites can drop coffee beans. Qi beans have planting data but no quest source yet. The host chooses a seasonal forage item when you sow each wild seed. Reconnecting preserves that choice.
- Buy a sapling at the general store, for example `!buy 633 1` for apple. Plant on the farm and leave the eight surrounding tiles clear. Space fruit trees at least three tiles apart on one axis. After 28 unobstructed nights, trees bear fruit in season and hold up to three fruit each. Shake to collect. Cherry, apricot, orange, peach, pomegranate, apple, banana and mango are supported.
- After the Pantry is restored, enter the greenhouse near (30, 16) on the farm. Crops survive season changes. Rain does not water them. Grow cactus inside and fruit trees outside on the farm.
- Pick up acorns, maple seeds and pine cones in the Forest at (68, 6), (70, 6) and (72, 6). Plant normally or use `!plant oak X Y`, substituting `maple` or `pine` as needed. At Foraging 4, use `!craft tapper` with 40 wood and two copper bars. At the mature tree use `!tap X Y` to attach, inspect or collect and `!untap X Y` to detach. Pine tar, oak resin and maple syrup take five, seven and nine nights respectively.

### Upgrading farm tools

Claim a starter axe with `!axe` on the farm and a pickaxe with `!pickaxe` at the mine entrance or the smith. Each is issued once per character. If an older farm lacks the axe definition, stop the server, back up the farm and use `--extend-farm` on a copy. These orders do not change tree chopping or ore yields.

1. Bring a hoe, watering can, axe or pickaxe and five matching bars, split across stacks if needed. Visit the smith counter at (3, 15) from 09:00 to before 16:00. Choose **Upgrade Tools** and select the upgrade. Other tools shown by the client are still unsupported.
2. The server holds the tool, consumes the bars and charges your shared or personal wallet together. Each player can have one pending order. Check the due day with `!smith`.
3. After two nights, leave a slot free and interact with the counter to collect. A full bag leaves the tool at the shop. The can keeps its original water level.
4. Chat works with the same order. A fresh bag has the hoe in slot 3 and the can in slot 4. Use `!smith 4` for a free quote, `!smith 4 copper` to confirm, and `!smith take` to collect at the counter.

| Confirmation word | Materials | Price | New can capacity |
| --- | --- | ---: | ---: |
| `copper` | 5 copper bars | 2,000g | 55 |
| `steel` | 5 iron bars | 5,000g | 70 |
| `gold` | 5 gold bars | 10,000g | 85 |
| `iridium` | 5 iridium bars | 25,000g | 100 |

Equip the upgraded tool, face the field, hold the use button and release it. Copper reaches three tiles ahead, steel five, gold a 3×3 area and iridium a 3×6 area. A full watering sweep uses 2, 3, 4 or 5 units respectively. Use `!where` to check your standing tile.

The server receives changed tiles. If any extend beyond ordinary reach, all must fit one pattern in the direction you face. The lowest matching charge level determines the cost of the swing. Changes entirely within ordinary reach still cost per tile. Temporary dig effects do not add items to the inventory.

### 2. Buildings and animals

**Build wells or build and upgrade coops and barns at the carpenter’s counter.** The example uses a clear site with its upper-left corner at (60, 40).

1. Visit Robin at (8, 19) from 09:00 until 17:00, except Tuesdays. Buy wood and stone from the shop menu. The host splits large orders into stacks of up to 99 and declines the whole order without charging if it will not fit. Chat alternatives include `!buy 388 10` and `!buy 390 10`.
2. Choose **Construct Farm Buildings**, select a well, coop or barn and pick a clear site on the farm preview. To upgrade, choose the matching Big or Deluxe blueprint and click the existing building. Only coops and barns can be upgraded. The host checks the price, materials and site before accepting the order. Use `!ranch` to check progress. The counter also accepts `!build coop 60 40`, `!build barn 60 40` and `!upgrade 60 40`.
3. Once the coop or barn is complete, visit Marnie at (12, 15) Wednesday through Sunday from 09:00 until 16:00. Select **Purchase Animals**, choose a suitable building with space, then enter a unique name. Names can contain up to 24 characters, including Chinese characters, letters, numbers, spaces and common separators. The client selects the color of chickens and cows. Use `!animals` inside the building to check the roster. The ranch counter also accepts `!animal chicken 60 40` for a white chicken. Open Supplies for hay (50g), a Milk Pail or Shears (1,000g each). Each player can buy one of each tool per day. Reconnecting preserves that limit. The commands `!buy 178 5`, `!buy pail 1` and `!buy shears 1` also work.

**Well.** Reserve a clear 3×3 site and bring 1,000g and 75 stone. Order through the blueprint or enter `!build well 60 40` at the counter. Wait two nights for construction to finish. Any player can then stand beside the well and use a watering can on it to refill. Moving the well moves the water source. Demolition removes it.

**Move or remove a building.** Read its top-left coordinates with `!ranch` and stand beside it. In public chat, `!ranch move 60 40 59 40` moves the building one tile left. Indoor animals, uncollected eggs and trough contents move with it. Wait until construction has finished, all players are out, the animals have returned and the destination is clear.

Only empty buildings can be removed. Send `!ranch demolish 60 44`, check the coordinates and enter the complete confirmation command from the private reply within 30 seconds. A new request, map change or building revision invalidates the old code. **There is no refund of money or materials.** Use `!help layout` for these chat controls.

**Use the vanilla controls for daily care.** Stand near the target. For chat alternatives, run `!animals` indoors to find the animal ID and stall.

| Task | Vanilla controls | Chat alternative |
| --- | --- | --- |
| Animal door | Right-click the small door from outside | `!door 60 40 open` or `!door 60 40 close` |
| Feed | Hold hay and click an empty space on the trough | `!feed ID` |
| Pet | Click the animal up close, once per day | `!pet ID` |
| Eggs and other ground produce | Click the item beside the stall with room in your bag | `!collect ID` |
| Milk and sheep wool | Select the Milk Pail for a cow or goat, or Shears for a sheep, then use the tool | `!collect ID` with the required tool in your bag |

Each portion feeds one unfed animal in that room. The trough slot stays occupied until morning. Maturity, mood, feeding and production intervals affect output. Uncollected produce stays available. When players claim the same item together, only one gets the item and experience. Pigs also require an open animal door and a sunny or windy day outside winter.

**Planting grass**　Buy Grass Starter (item 297, 100g) from Pierre. Use it on an adjacent empty farm tile near an animal door. The 1,000g recipe is unsupported. Outside winter each existing patch can spread to one adjacent tile overnight. LAN farms allow up to 256 patches. A rejected placement restores the authoritative inventory. If an older save lacks the item definition, use `--extend-farm` on a copy as described below.

**Scythe**　Type `!scythe` on the farm with a free slot. Each player can claim one regular scythe. Equip it and swing beside the grass to thin one or more patches. A full patch takes four cuts. Partial cuts survive a restart. Clearing grass awards no hay or fiber.

**Harvesting**　Swing beside mature wheat, kale, unmilled rice or planted fiber on the farm or in the greenhouse. One swing can cover several tiles. The host calculates yield and quality from the planted crops and fertilizer history and puts the harvest directly in your backpack. Each tile yields one crop or four fiber. The client can briefly show hay or mixed seeds. This build omits those random byproducts. One swing can also thin nearby grass. If the whole harvest cannot fit, the crops and grass stay intact. Free space and try again.

**Grazing**　Open the animal door on a sunny or windy day outside winter. From 08:00 until 17:00, animals can leave a completed coop or barn one at a time. Each ten-minute game tick moves them one tile within six tiles of the door. They avoid players, crops, buildings and obstacles and seek reachable grass. One patch feeds one animal for the day. A hay meal prevents a second meal. Use `!animals` inside to see outdoor positions. Pet animals outside and collect eggs or refill troughs inside.

Animals head home at 17:00. Keep the door open until all residents return. A blocked route sends stragglers back at 19:00. On restart or a new day, positions reset to stalls. Saved meals and consumed grass still count. Map-wide roaming and continuous walking animations remain open.

**Barn births.** The owner of an adult cow, goat, sheep or pig in a Big or Deluxe Barn can enable reproduction from the animal information menu. Stand close to the animal. Alternatively, check `!animals` inside its barn, then use `!breed ID on` or `!breed ID off`. Newly bought animals, newborns and older saves default to off.

This host gives each eligible barn a 5% chance of one birth per night. The barn must have a free stall and no ongoing project. At least one opted-in adult must have eaten hay or grass that day. Retrying a save keeps the same outcome. The baby takes the mother's breed and owner and uses an empty stall automatically. There is no naming prompt. The owner can check `!animals` inside the barn, stand near an unnamed offspring and use `!name ID Blue Bell` once. Names can contain spaces and must be unique ignoring case, up to 24 characters.

**Coop incubation.** Each Big or Deluxe Coop has one incubator at indoor tile (2, 3). Type `!help coop` for the short guide.

1. Stand next to the incubator and use a white or brown chicken egg, a large egg of either color, or a duck egg. Alternatively, type `!incubate 9` to use one egg from backpack slot 9. Slots start at 1. Each incubator holds one egg.
2. Type `!incubate` inside the coop to check the timer. Incubation takes 9,000 in-game minutes including nights. The timer pauses when the host stops and resumes on restart. An occupied incubator blocks demolition.
3. Once the timer ends, any player can trigger the hatch by entering the finished coop. A full coop keeps the egg until someone enters again with a stall free. The player who placed the egg owns the chick or duckling. Chicken colors follow the eggshell.
4. The owner can use `!animals` to look up the ID, stand near the hatchling and type `!name ID Goldie` once. Replace ID with the actual identifier. Naming uses chat. Profession speed bonuses are pending.

### 3. Mining and processing

1. At the mine entrance, request a starter sword with `!sword` and a pickaxe with `!pickaxe`. Each character receives each tool once. Discarding a tool does not unlock another. The blacksmith also issues the pickaxe.
2. Descend at (23, 9). Approach an enemy with a sword or hoe equipped and swing or use `!attack`. Use `!mine` to check the encounter or find ore. Swing a pickaxe or enter `!mine X Y` and pick up the drop. The shared elevator at (17, 3) unlocks stops every five floors.
3. The first two levels retain six shared mineral pickups. Eligible floors starting at 3 offer copper through 40, iron through 80 and gold deeper down, with iridium at 119. Every tenth floor is a rest stop and 120 is the last floor. Ore refreshes daily. Each combat floor has one enemy drawn from 12 types. The development branch supports [short-range pursuit and rescue](mine-combat.md). Check your server HP with `!me`.
4. Use `!craft furnace` with 20 copper ore and 25 stone. On the farm or inside the cabin use `!place furnace 61 18`, choosing a nearby free tile. Put five copper ore in slot 10 and carry one coal. Use `!load 61 18 10` and, 30 game minutes later, `!take 61 18`. Slot numbering starts at **1**.
5. Inspect with `!machine X Y` and recover with `!pickup X Y`. Finish processing and collect the output before moving a machine. Bee houses and lightning rods work automatically outdoors on the farm. Wild honey takes four non-winter nights. Flower variants are pending. Each storm day charges at most one empty rod on the farm, unless a crop already took the strike. Click to collect either output.

### Older standalone farms

Stop the server and back up the entire data directory. Put a copy named `farm-copy` beside the launcher and run `./start.sh --data ./farm-copy --extend-farm` once. On later starts use `./start.sh --data ./farm-copy`. This raises the legacy starter can capacity from 6 to 40. Existing cans keep their remaining water until you refill. It also adds missing definitions, maps and eligible supply sites while preserving previous growth schedules and unlock requirements. Use `--extend-maps` for definitions and maps only. Vanilla game saves are incompatible.

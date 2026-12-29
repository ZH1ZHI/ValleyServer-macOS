using Lidgren.Network;
using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed partial class LobbyServer
{
    private sealed record SmithOrder(int Slot, int Row, SmithUpgrade Offer, long Epoch, long BagVersion,
        long WalletVersion, long Started)
    {
        public bool Expired(OnlinePlayer actor, PrivatePlayerState? state, long now) =>
            actor.LocationId != "Blacksmith" || actor.MovementEpoch != Epoch ||
            state?.Backpack.Version != BagVersion || now - Started > 5000;
    }

    private async Task ApplySmithAsync(PeerSession session, OnlinePlayer actor, FarmerDelta delta)
    {
        if (actor.LocationId == "Blacksmith" && session.Smith == null && CanExchange(session) &&
            session.Private is { } owner && delta.Acknowledged >= session.BagSent &&
            delta is { Smith: { } edit, Items: { } items, InvalidItems: false, Meal: null, Craft: null,
                Resident: null, PersonalBinChanged: false, FishRecord: null } && SmithDelta.ValidBag(owner.Backpack, items))
        {
            var bag = owner.Backpack;
            if (owner.Upgrade == null && edit.Deposit(bag, items) is { } deposit)
            {
                session.Smith = new(deposit.Slot, deposit.Row, deposit.Offer, actor.MovementEpoch,
                    bag.Version, owner.WalletRevision, tradeClock.ElapsedMilliseconds);
                await TryStartSmithAsync(session, actor);
                return;
            }
            if (session.Sale == null && owner.Upgrade is { } order &&
                edit.CollectionSlot(bag, items, order) is int slot)
            {
                var result = await engine.ExecuteAsync(new CollectToolUpgrade(session.Id, order.Id, slot,
                    bag.Version, actor.MovementEpoch));
                if (result.Kind == ResultKind.Applied) checkpoints?.Request("collect upgraded tool");
            }
        }
        CancelSale(session);
        session.CorrectPlayer = true;
    }

    private async Task TryStartSmithAsync(PeerSession session, OnlinePlayer actor)
    {
        if (session.Smith is not { } order || session.Sale is not { } bill) return;
        if (bill.Order == null && (bill.Prediction == null || bill.Stock == null)) return;
        CancelSale(session);
        long now = tradeClock.ElapsedMilliseconds;
        if (order.Expired(actor, session.Private, now) || bill.Expired(actor, session.Private, now) ||
            now - bill.Started > 5000 || bill.Combined || bill.Order != null || !CanExchange(session) ||
            bill.Stock?.SmithRow != order.Row || bill.Prediction != -order.Offer.Gold) return;
        var result = await engine.ExecuteAsync(new StartToolUpgrade(session.Id, order.Slot, order.BagVersion,
            order.Epoch, order.WalletVersion)
        {
            SmithTier = order.Offer.Tier, VisibleSlots = LobbyProtocol.SlotCount(session.Private!.Backpack)
        });
        if (result.Kind == ResultKind.Applied) checkpoints?.Request("blacksmith order");
    }

    private async Task<bool> ApplySmithChatAsync(NetConnection connection, PeerSession session, OnlinePlayer actor,
        ChatInput chat)
    {
        if (chat.Recipient != 0 || !chat.Text.StartsWith('!')) return false;
        var args = chat.Text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (args[0] != "!smith") return false;
        if (await engine.GetPrivatePlayerStateAsync(session.Id, actor.PlayerId) is not { } owner) return true;
        var bag = owner.Backpack;
        int limit = Math.Min(bag.Slots.Length, LobbyProtocol.SlotCount(bag));
        bool zh = chat.Language == "zh";
        bool Reply(string message)
        {
            Send(connection, LobbyProtocol.Notice(actor.PlayerId, message));
            return true;
        }
        bool Available() => CanExchange(session) && session.Sale == null && session.Smith == null && session.Construction == null &&
            session.Livestock == null && session.Private!.Backpack.Slots == bag.Slots;
        string busy = zh ? "请先完成背包或商店操作后重试。" : "Finish the current inventory or shop action first.";
        string help = zh ? "铁匠铺 (3, 15) · 09:00–16:00 · !smith 3 查背包第 3 格报价 · !smith take 取件" :
            "Smith (3, 15) · 09:00–16:00 · !smith 3 for a quote on slot 3 · !smith take to collect";
        bool Declined(CommandResult result) => Reply(result.Error switch
        {
            ErrorCode.OutOfReach => zh ? "请到铁匠铺柜台 (3, 15)。" : "Visit the smith counter at (3, 15).",
            ErrorCode.InvalidPhase => zh ? "请在营业时间 09:00–16:00 办理。" : "Visit the smith between 09:00 and 16:00.",
            ErrorCode.InsufficientFunds => zh ? "金币不足。" : "Not enough gold.",
            ErrorCode.InsufficientItems => zh ? "请在背包中备齐 5 个对应的金属锭。" : "Carry five matching bars in your backpack.",
            ErrorCode.InvalidTool => zh ? "请核对农具等级。旧水壶需先更新农场。" : "Check the grade. Legacy cans need a farm update.",
            _ => (zh ? "升级未完成 " : "Upgrade declined ") + result.Error
        });

        string Label(string kind) => kind switch
        {
            "tool" => zh ? "锄头" : "Hoe",
            "pickaxe" => zh ? "十字镐" : "Pickaxe",
            "axe" => zh ? "斧头" : "Axe",
            _ => zh ? "水壶" : "Watering can"
        };

        if (owner.Upgrade is { } order)
        {
            string name = Label(order.Tool.DefinitionId);
            if (!order.Ready) return Reply(zh ? $"{name} 正在升级 · D{order.ReadyDayId} 可取" :
                $"{name} in progress · ready D{order.ReadyDayId}");
            if (args is not ["!smith", "take"])
                return Reply(name + (zh ? " 已完成 · !smith take" : " ready · !smith take"));
            if (!Available()) return Reply(busy);
            int target = Enumerable.Range(0, limit).FirstOrDefault(i => bag.Slots[i] == null, -1);
            if (target < 0) return Reply(zh ? "背包已满，农具仍保存在铁匠铺。" : "Backpack full. The smith will keep your tool.");
            var collect = await engine.ExecuteAsync(new CollectToolUpgrade(session.Id, order.Id, target, bag.Version,
                actor.MovementEpoch));
            if (collect.Kind != ResultKind.Applied) return Declined(collect);
            checkpoints?.Request("collect upgraded tool");
            return Reply(zh ? $"{name} 已取回 · 背包第 {target + 1} 格" : $"{name} collected · slot {target + 1}");
        }

        if (args.Length is < 2 or > 3 || !int.TryParse(args[1], out int slot) || slot < 1 || slot > limit)
            return Reply(help);
        if (bag.Slots[slot - 1] is not { DefinitionId: "tool" or "watering-can" or "axe" or "pickaxe", Instance: { } tool } item)
            return Reply(zh ? "请指定锄头、水壶、斧头或十字镐所在的背包格。" : "Choose the slot holding your hoe, watering can, axe or pickaxe.");
        if (SmithUpgrade.At(tool.UpgradeLevel + 1) is not { } offer)
            return Reply(zh ? "农具已到最高等级。" : "Tool is already at its highest grade.");
        string label = Label(item.DefinitionId);
        if (args.Length != 3 || args[2] != offer.Metal)
        {
            string required = zh ? offer.Tier switch { 1 => "铜锭", 2 => "铁锭", 3 => "金锭", _ => "铱锭" }
                : (offer.Tier == 2 ? "iron" : offer.Metal) + " bars";
            return Reply($"{label} · {offer.Gold}g + 5 {required} · " +
                (zh ? "两晚后可取 · 确认 " : "Two nights · confirm ") + $"!smith {slot} {offer.Metal}");
        }
        if (!Available()) return Reply(busy);
        var result = await engine.ExecuteAsync(new StartToolUpgrade(session.Id, slot - 1, bag.Version, actor.MovementEpoch,
            owner.WalletRevision) { SmithTier = offer.Tier, VisibleSlots = limit });
        if (result.Kind != ResultKind.Applied) return Declined(result);
        checkpoints?.Request("blacksmith order");
        return Reply(zh ? $"{label} 已送修 · D{owner.DayId + 2} 开始可取 · !smith take" :
            $"{label} ordered · ready D{owner.DayId + 2} · !smith take");
    }
}

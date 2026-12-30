using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    private static readonly SkillKind[] Levels =
        [SkillKind.Farming, SkillKind.Mining, SkillKind.Combat, SkillKind.Foraging, SkillKind.Fishing];

    internal static int SelectedSlot(InventoryState bag) => bag.ActiveSlot is int i &&
        i < SlotCount(bag) && Mapped(bag.Slots[i]) ? i : 0;

    private static void ReplaceItem(BinaryWriter w, ItemStack? item, NetVersion version)
    {
        w.Write(true);
        w.Block(b =>
        {
            if (item == null) { version.Write(b); b.Write(""); }
            else WriteItem(b, item, version);
        });
    }

    // The owner of this particular root is the client. The server must acknowledge the
    // latest client version before overriding a locally changed value such as stamina.
    internal static NetChanges PlayerChanges(PrivatePlayerState? previous, PrivatePlayerState next, NetVersion version,
        bool refresh = false, bool predictedBackpack = false)
    {
        var prior = refresh ? null : previous;
        var changes = new NetChanges(NetSchema.Farmer);
        var bag = next.Backpack;
        if (prior == null || !predictedBackpack && prior.Backpack.Slots != bag.Slots)
            changes.Add(39, w => { w.Write(true); w.Block(b => Backpack(b, bag, version)); });
        if (prior == null || SelectedSlot(prior.Backpack) != SelectedSlot(bag))
            changes.Add(40, w => w.Write(SelectedSlot(bag)));
        if (prior == null) changes.Add(42, w => ReplaceItem(w, null, version));
        foreach (EquipmentSlot slot in Enum.GetValues<EquipmentSlot>())
        {
            var item = next.Equipment.GetValueOrDefault(slot);
            if (prior != null && prior.Equipment.GetValueOrDefault(slot) == item) continue;
            changes.Add(46 + (int)slot, w => ReplaceItem(w, item, version));
        }
        if (prior == null || prior.Skills != next.Skills)
        {
            var xp = new NetChanges(6);
            foreach (var (skill, progress) in next.Skills)
            {
                if (prior?.Skills.GetValueOrDefault(skill) == progress) continue;
                xp.Add((int)skill, w => w.Write(progress.Experience));
                changes.Add(94 + Array.IndexOf(Levels, skill), w => w.Write(progress.Level));
            }
            if (!xp.Empty) changes.Add(85, xp.Write);
        }
        if (prior?.Vitals.MaxStamina != next.Vitals.MaxStamina)
            changes.Add(100, w => w.Write((int)decimal.Ceiling(next.Vitals.MaxStamina)));
        if (prior?.Vitals.Stamina != next.Vitals.Stamina)
            changes.Add(101, w => w.Write((float)next.Vitals.Stamina));
        if (prior == null || SlotCount(prior.Backpack) != SlotCount(bag))
            changes.Add(102, w => w.Write(SlotCount(bag)));
        // The client shows the target grade during the wait. The server keeps
        // the original instance (including remaining water) in escrow.
        var order = next.Upgrade is { AtBlacksmith: true } paid ? paid : null;
        if (prior == null || prior.Upgrade != next.Upgrade || order != null && prior.DayId != next.DayId)
        {
            var tool = order == null ? null : order.Tool with
                { Instance = order.Tool.Instance! with { UpgradeLevel = order.TargetLevel } };
            changes.Add(104, w => ReplaceItem(w, tool, version));
            changes.Add(105, w => w.Write(order == null ? 0 : (int)Math.Clamp(order.ReadyDayId - next.DayId, 0, 2)));
        }
        if (prior?.Vitals.Exhausted != next.Vitals.Exhausted)
            changes.Add(106, w => w.Write(next.Vitals.Exhausted));
        if (prior?.DeepestMineFloor != next.DeepestMineFloor)
            changes.Add(107, w => w.Write(next.DeepestMineFloor));
        if ((next.PersonalShipping != null || previous?.PersonalShipping != null) &&
            (prior?.PersonalShipping == null || next.PersonalShipping == null ||
             !prior.PersonalShipping.Pending.SequenceEqual(next.PersonalShipping.Pending)))
            changes.Add(114, w =>
            {
                w.Write(true);
                w.Block(bin => WriteShipping(bin, next.PersonalShipping ?? ShippingState.Empty, version));
            });
        string? oldLetter = previous == null ? null : MailMarker(previous);
        string? newLetter = MailMarker(next);
        bool updateMail = oldLetter != newLetter || refresh && newLetter != null;
        if (updateMail) changes.Add(60, w =>
        {
            w.Write(newLetter == null ? 0 : 1);
            w.Write(false);
            w.Block(slots =>
            {
                slots.Fields(10, 0);
                if (newLetter == null) slots.Write(false);
                else Text(slots, newLetter);
            });
        });
        TravelMail(changes, prior, next, updateMail ? oldLetter : null);
        return changes;
    }

    internal const string MailPrefix = "VLS.Mail.";
    internal static string? MailMarker(PrivatePlayerState owner) => owner.Inbox is { } letter
        ? FormattableString.Invariant($"{MailPrefix}{owner.PlayerId}.{letter.Number}") : null;

    internal static byte[] PrivateUpdate(long playerId, NetVersion version, NetChanges changes) => Frame(0, w =>
    {
        w.Write(playerId);
        w.Root(version, changes.Write);
    }, HostId);

    internal static byte[] MoneyUpdate(PrivatePlayerState previous, PrivatePlayerState next, NetVersion version,
        NetVersion creation, NetChanges? team = null)
    {
        int before = (int)Math.Min(previous.Gold, int.MaxValue);
        int after = (int)Math.Min(next.Gold, int.MaxValue);
        bool separate = next.WalletMode == WalletMode.Separate;
        bool switching = previous.WalletMode != next.WalletMode;
        var fields = team ?? new NetChanges(NetSchema.Team);
        if (before == after && !switching && !fields.Empty)
            return Frame(13, w => w.Root(version, fields.Write), HostId);
        if (!separate || switching)
        {
            int delta = (separate ? 0 : after) - (previous.WalletMode == WalletMode.Shared ? before : 0);
            fields.Add(0, w => w.Write(delta));
        }
        if (switching) fields.Add(16, w => w.Write(separate));
        if (separate || switching)
        {
            fields.Add(17, w =>
            {
                void Key(BinaryWriter b) => b.Write(next.PlayerId);
                if (!separate) w.Edit(NetEdit.Remove, creation, Key);
                else if (switching) w.Edit(NetEdit.Add, version, Key, b =>
                {
                    Reference(b, "Netcode.NetIntDelta");
                    b.Write(after);
                });
                else w.Edit(NetEdit.Update, creation, Key, b =>
                {
                    b.Write(false);
                    b.Block(v => v.Write(after - before));
                });
            });
        }
        return Frame(13, w => w.Root(version, fields.Write), HostId);
    }
}

using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static partial class LobbyProtocol
{
    // Vanilla reads special orders from each connection's own team root.
    // Only populate the active list. Offers, objective hooks, rewards and
    // donation slots stay empty so the client can't settle an order locally.
    private const string OrderType = "StardewValley.SpecialOrders.SpecialOrder";
    private const int JournalCapacity = 10;

    private static JournalEntry[] ActiveTasks(PrivatePlayerState owner) =>
        owner.Journal.Where(q => q.Stage == QuestStage.Active).ToArray();

    private static void WriteJournal(BinaryWriter w, long playerId, PrivatePlayerState? owner)
    {
        if (owner == null || owner.PlayerId != playerId || owner.Journal.IsEmpty)
        {
            ObjectList(w, OrderType);
            return;
        }
        var tasks = ActiveTasks(owner);
        w.Write(tasks.Length);
        Reference(w, "Netcode.NetArray`2");
        w.Write(OrderType);
        w.Write("Netcode.NetRef`1");
        w.Write(OrderType);
        w.Write(JournalCapacity);
        foreach (var task in tasks) WriteTask(w, default, playerId, task);
        Zeros(w, (JournalCapacity - tasks.Length) * 2);
    }

    internal static void JournalChanges(NetChanges team, PrivatePlayerState before, PrivatePlayerState after,
        NetVersion version)
    {
        if (before.Journal.SequenceEqual(after.Journal)) return;
        var prior = ActiveTasks(before);
        var next = ActiveTasks(after);
        var slots = Enumerable.Range(0, Math.Max(prior.Length, next.Length))
            .Where(i => i >= prior.Length || i >= next.Length || prior[i] != next[i]).ToArray();
        if (slots.Length == 0) return;
        team.Add(43, w =>
        {
            w.Write(next.Length);
            w.Write(false);
            w.Block(array =>
            {
                array.Fields(JournalCapacity, slots);
                foreach (int i in slots)
                {
                    array.Write(true);
                    array.Block(item =>
                    {
                        if (i < next.Length) WriteTask(item, version, after.PlayerId, next[i]);
                        else { version.Write(item); item.Write(""); }
                    });
                }
            });
        });
    }

    private static void WriteTask(BinaryWriter w, NetVersion version, long player, JournalEntry task)
    {
        var (label, labelZh, hint) = task.Kind switch
        {
            ObjectiveKind.Delivery => ("Wood", "交付木材", "submit wood"),
            ObjectiveKind.Fishing => ("Fish", "钓鱼", "claim fish"),
            ObjectiveKind.Harvest => ("Harvest", "收获作物", "claim harvest"),
            ObjectiveKind.Monsters => ("Hunt", "击败矿井目标", "claim hunt"),
            _ => throw new ArgumentOutOfRangeException(nameof(task))
        };
        string board = task.Team ? "Farm" : "Personal";
        string command = task.Team ? "!order" : "!quest";
        string scope = task.Team ? "团队" : "个人";
        string when = task.Kind == ObjectiveKind.Delivery ? "Submit / 交付" : "Once complete / 完成后";
        version.Write(w);
        w.Write(OrderType);
        Text(w, $"{board} {label} {task.Count}/{task.Target}");
        Text(w, $"{scope} · {labelZh} {task.Count}/{task.Target} · D{task.ThroughDay} · " +
            $"{when}  {command} {hint}");
        // The client's day index starts at zero and its due date is exclusive.
        w.Write((int)Math.Min(int.MaxValue, task.ThroughDay));
        ObjectList(w, "StardewValley.SpecialOrders.Objectives.OrderObjective");
        ObjectList(w, "StardewValley.SpecialOrders.Rewards.OrderReward");
        Zeros(w, 6); // in progress, no donated items
        Text(w, $"VLS_{board}_{label}_{task.ThroughDay}");
        Zeros(w, 13); // no requester, random elements or preselected items
        Text(w, "");
        Text(w, "");
        for (int i = 0; i < 2; i++) // participant and already seen
        {
            w.Write(1);
            w.Write(player);
            w.Write((byte)0);
            w.Write(true);
        }
        w.Write(0); // unclaimed local rewards
        w.Write(-1L);
        Zeros(w, 5); // no removal rules, default duration and removal flag
    }
}

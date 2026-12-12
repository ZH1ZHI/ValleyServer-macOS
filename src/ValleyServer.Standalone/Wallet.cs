using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace ValleyServer.Standalone;

public enum WalletMode { Shared, Separate }
public enum CurrencyKind { Gold, Voucher }

// Owner 0 denotes the team. Personal voucher balances never participate in a mode switch.
// Missing keys always denote zero. The gold cap applies across the entire farm.
public sealed record WalletState([property: JsonRequired] WalletMode Mode, [property: JsonRequired] long Version,
    ImmutableSortedDictionary<long, long> Gold, ImmutableSortedDictionary<long, long> Vouchers)
{
    public const long Limit = 1_000_000_000_000;
    public static WalletState Empty { get; } = new(WalletMode.Shared, 0,
        ImmutableSortedDictionary<long, long>.Empty, ImmutableSortedDictionary<long, long>.Empty);
    public long GoldOwner(long playerId) => Mode == WalletMode.Shared ? 0 : playerId;
    public long Balance(long playerId, CurrencyKind currency = CurrencyKind.Gold) => currency switch
    {
        CurrencyKind.Gold => Gold.GetValueOrDefault(GoldOwner(playerId)),
        CurrencyKind.Voucher => Vouchers.GetValueOrDefault(playerId),
        _ => throw new ArgumentOutOfRangeException(nameof(currency))
    };

    internal static ImmutableSortedDictionary<long, long> Put(ImmutableSortedDictionary<long, long> map,
        long owner, long amount) => amount == 0 ? map.Remove(owner) : map.SetItem(owner, amount);

    internal ErrorCode Plan(long playerId, CurrencyKind currency, long delta, out WalletState next)
    {
        next = this;
        if (!Enum.IsDefined(currency) || delta == 0) return ErrorCode.InvalidPayload;
        if (Version == long.MaxValue) return ErrorCode.InvalidPhase;
        long balance = Balance(playerId, currency);
        if (delta < -balance) return ErrorCode.InsufficientFunds;
        if (delta > Limit - (currency == CurrencyKind.Gold ? Gold.Values.Sum() : balance)) return ErrorCode.CapacityExceeded;
        next = currency == CurrencyKind.Gold
            ? this with { Version = Version + 1, Gold = Put(Gold, GoldOwner(playerId), balance + delta) }
            : this with { Version = Version + 1, Vouchers = Put(Vouchers, playerId, balance + delta) };
        return ErrorCode.None;
    }

    internal static void Validate(WorldSnapshot world, HashSet<long> players)
    {
        var wallet = world.Wallet;
        if (world.SchemaVersion < 32 && wallet == null) return;
        if (wallet == null || wallet.Gold == null || wallet.Vouchers == null || !Enum.IsDefined(wallet.Mode)
            || wallet.Version < 0 || wallet.Version > world.Revision
            || (world.SchemaVersion < 32 && wallet.Version != 0)
            || (wallet.Version == 0 && (wallet.Mode != WalletMode.Shared || !wallet.Gold.IsEmpty || !wallet.Vouchers.IsEmpty)))
            throw new InvalidDataException("Invalid wallet state.");
        long remaining = Limit;
        foreach (var (owner, amount) in wallet.Gold)
        {
            if (amount <= 0 || amount > remaining || (wallet.Mode == WalletMode.Shared ? owner != 0 : !players.Contains(owner)))
                throw new InvalidDataException("Invalid gold balance.");
            remaining -= amount;
        }
        if (wallet.Vouchers.Any(p => !players.Contains(p.Key) || p.Value is <= 0 or > Limit))
            throw new InvalidDataException("Invalid voucher balance.");
    }
}

public sealed record AdjustCurrency(long PlayerId, CurrencyKind Currency, long Delta, long ExpectedWalletVersion, string Source);
public sealed record SetWalletMode(WalletMode Mode, long ExpectedWalletVersion);
public sealed record TransferMoney(Guid SessionId, long RecipientId, long Amount, long ExpectedWalletVersion)
    : AwakePlayerCommand(SessionId);

public sealed record WalletBalanceChanged(long OwnerId, long Before, long After, long Version, string Source) : ServerEvent;
public sealed record CurrencyBalanceChanged(long PlayerId, CurrencyKind Currency, long Before, long After,
    long Version, string Source) : ServerEvent;
public sealed record WalletModeChanged(WalletState Before, WalletState After) : ServerEvent;
public sealed record MoneyTransferred(long SenderId, long RecipientId, long Amount, long Version) : ServerEvent;

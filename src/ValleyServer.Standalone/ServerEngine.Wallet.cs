using System.Collections.Immutable;

namespace ValleyServer.Standalone;

public sealed partial class ServerEngine
{
    private WalletState _wallet;

    private ErrorCode CheckWallet(long version)
    {
        if (_phase == WorldPhase.Stopping) return ErrorCode.ServerStopping;
        if (_phase != WorldPhase.Running || _revision == long.MaxValue) return ErrorCode.InvalidPhase;
        return _wallet.Version == version ? ErrorCode.None : ErrorCode.StaleEntity;
    }

    public Task<CommandResult> AdjustCurrencyAsync(AdjustCurrency command) => InvokeAsync(() =>
    {
        var error = CheckWallet(command.ExpectedWalletVersion);
        if (error != ErrorCode.None) return Reject(error);
        if (!_players.ContainsKey(command.PlayerId)) return Reject(ErrorCode.RoleUnavailable);
        if (!ItemFlowModel.ValidReference(command.Source)) return Reject(ErrorCode.InvalidPayload);
        if (command.Currency == CurrencyKind.Gold && command.Delta > AvailableGoldCapacity) return Reject(ErrorCode.CapacityExceeded);
        error = _wallet.Plan(command.PlayerId, command.Currency, command.Delta, out var next);
        if (error != ErrorCode.None) return Reject(error);
        _revision++;
        CommitWallet(next, command.Source);
        return Applied();
    });

    public Task<CommandResult> SetWalletModeAsync(SetWalletMode command) => InvokeAsync(() =>
    {
        var error = CheckWallet(command.ExpectedWalletVersion);
        if (error != ErrorCode.None) return Reject(error);
        if (!Enum.IsDefined(command.Mode)) return Reject(ErrorCode.InvalidPayload);
        if (command.Mode == _wallet.Mode) return NoChange();
        if (_players.Count == 0) return Reject(ErrorCode.InvalidPhase);
        long amount = _wallet.Gold.Values.Sum();
        var gold = ImmutableSortedDictionary<long, long>.Empty;
        if (command.Mode == WalletMode.Shared)
            gold = WalletState.Put(gold, 0, amount);
        else
        {
            long share = Math.DivRem(amount, _players.Count, out long remainder);
            foreach (long id in _players.Keys.Order())
                gold = WalletState.Put(gold, id, share + (remainder-- > 0 ? 1 : 0));
        }
        var next = _wallet with { Mode = command.Mode, Gold = gold, Version = _wallet.Version + 1 };
        _revision++;
        CommitWallet(next, "mode");
        return Applied();
    });

    private CommandResult TransferGold(TransferMoney command)
    {
        if (!TryPlayer(command.SessionId, out var actor)) return Reject(ErrorCode.InvalidSession);
        var error = CheckWallet(command.ExpectedWalletVersion);
        if (error != ErrorCode.None) return Reject(error);
        if (_wallet.Mode != WalletMode.Separate) return Reject(ErrorCode.InvalidPhase);
        if (!_players.ContainsKey(command.RecipientId)) return Reject(ErrorCode.RoleUnavailable);
        if (actor.PlayerId == command.RecipientId || command.Amount <= 0) return Reject(ErrorCode.InvalidPayload);
        long balance = _wallet.Balance(actor.PlayerId);
        if (balance < command.Amount) return Reject(ErrorCode.InsufficientFunds);
        var balances = WalletState.Put(_wallet.Gold, actor.PlayerId, balance - command.Amount);
        balances = WalletState.Put(balances, command.RecipientId, _wallet.Balance(command.RecipientId) + command.Amount);
        _revision++;
        CommitWallet(_wallet with { Gold = balances, Version = _wallet.Version + 1 }, "transfer");
        Broadcast(Emit(new MoneyTransferred(actor.PlayerId, command.RecipientId, command.Amount, _wallet.Version)));
        return Applied();
    }

    // The calling transaction owns the world revision. One version covers all affected wallets.
    private void CommitWallet(WalletState next, string source)
    {
        var previous = _wallet;
        if (previous == next) return;
        _wallet = next;
        if (previous.Mode != next.Mode) Broadcast(Emit(new WalletModeChanged(previous, next)));
        if (previous.Gold != next.Gold)
            foreach (var owner in previous.Gold.Keys.Union(next.Gold.Keys).Order())
            {
                long before = previous.Gold.GetValueOrDefault(owner);
                long after = next.Gold.GetValueOrDefault(owner);
                if (before != after) Broadcast(Emit(new WalletBalanceChanged(owner, before, after, next.Version, source)));
            }
        if (previous.Vouchers != next.Vouchers)
            foreach (var id in previous.Vouchers.Keys.Union(next.Vouchers.Keys).Order())
            {
                long before = previous.Vouchers.GetValueOrDefault(id);
                long after = next.Vouchers.GetValueOrDefault(id);
                if (before != after)
                    Broadcast(Emit(new CurrencyBalanceChanged(id, CurrencyKind.Voucher, before, after, next.Version, source)));
            }
    }
}

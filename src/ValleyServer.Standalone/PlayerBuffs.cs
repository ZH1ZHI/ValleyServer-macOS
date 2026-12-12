namespace ValleyServer.Standalone;

public sealed record PlayerBuff(string Id, int Strength, string Source, long AppliedAtStep, long ExpiresAtStep);

// Host rules address one session and the version of its entire effect collection.
public sealed record ApplyBuff(Guid SessionId, string BuffId, int Strength, int DurationSteps,
    string Source, long ExpectedVersion);
public sealed record RefreshBuff(Guid SessionId, string BuffId, int Strength, int DurationSteps,
    string Source, long ExpectedVersion);
public sealed record RemoveBuff(Guid SessionId, string BuffId, string Reason, long ExpectedVersion);

public sealed record BuffApplied(long PlayerId, Guid SessionId, long Version, PlayerBuff Buff) : ServerEvent;
public sealed record BuffRefreshed(long PlayerId, Guid SessionId, long Version, PlayerBuff Before, PlayerBuff After) : ServerEvent;
public sealed record BuffExpired(long PlayerId, Guid SessionId, long Version, PlayerBuff Buff) : ServerEvent;
public sealed record BuffRemoved(long PlayerId, Guid SessionId, long Version, PlayerBuff Buff, string Reason) : ServerEvent;

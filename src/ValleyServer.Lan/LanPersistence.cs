using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal static class LanDataDirectory
{
    public static FileStream Acquire(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, ".lan.lock");
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex)
        {
            throw new IOException($"Cannot acquire {Path.GetFullPath(path)}. Check for another LAN server using this world.", ex);
        }
    }
}

// A write runs via the engine's save queue, never on the packet pump. If the last
// player leaves during a write, one more checkpoint includes that departure.
internal sealed class LanCheckpoints(ServerEngine engine, TimeSpan interval, long started)
{
    private long next = started + (long)interval.TotalMilliseconds;
    private bool requested;
    private Task<SaveReceipt?>? pending;
    private long retryAfter;
    public bool Busy => pending != null;

    public void Request() => requested = true;

    public void Poll(long now)
    {
        if (pending is { IsCompleted: false }) return;
        if (pending != null)
        {
            try { Report(pending.GetAwaiter().GetResult()); }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"LAN checkpoint failed. Retrying in 5 seconds. {ex.Message}");
                retryAfter = now + 5000;
                // Keep the retry separate from any new departure request.
            }
            pending = null;
        }
        if (now < retryAfter || retryAfter == 0 && !requested && (interval == TimeSpan.Zero || now < next)) return;
        pending = engine.CheckpointAsync(requested ? "last player left" : retryAfter != 0 ? "retry" : "periodic");
        retryAfter = 0;
        requested = false;
        next = now + (long)interval.TotalMilliseconds;
    }

    public async Task FinishAsync()
    {
        if (pending == null) return;
        try { Report(await pending); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"LAN checkpoint failed. The final shutdown save will retry. {ex.Message}");
        }
        finally { pending = null; }
    }

    private static void Report(SaveReceipt? receipt)
    {
        if (receipt != null) Console.WriteLine($"Checkpoint saved revision {receipt.Revision} ({receipt.SaveId:N})");
    }
}

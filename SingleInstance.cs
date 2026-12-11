using System.Security.Cryptography;
using System.Text;

namespace DeskShardling;

/// <summary>
/// One toy per exe. A second start asks the running copy to come over to the cursor (as when shaken for)
/// and exits, so a double double-click doesn't leave two cubes (and two of every scheduled prompt).
/// Both names come from the exe's path: a test build elsewhere still runs beside the installed copy, and
/// an update, which keeps the path, waits for the previous version to let go before starting.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const int UpdateWait = 30_000;              // ms the new version waits for the old one to exit

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _summon;
    private readonly bool _owned;
    private RegisteredWaitHandle? _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle summon, bool owned)
    {
        _mutex = mutex;
        _summon = summon;
        _owned = owned;
    }

    /// <summary>
    /// Take this exe's place, or, when another copy holds it, signal that copy and return null.
    /// After an update the old version is still on its way out: wait for it, and if it never lets go,
    /// start anyway rather than leave no cube at all.
    /// </summary>
    public static SingleInstance? Claim(bool updated)
    {
        string id = Id();
        var mutex = new Mutex(false, $"DeskShardling.Instance.{id}");
        var summon = new EventWaitHandle(false, EventResetMode.AutoReset, $"DeskShardling.Summon.{id}");
        bool owned;
        try { owned = mutex.WaitOne(updated ? UpdateWait : 0); }
        catch (AbandonedMutexException) { owned = true; }   // the last copy ended without letting go
        if (owned) return new SingleInstance(mutex, summon, true);
        if (updated)
        {
            Log.Write("update: the previous version is still running; starting anyway");
            return new SingleInstance(mutex, summon, false);
        }
        summon.Set();
        Log.Write("started again while running: called the running copy over instead");
        summon.Dispose();
        mutex.Dispose();
        return null;
    }

    /// <summary>Call <paramref name="onSummon"/> (on a pool thread) each time this exe is started again.</summary>
    public void Listen(Action onSummon) =>
        _wait = ThreadPool.RegisterWaitForSingleObject(_summon, (_, _) => onSummon(), null, Timeout.Infinite, executeOnlyOnce: false);

    private static string Id()
    {
        string path = (Environment.ProcessPath ?? "DeskShardling").ToLowerInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16];
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _summon.Dispose();
        if (_owned)
        {
            try { _mutex.ReleaseMutex(); }
            catch (ApplicationException) { }           // not this thread's: released when the process ends
        }
        _mutex.Dispose();
    }
}

namespace TrackpadSwitch;

/// <summary>
/// Held while this app pairs or unpairs the trackpad. Other apps that change Bluetooth on this PC (for example one that
/// turns the radio off and on to move a keyboard) take the same lock first, since a restart in the middle of a pairing
/// or unpairing spoils it. Its name is shared with those apps, so don't change it.
/// </summary>
internal sealed class BluetoothLock : IDisposable
{
    const string Name = @"Local\BluetoothBusy";
    readonly Mutex mutex;

    BluetoothLock(Mutex mutex) => this.mutex = mutex;

    /// <summary>Waits up to <paramref name="wait"/> for the lock; null if another app still has it. Release it on the same thread.</summary>
    public static BluetoothLock? Take(TimeSpan wait)
    {
        var mutex = new Mutex(false, Name);
        try { if (mutex.WaitOne(wait)) return new(mutex); }
        catch (AbandonedMutexException) { return new(mutex); } // its holder ended without letting go: it's ours now
        mutex.Dispose();
        return null;
    }

    public void Dispose()
    {
        try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
        mutex.Dispose();
    }
}

namespace SonnyWave;

// Explorer can temporarily reject transparent child windows during a restart.
// Retry the same host with a bounded delay, and a new host immediately.
internal sealed class DesktopRecovery
{
    IntPtr rejected;
    long retryAfter;
    int failures;
    internal bool Ready(IntPtr host, long now) => host != 0 && (host != rejected || now >= retryAfter);
    internal void Failed(IntPtr host, long now)
    {
        if (host != rejected) failures = 0;
        rejected = host;
        retryAfter = now + Min(60000L, 2000L << Min(failures, 5));
        failures = Min(6, failures + 1);
    }
    internal void Reset()
    {
        rejected = IntPtr.Zero; failures = 0; retryAfter = 0;
    }
}

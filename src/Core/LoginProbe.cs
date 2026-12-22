namespace SonnyWave;

internal enum LoginVerdict { Pending, Expired, RetryLater }

// A successful website response saying "guest" is different from a failed
// request. Intermittent timeouts must not clear the user's saved preference.
internal sealed class LoginProbe
{
    int guests, attempts;
    internal int Failures { get; private set; }

    internal LoginVerdict Observe(bool confirmedGuest)
    {
        attempts++;
        guests = confirmedGuest ? guests + 1 : 0;
        Failures = confirmedGuest ? 0 : Failures + 1;
        if (guests >= 3) return LoginVerdict.Expired;
        if (Failures >= 3 || attempts >= 8) return LoginVerdict.RetryLater;
        return LoginVerdict.Pending;
    }

    internal static TimeSpan? RetryDelay(int failure) => failure switch
    {
        1 => TimeSpan.FromSeconds(30),
        2 => TimeSpan.FromMinutes(2),
        _ => null
    };
}

namespace Berry;

// Short calls are also the only way to collect messages from an older peer.
// Only slow down successful checks when the live channel can wake us.
internal static class ConnectionTiming
{
    internal const int IdleSeconds = 12;
    internal static int RetrySeconds(int failures, bool pending)
        => Math.Min(pending ? 8 : 30, 4 << Math.Min(3, Math.Max(0, failures - 1)));

    internal static int PrimarySeconds(int failures, bool pending, bool live, bool visible, bool lanLost = false)
        => lanLost && !visible && !live && !pending && failures >= 4 ? 90
            : failures > 0 ? RetrySeconds(failures, pending)
            : live && !visible && !pending ? IdleSeconds : 5;

    internal static int DirectSeconds(int failures, bool pending, bool live)
        => failures > 0 ? RetrySeconds(failures, pending) : live ? IdleSeconds : 4;
}

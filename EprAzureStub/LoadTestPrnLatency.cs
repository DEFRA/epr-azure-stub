namespace EprAzureStub;

public sealed partial class LoadTestSessionState
{
    // Client attempt ms by page, less the matching undelayed perf-test page.
    // December 2026 CSV traces (7,338 ms and 14,840 ms), in request order.
    private static readonly int[] LowerSearchMs =
    [
        65, 41, 69, 67, 81, 72, 83, 242, 127, 183,
        56, 62, 74, 73, 53, 55, 80, 93, 43, 56,
        79, 52, 56, 71, 60, 65, 58, 81, 65, 61,
        81, 69, 84, 67, 59, 74, 71, 54, 70, 63,
        64, 62, 68, 84, 69, 75, 57, 79, 71, 78,
        53, 59, 59, 61, 572, 59, 67, 62, 82, 59,
    ];

    private static readonly int[] HigherSearchMs =
    [
        174, 182, 182, 209, 183, 199, 181, 189, 189, 190,
        183, 211, 209, 185, 186, 195, 194, 200, 189, 198,
        235, 189, 191, 210, 197, 197, 195, 200, 205, 195,
        201, 216, 212, 204, 204, 211, 209, 218, 240, 199,
        211, 209, 219, 196, 233, 206, 219, 218, 215, 209,
        215, 204, 210, 232, 224, 217, 228, 223, 217, 212,
    ];

    internal enum PrnOperation { Search, Detail, Status }

    internal static int DelayMs(string? mode, PrnOperation operation, int page = 1) =>
        (mode, operation) switch
        {
            (null, _) => 0,
            ("lower", PrnOperation.Search) when page >= 1 && page <= LowerSearchMs.Length => LowerSearchMs[page - 1],
            ("higher", PrnOperation.Search) when page >= 1 && page <= HigherSearchMs.Length => HigherSearchMs[page - 1],
            // The same 67 paired production reads/writes inform both scenarios.
            (_, PrnOperation.Detail) => 7, // 17.7 - 11.0 ms
            (_, PrnOperation.Status) => 64, // 75.6 - 11.8 ms
            _ => 0,
        };

    internal Task DelayPrnAsync(Guid organisationId, PrnOperation operation, CancellationToken cancellation, int page = 1)
    {
        int milliseconds;
        lock (_sync)
        {
            if (_session?.PrnLatency is null)
            {
                return Task.CompletedTask;
            }

            ExpireRunLeaseIfNeeded(timeProvider.GetUtcNow());
            if (_session is null || !_session.Allocations.Any(a => a.OrganisationId == organisationId))
            {
                return Task.CompletedTask;
            }

            milliseconds = DelayMs(_session.PrnLatency, operation, page);
        }

        return Task.Delay(TimeSpan.FromMilliseconds(milliseconds), timeProvider, cancellation);
    }
}

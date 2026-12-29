namespace EprAzureStub;

/// <summary>
/// Recorded PRN Common Backend times for the two calls Waste Obligations makes when it compares each obligation
/// calculation with Azure. Replayed in order, one per call, the next after the last, by <see cref="PackagingState"/>.
/// </summary>
public static class PrnComparisonLatency
{
    /// <summary>
    /// GET /api/v1/prn/organisation/{id}/obligation-calculations/{year} in production, in the order the calls
    /// started: the 431 calls of the run on 16 December 2026 (09:28 to 09:32), then the 17 calls of the nightly runs
    /// from 17 to 24 December 2026. Waste Obligations' own time for each call, from its HTTP client log ("End
    /// processing HTTP request after"), rounded to whole milliseconds. All returned 200.
    /// </summary>
    public static readonly int[] ReadMs =
    [
        721, 304, 19, 13, 12, 15, 286, 178, 16, 18, 18, 19, 19, 18, 17, 21, 25, 366, 15, 16, 20, 14, 17, 13, 18, 17, 17,
        19, 19, 16, 15, 16, 27, 14, 22, 18, 22, 16, 21, 33, 22, 17, 36, 23, 17, 17, 15, 26, 15, 15, 14, 16, 15, 16, 15,
        15, 14, 18, 18, 24, 19, 19, 14, 14, 16, 28, 18, 16, 15, 16, 15, 15, 15, 21, 15, 20, 16, 15, 16, 16, 14, 15, 17,
        15, 16, 17, 14, 15, 14, 42, 18, 14, 14, 16, 17, 15, 14, 16, 16, 16, 17, 15, 16, 25, 16, 14, 15, 15, 14, 15, 14,
        13, 22, 16, 14, 18, 31, 21, 21, 15, 20, 14, 20, 16, 23, 19, 19, 16, 18, 20, 22, 26, 28, 15, 15, 15, 14, 16, 15,
        16, 14, 14, 13, 16, 25, 17, 21, 17, 16, 18, 22, 17, 16, 19, 25, 16, 17, 16, 18, 21, 14, 18, 19, 15, 15, 15, 38,
        14, 13, 16, 14, 15, 14, 15, 13, 13, 15, 15, 17, 15, 15, 15, 13, 16, 15, 15, 18, 16, 18, 15, 17, 20, 17, 22, 18,
        14, 15, 16, 15, 15, 18, 16, 16, 15, 16, 18, 14, 13, 15, 21, 14, 13, 23, 17, 17, 16, 16, 15, 19, 13, 18, 17, 16,
        20, 13, 20, 13, 18, 15, 16, 14, 14, 20, 14, 16, 13, 12, 13, 12, 17, 16, 15, 16, 24, 14, 14, 15, 14, 15, 16, 19,
        15, 13, 16, 16, 19, 15, 18, 14, 15, 13, 16, 16, 16, 35, 18, 25, 16, 21, 20, 14, 16, 121, 21, 23, 17, 18, 16, 15,
        21, 16, 17, 14, 16, 17, 15, 16, 16, 17, 15, 16, 13, 14, 14, 17, 16, 17, 14, 17, 17, 16, 14, 15, 14, 26, 28, 25,
        32, 40, 31, 17, 14, 17, 16, 18, 16, 14, 15, 16, 16, 18, 15, 17, 14, 16, 14, 15, 16, 22, 16, 19, 15, 16, 14, 14,
        15, 22, 13, 14, 14, 14, 13, 14, 13, 14, 14, 15, 13, 16, 16, 17, 15, 15, 15, 27, 19, 14, 14, 30, 16, 21, 14, 13,
        18, 20, 19, 15, 18, 16, 14, 16, 16, 18, 16, 62, 26, 17, 31, 17, 33, 15, 57, 31, 19, 14, 85, 42, 69, 20, 35, 16,
        16, 31, 17, 22, 24, 14, 13, 14, 14, 13, 13, 14, 15, 14, 15, 20, 15, 14, 13, 19, 20, 15, 13, 14, 23, 15, 17, 24,
        16, 16, 17, 18, 16, 17, 18, 12, 15, 16, 17, 29, 93, 24, 15, 71, 760, 68, 201, 17, 15, 15, 101, 1_311, 1_215, 19,
        394, 152, 17
    ];

    /// <summary>
    /// POST /api/v1/prn/obligationcalculations/cdp, which production doesn't call yet: the five calls that succeeded
    /// on CDP test from 23 to 25 December 2026, in order, timed the same way. The other 18 calls there got 404 or 400.
    /// </summary>
    public static readonly int[] ResultMs = [97, 2_126, 46, 42, 41];
}

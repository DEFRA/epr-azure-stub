using System.Text.Json;
using Microsoft.Extensions.Options;

namespace EprAzureStub;

public sealed record PackagingCall(
    int Call,
    int YearCall,
    int DelayMs,
    byte[] Body,
    int PackagingYear,
    IReadOnlyList<PackagingSubmission> Data
);

public sealed record PackagingSummary(
    int PackagingYear,
    int ObligationYear,
    int YearCalls,
    int Calls,
    int? LastDelayMs,
    int Submitters,
    int DirectRegistrants,
    int ComplianceSchemes,
    int Producers,
    int Materials,
    int ProducersWithEvents,
    int Bytes,
    int Seed,
    PackagingOptions Settings,
    PackagingSizes Sizes,
    int ComparisonReads,
    int ComparisonResults,
    int? LastComparisonReadDelayMs,
    int? LastComparisonResultDelayMs
);

/// <summary>
/// The simulated packaging API's state: the calls made so far, and each year's data as last returned. Held in
/// memory, so the stub runs as one instance (as the load-test leases already need).
/// </summary>
public sealed class PackagingState(IOptions<PackagingOptions> options)
{
    /// <summary>
    /// The packaging API's own time for the full-year route on each production run, 16 to 22 December 2026
    /// (Grafana, namespace waste-submit-reg-packaging-api, RequestDuration). Replayed in order, one per call.
    /// </summary>
    public static readonly int[] ProductionLatencyMs = [13_485, 13_852, 12_419, 12_715, 15_973, 16_277, 15_724];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Lock _sync = new();
    private readonly Dictionary<int, YearState> _years = [];
    private readonly Dictionary<int, List<PackagingSubmission>> _firstCalls = [];
    private int _calls;
    private int? _lastDelayMs;
    private int _comparisonReads;
    private int _comparisonResults;
    private int _comparisonReadCalls;
    private int _comparisonResultCalls;
    private int? _lastComparisonReadDelayMs;
    private int? _lastComparisonResultDelayMs;
    private PackagingSizes? _sizes;

    public PackagingOptions Settings => options.Value;

    /// <summary>
    /// Starts a call for the year: the delay to wait and the body to send. The year's data moves on only when
    /// <see cref="Complete"/> is called once the body is sent, so a call cancelled during the delay changes nothing
    /// the Azure comparison reads.
    /// </summary>
    public PackagingCall NextCall(int packagingYear)
    {
        lock (_sync)
        {
            var settings = options.Value;
            var call = ++_calls;
            var delay = settings.LatencyMs ?? ProductionLatencyMs[(call - 1) % ProductionLatencyMs.Length];
            _lastDelayMs = delay;

            var year = _years.TryGetValue(packagingYear, out var found) ? found : null;
            var yearCall = (year?.Calls ?? 0) + 1;
            var data = year is null
                ? FirstCall(packagingYear)
                : PackagingGenerator.NextCall(
                    year.Data,
                    packagingYear,
                    yearCall,
                    settings.ChangedSubmittersPercent,
                    settings.NewSubmittersPerCall
                );
            var body = JsonSerializer.SerializeToUtf8Bytes(new PackagingResponse(data), JsonOptions);

            return new PackagingCall(call, yearCall, delay, body, packagingYear, data);
        }
    }

    /// <summary>Records the call's data as the year's latest, unless another call for the year completed first.</summary>
    public void Complete(PackagingCall call)
    {
        lock (_sync)
        {
            var completed = _years.GetValueOrDefault(call.PackagingYear)?.Calls ?? 0;
            if (completed == call.YearCall - 1)
                _years[call.PackagingYear] = new YearState(call.YearCall, call.Data, call.Body.Length);
        }
    }

    /// <summary>
    /// The delay before the next comparison read answers: the fixed setting, or the next recorded PRN Common Backend
    /// time. The read is counted once it answers (<see cref="Submitter"/>).
    /// </summary>
    public int NextComparisonReadDelay()
    {
        lock (_sync)
        {
            var call = ++_comparisonReadCalls;
            var delay = options.Value.ComparisonReadLatencyMs
                ?? PrnComparisonLatency.ReadMs[(call - 1) % PrnComparisonLatency.ReadMs.Length];
            _lastComparisonReadDelayMs = delay;

            return delay;
        }
    }

    /// <summary>
    /// The delay before the next comparison result is accepted: the fixed setting, or the next recorded time. The
    /// result is counted once it is accepted (<see cref="RecordComparisonResult"/>).
    /// </summary>
    public int NextComparisonResultDelay()
    {
        lock (_sync)
        {
            var call = ++_comparisonResultCalls;
            var delay = options.Value.ComparisonResultLatencyMs
                ?? PrnComparisonLatency.ResultMs[(call - 1) % PrnComparisonLatency.ResultMs.Length];
            _lastComparisonResultDelayMs = delay;

            return delay;
        }
    }

    /// <summary>The submitter as the packaging API last returned it for the year, or the first call's data.</summary>
    public PackagingSubmission? Submitter(int packagingYear, Guid submitterId)
    {
        lock (_sync)
        {
            _comparisonReads++;

            return DataFor(packagingYear).FirstOrDefault(x => x.SubmitterOrganisationId == submitterId);
        }
    }

    public void RecordComparisonResult()
    {
        lock (_sync)
        {
            _comparisonResults++;
        }
    }

    public PackagingSummary Summary(int packagingYear)
    {
        lock (_sync)
        {
            var data = DataFor(packagingYear);
            var year = _years.GetValueOrDefault(packagingYear);
            var producers = data.SelectMany(x => x.Producers).ToList();

            return new PackagingSummary(
                packagingYear,
                packagingYear + 1,
                year?.Calls ?? 0,
                _calls,
                _lastDelayMs,
                data.Count,
                data.Count(x => x.SubmitterType == PackagingGenerator.DirectRegistrant),
                data.Count(x => x.SubmitterType == PackagingGenerator.ComplianceScheme),
                producers.Count,
                producers.Sum(x => x.Materials.Count),
                producers.Count(x => x.Events.Count > 0),
                year?.Bytes ?? 0,
                packagingYear,
                options.Value,
                _sizes ?? options.Value.Sizes,
                _comparisonReads,
                _comparisonResults,
                _lastComparisonReadDelayMs,
                _lastComparisonResultDelayMs
            );
        }
    }

    /// <summary>
    /// Starts again: the next call waits the first production time and returns each year's first data, generated
    /// with <paramref name="sizes"/> (null: the configured sizes) until the next reset.
    /// </summary>
    public void Reset(PackagingSizes? sizes = null)
    {
        lock (_sync)
        {
            _sizes = sizes;
            _years.Clear();
            _firstCalls.Clear();
            _calls = 0;
            _lastDelayMs = null;
            _comparisonReads = 0;
            _comparisonResults = 0;
            _comparisonReadCalls = 0;
            _comparisonResultCalls = 0;
            _lastComparisonReadDelayMs = null;
            _lastComparisonResultDelayMs = null;
        }
    }

    private IReadOnlyList<PackagingSubmission> DataFor(int packagingYear)
    {
        if (_years.TryGetValue(packagingYear, out var year))
            return year.Data;

        // Not called yet: what the first call will return. The year's call count stays at 0.
        return FirstCall(packagingYear);
    }

    private List<PackagingSubmission> FirstCall(int packagingYear)
    {
        if (!_firstCalls.TryGetValue(packagingYear, out var data))
        {
            data = PackagingGenerator.Generate(packagingYear, _sizes ?? options.Value.Sizes);
            _firstCalls[packagingYear] = data;
        }

        return data;
    }

    private sealed record YearState(int Calls, IReadOnlyList<PackagingSubmission> Data, int Bytes);
}

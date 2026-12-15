using Microsoft.Extensions.Options;

namespace EprAzureStub;

public sealed partial class LoadTestSessionState(TimeProvider timeProvider, IOptions<LoadTestOptions> options)
{
    public const string SessionHeaderName = "X-EPR-Load-Test-Session";

    public int MaximumOrganisationCount => options.Value.MaxOrganisationCount;
    public const int MinimumLeaseDurationSeconds = 60;
    public const int MaximumLeaseDurationSeconds = 86_400;
    public static readonly Guid ComplianceSchemeUserId = Guid.Parse(
        "579c319d-d552-47a2-bf4c-5a125a3183bc"
    );
    public static readonly Guid DirectProducerUserId = Guid.Parse(
        "79d0deab-c22d-4c30-8082-508ff8dc1bd7"
    );

    private readonly object _sync = new();
    private LoadTestRunLease? _runLease;
    private LoadTestSession? _session;

    /// <summary>
    /// Raised when a lease is released or found expired, after its allocations are cleared, so state built
    /// from them can go too. Handlers run while this class holds its lock: a handler may take its own lock,
    /// but its class must never call this class while holding that lock.
    /// </summary>
    public event Action? RunEnded;

    public Guid? GetActiveRunId()
    {
        lock (_sync)
        {
            ExpireRunLeaseIfNeeded(timeProvider.GetUtcNow());
            return _runLease?.RunId;
        }
    }

    public static bool IsSupportedUser(Guid userId)
    {
        return userId == ComplianceSchemeUserId || userId == DirectProducerUserId;
    }

    public LoadTestRunLeaseAcquireResult AcquireRunLease(
        Guid runId,
        string profile,
        int leaseDurationSeconds
    )
    {
        var now = timeProvider.GetUtcNow();
        var expiresAtUtc = now.AddSeconds(leaseDurationSeconds);

        lock (_sync)
        {
            ExpireRunLeaseIfNeeded(now);

            if (_runLease is null)
            {
                _runLease = new(runId, profile, expiresAtUtc);
                return new(true, false, _runLease.ToResponse());
            }

            if (_runLease.RunId == runId)
            {
                _runLease = _runLease with { ExpiresAtUtc = expiresAtUtc };
                return new(true, true, _runLease.ToResponse());
            }

            return new(false, false, _runLease.ToResponse());
        }
    }

    public bool RenewRunLease(Guid runId, int leaseDurationSeconds)
    {
        var now = timeProvider.GetUtcNow();

        lock (_sync)
        {
            ExpireRunLeaseIfNeeded(now);

            if (_runLease?.RunId != runId)
            {
                return false;
            }

            _runLease = _runLease with { ExpiresAtUtc = now.AddSeconds(leaseDurationSeconds) };
            return true;
        }
    }

    public LoadTestRunLeaseReleaseResult ReleaseRunLease(Guid runId)
    {
        var now = timeProvider.GetUtcNow();

        lock (_sync)
        {
            ExpireRunLeaseIfNeeded(now);

            if (_runLease is null)
            {
                return LoadTestRunLeaseReleaseResult.Released;
            }

            if (_runLease.RunId != runId)
            {
                return LoadTestRunLeaseReleaseResult.HeldByAnotherRun;
            }

            _runLease = null;
            _polling = null;
            if (_session?.RunId == runId)
            {
                _session = null;
            }
            RunEnded?.Invoke();

            return LoadTestRunLeaseReleaseResult.Released;
        }
    }

    public LoadTestSessionInitialisationResult Initialise(
        Guid runId,
        int directProducerUserCount,
        int complianceSchemeUserCount,
        string? exportAccountType = null,
        string? prnLatency = null
    )
    {
        if (prnLatency is not (null or "lower" or "higher"))
        {
            throw new ArgumentOutOfRangeException(nameof(prnLatency));
        }

        if (exportAccountType is not null && !(exportAccountType switch
        {
            "cso" => complianceSchemeUserCount >= 4,
            "dp" => directProducerUserCount >= 4,
            _ => false,
        }))
        {
            throw new ArgumentOutOfRangeException(nameof(exportAccountType));
        }

        var totalUserCount = (long)directProducerUserCount + complianceSchemeUserCount;

        if (
            directProducerUserCount < 0
            || complianceSchemeUserCount < 0
            || totalUserCount < 1 || totalUserCount > MaximumOrganisationCount
        )
        {
            throw new ArgumentOutOfRangeException(
                nameof(totalUserCount),
                $"The total user count must be between 1 and {MaximumOrganisationCount}."
            );
        }

        lock (_sync)
        {
            ExpireRunLeaseIfNeeded(timeProvider.GetUtcNow());

            if (_runLease?.RunId != runId)
            {
                return new(null, false);
            }

            if (_session?.RunId == runId)
            {
                return new(_session.ToResponse(), true);
            }

            var session = new LoadTestSession(
                runId,
                (int)totalUserCount,
                directProducerUserCount,
                complianceSchemeUserCount,
                prnLatency,
                CreateAllocations(directProducerUserCount, complianceSchemeUserCount, exportAccountType)
            );

            _session = session;
            return new(session.ToResponse(), false);
        }
    }

    public bool TryGetAllocationForUser(
        Guid userId,
        string sessionKey,
        out LoadTestOrganisationAllocation allocation
    )
    {
        allocation = default!;

        if (!TryParseSessionKey(sessionKey, out var runId, out var userIndex))
        {
            return false;
        }

        lock (_sync)
        {
            ExpireRunLeaseIfNeeded(timeProvider.GetUtcNow());

            if (_session?.RunId != runId)
            {
                return false;
            }

            GrowCatalogue();
            allocation = (_polling?.Allocations ?? _session.Allocations).SingleOrDefault(candidate =>
                candidate.UserId == userId && candidate.UserIndex == userIndex
            )!;

            return allocation is not null;
        }
    }

    public bool TryGetComplianceSchemeForOperator(
        Guid operatorOrganisationId,
        string sessionKey,
        out LoadTestOrganisationAllocation allocation
    )
    {
        allocation = default!;

        if (!TryParseSessionKey(sessionKey, out var runId, out var userIndex))
        {
            return false;
        }

        lock (_sync)
        {
            ExpireRunLeaseIfNeeded(timeProvider.GetUtcNow());

            if (_session?.RunId != runId)
            {
                return false;
            }

            GrowCatalogue();
            allocation = (_polling?.Allocations ?? _session.Allocations).SingleOrDefault(candidate =>
                candidate.UserId == ComplianceSchemeUserId
                && candidate.UserIndex == userIndex
                && candidate.OperatorOrganisationId == operatorOrganisationId
            )!;

            return allocation is not null;
        }
    }

    public bool TryGetAllocationForOrganisation(
        Guid organisationId,
        out LoadTestOrganisationAllocation allocation
    )
    {
        allocation = default!;

        lock (_sync)
        {
            ExpireRunLeaseIfNeeded(timeProvider.GetUtcNow());
            GrowCatalogue();

            if (_session is null)
            {
                return false;
            }

            allocation = (_polling?.Allocations ?? _session.Allocations).SingleOrDefault(candidate =>
                candidate.OrganisationId == organisationId
            )!;

            return allocation is not null;
        }
    }

    private static bool TryParseSessionKey(string sessionKey, out Guid runId, out int userIndex)
    {
        runId = Guid.Empty;
        userIndex = -1;

        var separatorIndex = sessionKey.LastIndexOf(':');

        if (separatorIndex <= 0 || separatorIndex == sessionKey.Length - 1)
        {
            return false;
        }

        return Guid.TryParse(sessionKey[..separatorIndex], out runId)
            && int.TryParse(sessionKey[(separatorIndex + 1)..], out userIndex)
            && userIndex >= 0;
    }

    private List<LoadTestOrganisationAllocation> CreateAllocations(
        int directProducerUserCount,
        int complianceSchemeUserCount,
        string? exportAccountType
    )
    {
        var allocations = new List<LoadTestOrganisationAllocation>();

        for (var userIndex = 0; userIndex < directProducerUserCount; userIndex++)
            allocations.Add(CreateAllocation(false, userIndex));
        for (var userIndex = 0; userIndex < complianceSchemeUserCount; userIndex++)
            allocations.Add(CreateAllocation(true, userIndex));
        if (exportAccountType is not null)
        {
            // The runner reserves the final four slots of one role, separate from scheduled users.
            int[] counts = [6_000, 100, 500, 3_300];
            var end = exportAccountType == "cso" ? allocations.Count : directProducerUserCount;
            for (var i = 0; i < counts.Length; i++)
            {
                var index = end - counts.Length + i;
                allocations[index] = allocations[index] with { ExportNoteCount = counts[i] };
            }
        }

        return allocations;
    }

    // Keep identifiers distinct across runs while downstream process-local caches survive.
    private static int _lastMetadataNumber = 20_000_000;

    private static LoadTestOrganisationAllocation CreateAllocation(bool scheme, int userIndex)
    {
        var number = Interlocked.Increment(ref _lastMetadataNumber);
        if (number > 99_999_999)
            throw new InvalidOperationException("Synthetic Companies House numbers exhausted.");
        return new(scheme ? ComplianceSchemeUserId : DirectProducerUserId, userIndex,
            Guid.NewGuid(), scheme ? Guid.NewGuid() : null,
            scheme ? $"Organisation Name {userIndex + 1}" : $"POP QUEST LTD {userIndex + 1}",
            scheme ? $"Compliance Scheme Name {userIndex + 1}" : null,
            number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            number.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private void ExpireRunLeaseIfNeeded(DateTimeOffset now)
    {
        if (_runLease is not null && _runLease.ExpiresAtUtc <= now)
        {
            _runLease = null;
            _session = null;
            _polling = null;
            RunEnded?.Invoke();
        }
    }

    private sealed record LoadTestRunLease(Guid RunId, string Profile, DateTimeOffset ExpiresAtUtc)
    {
        public LoadTestRunLeaseResponse ToResponse() => new(RunId, Profile, ExpiresAtUtc);
    }

    private sealed record LoadTestSession(
        Guid RunId,
        int UserCount,
        int DirectProducerUserCount,
        int ComplianceSchemeUserCount,
        string? PrnLatency,
        IReadOnlyList<LoadTestOrganisationAllocation> Allocations
    )
    {
        public LoadTestSessionResponse ToResponse()
        {
            return new(
                RunId,
                UserCount,
                DirectProducerUserCount,
                ComplianceSchemeUserCount,
                [
                    CreateUserAllocationsResponse(DirectProducerUserId),
                    CreateUserAllocationsResponse(ComplianceSchemeUserId),
                ],
                PrnLatency
            );
        }

        private LoadTestUserAllocationsResponse CreateUserAllocationsResponse(Guid userId)
        {
            return new(
                userId,
                Allocations
                    .Where(allocation => allocation.UserId == userId)
                    .OrderBy(allocation => allocation.UserIndex)
                    .ToList()
            );
        }
    }
}

public sealed record LoadTestRunLeaseAcquireResult(
    bool Acquired,
    bool Renewed,
    LoadTestRunLeaseResponse ActiveLease
);

public enum LoadTestRunLeaseReleaseResult
{
    Released,
    HeldByAnotherRun,
}

public sealed record LoadTestSessionInitialisationResult(
    LoadTestSessionResponse? Response,
    bool Existing
);

public sealed record LoadTestRunLeaseRequest(Guid RunId, string Profile, int LeaseDurationSeconds);

public sealed record LoadTestRunLeaseResponse(
    Guid RunId,
    string Profile,
    DateTimeOffset ExpiresAtUtc
);

public sealed record LoadTestSessionInitialisationRequest(
    Guid RunId,
    int DirectProducerUserCount,
    int ComplianceSchemeUserCount,
    string? ExportAccountType = null,
    string? PrnLatency = null
);

public sealed record LoadTestSessionResponse(
    Guid RunId,
    int UserCount,
    int DirectProducerUserCount,
    int ComplianceSchemeUserCount,
    IReadOnlyList<LoadTestUserAllocationsResponse> Users,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? PrnLatency = null
);

public sealed record LoadTestUserAllocationsResponse(
    Guid UserId,
    IReadOnlyList<LoadTestOrganisationAllocation> Allocations
);

public sealed record LoadTestOrganisationAllocation(
    Guid UserId,
    int UserIndex,
    Guid OrganisationId,
    Guid? OperatorOrganisationId,
    string OrganisationName,
    string? ComplianceSchemeName,
    string CompaniesHouseNumber,
    string ReferenceNumber
)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? ExportNoteCount { get; init; }

    public bool IsComplianceScheme => OperatorOrganisationId.HasValue;
}

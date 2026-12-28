using Microsoft.AspNetCore.Mvc;
using static EprAzureStub.LoadTestSessionState;

namespace EprAzureStub;

public static class EprPrnCommonBackendEndpoints
{
    private const string OrganisationHeader = "X-EPR-ORGANISATION";
    private const string UserHeader = "X-EPR-USER";
    private const int MinimumAcceptableIntoYear = 2023;
    private const int MaximumAcceptableIntoYear = 2050;
    private const int StartYear = 2024;
    private const int EndYear = 2029;

    public static void MapEprPrnCommonBackendEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/epr-prn-common-backend");

        group.MapGet("/admin/health", () => Results.Ok());

        // Azure's figures for Waste Obligations' comparison, worked out from the simulated packaging data, after
        // the next recorded PRN Common Backend time.
        group.MapGet(
            "/api/v1/prn/organisation/{organisationId:guid}/obligation-calculations/{year:int}",
            async (Guid organisationId, int year, PackagingState state, TimeProvider timeProvider, HttpContext context) =>
            {
                if (!LegacyObligationCalculator.HasTargets(year))
                    return Results.BadRequest($"Invalid year provided: {year}.");

                var delay = state.NextComparisonReadDelay();
                await Task.Delay(TimeSpan.FromMilliseconds(delay), timeProvider, context.RequestAborted);

                var submission = state.Submitter(year - 1, organisationId);

                return Results.Ok(
                    submission is null
                        ? []
                        : LegacyObligationCalculator.Calculate(submission, year, timeProvider.GetUtcNow().UtcDateTime)
                );
            }
        );

        // Waste Obligations sends each calculation here after comparing it; the stub waits the next recorded time,
        // then only counts it.
        group.MapPost(
            "/api/v1/prn/obligationcalculations/cdp",
            async (PackagingState state, TimeProvider timeProvider, HttpContext context) =>
            {
                var delay = state.NextComparisonResultDelay();
                await Task.Delay(TimeSpan.FromMilliseconds(delay), timeProvider, context.RequestAborted);

                state.RecordComparisonResult();

                return Results.Ok();
            }
        );

        group.MapGet(
            "/api/v1/prn/obligationcalculation/{year:int}",
            (
                int year,
                [FromHeader(Name = OrganisationHeader)] Guid? organisationId,
                LoadTestSessionState loadTestSessionState,
                ILoggerFactory loggerFactory
            ) =>
            {
                var phase = 0;
                var simulated = organisationId.HasValue && loadTestSessionState.TryGetPrnPhase(organisationId.Value, year, out phase);
                if (!simulated && ((year is < StartYear or > EndYear)
                    || loadTestSessionState.GetPollingAllocations().Any(allocation => allocation.OrganisationId == organisationId)))
                {
                    return Results.BadRequest($"Invalid year provided: {year}.");
                }

                if (organisationId is null || organisationId == Guid.Empty)
                {
                    return Results.BadRequest($"Missing or invalid {OrganisationHeader} header.");
                }

                if (
                    loadTestSessionState.TryGetAllocationForOrganisation(
                        organisationId.Value,
                        out var loadTestAllocation
                    )
                )
                {
                    loggerFactory
                        .CreateLogger(nameof(EprPrnCommonBackendEndpoints))
                        .LogInformation(
                            "Load-test PRN mapping: organisation {OrganisationId} maps to {OrganisationType} allocation {LoadTestUserIndex} for obligation year {ObligationYear}.",
                            organisationId.Value,
                            loadTestAllocation.IsComplianceScheme
                                ? "compliance scheme"
                                : "direct producer",
                            loadTestAllocation.UserIndex,
                            year
                        );

                    var response = loadTestAllocation.IsComplianceScheme
                        ? CreateComplianceSchemeResponse(organisationId.Value)
                        : CreateLargeProducerResponse(organisationId.Value);
                    if (simulated && phase > 0)
                        response = response with
                        {
                            NumberOfPrnsAwaitingAcceptance = phase % 2 == 1 ? 0 : 1,
                            ObligationData = response.ObligationData.Select(material =>
                            {
                                var obligation = (material.ObligationToMeet ?? 0) + phase * 5;
                                var outstanding = phase % 2 == 1 ? 0 : 10 + phase;
                                return material with
                                {
                                    Tonnage = material.Tonnage + phase * 10,
                                    ObligationToMeet = obligation,
                                    TonnageAwaitingAcceptance = outstanding,
                                    TonnageAccepted = obligation - outstanding,
                                    TonnageOutstanding = outstanding,
                                    Status = outstanding == 0 ? "Met" : "NotMet"
                                };
                            }).ToArray()
                        };
                    return Results.Ok(response);
                }

                return organisationId.Value switch
                {
                    var id when id == WasteOrganisationStubIds.LargeProducerGuid => Results.Ok(
                        CreateLargeProducerResponse(id)
                    ),
                    var id when id == WasteOrganisationStubIds.ComplianceSchemeGuid => Results.Ok(
                        CreateComplianceSchemeResponse(id)
                    ),
                    var id
                        when id == WasteOrganisationStubIds.SeededDirectProducerOrganisationGuid
                            => Results.Ok(CreateLargeProducerResponse(id)),
                    var id
                        when id == WasteOrganisationStubIds.SeededComplianceSchemeOrganisationGuid
                            => Results.Ok(CreateComplianceSchemeResponse(id)),
                    var id
                        when id == WasteOrganisationStubIds.SeededComplianceSchemeExternalIdGuid
                            => Results.Ok(CreateComplianceSchemeResponse(id)),
                    _ => Results.NotFound(),
                };
            }
        );

        group.MapGet(
            "/api/v1/prn/export",
            async (
                [FromHeader(Name = OrganisationHeader)] Guid? organisationId,
                LoadTestPrnState state,
                LoadTestSessionState session,
                CancellationToken cancellation,
                int obligationYear,
                string? fields,
                string? sort
            ) =>
            {
                if (organisationId is null || organisationId == Guid.Empty)
                    return Results.Unauthorized();

                var columns = fields?.Split(',') ?? [];
                if (obligationYear is < MinimumAcceptableIntoYear or > MaximumAcceptableIntoYear || !PrnExport.Valid(columns, sort))
                    return Results.BadRequest();

                // Use one search delay for this single request, independent of the row count.
                await session.DelayPrnAsync(organisationId.Value, PrnOperation.Search, cancellation, 1);
                var query = new PrnSearchQuery(1, int.MaxValue, null, null, null, null, obligationYear);
                var notes = state.Search(organisationId.Value, query)?.Items ?? [];
                return Results.Ok(PrnExport.Project(notes, columns, sort));
            }
        );

        group.MapGet(
            "/api/v1/prn/search",
            async (
                [FromHeader(Name = OrganisationHeader)] Guid? organisationId,
                LoadTestPrnState prnState,
                LoadTestSessionState session,
                CancellationToken cancellation,
                int page = 1,
                int pageSize = 10,
                string? search = null,
                string? filterBy = null,
                string? sortBy = null,
                int? acceptableIntoYear = null,
                int? obligationYear = null
            ) =>
            {
                // As the backend: no organisation is unauthorised, and a year outside 2023-2050 is invalid.
                if (organisationId is null || organisationId == Guid.Empty)
                {
                    return Results.Unauthorized();
                }

                if (acceptableIntoYear is < MinimumAcceptableIntoYear or > MaximumAcceptableIntoYear)
                {
                    return Results.BadRequest(
                        $"acceptableIntoYear must be from {MinimumAcceptableIntoYear} to {MaximumAcceptableIntoYear}."
                    );
                }

                if (obligationYear is < MinimumAcceptableIntoYear or > MaximumAcceptableIntoYear)
                {
                    return Results.BadRequest(
                        $"obligationYear must be from {MinimumAcceptableIntoYear} to {MaximumAcceptableIntoYear}."
                    );
                }

                if (pageSize == 100)
                {
                    await session.DelayPrnAsync(organisationId.Value, PrnOperation.Search, cancellation, page);
                }

                var query = new PrnSearchQuery(
                    Math.Max(1, page),
                    Math.Max(1, pageSize),
                    search,
                    filterBy,
                    sortBy,
                    acceptableIntoYear,
                    obligationYear
                );

                // The backend answers an organisation with no notes with an empty page, not a not-found.
                return Results.Ok(
                    prnState.Search(organisationId.Value, query)
                        ?? new PrnSearchResponse([], query.Page, 0, query.PageSize, search, filterBy, sortBy)
                );
            }
        );

        group.MapGet(
            "/api/v1/prn/{prnId:guid}",
            async (
                Guid prnId,
                [FromHeader(Name = OrganisationHeader)] Guid? organisationId,
                LoadTestPrnState prnState,
                LoadTestSessionState session,
                CancellationToken cancellation
            ) =>
            {
                if (organisationId is null || organisationId == Guid.Empty)
                {
                    return Results.BadRequest($"Missing or invalid {OrganisationHeader} header.");
                }

                await session.DelayPrnAsync(organisationId.Value, PrnOperation.Detail, cancellation);
                var prn = prnState.GetPrn(organisationId.Value, prnId);

                return prn is null ? Results.NotFound() : Results.Ok(prn);
            }
        );

        group.MapPost(
            "/api/v1/prn/status",
            async (
                [FromHeader(Name = OrganisationHeader)] Guid? organisationId,
                [FromHeader(Name = UserHeader)] Guid? userId,
                List<PrnStatusUpdateRequest>? updates,
                LoadTestPrnState prnState,
                LoadTestSessionState session,
                CancellationToken cancellation
            ) =>
            {
                if (organisationId is null || organisationId == Guid.Empty || userId is null)
                {
                    return Results.BadRequest($"Missing or invalid {OrganisationHeader} or {UserHeader} header.");
                }

                if (
                    updates is null
                    || updates.Count == 0
                    || updates.Any(update =>
                        !LoadTestPrnState.IsKnownStatus(update.Status)
                        || (update.ExpectedStatus is { } expected && !LoadTestPrnState.IsKnownStatus(expected))
                    )
                )
                {
                    return Results.BadRequest("Each update needs a PRN and a known status.");
                }

                await session.DelayPrnAsync(organisationId.Value, PrnOperation.Status, cancellation);
                var result = prnState.UpdateStatuses(organisationId.Value, updates);

                return result == PrnStatusUpdateResult.Updated
                    ? Results.Ok()
                    : Results.Problem(result.Detail, statusCode: result.StatusCode);
            }
        );
    }

    private static ObligationModel CreateLargeProducerResponse(Guid organisationId)
    {
        return new ObligationModel
        {
            NumberOfPrnsAwaitingAcceptance = 1,
            ObligationData =
            [
                new(organisationId, "Plastic", 100, 0.49, 120, 10, 80, 40, "NotMet"),
                new(organisationId, "Wood", 50, 0.35, 40, 0, 45, 0, "Met"),
                new(organisationId, "Glass", 25, 0.75, 30, 5, 20, 10, "NotMet"),
                new(organisationId, "Paper", 75, 0.83, 70, 0, 70, 0, "Met"),
            ],
        };
    }

    private static ObligationModel CreateComplianceSchemeResponse(Guid organisationId)
    {
        return new ObligationModel
        {
            NumberOfPrnsAwaitingAcceptance = 2,
            ObligationData =
            [
                new(organisationId, "Plastic", 160, 0.49, 180, 20, 120, 60, "NotMet"),
                new(organisationId, "Wood", 80, 0.35, 65, 5, 70, 0, "Met"),
                new(organisationId, "Glass", 40, 0.75, 48, 5, 35, 13, "NotMet"),
                new(organisationId, "Paper", 110, 0.83, 105, 0, 105, 0, "Met"),
            ],
        };
    }

    private sealed record ObligationModel
    {
        public int NumberOfPrnsAwaitingAcceptance { get; init; }

        public required IReadOnlyList<ObligationData> ObligationData { get; init; }
    }

    private sealed record ObligationData(
        Guid OrganisationId,
        string MaterialName,
        int Tonnage,
        double MaterialTarget,
        int? ObligationToMeet,
        int TonnageAwaitingAcceptance,
        int TonnageAccepted,
        int? TonnageOutstanding,
        string Status
    );
}

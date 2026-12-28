# Stub endpoints for services in Azure

- CDP is the new platform in which EPR services will run.
- Outgoing services currently run in Azure and this repository replicates some services and specific endpoints, which are needed by services in CDP.
- You will find other repositories in the parent folder of this repository on disk.
- Confirm you can see all repositories listed below before starting work.

## Repository references

### OAuth

Endpoints to replicate are:

- /oauth2/v2.0/token
  - Should replicate a token POST request, returning the payload for an access token
  - Stub does not need to be complex or validate any request params
  - It should return JSON response with expires_in and access_token value of "access_token"

### [epr-prn-common-backend](https://github.com/DEFRA/epr-prn-common-backend)

Endpoints to replicate are:

- /api/v1/prn/obligationcalculation/{year}
  - The organisation ID is taken from HTTP header `X-EPR-ORGANISATION`
  - Resolve organisation labels to IDs using the `waste-organisations-stub` section below
  - Stub variants:
    - LargeProducer
    - ComplianceScheme
- GET /api/v1/prn/search, GET /api/v1/prn/{prnId}, POST /api/v1/prn/status
  - The organisation ID is taken from HTTP header `X-EPR-ORGANISATION`; the status update also needs `X-EPR-USER`
  - Notes come from `LoadTestPrnState`: generated per organisation for the fixtures and load-test allocations
  - Search follows the backend's `Repository.GetSearchPrnsForOrganisation` (filters, sorts, paging) and its
    `PaginatedRequestDtoValidator`: 401 without an organisation, 400 for `acceptableIntoYear` outside 2023-2050
  - `PrnAcceptanceYearRule` is a copy of the backend's `AcceptanceYearRule`; change both together
  - Generated IDs must be valid version 4 or 5 UUIDs with the RFC 4122 variant: the frontend validates IDs in
    its URLs with `Joi.string().guid({ version: ['uuidv4', 'uuidv5'] })` and returns 400 for anything else.
    A hash cut to 16 bytes is not enough; set the version and variant bits (see `LoadTestPrnState.DeterministicGuid`)
  - Generated data uses every value the upstream stores: take lists such as materials from the upstream
    constants (`PrnConstants.Materials`), or say in the README which values are left out and why. Check that
    each value can still reach every status: values chosen by `index % n` alongside other `index % n` fields
    can end up tied to one status
  - The status update follows the backend's `PrnService.UpdateStatus`: all or nothing, 404 for an unknown note,
    409 for a repeated note or a note no longer in its status, with the backend's messages
- /admin/health
  - A simple GET endpoint that returns 200

- GET /api/v1/prn/organisation/{organisationId}/obligation-calculations/{year} and POST /api/v1/prn/obligationcalculations/cdp
  - Used by Waste Obligations' comparison with Azure after each obligation calculation; the contract is Waste
    Obligations' `PrnCommonBackendService` (`ObligationCalculationResponse`)
  - The GET works Azure's figures out from the simulated packaging data with `LegacyObligationCalculator`, a copy of
    Waste Obligations' `ObligationCalculator` and its targets; change both together
  - The POST is accepted and counted only
  - Both wait the next recorded PRN Common Backend time in `PrnComparisonLatency` (production for the GET, CDP test
    for the POST, which production doesn't call yet), unless `Packaging__ComparisonReadLatencyMs` or
    `Packaging__ComparisonResultLatencyMs` sets a fixed delay

### [waste-submit-reg-packaging-api](https://github.com/DEFRA/waste-submit-reg-packaging-api)

Endpoints to replicate are:

- GET /packaging/{packagingYear}/producer-material-totals-by-submitter
  - The contract is Waste Obligations' `WastePackagingService` (`PackagingResponse`): one full-year response grouped
    by submitter and producer, Basic auth
  - Data comes from `PackagingGenerator`, a port of waste-submit-stubs' `ApprovedSubmissionsGenerator` with its
    `Prd2025` sizes; keep the sizes in step with theirs
  - Timing replays the production times in `PackagingState.ProductionLatencyMs`; take new figures from the
    packaging API's RequestDuration in production Grafana, never invent them

### [epr-backend-account-microservice](https://github.com/DEFRA/epr-backend-account-microservice)

Endpoints to replicate are:

- /api/organisations/person-emails?organisationId={organisationId}&entityTypeCode={entityTypeCode}
  - Resolve organisation labels to IDs using the endpoint-specific lookup behaviour below and use the resolved ID as the `organisationId` query parameter
  - For `entityTypeCode=DR`, `organisationId` is matched against `Organisations.ExternalId`
  - For `entityTypeCode=CS`, `organisationId` is matched against `ComplianceSchemes.ExternalId`, not `Organisations.ExternalId`
  - Source logic: [`OrganisationService.GetPersonEmails`](https://github.com/DEFRA/epr-backend-account-microservice/blob/main/src/BackendAccountService.Core/Services/OrganisationService.cs#L990-L1027)
  - Stub variants:
    - LargeProducer where `entityTypeCode=DR`
    - ComplianceScheme where `entityTypeCode=CS`
    - Seeded direct producer where `entityTypeCode=DR`, using `@dpOrgExternalId` from the epr-local-environment seed data
    - Seeded compliance scheme where `entityTypeCode=CS`, using `@complianceSchemeExternalId` from the epr-local-environment seed data
  - Do not use `@organisationExternalId` for the seeded `CS` person-emails lookup. That value belongs to `Organisations.ExternalId`, while the upstream `CS` query filters on `ComplianceSchemes.ExternalId`
- /api/users/user-organisations?userId={userId}
  - User IDs should be taken from the epr-local-environment seeded users
- /admin/health
  - A simple GET endpoint that returns 200

### [waste-organisations](https://github.com/DEFRA/waste-organisations)

Endpoints to replicate are:

- /organisations/{id}
  - Available under the `/waste-organisations` route group in this stub.
  - Return responses for the seeded direct producer and compliance scheme used to establish browser sessions, the static `LargeProducer` and `ComplianceScheme` fixtures consumed by the K6 tests, and organisation IDs allocated by `LoadTestSessionState`.
    - Preserve the names, trading names, registration type and registration years from the corresponding `waste-organisations-stub` fixture for the two static K6 IDs.
  - Also return every static organisation fixture under [`../epr-local-environment/compose/waste-organisations-seed/payloads/`](../epr-local-environment/compose/waste-organisations-seed/payloads/). The filename is the organisation ID; its JSON provides the name, trading name and registration type.
    - The Local Environment seeder writes each fixture for registration years 2025–2030. Keep the stub response registrations aligned with those years so `waste-obligations-seed` can create and query its seeded declarations when Waste Obligations is routed here.
    - `waste-organisations-seed` itself continues to PUT to the normal local `waste-organisations` service. This stub needs only the corresponding deterministic GET responses used downstream by Waste Obligations.
    - When fixtures change, refresh `LocalEnvironmentSeededOrganisations` in `EprAzureStub/WasteOrganisationsEndpoints.cs`, update `GetOrganisation_ReturnsOrganisationSeededByLocalEnvironment` in `EprAzureStub.Test/WasteOrganisationsEndpointsTests.cs`, then run `dotnet build EprAzureStub.Test` followed by `dotnet test --test-modules EprAzureStub.Test/bin/Debug/net10.0/EprAzureStub.Test.dll --no-build`.
  - The allocated direct producer returns a `LARGE_PRODUCER` registration; the allocated compliance scheme returns a `COMPLIANCE_SCHEME` registration and its numbered scheme name as `tradingName`.
  - The compliance operator organisation ID is not a Waste Organisations ID. It is only used to resolve the scheme through Account Service's `get-for-operator` endpoint.
  - Keep this endpoint backed by the same `LoadTestSessionState` as the Account Service and PRN stubs. Do not create an independent random allocation or depend on forwarding the load-test header from Waste Obligations.
- /health/authorized
  - A simple GET endpoint that returns 200 for downstream dependency checks.

## Stub control endpoints

These routes are specific to this stub and do not replicate an upstream service API.

- /admin/load-test-sessions
  - Initialise the single in-memory load-test allocation set for an already leased run.
  - Callers supply `runId`, `directProducerUserCount`, and `complianceSchemeUserCount`; the response reports the total `userCount` and each requested type count. Repeating the request for the same run must return the existing allocations rather than generating different organisation IDs.
  - The allocation is selected later using `X-EPR-Load-Test-Session: {runId}:{userIndex}`. Keep every generated organisation response backed by this shared state.
- /admin/load-test-runs
  - `POST` acquires the single exclusive run lease for a `runId`, profile, and bounded lease duration. A different active run must receive `409 Conflict`; the same run can renew idempotently.
  - `PUT /{runId}` renews the matching lease and `DELETE /{runId}` releases it. Releasing a different run's lease must return `409 Conflict`.
  - Lease expiry must clear the matching allocations so an interrupted run cannot leave generated organisation mappings available forever. The performance-test root entrypoint owns acquisition, heartbeat, and release for all profiles.
  - State built from an allocation (for example `LoadTestPrnState`'s generated notes) belongs to the run that created it. Check the allocation is still active on every request, before returning cached state, and remove that state when the lease is released or expires, not only when a different run starts or on the next request. Don't keep it to survive a missed heartbeat: an expired lease has already ended the run for the other stubs.
    - Remove it by subscribing to `LoadTestSessionState.RunEnded`, which fires on release and on expiry, as `LoadTestPrnState.ClearAllocatedNotes` does.
    - `RunEnded` runs while `LoadTestSessionState` holds its lock. A subscriber may take its own lock in the handler, but must never call `LoadTestSessionState` while holding that lock: read the session first, then lock (see `LoadTestPrnState.LookUp`). Otherwise a release and a request can deadlock.
    - Guard against a lease ending between that read and taking the lock (`LoadTestPrnState` compares a count of ended runs). A request that read the session before a lease ended is stale: it must not generate cleared state again, and must not act on the run ID it read, for example to reset other state, because a new run may have started since.
    - Expiry is noticed on the next call that reads the lease, from any stub or the runner, not on a timer.
  - Fixture organisations are not allocations. Their state may persist across runs; keep fixture and allocation state in separate stores so clearing one never touches the other.
  - These controls are administrative endpoints. Restrict `/admin/load-test-runs` and `/admin/load-test-sessions` to the performance-test runner at ingress; do not expose them publicly.
  - Lease and allocation state are process-local. Deploy a single stub replica while this in-memory implementation is used; move both to shared durable state before scaling out.

## Replicating stub endpoints

1. Confirm the required repositories exist in the parent folder before starting:
   - epr-prn-common-backend
   - epr-backend-account-microservice
   - waste-organisations
   - waste-organisations-stub
   - epr-local-environment
2. Find each endpoint within the relevant source repository.
3. Note the required stub variants and make sure you understand the request/response behaviour.
4. Base the stub response structure on the real endpoint implementation.
5. Each stub endpoint path should be prefixed with the source repository name.
   - Example: `/epr-prn-common-backend/api/v1/prn/obligationcalculation/{year}`
   - Example: `/epr-backend-account-microservice/api/organisations/person-emails?...`
6. Ensure you understand each endpoint and how it functions before implementing the stub.

## Project implementation guidance

- This repository is a .NET 10 ASP.NET Core minimal API.
- Keep `EprAzureStub/Endpoints.cs` as the top-level endpoint registration entry point using the `MapEndpoints` extension method.
- Give each upstream service being stubbed its own endpoint extension method, for example `MapEprPrnCommonBackendEndpoints` or `MapEprBackendAccountMicroserviceEndpoints`.
- Keep `EprAzureStub/Program.cs` focused on application setup, such as services, health checks, middleware, and endpoint registration.
- Preserve the existing `/health` endpoint.
- Use minimal API route groups for upstream service prefixes, then map service-local endpoint paths inside the group.
  - Example: `var group = app.MapGroup("/epr-prn-common-backend"); group.MapGet("/api/v1/prn/obligationcalculation/{year}", ...)`
- Stub routes should return deterministic responses based on request path, headers, and query parameters.
- Prefer simple minimal API handlers unless the endpoint logic becomes large enough to justify extracting private helper methods or small response models.
- Use nullable-aware C# and keep response DTOs explicit when they make the stub response shape easier to understand.
- Add or update tests in `EprAzureStub.Test` for each stub variant added.
- Tests should exercise the HTTP surface using `Microsoft.AspNetCore.Mvc.Testing`, including expected status codes, required headers/query parameters, and response body shape.
- Before considering endpoint work complete, run `dotnet build EprAzureStub.Test` followed by `dotnet test --test-modules EprAzureStub.Test/bin/Debug/net10.0/EprAzureStub.Test.dll --no-build`.

## Supporting repository references

### [waste-organisations](https://github.com/DEFRA/waste-organisations)

- Service accepts organisations with a single registration
- Registrations will be added to if they do not already exist for the organisation
- For performance testing, the frontend and Waste Obligations use this repository's `/waste-organisations` route group rather than `waste-organisations-stub`, so generated organisation IDs can be resolved from the shared load-test allocation.

### [waste-organisations-stub](https://github.com/DEFRA/waste-organisations-stub)

- This is a stub representation of repository `waste-organisations`
- See [README.md](../waste-organisations/tests/Api.IntegrationTests/Stubs/README.md) for how stubs are generated
- Organisations of interest, keyed by organisation label:
  - LargeProducer - 9d3c4d0f-8e5a-4b91-9f7a-2e8d6a1c5f42
  - ComplianceScheme - c71b2e84-3f9d-47aa-a8c6-5b4ef0139d8e
- Additional stub organisations should also be taken from the epr-local-environment seed data
  - There should be a valid response, using the seed data, for each organisation found in [seed.sql](../epr-local-environment/compose/epr-backend-account-microservice-migrations/seed.sql)
  - The organisation data used can be cross referenced with organisation data matching on organisation ID in [seed.sql](../epr-local-environment/compose/epr-common-data-api-migrations/seed.sql)

### [epr-local-environment](https://github.com/DEFRA/epr-local-environment)

- Full configuration of Azure and CDP services
- See [README.md](../epr-local-environment/README.md) for seeded users
  - The user definitions we need in this stub should be generated from the seeded users
  - The referenced [seed.sql](../epr-local-environment/compose/epr-backend-account-microservice-migrations/seed.sql) contains the definition for each user and we should use that data in the response data of this stub
  - For `/api/organisations/person-emails`, use `@dpOrgExternalId` for `entityTypeCode=DR` and `@complianceSchemeExternalId` for `entityTypeCode=CS`
  - `@organisationExternalId` can be used for seeded organisation details in `/api/users/user-organisations`, but should not be used as the seeded `CS` lookup ID for `/api/organisations/person-emails`
  - Ensure you can read and understand what users are being seeded

### [waste-obligations-perf-tests](https://github.com/DEFRA/waste-obligations-perf-tests)

- Performance tests for waste-obligations service
- See [config.js](../waste-obligations-perf-tests/scenarios-k6/lib/config.js) for `ORG_IDS`
- All GUIDs should be noted in the waste-organisations-stub guidance above under `Organisations of interest`
  - If there are any missing then please highlight

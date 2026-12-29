# epr-azure-stub

Stub endpoints for EPR services that currently run in Azure and are needed by services running in CDP.

- [Project structure](#project-structure)
- [Running](#running)
- [Testing](#testing)
- [Docker Compose](#docker-compose)

## Project structure

This is a .NET 10 ASP.NET Core minimal API.

- `EprAzureStub/Program.cs` configures the application, maps `/health`, and registers stub endpoints with `app.MapEndpoints()`.
- `EprAzureStub/Endpoints.cs` contains top-level endpoint registration, with route groups organised by upstream service.
- `EprAzureStub.Test` contains the test project for endpoint coverage.

## OAuth token lifetime

`POST /oauth2/v2.0/token` returns a fixed `expires_in` of 3,600 seconds.
This is the lower end of [Microsoft Entra’s default 60–90 minute range](https://learn.microsoft.com/en-us/entra/identity-platform/access-tokens#token-lifetime).
A fixed value keeps tests repeatable and gives Waste Obligations 59 minutes
of token reuse after its one-minute refresh margin.

## Running

```bash
dotnet run --project EprAzureStub --launch-profile EprAzureStub
```

The local launch profile listens on `http://localhost:8085`.

The health check endpoint is available at:

```text
GET /health
```

## Testing

Run the full test suite with:

```bash
dotnet build EprAzureStub.Test
dotnet test --test-modules EprAzureStub.Test/bin/Debug/net10.0/EprAzureStub.Test.dll --no-build
```

## Polling performance data

The runner acquires `/admin/load-test-runs` before posting to
`/admin/load-test-polling`. The polling request initialises one shared catalogue
and the browser session allocations together:

```json
{
  "runId": "a23c8152-2079-4f35-982a-51a137a937d6",
  "directProducerUserCount": 125,
  "complianceSchemeUserCount": 375,
  "registrationYears": [2025, 2026, 2027, 2028, 2029, 2030],
  "organisationGrowthIntervalSeconds": 1800,
  "obligationChangeIntervalSeconds": 1800,
  "maximumAdditionalOrganisations": 288
}
```

The initial count is the total across both types. Initial count plus maximum
growth must fit `LoadTest__MaxOrganisationCount` (100000 by default, configurable
1–1000000). This bound applies to session-only allocations too, with count sums
validated before allocation. Years must be 2023–2050, growth must be
nonnegative, and each interval must be 1–86400 seconds. Duplicate years are
normalised. Repeating the same request keeps IDs and clocks; a changed
configuration returns 409. GET `/admin/load-test-polling/{runId}` reports the
current catalogue and start time. Legacy session-only initialisation is unchanged.

GET `/waste-organisations/organisations` returns the complete active catalogue.
Outside a polling run it returns the two existing seeded browser organisations,
so downstream refreshes can replace the previous generated catalogue.
Its IDs join detail responses, Account bulk lookups, person recipients, session
lookups and PRN calculations. One extra organisation appears per interval from
initialisation, with missed intervals caught up on the next request and growth
capped. The growth period defaults to 1800 seconds. Initial browser session
allocations stay fixed, including a 750-organisation pool. Each synthetic compliance scheme has its own Account operator ID, distinct from
its Waste Organisations ID. The scheme and operator share their allocated Companies
House and reference numbers. Every synthetic organisation has unique numbers,
including growth and later runs in the same process. Account lookups use the same
metadata for polling and session-only allocations. The seeded login users and their
contact details are reused for each type.

Each organisation/year starts its PRN clock on its first PRN request. Its independent
change period defaults to 1800 seconds. Numeric obligations increase by phase while
accepted/outstanding tonnage and status remain coherent across met/unmet phases,
so skipping several intervals still produces changed values. Phase zero and legacy
fixture responses stay unchanged. Discovery and Account reads do not start those
clocks. `changeIntervalSeconds` remains a compatibility fallback for either new
period that is omitted. Releasing or expiring the lease clears the catalogue and clocks.

Restrict `/admin/load-test-runs`, `/admin/load-test-sessions` and
`/admin/load-test-polling` to the performance runner at ingress. All state is
process-local: deploy one stub replica until lease and catalogue state are shared.

## PRNs and PERNs

The PRN common backend endpoints also serve notes for the fixture organisations and
every load-test allocation: `GET /epr-prn-common-backend/api/v1/prn/search`,
`GET /epr-prn-common-backend/api/v1/prn/{prnId}` and
`POST /epr-prn-common-backend/api/v1/prn/status`, with the backend's filters, sorts,
paging and acceptance-year rule. A status update applies to the whole batch or none
of it. Each organisation gets `LoadTest:PrnsPerOrganisation` notes (default 1000):
every material the backend stores (including Fibre, Paper Composting and Wood
Composting), PRNs and PERNs, mostly awaiting acceptance, some December waste.
About 650 of each organisation's 1000 notes can be accepted into the current year;
set the option from the planned users, iterations and notes used per iteration.
`LoadTest:PrnsPerComplianceScheme`, when set, replaces it for compliance schemes
(allocated and fixture), so schemes can have more notes than direct producers.
They are generated from the organisation ID on first use and generated again when a
new run lease starts, so each run starts with the same notes awaiting acceptance. When
the lease is released or expires, an allocated organisation's notes go with its
allocation: search returns an empty page, and reading or updating a note returns 404.
Fixture organisations keep their notes until the next run. Each organisation that
reaches these endpoints keeps its notes in memory (about 0.5 MB per 1000). The obligation calculation response does not follow accepted notes.

Differences from the backend, for inputs Waste Obligations doesn't send: statuses are
upper-case names only (not lower case or numbers), an empty batch is a 400, and a PRN
ID that isn't a GUID is a 404. As in the backend, `awaiting-paperfiber` matches
`Paper/board` and `Fibre`.

## Packaging data for the obligation calculation

Waste Obligations' obligation calculation reads a whole packaging year in one call to the packaging API, then
compares each submitter's result with Azure. For its performance test the stub serves both, so the run measures
Waste Obligations only.

`GET /waste-submit-reg-packaging-api/packaging/{packagingYear}/producer-material-totals-by-submitter` (Basic auth
required, any credentials) returns the packaging API's grouped response: `items[]` by submitter, each with
`producers[]`, their joiner and leaver `events[]` and `materials[]` in kilograms. Packaging years outside 2024 to 2029
(the obligation years with targets are 2025 to 2030) get 400, here and on the admin routes.

- **Content:** generated from the production counts the Submit team measured on 19 November 2026 (`Prd2025` in
  waste-submit-stubs): 411 direct registrants (11% with a subsidiary), 17 compliance schemes (largest 2,338
  producers, average 513), 1 to 6 materials a producer and 3.7% with a joiner or leaver code. That is 428
  submitters and about 9,200 producers. The same year always gives the same data.
- **Time:** each call waits before it answers. Unset, it replays the packaging API's own time on the seven
  production runs from 16 to 22 December 2026, in order, one per call: 13,485, 13,852, 12,419, 12,715, 15,973,
  16,277 and 15,724 ms, then the first again. `Packaging__LatencyMs` sets a fixed delay for every call instead.
- **Day-to-day change:** each call after the first for a year adds 10 tonnes to one material of
  `Packaging__ChangedSubmittersPercent` (default 10) of the submitters, and adds
  `Packaging__NewSubmittersPerCall` (default 2) direct registrants. Which submitters change depends on the year and
  the call number only. A call moves the year's data on only once its answer is sent: a call cancelled during the
  wait changes nothing the Azure comparison reads, and its retry gets the same next data.
- **Sizes:** `Packaging__Sizes__*` (for example `Packaging__Sizes__DirectRegistrants`) change the generated year;
  the stub won't start with a size out of range or more minimum than maximum materials a producer.

`GET /epr-prn-common-backend/api/v1/prn/organisation/{id}/obligation-calculations/{year}` returns Azure's figures
for a submitter, worked out from the packaging data last returned for the year before, with a copy of Waste
Obligations' calculation and targets (`LegacyObligationCalculator`: change it with theirs). So the comparison comes
out Matching, as it does in production. An unknown submitter gets no rows; a year without targets gets 400.
`POST /epr-prn-common-backend/api/v1/prn/obligationcalculations/cdp` accepts each compared calculation and counts it.

Both wait before they answer, as PRN Common Backend does. Unset, each call waits the next of the recorded times in
`PrnComparisonLatency`, in order, then the first again:

- **Read:** the 448 production calls, 431 from the run on 16 December 2026 and 17 from the nightly runs to 24
  December 2026, timed by Waste Obligations' HTTP client: median 16 ms, 95% within 40 ms, longest 1,311 ms.
- **Result:** production doesn't send results yet, so the five calls that succeeded on CDP test from 23 to 25
  December 2026: 97, 2,126, 46, 42 and 41 ms.

`Packaging__ComparisonReadLatencyMs` and `Packaging__ComparisonResultLatencyMs` set a fixed delay instead. A read or
result is counted once it answers, so one cancelled during its wait isn't.

For a run's records, `GET /admin/packaging/{packagingYear}` returns the data's size (submitters by type,
producers, materials, bytes), the settings and the sizes in use, the calls so far and the last call's delay, and the
comparison reads and results with the last delay of each (these count every year). `POST /admin/packaging/reset` starts again: the next call
waits the first production time, the comparison calls the first recorded times, and each year returns its first data. An optional JSON body sets sizes for the runs
after it, for a headroom run on a larger year, for example `{"directRegistrants": 483}` (500 submitters with the 17
compliance schemes). Sizes left out keep the configured ones, a size out of range gets 400 and changes nothing, and a
reset without a body goes back to the configured sizes. The state is in memory: deploy one stub replica.

## Docker Compose

A Docker Compose setup is available in [compose.yml](compose.yml).

It builds and runs this service on port `8085`, alongside local supporting services defined in the compose file.

```bash
docker compose up --build -d
```

### About the licence

The Open Government Licence (OGL) was developed by the Controller of Her Majesty's Stationery Office (HMSO) to enable
information providers in the public sector to license the use and re-use of their information under a common open
licence.

It is designed to encourage use and re-use of information freely and flexibly, with only a few conditions.
# Capturing notification requests

The `/govuk-notify` route group implements `GET /v2/templates?type=email` for
the notification service's health check and `POST /v2/notifications/email` for
SDK email sends. It returns HTTP 201 with a generated notification ID, the
submitted reference and template ID, and template version 1. It does not contact
GOV.UK Notify, send email, render templates or validate Notify JWTs. Use a
synthetic SDK-shaped API key when pointing the notification service here.

Notify requests are captured only while a load-test run lease is active. Every
capture includes that lease's `runId`, the same ID supplied when initialising
`/admin/load-test-sessions`, and its own `acceptedAtUtc` and `expiresAtUtc`.
All valid sends receive HTTP 201, including sends outside an active run; those
sends are accepted without capture. Lease renewal extends the capture window.
Lease release or expiry stops new capture without deleting retained requests.

`GET /admin/notify/notifications?after=0&runId=<runId>` returns an instance ID,
a global monotonic cursor, a truncation flag and retained requests for that run.
Omit `runId` to inspect all runs. Save the starting cursor and query after it to
restrict the observation window. The run ID identifies the active lease at
acceptance, not the originating declaration; delayed requests from earlier runs
can arrive during a later run. Repeated references remain separate requests so
retries remain visible. Requests are not deduplicated by this stub.

Each request expires 24 hours after acceptance by default. Configure
`NotifyCapture__RetentionSeconds` (60–604800 seconds) to change retention. Expired
records are removed on the next capture or inspection, independently of the lease.
The latest 10,000 unexpired requests are retained in memory; a process restart
clears them and changes the instance ID. Expiry or eviction after a requested
cursor marks the result truncated, conservatively across all runs. Use one replica.
Restrict the inspection endpoint to the perf-test runner at ingress:
responses include names and recipient addresses. The perf-test runner produces
an HTML view and JSON snapshot; they demonstrate stub acceptance, not delivery.

### PRN export comparison

A leased session can request `exportAccountType` of `cso` or `dp` on
`POST /admin/load-test-sessions`. Include four extra users of that type
in the requested counts. Only the last four allocations of that role carry
`exportNoteCount` (6000, 100, 500 and 3300 in order). Four fifths of each
sample belong to the current compliance year, the rest to the previous year.
This keeps the input stable as the export implementation changes.
An existing session cannot switch datasets. Omit the field for ordinary
sessions. Fixture accounts and configured default counts are unchanged.

### Simulated Azure PRN latency

Omit `prnLatency` on `POST /admin/load-test-sessions` for normal behaviour.
A leased run can select `lower` or `higher`. The response confirms the mode.
Unknown values return 400. Changing mode on an existing session returns 409.
Only allocated organisations are eligible. Releasing or expiring the lease
removes the setting. Fixture accounts, OAuth and organisation calls are unchanged.

| PRN backend request | Added delay |
| --- | --- |
| Search, page size 100, pages 1–60 | Ordered page samples, 4,855 ms total for lower or 12,273 ms for higher |
| Detail GET | 7 ms per request |
| Status POST | 64 ms per request, including a batch |
| Other requests | None |

`GET /epr-prn-common-backend/api/v1/prn/export?obligationYear=2026&fields=prnNumber,prnStatus&sort=issueDate[desc],prnNumber[asc]` returns a JSON array of arrays. The first row names the selected fields in request order. Field and sort names use the exact JSON property names. Sorting is optional and defaults to the order shown. A sort field can be omitted from the result. Duplicate, unknown or incorrectly cased fields and unsupported sorts return HTTP 400. Remaining rows contain only notes assigned to that year for the organisation in `X-EPR-ORGANISATION`. The stub applies the first search delay once per export. This estimates request latency only. It does not model database time for a full export.

The two search sequences come from 60-page exports observed on 14 and 11
December 2026 (7,338 and 14,840 ms at the frontend). Each delay is the
production PRN client attempt minus the corresponding undelayed perf-test
attempt from the 3,479 ms export, rounded to whole milliseconds and floored
at zero. The search request cannot distinguish CSV downloads from setup
or other searches with the same page size. All use the same page sequence.
The detail and status delays use median differences from 67 production pairs
and 45 perf-test reads and 12 writes. They omit tail variation.
These are repeatable scenarios. Neither represents a frequency estimate
or a prediction of end-to-end time.

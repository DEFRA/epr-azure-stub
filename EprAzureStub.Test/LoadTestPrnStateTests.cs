using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EprAzureStub.Test;

// The acceptance-year rule (cases ported from the PRN common backend's AcceptanceYearRuleTests), the notes generator,
// and the notes on a fixed clock and across run leases.
public class LoadTestPrnStateTests
{
    private const string Base = "/epr-prn-common-backend/api/v1/prn";
    private const string OrganisationHeader = "X-EPR-ORGANISATION";

    private static readonly DateTimeOffset DecemberChoiceWindow = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset BeforeChoiceWindow = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset JanuaryChoiceWindow = new(2027, 1, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AfterChoiceWindow = new(2027, 2, 15, 12, 0, 0, TimeSpan.Zero);

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(int seconds) => _now = _now.AddSeconds(seconds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Search_ObligationYear_FiltersAllStatusesBeforeCountingAndPaging(bool allocated)
    {
        using var factory = Factory(new MutableTimeProvider(DecemberChoiceWindow));
        using var client = factory.CreateClient();
        var token = TestContext.Current.CancellationToken;
        var organisationId = WasteOrganisationStubIds.SeededComplianceSchemeOrganisationGuid;
        if (allocated)
        {
            var runId = Guid.NewGuid();
            await StartRun(client, runId);
            var response = await client.PostAsJsonAsync(
                "/admin/load-test-sessions",
                new LoadTestSessionInitialisationRequest(runId, 0, 1),
                token
            );
            var session = (await response.Content.ReadFromJsonAsync<LoadTestSessionResponse>(token))!;
            organisationId = session.Users.SelectMany(user => user.Allocations).Single().OrganisationId;
        }

        var all = await Search(client, "pageSize=10000", organisationId);
        var expected = all.Items.Where(prn => prn.ObligationYear == "2025").ToList();
        Assert.NotEmpty(expected);
        Assert.True(expected.Count < all.TotalItems);
        var filtered = await Search(client, "pageSize=10000&obligationYear=2025", organisationId);
        Assert.Equal(expected.Select(prn => prn.ExternalId), filtered.Items.Select(prn => prn.ExternalId));
        Assert.Equal(expected.Count, filtered.TotalItems);
        var page = await Search(client, "page=2&pageSize=7&obligationYear=2025", organisationId);
        Assert.Equal(expected.Count, page.TotalItems);
        Assert.Equal(expected.Skip(7).Take(7).Select(prn => prn.ExternalId), page.Items.Select(prn => prn.ExternalId));
        Assert.True(filtered.Items.Select(prn => prn.PrnStatus).Distinct().Count() > 1);
        var absent = await Search(client, "obligationYear=2050", organisationId);
        Assert.Empty(absent.Items);
        Assert.Equal(0, absent.TotalItems);
        var allAgain = await Search(client, "pageSize=10000", organisationId);
        Assert.Equal(all.TotalItems, allAgain.TotalItems);
    }

    [Theory]
    [InlineData(2026, new[] { 2026 })]
    [InlineData(2027, new int[0])]
    [InlineData(2025, new int[0])]
    public void StandardNote_IsAcceptableOnlyIntoTheCurrentComplianceYear(int obligationYear, int[] expected)
    {
        Assert.Equal(expected, PrnAcceptanceYearRule.AvailableYears(obligationYear, false, DecemberChoiceWindow));
    }

    [Fact]
    public void DecemberWaste_FollowsTheChoiceWindow()
    {
        Assert.Equal([2026, 2027], PrnAcceptanceYearRule.AvailableYears(2026, true, DecemberChoiceWindow));
        Assert.Equal([2026, 2027], PrnAcceptanceYearRule.AvailableYears(2026, true, JanuaryChoiceWindow));
        Assert.Equal([2026], PrnAcceptanceYearRule.AvailableYears(2026, true, BeforeChoiceWindow));
        Assert.Equal([2027], PrnAcceptanceYearRule.AvailableYears(2026, true, AfterChoiceWindow));
        Assert.Empty(PrnAcceptanceYearRule.AvailableYears(2024, true, AfterChoiceWindow));
    }

    [Fact]
    public void December2025Waste_NeverOffersAChoice()
    {
        Assert.Equal([2026], PrnAcceptanceYearRule.AvailableYears(2025, true, BeforeChoiceWindow));
        Assert.Equal([2026], PrnAcceptanceYearRule.AvailableYears(2025, true, DecemberChoiceWindow));
    }

    [Fact]
    public void NoteFromAFutureYearOrAnImpossibleYear_IsNeverAcceptable()
    {
        Assert.Empty(PrnAcceptanceYearRule.AvailableYears(2028, false, DecemberChoiceWindow));
        Assert.Empty(PrnAcceptanceYearRule.AvailableYears(2028, true, DecemberChoiceWindow));
        Assert.Empty(PrnAcceptanceYearRule.AvailableYears(0, true, DecemberChoiceWindow));
        Assert.Empty(PrnAcceptanceYearRule.AvailableYears(10000, true, DecemberChoiceWindow));
    }

    [Fact]
    public void ComplianceYear_RunsFebruaryToJanuaryInUkTime()
    {
        Assert.Equal(2026, PrnAcceptanceYearRule.ComplianceYear(JanuaryChoiceWindow));
        Assert.Equal(2027, PrnAcceptanceYearRule.ComplianceYear(AfterChoiceWindow));
        Assert.Equal(2026, PrnAcceptanceYearRule.ComplianceYear(new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero)));
        Assert.Equal(2027, PrnAcceptanceYearRule.ComplianceYear(new DateTimeOffset(2027, 1, 31, 20, 0, 0, TimeSpan.FromHours(-5))));
    }

    [Fact]
    public void Generate_GivesEveryOrganisationUniqueWellFormedNumbersAndIds()
    {
        var random = new Random(720);

        for (var organisation = 0; organisation < 2_000; organisation++)
        {
            var bytes = new byte[16];
            random.NextBytes(bytes);
            var prns = LoadTestPrnState.Generate(new Guid(bytes), "Organisation", 1_000, DecemberChoiceWindow);

            Assert.All(prns, prn => Assert.Matches(new Regex(@"^E[RX]\d{8}$"), prn.PrnNumber));
            Assert.Equal(prns.Count, prns.Select(prn => prn.PrnNumber).Distinct().Count());
            Assert.Equal(prns.Count, prns.Select(prn => prn.ExternalId).Distinct().Count());
            // The frontend's rule for a PRN ID: Joi.string().guid({ version: ['uuidv4', 'uuidv5'] }).
            Assert.All(prns, prn => Assert.Matches(FrontendPrnId, prn.ExternalId.ToString("D")));
        }
    }

    private static readonly Regex FrontendPrnId =
        new("^[0-9a-f]{8}-[0-9a-f]{4}-[45][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$");

    [Fact]
    public void Generate_GivesTheSameIdsOnEveryCall()
    {
        var organisationId = Guid.NewGuid();

        Assert.Equal(
            LoadTestPrnState.Generate(organisationId, "Organisation", 100, DecemberChoiceWindow).Select(prn => prn.ExternalId),
            LoadTestPrnState.Generate(organisationId, "Organisation", 100, DecemberChoiceWindow).Select(prn => prn.ExternalId)
        );
    }

    [Fact]
    public async Task Search_InDecember_OffersThisYearsDecemberWasteForNextYear()
    {
        using var factory = Factory(new MutableTimeProvider(DecemberChoiceWindow));
        using var client = factory.CreateClient();

        var nextYear = await Search(client, "filterBy=awaiting-all&pageSize=10000&acceptableIntoYear=2027");

        Assert.NotEmpty(nextYear.Items);
        Assert.All(nextYear.Items, prn => Assert.True(prn.DecemberWaste));
        Assert.All(nextYear.Items, prn => Assert.Equal("2026", prn.ObligationYear));

        var assignedThisYear = await Search(client, "filterBy=awaiting-all&pageSize=10000&acceptableIntoYear=2027&obligationYear=2026");
        Assert.Equal(nextYear.Items.Select(prn => prn.ExternalId), assignedThisYear.Items.Select(prn => prn.ExternalId));
        var assignedNextYear = await Search(client, "filterBy=awaiting-all&acceptableIntoYear=2027&obligationYear=2027");
        Assert.Empty(assignedNextYear.Items);
        Assert.Equal(0, assignedNextYear.TotalItems);
    }

    [Theory]
    [InlineData("prn-obligations")]
    [InlineData("prn-obligations-lighthouse")]
    [InlineData("prn-obligations-browser-load")]
    public async Task RunLease_AcceptsThePrnPerformanceProfiles(string profile)
    {
        using var factory = Factory(new MutableTimeProvider(DecemberChoiceWindow));
        using var client = factory.CreateClient();

        var lease = await client.PostAsJsonAsync(
            "/admin/load-test-runs",
            new LoadTestRunLeaseRequest(Guid.NewGuid(), profile, 60),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(HttpStatusCode.Created, lease.StatusCode);
    }

    [Fact]
    public async Task FixtureNotes_StayAsTheyAreWhenTheLeaseExpires_AndStartAgainWithANewRun()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero));
        using var factory = Factory(clock);
        using var client = factory.CreateClient();
        await StartRun(client, Guid.NewGuid());
        var note = (await Search(client, "filterBy=awaiting-all&pageSize=1")).Items.Single();
        using var accept = new HttpRequestMessage(HttpMethod.Post, $"{Base}/status")
        {
            Content = JsonContent.Create(new[] { new { prnId = note.ExternalId, status = "ACCEPTED" } }),
        };
        accept.Headers.Add(OrganisationHeader, WasteOrganisationStubIds.SeededDirectProducerOrganisation);
        accept.Headers.Add("X-EPR-USER", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(accept, TestContext.Current.CancellationToken)).StatusCode);

        clock.Advance(120);
        Assert.Equal("ACCEPTED", (await Read(client, note.ExternalId)).PrnStatus);

        await StartRun(client, Guid.NewGuid());
        Assert.Equal("AWAITINGACCEPTANCE", (await Read(client, note.ExternalId)).PrnStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AllocatedNotes_EndWithTheLease(bool expire)
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero));
        using var factory = Factory(clock);
        using var client = factory.CreateClient();
        var token = TestContext.Current.CancellationToken;
        var runId = Guid.NewGuid();
        await StartRun(client, runId);
        var session = await client.PostAsJsonAsync(
            "/admin/load-test-sessions",
            new LoadTestSessionInitialisationRequest(runId, 1, 0),
            token
        );
        var organisationId = (await session.Content.ReadFromJsonAsync<LoadTestSessionResponse>(token))!
            .Users.SelectMany(user => user.Allocations)
            .Single()
            .OrganisationId;
        var note = (await Search(client, "filterBy=awaiting-all&pageSize=1", organisationId)).Items.Single();

        if (expire)
        {
            clock.Advance(120);
        }
        else
        {
            Assert.Equal(
                HttpStatusCode.NoContent,
                (await client.DeleteAsync($"/admin/load-test-runs/{runId}", token)).StatusCode
            );
        }

        Assert.Equal(0, (await Search(client, "filterBy=awaiting-all", organisationId)).TotalItems);
        using var read = new HttpRequestMessage(HttpMethod.Get, $"{Base}/{note.ExternalId}");
        read.Headers.Add(OrganisationHeader, organisationId.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(read, token)).StatusCode);
        using var accept = new HttpRequestMessage(HttpMethod.Post, $"{Base}/status")
        {
            Content = JsonContent.Create(new[] { new { prnId = note.ExternalId, status = "ACCEPTED" } }),
        };
        accept.Headers.Add(OrganisationHeader, organisationId.ToString());
        accept.Headers.Add("X-EPR-USER", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(accept, token)).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AllocatedNotes_LeaveMemoryWhenTheLeaseEnds_WithoutAnotherPrnRequest(bool expire)
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero));
        using var factory = Factory(clock);
        using var client = factory.CreateClient();
        var token = TestContext.Current.CancellationToken;
        var runId = Guid.NewGuid();
        await StartRun(client, runId);
        var session = await client.PostAsJsonAsync(
            "/admin/load-test-sessions",
            new LoadTestSessionInitialisationRequest(runId, 1, 1),
            token
        );
        var organisationIds = (await session.Content.ReadFromJsonAsync<LoadTestSessionResponse>(token))!
            .Users.SelectMany(user => user.Allocations)
            .Select(allocation => allocation.OrganisationId)
            .ToList();
        foreach (var organisationId in organisationIds)
        {
            await Search(client, "pageSize=1", organisationId);
        }
        var prnState = factory.Services.GetRequiredService<LoadTestPrnState>();
        Assert.Equal(2, prnState.AllocatedOrganisationCount);

        if (expire)
        {
            clock.Advance(120);
            // Any call that reads the lease finds it expired; here, the next run asking for one.
            await StartRun(client, Guid.NewGuid());
        }
        else
        {
            Assert.Equal(
                HttpStatusCode.NoContent,
                (await client.DeleteAsync($"/admin/load-test-runs/{runId}", token)).StatusCode
            );
        }

        Assert.Equal(0, prnState.AllocatedOrganisationCount);
    }

    // A request that looked up its allocation before the lease ended doesn't bring the cleared notes back.
    [Fact]
    public async Task RequestThatStraddlesTheLeaseEnding_DoesNotRegenerateAllocatedNotes()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero));
        using var factory = Factory(clock);
        using var client = factory.CreateClient();
        var token = TestContext.Current.CancellationToken;
        var runId = Guid.NewGuid();
        await StartRun(client, runId);
        var session = await client.PostAsJsonAsync(
            "/admin/load-test-sessions",
            new LoadTestSessionInitialisationRequest(runId, 1, 0),
            token
        );
        var organisationId = (await session.Content.ReadFromJsonAsync<LoadTestSessionResponse>(token))!
            .Users.SelectMany(user => user.Allocations)
            .Single()
            .OrganisationId;
        var prnState = factory.Services.GetRequiredService<LoadTestPrnState>();

        var owner = prnState.LookUp(organisationId);
        Assert.NotNull(owner.RecipientName);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/admin/load-test-runs/{runId}", token)).StatusCode);

        Assert.Null(prnState.Search(owner, AllNotes));
        Assert.Equal(0, prnState.AllocatedOrganisationCount);
    }

    // A request that read the previous run, finishing after the next run has changed fixture notes,
    // must not reset them.
    [Fact]
    public async Task RequestThatStraddlesARunChange_KeepsTheNewRunsFixtureNotes()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero));
        using var factory = Factory(clock);
        using var client = factory.CreateClient();
        var token = TestContext.Current.CancellationToken;
        var firstRun = Guid.NewGuid();
        await StartRun(client, firstRun);
        var prnState = factory.Services.GetRequiredService<LoadTestPrnState>();
        var staleOwner = prnState.LookUp(Guid.Parse(WasteOrganisationStubIds.SeededDirectProducerOrganisation));

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/admin/load-test-runs/{firstRun}", token)).StatusCode);
        await StartRun(client, Guid.NewGuid());
        var note = (await Search(client, "filterBy=awaiting-all&pageSize=1")).Items.Single();
        await Accept(client, note.ExternalId);

        Assert.NotNull(prnState.Search(staleOwner, AllNotes));
        Assert.Equal("ACCEPTED", (await Read(client, note.ExternalId)).PrnStatus);
    }

    [Fact]
    public async Task FixtureNotes_StartAgain_WhenARunReusesItsId()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero));
        using var factory = Factory(clock);
        using var client = factory.CreateClient();
        var token = TestContext.Current.CancellationToken;
        var runId = Guid.NewGuid();
        await StartRun(client, runId);
        var note = (await Search(client, "filterBy=awaiting-all&pageSize=1")).Items.Single();
        await Accept(client, note.ExternalId);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/admin/load-test-runs/{runId}", token)).StatusCode);
        Assert.Equal("ACCEPTED", (await Read(client, note.ExternalId)).PrnStatus);
        await StartRun(client, runId);

        Assert.Equal("AWAITINGACCEPTANCE", (await Read(client, note.ExternalId)).PrnStatus);
    }

    private static readonly PrnSearchQuery AllNotes = new(1, 10, null, null, null, null);

    private static async Task Accept(HttpClient client, Guid prnId)
    {
        using var accept = new HttpRequestMessage(HttpMethod.Post, $"{Base}/status")
        {
            Content = JsonContent.Create(new[] { new { prnId, status = "ACCEPTED" } }),
        };
        accept.Headers.Add(OrganisationHeader, WasteOrganisationStubIds.SeededDirectProducerOrganisation);
        accept.Headers.Add("X-EPR-USER", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(accept, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task AwaitingPaperFiber_MatchesPaperAndFibre_AsTheBackendDoes()
    {
        using var factory = Factory(new MutableTimeProvider(BeforeChoiceWindow));
        using var client = factory.CreateClient();

        var paper = await Search(client, "filterBy=awaiting-paperfiber&pageSize=10000");
        var materials = paper.Items.Select(prn => prn.MaterialName).Distinct().Order().ToList();

        Assert.Equal(["Fibre", "Paper/board"], materials);
        Assert.All(paper.Items, prn => Assert.Equal("AWAITINGACCEPTANCE", prn.PrnStatus));
    }

    [Fact]
    public async Task ExportHonoursRequestedSortAndFieldOrder()
    {
        using var factory = Factory(new MutableTimeProvider(DecemberChoiceWindow));
        using var client = factory.CreateClient();
        var token = TestContext.Current.CancellationToken;
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{Base}/export?obligationYear=2026&fields=prnNumber,tonnageValue&sort=tonnageValue[asc],prnNumber[desc]");
        request.Headers.Add(OrganisationHeader, WasteOrganisationStubIds.SeededDirectProducerOrganisation);
        using var response = await client.SendAsync(request, token);
        var rows = (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement[][]>(token))!;
        var notes = rows.Skip(1).Select(row => (Number: row[0].GetString(), Tonnes: row[1].GetInt32())).ToList();
        Assert.True(notes.Count > 1);
        Assert.Equal(notes.OrderBy(note => note.Tonnes).ThenByDescending(note => note.Number), notes);
    }

    [Fact]
    public async Task ExportMatchesSearchValuesForTheRequestedColumns()
    {
        using var factory = Factory(new MutableTimeProvider(DecemberChoiceWindow));
        using var client = factory.CreateClient();
        var token = TestContext.Current.CancellationToken;
        var org = WasteOrganisationStubIds.SeededDirectProducerOrganisation;
        const string fields = "organisationId,obligationYear,prnNumber,isExport,prnStatus,issuedByOrg,organisationName,accreditationNumber,issueDate,decemberWaste,materialName,processToBeUsed,tonnageValue,statusUpdatedOn,lastUpdatedDate,issuerNotes,externalId,prnStatusId,prnSignatory,prnSignatoryPosition,reprocessingSite,reprocessorExporterAgency,accreditationYear,createdOn";
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Base}/export?obligationYear=2026&fields={fields}");
        request.Headers.Add(OrganisationHeader, org);
        using var response = await client.SendAsync(request, token);
        var rows = (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement[][]>(token))!;
        Assert.Equal(fields.Split(','), rows[0].Select(field => field.GetString()));
        using var search = new HttpRequestMessage(HttpMethod.Get, $"{Base}/search?obligationYear=2026&pageSize=1");
        search.Headers.Add(OrganisationHeader, org);
        using var first = await client.SendAsync(search, token);
        var note = (await first.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(token)).GetProperty("items")[0];
        Assert.Equal(fields.Split(',').Select(field => note.GetProperty(field).GetRawText()), rows[1].Select(value => value.GetRawText()));
    }

    [Theory]
    [InlineData("cso")]
    [InlineData("dp")]
    public async Task ExportSizes_ReserveOnlyTheLastFourAllocationsOfTheRequestedRole(string role)
    {
        using var factory = Factory(new MutableTimeProvider(DecemberChoiceWindow));
        using var client = factory.CreateClient();
        var token = TestContext.Current.CancellationToken;
        var runId = Guid.NewGuid();
        await StartRun(client, runId);
        const string path = "/admin/load-test-sessions";
        var request = new LoadTestSessionInitialisationRequest(runId, 5, 5, role);
        var invalid = await client.PostAsJsonAsync(path, request with { DirectProducerUserCount = 3, ComplianceSchemeUserCount = 3 }, token);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var response = await client.PostAsJsonAsync(path, request, token);
        var session = (await response.Content.ReadFromJsonAsync<LoadTestSessionResponse>(token))!;
        var allocations = session.Users.SelectMany(user => user.Allocations)
            .OrderBy(a => a.IsComplianceScheme).ThenBy(a => a.UserIndex).ToList();
        var samples = allocations.Where(a => a.ExportNoteCount.HasValue).ToList();
        Assert.Equal(new int?[] { 6000, 100, 500, 3300 }, samples.Select(a => a.ExportNoteCount));
        Assert.All(samples, a => Assert.Equal(role == "cso", a.IsComplianceScheme));
        Assert.Equal(1000, (await Search(client, "", allocations[0].OrganisationId)).TotalItems);
        foreach (var allocation in samples)
        {
            var pages = allocation.ExportNoteCount!.Value / 100;
            var last = await Search(client, $"page={pages}&pageSize=100", allocation.OrganisationId);
            Assert.Equal(allocation.ExportNoteCount, last.TotalItems);
            Assert.Equal(100, last.Items.Count);
            var all = await Search(client, "pageSize=10000", allocation.OrganisationId);
            using var requestRows = new HttpRequestMessage(HttpMethod.Get, $"{Base}/export?obligationYear=2026&fields=prnNumber,obligationYear");
            requestRows.Headers.Add(OrganisationHeader, allocation.OrganisationId.ToString());
            using var responseRows = await client.SendAsync(requestRows, token);
            var rows = (await responseRows.Content.ReadFromJsonAsync<string[][]>(token))!;
            Assert.Equal(["prnNumber", "obligationYear"], rows[0]);
            Assert.Equal(pages * 80 + 1, rows.Length);
            Assert.All(rows.Skip(1), row => Assert.Equal("2026", row[1]));
            Assert.Equal(all.Items.Where(note => note.PrnNumber[2..4] == "26").Select(note => note.PrnNumber),
                rows.Skip(1).Select(row => row[0]));
            Assert.Equal(pages * 80, all.Items.Count(note => note.PrnNumber[2..4] == "26"));
            Assert.Empty((await Search(client, $"page={pages + 1}&pageSize=100", allocation.OrganisationId)).Items);
        }

        Assert.Equal(1000, (await Search(client, "")).TotalItems);
        var retry = await client.PostAsJsonAsync(path, request, token);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var conflict = await client.PostAsJsonAsync(path, request with { ExportAccountType = null }, token);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
    }

    [Fact]
    public async Task ComplianceSchemes_GetPrnsPerComplianceScheme_AndDirectProducersPrnsPerOrganisation()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero));
        using var factory = Factory(clock, new LoadTestOptions { PrnsPerOrganisation = 100, PrnsPerComplianceScheme = 150 });
        using var client = factory.CreateClient();
        var token = TestContext.Current.CancellationToken;
        var runId = Guid.NewGuid();
        await StartRun(client, runId);
        var session = await client.PostAsJsonAsync(
            "/admin/load-test-sessions",
            new LoadTestSessionInitialisationRequest(runId, 1, 1),
            token
        );
        var allocations = (await session.Content.ReadFromJsonAsync<LoadTestSessionResponse>(token))!
            .Users.SelectMany(user => user.Allocations)
            .ToList();

        Assert.Equal(100, (await Search(client, "", allocations.Single(a => !a.IsComplianceScheme).OrganisationId)).TotalItems);
        Assert.Equal(150, (await Search(client, "", allocations.Single(a => a.IsComplianceScheme).OrganisationId)).TotalItems);
        Assert.Equal(100, (await Search(client, "")).TotalItems);
        Assert.Equal(
            150,
            (await Search(client, "", WasteOrganisationStubIds.SeededComplianceSchemeOrganisationGuid)).TotalItems
        );
    }

    [Fact]
    public async Task ComplianceSchemes_GetPrnsPerOrganisation_WhenPrnsPerComplianceSchemeIsNotSet()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero));
        using var factory = Factory(clock, new LoadTestOptions { PrnsPerOrganisation = 100 });
        using var client = factory.CreateClient();
        await StartRun(client, Guid.NewGuid());

        Assert.Equal(
            100,
            (await Search(client, "", WasteOrganisationStubIds.SeededComplianceSchemeOrganisationGuid)).TotalItems
        );
    }

    [Fact]
    public void Generate_GivesEveryBackendMaterialNotesAwaitingAcceptance()
    {
        var prns = LoadTestPrnState.Generate(Guid.NewGuid(), "Organisation", 1000, BeforeChoiceWindow);

        Assert.Equal(10, LoadTestPrnState.Materials.Count);
        Assert.Contains("Fibre", LoadTestPrnState.Materials);
        Assert.All(
            LoadTestPrnState.Materials,
            material => Assert.Contains(
                prns,
                prn => prn.MaterialName == material && prn.Status == LoadTestPrnState.AwaitingAcceptance
            )
        );
    }

    private sealed class RecordingClock : TimeProvider
    {
        private TaskCompletionSource<ITimer>? pending;
        public readonly List<double> Delays = [];

        public async Task<T> CheckWait<T>(string? mode, Func<Task<T>> send, Action? beforeRelease = null)
        {
            if (mode is null) return await send();
            pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var request = send();
            var timer = await pending.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            pending = null;
            Assert.False(request.IsCompleted);
            beforeRelease?.Invoke();
            timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            return await request;
        }

        public DateTimeOffset Now { get; set; } = DecemberChoiceWindow;
        public override DateTimeOffset GetUtcNow() => Now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Add(dueTime.TotalMilliseconds);
            var timer = base.CreateTimer(callback, state, pending is null ? TimeSpan.Zero : Timeout.InfiniteTimeSpan, period);
            pending?.SetResult(timer);
            return timer;
        }
    }

    [Theory]
    [InlineData(null, 0, 0)]
    [InlineData("lower", 65, 4855)]
    [InlineData("higher", 174, 12273)]
    public async Task PrnLatency_IsOptInAndLimitedToTheActiveAllocation(string? mode, int first, int total)
    {
        var clock = new RecordingClock();
        using var factory = Factory(clock);
        using var client = factory.CreateClient();
        var token = TestContext.Current.CancellationToken;
        var runId = Guid.NewGuid();
        await StartRun(client, runId);
        const string path = "/admin/load-test-sessions";
        var request = new LoadTestSessionInitialisationRequest(runId, 1, 0, PrnLatency: mode);
        var invalid = await client.PostAsJsonAsync(path, request with { PrnLatency = "other" }, token);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var response = await client.PostAsJsonAsync(path, request, token);
        var session = (await response.Content.ReadFromJsonAsync<LoadTestSessionResponse>(token))!;
        Assert.Equal(mode, session.PrnLatency);
        var org = session.Users.SelectMany(u => u.Allocations).Single().OrganisationId;
        var retry = await client.PostAsJsonAsync(path, request, token);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var conflict = await client.PostAsJsonAsync(path, request with { PrnLatency = mode is null ? "lower" : null }, token);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        await Search(client, "pageSize=100");
        await Search(client, "pageSize=20", org);
        await Search(client, "pageSize=100&page=61", org);
        Assert.Empty(clock.Delays);
        using var export = new HttpRequestMessage(HttpMethod.Get, $"{Base}/export?obligationYear=2026&fields=prnNumber");
        export.Headers.Add(OrganisationHeader, org.ToString());
        using var exported = await clock.CheckWait(mode, () => client.SendAsync(export, token));
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        var page = await clock.CheckWait(mode, () => Search(client, "pageSize=100&filterBy=awaiting-all", org));
        var id = page.Items.First(x => !x.DecemberWaste).ExternalId;
        using var detail = new HttpRequestMessage(HttpMethod.Get, $"{Base}/{id}");
        detail.Headers.Add(OrganisationHeader, org.ToString());
        using var read = await clock.CheckWait(mode, () => client.SendAsync(detail, token));
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using var write = new HttpRequestMessage(HttpMethod.Post, $"{Base}/status")
        {
            Content = JsonContent.Create(new[] { new { prnId = id, status = "REJECTED" } }),
        };
        write.Headers.Add(OrganisationHeader, org.ToString());
        write.Headers.Add("X-EPR-USER", LoadTestSessionState.DirectProducerUserId.ToString());
        var notes = factory.Services.GetRequiredService<LoadTestPrnState>();
        using var written = await clock.CheckWait(mode, () => client.SendAsync(write, token),
            () => Assert.Equal("AWAITINGACCEPTANCE", notes.GetPrn(org, id)?.PrnStatus));
        Assert.Equal(HttpStatusCode.OK, written.StatusCode);
        Assert.Equal("REJECTED", notes.GetPrn(org, id)?.PrnStatus);
        Assert.Equal(mode is null ? Array.Empty<double>() : [first, first, 7, 64], clock.Delays);
        Assert.Equal(total, Enumerable.Range(1, 60).Sum(i => LoadTestSessionState.DelayMs(
            mode, LoadTestSessionState.PrnOperation.Search, i)));

        clock.Delays.Clear();
        var state = factory.Services.GetRequiredService<LoadTestSessionState>();
        if (mode is not null)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                state.DelayPrnAsync(org, LoadTestSessionState.PrnOperation.Search, new CancellationToken(true)));
        }
        if (mode == "higher")
        {
            clock.Now = clock.Now.AddSeconds(60);
        }
        else
        {
            state.ReleaseRunLease(runId);
        }
        await Search(client, "pageSize=100", org);
        Assert.Empty(clock.Delays);
    }

    // Fingerprints from the paired, rounded CSV samples. Check order as well as total delay.
    [Theory]
    [InlineData("lower", "58AEA2D07022C99F4FE74FC4E945FB4DAB008245F04FC0D3F56489AEB84BDAD4")]
    [InlineData("higher", "1C70BB999AB7A04A80F194EDD24F4C869D463BDB19A71A4DE59C709896DFA108")]
    public void SearchTracePreservesTheMeasuredPageOrder(string mode, string expected)
    {
        int Delay(int page) => LoadTestSessionState.DelayMs(mode, LoadTestSessionState.PrnOperation.Search, page);
        var sequence = string.Join(",", Enumerable.Range(1, 60).Select(Delay));
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sequence));
        Assert.Equal(expected, Convert.ToHexString(hash));
        Assert.Equal(0, Delay(0));
        Assert.Equal(0, Delay(61));
    }

    private static WebApplicationFactory<Program> Factory(TimeProvider clock, LoadTestOptions? options = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(clock);

            if (options is not null)
            {
                services.AddSingleton(Microsoft.Extensions.Options.Options.Create(options));
            }
        }));

    private static async Task StartRun(HttpClient client, Guid runId)
    {
        var lease = await client.PostAsJsonAsync(
            "/admin/load-test-runs",
            new LoadTestRunLeaseRequest(runId, "prn-obligations", 60),
            TestContext.Current.CancellationToken
        );
        Assert.Equal(HttpStatusCode.Created, lease.StatusCode);
    }

    private static async Task<SearchPage> Search(HttpClient client, string query, Guid? organisationId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Base}/search?{query}");
        request.Headers.Add(
            OrganisationHeader,
            organisationId?.ToString() ?? WasteOrganisationStubIds.SeededDirectProducerOrganisation
        );
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<SearchPage>(TestContext.Current.CancellationToken))!;
    }

    private static async Task<Prn> Read(HttpClient client, Guid prnId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Base}/{prnId}");
        request.Headers.Add(OrganisationHeader, WasteOrganisationStubIds.SeededDirectProducerOrganisation);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<Prn>(TestContext.Current.CancellationToken))!;
    }

    private sealed record SearchPage(IReadOnlyList<Prn> Items, int TotalItems);

    private sealed record Prn(
        Guid ExternalId,
        string PrnNumber,
        string PrnStatus,
        bool DecemberWaste,
        string ObligationYear,
        string MaterialName
    );
}

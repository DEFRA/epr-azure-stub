using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;

namespace EprAzureStub.Test;

public class WasteSubmitRegPackagingApiEndpointsTests
{
    private const string Route = "/waste-submit-reg-packaging-api/packaging/2025/producer-material-totals-by-submitter";

    private static WebApplicationFactory<Program> Factory(
        int changedPercent = 10,
        int newSubmitters = 2
    ) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Packaging:LatencyMs", "0");
            builder.UseSetting("Packaging:ChangedSubmittersPercent", changedPercent.ToString());
            builder.UseSetting("Packaging:NewSubmittersPerCall", newSubmitters.ToString());
        });

    private static HttpClient Client(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", "Y2xpZW50OnNlY3JldA==");
        return client;
    }

    private static async Task<JsonElement> Read(HttpClient client, string path)
    {
        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    private static Dictionary<Guid, string> Submitters(JsonElement body) =>
        body.GetProperty("items")
            .EnumerateArray()
            .ToDictionary(x => x.GetProperty("submitterOrganisationId").GetGuid(), x => x.GetRawText());

    [Fact]
    public async Task Packaging_WithoutBasicAuth_ReturnsUnauthorized()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(Route, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Packaging_FirstCall_ReturnsProductionSizedYearInThePackagingApiShape()
    {
        using var factory = Factory();
        using var client = Client(factory);

        var body = await Read(client, Route);

        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(428, items.Count);
        Assert.Equal(411, items.Count(x => x.GetProperty("submitterType").GetString() == "DirectRegistrant"));
        Assert.Equal(17, items.Count(x => x.GetProperty("submitterType").GetString() == "ComplianceScheme"));
        var producers = items.SelectMany(x => x.GetProperty("producers").EnumerateArray()).ToList();
        Assert.InRange(producers.Count, 9_000, 9_400);
        Assert.Contains(
            producers.SelectMany(x => x.GetProperty("materials").EnumerateArray()),
            x => x.GetProperty("materialCode").GetString() == "GL" && x.GetProperty("kilograms").GetInt64() > 0
        );
        var events = producers.SelectMany(x => x.GetProperty("events").EnumerateArray()).ToList();
        Assert.NotEmpty(events);
        Assert.All(events, x =>
        {
            Assert.Equal(JsonValueKind.Number, x.GetProperty("code").ValueKind);
            Assert.Contains(x.GetProperty("action").GetString(), new[] { "Joined", "Left" });
            Assert.StartsWith("2026-", x.GetProperty("date").GetString());
        });
        var ids = items.Select(x => x.GetProperty("submitterOrganisationId").GetGuid().ToString()).ToList();
        Assert.Equal(ids.Order(StringComparer.OrdinalIgnoreCase), ids);
    }

    [Fact]
    public async Task Packaging_LaterCall_ChangesTheConfiguredShareAndAddsNewSubmitters()
    {
        using var factory = Factory(changedPercent: 10, newSubmitters: 2);
        using var client = Client(factory);

        var first = Submitters(await Read(client, Route));
        var second = Submitters(await Read(client, Route));

        Assert.Equal(first.Count + 2, second.Count);
        Assert.Equal(43, first.Count(x => second[x.Key] != x.Value));
    }

    [Fact]
    public async Task Packaging_WithNoChanges_ReturnsTheSameDataOnEveryCall()
    {
        using var factory = Factory(changedPercent: 0, newSubmitters: 0);
        using var client = Client(factory);

        var first = await client.GetStringAsync(Route, TestContext.Current.CancellationToken);
        var second = await client.GetStringAsync(Route, TestContext.Current.CancellationToken);

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Admin_SummaryCountsCallsAndResetStartsAgain()
    {
        using var factory = Factory();
        using var client = Client(factory);

        await Read(client, Route);
        await Read(client, Route);
        var summary = await Read(client, "/admin/packaging/2025");

        Assert.Equal(2, summary.GetProperty("calls").GetInt32());
        Assert.Equal(2, summary.GetProperty("yearCalls").GetInt32());
        Assert.Equal(0, summary.GetProperty("lastDelayMs").GetInt32());
        Assert.Equal(430, summary.GetProperty("submitters").GetInt32());
        Assert.True(summary.GetProperty("bytes").GetInt32() > 1_000_000);

        var reset = await client.PostAsync("/admin/packaging/reset", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        summary = await Read(client, "/admin/packaging/2025");

        Assert.Equal(0, summary.GetProperty("calls").GetInt32());
        Assert.Equal(428, summary.GetProperty("submitters").GetInt32());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("lastDelayMs").ValueKind);
    }

    [Fact]
    public async Task RunLease_AcceptsTheObligationCalculationProfile()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        var lease = await client.PostAsJsonAsync(
            "/admin/load-test-runs",
            new LoadTestRunLeaseRequest(Guid.NewGuid(), "obligation-calculation", 60),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(HttpStatusCode.Created, lease.StatusCode);
    }

    [Fact]
    public void Latency_Unset_ReplaysTheProductionTimesInOrder()
    {
        var state = new PackagingState(Options.Create(new PackagingOptions { ChangedSubmittersPercent = 0, NewSubmittersPerCall = 0 }));

        var delays = Enumerable.Range(0, 8).Select(_ => state.NextCall(2025).DelayMs).ToList();

        Assert.Equal([13_485, 13_852, 12_419, 12_715, 15_973, 16_277, 15_724, 13_485], delays);
        state.Reset();
        Assert.Equal(13_485, state.NextCall(2026).DelayMs);
    }

    [Fact]
    public void Latency_Set_UsesTheFixedDelayForEveryCall()
    {
        var state = new PackagingState(Options.Create(new PackagingOptions { LatencyMs = 110_000 }));

        Assert.All(Enumerable.Range(0, 3), _ => Assert.Equal(110_000, state.NextCall(2025).DelayMs));
    }

    [Fact]
    public async Task Comparison_ReturnsAzureFiguresForTheSubmitterAsLastSent()
    {
        using var factory = Factory();
        using var client = Client(factory);
        var packaging = await Read(client, Route);
        var submitter = packaging.GetProperty("items")[0];
        var id = submitter.GetProperty("submitterOrganisationId").GetGuid();

        var rows = await Read(client, $"/epr-prn-common-backend/api/v1/prn/organisation/{id}/obligation-calculations/2026");

        var expectedRows = submitter
            .GetProperty("producers")
            .EnumerateArray()
            .Sum(p => p.GetProperty("materials").EnumerateArray().Sum(m => m.GetProperty("materialCode").GetString() == "GL" ? 2 : 1));
        Assert.Equal(expectedRows, rows.GetArrayLength());
        Assert.All(rows.EnumerateArray(), row =>
        {
            Assert.Equal(id, row.GetProperty("submitterId").GetGuid());
            Assert.Equal(2026, row.GetProperty("year").GetInt32());
            Assert.True(row.GetProperty("materialObligationValue").GetInt64() >= 0);
        });
    }

    [Fact]
    public async Task Comparison_UnknownSubmitter_ReturnsNoRows()
    {
        using var factory = Factory();
        using var client = Client(factory);

        var rows = await Read(client, $"/epr-prn-common-backend/api/v1/prn/organisation/{Guid.NewGuid()}/obligation-calculations/2026");

        Assert.Equal(0, rows.GetArrayLength());
    }

    [Fact]
    public async Task Comparison_YearWithoutTargets_ReturnsBadRequest()
    {
        using var factory = Factory();
        using var client = Client(factory);

        var response = await client.GetAsync(
            $"/epr-prn-common-backend/api/v1/prn/organisation/{Guid.NewGuid()}/obligation-calculations/2040",
            TestContext.Current.CancellationToken
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ComparisonResult_IsAcceptedAndCounted()
    {
        using var factory = Factory();
        using var client = Client(factory);

        var response = await client.PostAsJsonAsync(
            "/epr-prn-common-backend/api/v1/prn/obligationcalculations/cdp",
            new { SubmitterId = Guid.NewGuid(), ObligationYear = 2026 },
            TestContext.Current.CancellationToken
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, (await Read(client, "/admin/packaging/2025")).GetProperty("comparisonResults").GetInt32());
    }

    [Theory]
    [InlineData(2026, 1, 1, 6)] // joined 1 January: the whole year, ceil(5.7) = 6
    [InlineData(2026, 12, 31, 1)] // joined 31 December: one day, ceil(6 x 1 / 365) = 1
    [InlineData(2028, 7, 1, 4)] // leap year: 10 t at 0.61 = ceil(6.1) = 7; 184 of 366 days, ceil(7 x 184 / 366) = 4
    public void Calculator_ProRatesJoinersOverTheDaysInTheYear(int year, int month, int day, long expected)
    {
        var submission = new PackagingSubmission(
            Guid.NewGuid(),
            PackagingGenerator.DirectRegistrant,
            [
                new PackagingProducer(
                    Guid.NewGuid(),
                    [new PackagingEvent(3, "Joined", new DateOnly(year, month, day))],
                    [new PackagingMaterial("PL", 10_000)]
                ),
            ]
        );

        var row = LegacyObligationCalculator.Calculate(submission, year, DateTime.UnixEpoch).Single();

        Assert.Equal(expected, row.MaterialObligationValue);
    }

    [Fact]
    public void Calculator_SplitsGlassAndShortensTheYearForJoinerCodesTwoAndThree()
    {
        var submission = new PackagingSubmission(
            Guid.NewGuid(),
            PackagingGenerator.DirectRegistrant,
            [
                new PackagingProducer(Guid.NewGuid(), [], [new PackagingMaterial("GL", 100_000)]),
                new PackagingProducer(
                    Guid.NewGuid(),
                    [new PackagingEvent(2, "Joined", new DateOnly(2026, 7, 1))],
                    [new PackagingMaterial("PL", 10_000)]
                ),
                new PackagingProducer(
                    Guid.NewGuid(),
                    [new PackagingEvent(4, "Left", new DateOnly(2026, 7, 1))],
                    [new PackagingMaterial("PL", 10_000)]
                ),
            ]
        );

        var rows = LegacyObligationCalculator.Calculate(submission, 2026, DateTime.UnixEpoch);

        // Glass 100 t: 76 at 0.76, of which remelt ceil(76 x 0.76) = 58, leaving 18.
        Assert.Equal(18, rows.Single(x => x.MaterialCode == "GL").MaterialObligationValue);
        Assert.Equal(58, rows.Single(x => x.MaterialCode == "GR").MaterialObligationValue);
        // Plastic 10 t: ceil(5.7) = 6; joined 1 July: ceil(6 x 184 / 365) = 4. A leaver keeps the full year.
        Assert.Equal([4, 6], rows.Where(x => x.MaterialCode == "PL").Select(x => x.MaterialObligationValue).Order());
    }
}

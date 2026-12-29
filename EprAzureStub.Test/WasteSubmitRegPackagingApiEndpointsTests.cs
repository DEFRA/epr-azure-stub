using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EprAzureStub.Test;

public class WasteSubmitRegPackagingApiEndpointsTests
{
    private const string Route = "/waste-submit-reg-packaging-api/packaging/2025/producer-material-totals-by-submitter";

    private static WebApplicationFactory<Program> Factory(
        int changedPercent = 10,
        int newSubmitters = 2,
        int comparisonLatencyMs = 0
    ) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Packaging:LatencyMs", "0");
            builder.UseSetting("Packaging:ComparisonReadLatencyMs", comparisonLatencyMs.ToString());
            builder.UseSetting("Packaging:ComparisonResultLatencyMs", comparisonLatencyMs.ToString());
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

    private static Task<HttpResponseMessage> Reset(HttpClient client, object sizes) =>
        client.PostAsJsonAsync("/admin/packaging/reset", sizes, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Admin_ResetWithSizes_GeneratesThoseSizesUntilTheNextResetWithout()
    {
        using var factory = Factory();
        using var client = Client(factory);

        var reset = await Reset(client, new { directRegistrants = 483 });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        var summary = await Read(client, "/admin/packaging/2025");
        Assert.Equal(500, summary.GetProperty("submitters").GetInt32());
        Assert.Equal(483, summary.GetProperty("directRegistrants").GetInt32());
        Assert.Equal(17, summary.GetProperty("complianceSchemes").GetInt32());
        Assert.Equal(483, summary.GetProperty("sizes").GetProperty("directRegistrants").GetInt32());
        Assert.Equal(500, (await Read(client, Route)).GetProperty("items").GetArrayLength());

        // a later run's comparison reads the same sizes as its packaging call
        await Read(client, Route);
        Assert.Equal(502, (await Read(client, "/admin/packaging/2025")).GetProperty("submitters").GetInt32());

        reset = await client.PostAsync("/admin/packaging/reset", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        summary = await Read(client, "/admin/packaging/2025");
        Assert.Equal(428, summary.GetProperty("submitters").GetInt32());
        Assert.Equal(411, summary.GetProperty("sizes").GetProperty("directRegistrants").GetInt32());
    }

    [Fact]
    public async Task Admin_ResetWithSomeSizes_KeepsTheConfiguredOthers()
    {
        using var factory = Factory().WithWebHostBuilder(builder =>
            builder.UseSetting("Packaging:Sizes:ComplianceSchemes", "3")
        );
        using var client = Client(factory);

        await Reset(client, new { directRegistrants = 10 });
        var summary = await Read(client, "/admin/packaging/2025");

        Assert.Equal(10, summary.GetProperty("directRegistrants").GetInt32());
        Assert.Equal(3, summary.GetProperty("complianceSchemes").GetInt32());
    }

    [Theory]
    [InlineData("""{"directRegistrants":-1}""", "DirectRegistrants")]
    [InlineData("""{"materialsPerProducerMin":5,"materialsPerProducerMax":4}""", "MaterialsPerProducerMin")]
    public async Task Admin_ResetWithInvalidSizes_ReturnsBadRequestAndChangesNothing(string body, string field)
    {
        using var factory = Factory();
        using var client = Client(factory);
        await Read(client, Route);

        var reset = await client.PostAsync(
            "/admin/packaging/reset",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(HttpStatusCode.BadRequest, reset.StatusCode);
        Assert.Contains(field, await reset.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var summary = await Read(client, "/admin/packaging/2025");
        Assert.Equal(1, summary.GetProperty("calls").GetInt32());
        Assert.Equal(428, summary.GetProperty("submitters").GetInt32());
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
    public void ComparisonLatency_Unset_ReplaysTheRecordedTimesInOrderThenStartsAgain()
    {
        var state = new PackagingState(Options.Create(new PackagingOptions()));

        var reads = Enumerable.Range(0, PrnComparisonLatency.ReadMs.Length + 1).Select(_ => state.NextComparisonReadDelay()).ToList();
        var results = Enumerable.Range(0, 6).Select(_ => state.NextComparisonResultDelay()).ToList();

        Assert.Equal([.. PrnComparisonLatency.ReadMs, 721], reads);
        Assert.Equal([97, 2_126, 46, 42, 41, 97], results);
        Assert.Equal(721, state.Summary(2025).LastComparisonReadDelayMs);
        Assert.Equal(97, state.Summary(2025).LastComparisonResultDelayMs);
        state.Reset();
        Assert.Null(state.Summary(2025).LastComparisonReadDelayMs);
        Assert.Equal(721, state.NextComparisonReadDelay());
        Assert.Equal(97, state.NextComparisonResultDelay());
    }

    [Fact]
    public void ComparisonLatency_RecordedReadTimes_AreTheProductionCalls()
    {
        // 431 calls on 16 December 2026 and 17 from the nightly runs to 24 December: median 16 ms, longest 1,311 ms.
        var sorted = PrnComparisonLatency.ReadMs.Order().ToList();

        Assert.Equal(448, sorted.Count);
        Assert.Equal(14_031, sorted.Sum());
        Assert.Equal(12, sorted[0]);
        Assert.Equal(16, sorted[sorted.Count / 2]);
        Assert.Equal(1_311, sorted[^1]);
    }

    [Fact]
    public void ComparisonLatency_Set_UsesTheFixedDelayForEveryCall()
    {
        var state = new PackagingState(Options.Create(new PackagingOptions { ComparisonReadLatencyMs = 250, ComparisonResultLatencyMs = 0 }));

        Assert.All(Enumerable.Range(0, 3), _ => Assert.Equal(250, state.NextComparisonReadDelay()));
        Assert.All(Enumerable.Range(0, 3), _ => Assert.Equal(0, state.NextComparisonResultDelay()));
    }

    [Fact]
    public async Task Comparison_WaitsTheDelayBeforeAnsweringAndCountsOnlyAnsweredCalls()
    {
        using var factory = Factory(comparisonLatencyMs: 300);
        using var client = Client(factory);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        await Read(client, $"/epr-prn-common-backend/api/v1/prn/organisation/{Guid.NewGuid()}/obligation-calculations/2026");
        var readMs = stopwatch.ElapsedMilliseconds;
        var posted = await client.PostAsJsonAsync(
            "/epr-prn-common-backend/api/v1/prn/obligationcalculations/cdp",
            new { SubmitterId = Guid.NewGuid(), ObligationYear = 2026 },
            TestContext.Current.CancellationToken
        );

        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        Assert.True(readMs >= 300, $"read answered after {readMs} ms");
        Assert.True(stopwatch.ElapsedMilliseconds >= 600, $"both answered after {stopwatch.ElapsedMilliseconds} ms");

        // A read cancelled during its delay is not counted.
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync(
            $"/epr-prn-common-backend/api/v1/prn/organisation/{Guid.NewGuid()}/obligation-calculations/2026",
            cancel.Token
        ));
        await Task.Delay(400, TestContext.Current.CancellationToken);
        var summary = await Read(client, "/admin/packaging/2025");

        Assert.Equal(1, summary.GetProperty("comparisonReads").GetInt32());
        Assert.Equal(1, summary.GetProperty("comparisonResults").GetInt32());
        Assert.Equal(300, summary.GetProperty("lastComparisonReadDelayMs").GetInt32());
        Assert.Equal(300, summary.GetProperty("lastComparisonResultDelayMs").GetInt32());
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
        using var factory = Factory(changedPercent: 100);
        using var client = Client(factory);
        var first = await Read(client, Route);
        var second = await Read(client, Route);
        var sent = second.GetProperty("items")[0];
        var id = sent.GetProperty("submitterOrganisationId").GetGuid();
        var submission = sent.Deserialize<PackagingSubmission>(JsonSerializerOptions.Web)!;
        var firstSubmission = first.GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("submitterOrganisationId").GetGuid() == id)
            .Deserialize<PackagingSubmission>(JsonSerializerOptions.Web)!;

        var rows = await Read(client, $"/epr-prn-common-backend/api/v1/prn/organisation/{id}/obligation-calculations/2026");

        static string Key(Guid organisationId, string material, long tonnage, long value) =>
            $"{organisationId}/{material}/{tonnage}/{value}";
        var expected = LegacyObligationCalculator.Calculate(submission, 2026, DateTime.UnixEpoch)
            .Select(x => Key(x.OrganisationId, x.MaterialCode, x.Tonnage, x.MaterialObligationValue))
            .Order();
        var actual = rows.EnumerateArray()
            .Select(x =>
            {
                Assert.Equal(id, x.GetProperty("submitterId").GetGuid());
                Assert.Equal(2026, x.GetProperty("year").GetInt32());
                return Key(
                    x.GetProperty("organisationId").GetGuid(),
                    x.GetProperty("materialCode").GetString()!,
                    x.GetProperty("tonnage").GetInt64(),
                    x.GetProperty("materialObligationValue").GetInt64()
                );
            })
            .Order();
        Assert.Equal(expected, actual);
        // Every submitter changed on the second call, so the first call's figures would not match.
        Assert.NotEqual(
            LegacyObligationCalculator.Calculate(firstSubmission, 2026, DateTime.UnixEpoch).Select(x => x.Tonnage).Order(),
            LegacyObligationCalculator.Calculate(submission, 2026, DateTime.UnixEpoch).Select(x => x.Tonnage).Order()
        );
    }

    [Fact]
    public void State_CallCancelledDuringTheDelay_LeavesTheYearsDataAsItWas()
    {
        var state = new PackagingState(Options.Create(new PackagingOptions { LatencyMs = 0, ChangedSubmittersPercent = 100 }));
        var first = state.NextCall(2025);
        state.Complete(first);

        var cancelled = state.NextCall(2025);

        Assert.Equal(1, state.Summary(2025).YearCalls);
        var submitter = first.Data[0];
        Assert.Same(submitter, state.Submitter(2025, submitter.SubmitterOrganisationId));
        Assert.NotEqual(submitter, cancelled.Data.Single(x => x.SubmitterOrganisationId == submitter.SubmitterOrganisationId));

        // A retry gets the same next data and moves the year on once it is sent.
        var retried = state.NextCall(2025);
        Assert.Equal(2, retried.YearCall);
        state.Complete(retried);
        state.Complete(cancelled);
        Assert.Equal(2, state.Summary(2025).YearCalls);
        Assert.Equal(3, state.Summary(2025).Calls);
    }

    [Theory]
    [InlineData("/waste-submit-reg-packaging-api/packaging/2040/producer-material-totals-by-submitter")]
    [InlineData("/waste-submit-reg-packaging-api/packaging/9999/producer-material-totals-by-submitter")]
    [InlineData("/admin/packaging/2023")]
    public async Task Packaging_YearWithoutTargets_ReturnsBadRequest(string path)
    {
        using var factory = Factory();
        using var client = Client(factory);

        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public void Options_SizesOutOfRangeOrMinimumAboveMaximum_AreInvalid()
    {
        static List<string> Errors(PackagingSizes sizes)
        {
            var options = new PackagingOptions { Sizes = sizes };
            var results = new List<System.ComponentModel.DataAnnotations.ValidationResult>();
            System.ComponentModel.DataAnnotations.Validator.TryValidateObject(
                options,
                new System.ComponentModel.DataAnnotations.ValidationContext(options),
                results,
                validateAllProperties: true
            );
            return results.SelectMany(x => x.MemberNames).ToList();
        }

        Assert.Empty(Errors(new PackagingSizes()));
        Assert.Equal(["Sizes.DirectRegistrants"], Errors(new PackagingSizes { DirectRegistrants = -1 }));
        Assert.Equal(
            ["Sizes.MaterialsPerProducerMin"],
            Errors(new PackagingSizes { MaterialsPerProducerMin = 5, MaterialsPerProducerMax = 4 })
        );
    }

    [Fact]
    public void Options_BindingSizes_LeavesTheProductionDefaultsAlone()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseSetting("Packaging:Sizes:DirectRegistrants", "5")
        );

        var bound = factory.Services.GetRequiredService<IOptions<PackagingOptions>>().Value;

        Assert.Equal(5, bound.Sizes.DirectRegistrants);
        Assert.Equal(411, PackagingSizes.Prd2025.DirectRegistrants);
        Assert.Equal(411, new PackagingOptions().Sizes.DirectRegistrants);
    }

    [Fact]
    public void Options_MinimumAboveMaximum_StopsTheStubStarting()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Packaging:Sizes:MaterialsPerProducerMin", "5");
            builder.UseSetting("Packaging:Sizes:MaterialsPerProducerMax", "4");
        });

        Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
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
    [InlineData(2026, 7, 1, 6, 1)] // other joiner codes keep the whole year
    [InlineData(2026, 7, 1, 6, 18)]
    [InlineData(2026, 7, 1, 6, 19)]
    [InlineData(2025, 7, 1, 6)] // code 3 dated before the obligation year: the whole year
    [InlineData(2027, 7, 1, 6)] // and after it
    public void Calculator_ProRatesJoinersOverTheDaysInTheYear(int year, int month, int day, long expected, int code = 3)
    {
        // The obligation year is 2026 unless the joiner is in a leap year's own test.
        var obligationYear = year == 2028 ? 2028 : 2026;
        var submission = new PackagingSubmission(
            Guid.NewGuid(),
            PackagingGenerator.DirectRegistrant,
            [
                new PackagingProducer(
                    Guid.NewGuid(),
                    [new PackagingEvent(code, "Joined", new DateOnly(year, month, day))],
                    [new PackagingMaterial("PL", 10_000)]
                ),
            ]
        );

        var row = LegacyObligationCalculator.Calculate(submission, obligationYear, DateTime.UnixEpoch).Single();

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

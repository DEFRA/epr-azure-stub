namespace EprAzureStub;

public sealed record PackagingSubmission(
    Guid SubmitterOrganisationId,
    string SubmitterType,
    IReadOnlyList<PackagingProducer> Producers
);

public sealed record PackagingProducer(
    Guid ProducerOrganisationId,
    IReadOnlyList<PackagingEvent> Events,
    IReadOnlyList<PackagingMaterial> Materials
);

public sealed record PackagingEvent(int Code, string Action, DateOnly? Date);

public sealed record PackagingMaterial(string MaterialCode, long Kilograms);

public sealed record PackagingResponse(IReadOnlyList<PackagingSubmission> Items);

/// <summary>
/// Generates a packaging year at production size, in the shape of the packaging API's
/// <c>producer-material-totals-by-submitter</c> response. A port of the Submit team's <c>Prd2025</c> generator
/// (waste-submit-stubs <c>ApprovedSubmissionsGenerator</c>): the same year and sizes always give the same data,
/// because the IDs are name-based UUIDs and the random values come from a generator seeded by the year.
/// </summary>
public static class PackagingGenerator
{
    public const string DirectRegistrant = "DirectRegistrant";
    public const string ComplianceScheme = "ComplianceScheme";

    private static readonly string[] Materials = ["AL", "FC", "GL", "PC", "PL", "ST", "WD"];

    // The packaging API's joiner and leaver codes; the calculation keeps only joiners 2 and 3.
    private static readonly int[] JoinerCodes = [1, 2, 3, 7, 9, 15, 17, 18, 19, 20];
    private static readonly int[] LeaverCodes = [4, 5, 6, 8, 10, 11, 12, 13, 14, 16, 21];

    // Added to one material of each changed submitter on a later call: enough to change its figures.
    internal const long ChangeKilograms = 10_000;

    public static List<PackagingSubmission> Generate(int packagingYear, PackagingSizes sizes)
    {
        var random = new Random(packagingYear);
        var obligationYear = packagingYear + 1;
        var daysInYear = DateTime.IsLeapYear(obligationYear) ? 366 : 365;
        var producerIndex = 0;

        PackagingProducer Producer(Guid producerId)
        {
            IReadOnlyList<PackagingEvent> events = random.NextDouble() < sizes.LeaverCodeShare
                ? [JoinedOrLeft(random, obligationYear, daysInYear)]
                : [];

            // An even spread of material counts, and a rotating start, so every material is used.
            var span = sizes.MaterialsPerProducerMax - sizes.MaterialsPerProducerMin + 1;
            var count = sizes.MaterialsPerProducerMin + producerIndex % span;
            var first = producerIndex * 3 % Materials.Length;
            producerIndex++;

            var materials = Enumerable
                .Range(0, count)
                .Select(m => new PackagingMaterial(Materials[(first + m) % Materials.Length], WeightKg(random)))
                .OrderBy(x => x.MaterialCode, StringComparer.Ordinal)
                .ToList();

            return new PackagingProducer(producerId, events, materials);
        }

        var submissions = new List<PackagingSubmission>();
        for (var d = 0; d < sizes.DirectRegistrants; d++)
        {
            var submitterId = Id(packagingYear, $"direct-registrant/{d}");
            var producers = new List<PackagingProducer> { Producer(submitterId) };
            if (random.NextDouble() < sizes.DirectRegistrantSubsidiaryShare)
                producers.Add(Producer(Id(packagingYear, $"direct-registrant/{d}/subsidiary")));

            submissions.Add(new PackagingSubmission(submitterId, DirectRegistrant, producers));
        }

        var schemeSizes = SchemeSizes(sizes);
        for (var s = 0; s < schemeSizes.Count; s++)
        {
            var schemeId = Id(packagingYear, $"compliance-scheme/{s}");
            var producers = Enumerable
                .Range(0, schemeSizes[s])
                .Select(p => Producer(Id(packagingYear, $"compliance-scheme/{s}/producer/{p}")))
                .ToList();
            submissions.Add(new PackagingSubmission(schemeId, ComplianceScheme, producers));
        }

        return Ordered(submissions);
    }

    /// <summary>
    /// The data a later call returns: the previous call's data with the material figures of
    /// <paramref name="changedPercent"/>% of submitters changed and <paramref name="newSubmitters"/> direct
    /// registrants added. Which submitters change depends on the year and the call number only.
    /// </summary>
    public static List<PackagingSubmission> NextCall(
        IReadOnlyList<PackagingSubmission> previous,
        int packagingYear,
        int call,
        int changedPercent,
        int newSubmitters
    )
    {
        // Not HashCode.Combine: its seed changes with each process, and the choice must survive a restart.
        var random = new Random(packagingYear * 10_000 + call);
        var changeCount = (int)Math.Round(previous.Count * changedPercent / 100.0, MidpointRounding.AwayFromZero);
        var changed = Enumerable
            .Range(0, previous.Count)
            .OrderBy(_ => random.Next())
            .Take(changeCount)
            .ToHashSet();

        var next = previous
            .Select((submission, index) => changed.Contains(index) ? Changed(submission) : submission)
            .ToList();

        for (var n = 0; n < newSubmitters; n++)
        {
            var submitterId = Id(packagingYear, $"direct-registrant/call/{call}/{n}");
            next.Add(
                new PackagingSubmission(
                    submitterId,
                    DirectRegistrant,
                    [new PackagingProducer(submitterId, [], [new PackagingMaterial(Materials[n % Materials.Length], WeightKg(random))])]
                )
            );
        }

        return Ordered(next);
    }

    /// <summary>
    /// The largest scheme gets its measured size. The rest are spread evenly from an eighth of their average to just
    /// under twice it, so the overall average matches.
    /// </summary>
    public static IReadOnlyList<int> SchemeSizes(PackagingSizes sizes)
    {
        if (sizes.ComplianceSchemes == 0)
            return [];

        var result = new List<int> { sizes.LargestSchemeProducers };
        var others = sizes.ComplianceSchemes - 1;
        if (others == 0)
            return result;

        var averageOfOthers =
            ((double)sizes.ProducersPerSchemeAverage * sizes.ComplianceSchemes - sizes.LargestSchemeProducers) / others;
        var smallest = Math.Max(1, Math.Round(averageOfOthers / 8));
        var largest = Math.Max(smallest, 2 * averageOfOthers - smallest);

        for (var i = 0; i < others; i++)
        {
            var step = others == 1 ? 0.5 : (double)i / (others - 1);
            result.Add((int)Math.Round(smallest + (largest - smallest) * step));
        }

        return result;
    }

    private static PackagingSubmission Changed(PackagingSubmission submission)
    {
        var producer = submission.Producers[0];
        var material = producer.Materials[0];
        var materials = producer.Materials.ToList();
        materials[0] = material with { Kilograms = material.Kilograms + ChangeKilograms };
        var producers = submission.Producers.ToList();
        producers[0] = producer with { Materials = materials };

        return submission with { Producers = producers };
    }

    // The packaging API orders by submitter, then producer, comparing the IDs as text.
    private static List<PackagingSubmission> Ordered(IEnumerable<PackagingSubmission> submissions) =>
        submissions
            .Select(x => x with
            {
                Producers = x.Producers
                    .OrderBy(p => p.ProducerOrganisationId.ToString(), StringComparer.OrdinalIgnoreCase)
                    .ToList(),
            })
            .OrderBy(x => x.SubmitterOrganisationId.ToString(), StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static Guid Id(int packagingYear, string name) =>
        LoadTestPrnState.DeterministicGuid($"waste-submit-reg-packaging-api/{packagingYear}/{name}");

    /// <summary>Spread over several orders of magnitude, from 500 kg to 5,000 tonnes, as large producers are.</summary>
    private static long WeightKg(Random random) => (long)Math.Round(500 * Math.Pow(10_000, random.NextDouble()));

    private static PackagingEvent JoinedOrLeft(Random random, int year, int daysInYear)
    {
        var date = DateOnly.FromDateTime(new DateTime(year, 1, 1).AddDays(random.Next(1, daysInYear - 1)));

        return random.Next(2) == 0
            ? new PackagingEvent(JoinerCodes[random.Next(JoinerCodes.Length)], "Joined", date)
            : new PackagingEvent(LeaverCodes[random.Next(LeaverCodes.Length)], "Left", date);
    }
}

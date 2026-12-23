namespace EprAzureStub;

/// <summary>One row of the PRN common backend's <c>obligation-calculations</c> response.</summary>
public sealed record LegacyObligationCalculation(
    Guid SubmitterId,
    string SubmitterType,
    Guid OrganisationId,
    int Year,
    string MaterialCode,
    long Tonnage,
    long MaterialObligationValue,
    DateTime CalculatedOn
);

/// <summary>
/// Azure's obligation figures for a submitter, worked out from the generated packaging data, so Waste
/// Obligations' comparison with Azure comes out Matching as it does in production. A copy of Waste Obligations'
/// <c>ObligationCalculator</c> and its targets (<c>ObligationCalculation:Targets</c> in its appsettings.json);
/// change them together.
/// </summary>
public static class LegacyObligationCalculator
{
    private const string Glass = "GL";
    private const string GlassRemelt = "GR";

    private static readonly Dictionary<int, Dictionary<string, decimal>> Targets = new()
    {
        [2025] = Year(0.55m, 0.75m, 0.75m, 0.61m, 0.8m, 0.45m, 0.74m, 0.75m),
        [2026] = Year(0.57m, 0.77m, 0.77m, 0.62m, 0.81m, 0.46m, 0.76m, 0.76m),
        [2027] = Year(0.59m, 0.79m, 0.79m, 0.63m, 0.82m, 0.47m, 0.78m, 0.77m),
        [2028] = Year(0.61m, 0.81m, 0.81m, 0.64m, 0.83m, 0.48m, 0.8m, 0.78m),
        [2029] = Year(0.63m, 0.83m, 0.83m, 0.65m, 0.84m, 0.49m, 0.82m, 0.79m),
        [2030] = Year(0.65m, 0.85m, 0.85m, 0.67m, 0.85m, 0.5m, 0.85m, 0.8m),
    };

    public static bool HasTargets(int obligationYear) => Targets.ContainsKey(obligationYear);

    public static IReadOnlyList<LegacyObligationCalculation> Calculate(
        PackagingSubmission submission,
        int obligationYear,
        DateTime calculatedOn
    )
    {
        var targets = Targets[obligationYear];
        var yearDays = DateTime.IsLeapYear(obligationYear) ? 366 : 365;

        return submission
            .Producers.SelectMany(producer =>
            {
                var fraction = (decimal)DaysObligated(producer, obligationYear, yearDays) / yearDays;

                return producer.Materials.SelectMany(material =>
                    Material(material, targets, fraction)
                        .Select(x => new LegacyObligationCalculation(
                            submission.SubmitterOrganisationId,
                            submission.SubmitterType,
                            producer.ProducerOrganisationId,
                            obligationYear,
                            x.MaterialCode,
                            x.Tonnes,
                            x.Obligation,
                            calculatedOn
                        ))
                );
            })
            .ToList();
    }

    // Only joiner codes 2 and 3 dated in the obligation year shorten the year.
    private static int DaysObligated(PackagingProducer producer, int obligationYear, int yearDays)
    {
        var joined = producer.Events.FirstOrDefault(x =>
            x.Action == "Joined" && x.Code is 2 or 3 && x.Date is { } date && date.Year == obligationYear
        );

        return joined?.Date is { } joinedOn
            ? new DateOnly(obligationYear, 12, 31).DayNumber - joinedOn.DayNumber + 1
            : yearDays;
    }

    private static IEnumerable<(string MaterialCode, long Tonnes, long Obligation)> Material(
        PackagingMaterial material,
        Dictionary<string, decimal> targets,
        decimal fraction
    )
    {
        var tonnes = (long)decimal.Round(material.Kilograms / 1000m, 0, MidpointRounding.AwayFromZero);
        var initialTarget = targets[material.MaterialCode] * tonnes;
        var total = (long)decimal.Ceiling(initialTarget);
        if (material.MaterialCode != Glass)
        {
            yield return (material.MaterialCode, tonnes, (long)decimal.Ceiling(total * fraction));
            yield break;
        }

        var remelt = (long)decimal.Ceiling(initialTarget * targets[GlassRemelt]);
        yield return (Glass, tonnes, (long)decimal.Ceiling((total - remelt) * fraction));
        yield return (GlassRemelt, tonnes, (long)decimal.Ceiling(remelt * fraction));
    }

    private static Dictionary<string, decimal> Year(
        decimal plastic,
        decimal paperCard,
        decimal fibreComposite,
        decimal aluminium,
        decimal steel,
        decimal wood,
        decimal glass,
        decimal glassRemelt
    ) =>
        new()
        {
            ["PL"] = plastic,
            ["PC"] = paperCard,
            ["FC"] = fibreComposite,
            ["AL"] = aluminium,
            ["ST"] = steel,
            ["WD"] = wood,
            [Glass] = glass,
            [GlassRemelt] = glassRemelt,
        };
}

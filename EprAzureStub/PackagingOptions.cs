using System.ComponentModel.DataAnnotations;

namespace EprAzureStub;

/// <summary>
/// The simulated waste-submit-reg-packaging-api full-year route, bound from the <c>Packaging</c> section
/// (<c>Packaging__LatencyMs</c> and so on).
/// </summary>
public sealed record PackagingOptions : IValidatableObject
{
    public const string SectionName = "Packaging";

    // A fixed delay for every call. Unset, each call waits the next of the production times in
    // PackagingState.ProductionLatencyMs, in order.
    [Range(0, 600_000)]
    public int? LatencyMs { get; init; }

    // A fixed delay for every comparison read (GET obligation-calculations). Unset, each read waits the next of the
    // recorded times in PrnComparisonLatency.ReadMs, in order.
    [Range(0, 600_000)]
    public int? ComparisonReadLatencyMs { get; init; }

    // A fixed delay for every comparison result (POST obligationcalculations/cdp). Unset, each result waits the next
    // of the recorded times in PrnComparisonLatency.ResultMs, in order.
    [Range(0, 600_000)]
    public int? ComparisonResultLatencyMs { get; init; }

    // The share of submitters whose material figures change on each call after the first for a year.
    [Range(0, 100)]
    public int ChangedSubmittersPercent { get; init; } = 10;

    // Direct registrants added on each call after the first for a year.
    [Range(0, 1_000)]
    public int NewSubmittersPerCall { get; init; } = 2;

    // A new instance, so binding Packaging__Sizes__* never changes the shared production defaults.
    public PackagingSizes Sizes { get; init; } = new();

    // ValidateDataAnnotations checks only this object's own properties, so the sizes are checked here.
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        Sizes.Validate().Select(result => new ValidationResult(
            $"{nameof(Sizes)}: {result.ErrorMessage}",
            result.MemberNames.Select(name => $"{nameof(Sizes)}.{name}")
        ));
}

/// <summary>
/// The size of a generated year. The defaults are the production counts the Submit team measured in PRD
/// Synapse on 19 November 2026 (<c>Prd2025</c> in waste-submit-stubs).
/// </summary>
public sealed record PackagingSizes
{
    public static readonly PackagingSizes Prd2025 = new();

    [Range(0, 100_000)]
    public int DirectRegistrants { get; init; } = 411;

    [Range(0.0, 1.0)]
    public double DirectRegistrantSubsidiaryShare { get; init; } = 0.11;

    [Range(0, 1_000)]
    public int ComplianceSchemes { get; init; } = 17;

    [Range(1, 100_000)]
    public int LargestSchemeProducers { get; init; } = 2_338;

    [Range(1, 100_000)]
    public int ProducersPerSchemeAverage { get; init; } = 513;

    [Range(1, 7)]
    public int MaterialsPerProducerMin { get; init; } = 1;

    [Range(1, 7)]
    public int MaterialsPerProducerMax { get; init; } = 6;

    [Range(0.0, 1.0)]
    public double LeaverCodeShare { get; init; } = 0.037;

    /// <summary>Each size out of range, and a minimum above the maximum materials a producer.</summary>
    public IEnumerable<ValidationResult> Validate()
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(this, new ValidationContext(this), results, validateAllProperties: true);
        if (MaterialsPerProducerMin > MaterialsPerProducerMax)
            results.Add(
                new ValidationResult(
                    $"{nameof(MaterialsPerProducerMin)} must not be more than {nameof(MaterialsPerProducerMax)}.",
                    [nameof(MaterialsPerProducerMin)]
                )
            );
        return results;
    }
}

/// <summary>
/// Sizes a reset sets for the runs after it (<c>POST /admin/packaging/reset</c>); each one left out keeps the
/// configured size.
/// </summary>
public sealed record PackagingSizesChange(
    int? DirectRegistrants = null,
    double? DirectRegistrantSubsidiaryShare = null,
    int? ComplianceSchemes = null,
    int? LargestSchemeProducers = null,
    int? ProducersPerSchemeAverage = null,
    int? MaterialsPerProducerMin = null,
    int? MaterialsPerProducerMax = null,
    double? LeaverCodeShare = null
)
{
    public PackagingSizes ApplyTo(PackagingSizes sizes) =>
        sizes with
        {
            DirectRegistrants = DirectRegistrants ?? sizes.DirectRegistrants,
            DirectRegistrantSubsidiaryShare = DirectRegistrantSubsidiaryShare ?? sizes.DirectRegistrantSubsidiaryShare,
            ComplianceSchemes = ComplianceSchemes ?? sizes.ComplianceSchemes,
            LargestSchemeProducers = LargestSchemeProducers ?? sizes.LargestSchemeProducers,
            ProducersPerSchemeAverage = ProducersPerSchemeAverage ?? sizes.ProducersPerSchemeAverage,
            MaterialsPerProducerMin = MaterialsPerProducerMin ?? sizes.MaterialsPerProducerMin,
            MaterialsPerProducerMax = MaterialsPerProducerMax ?? sizes.MaterialsPerProducerMax,
            LeaverCodeShare = LeaverCodeShare ?? sizes.LeaverCodeShare,
        };
}

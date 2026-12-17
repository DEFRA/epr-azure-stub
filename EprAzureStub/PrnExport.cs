namespace EprAzureStub;

public static class PrnExport
{
    // Explicit public contract. Never expose an entity property just because it exists.
    private static readonly Dictionary<string, Func<PrnResponse, object?>> Columns = new()
    {
        ["externalId"] = note => note.ExternalId,
        ["prnNumber"] = note => note.PrnNumber,
        ["organisationId"] = note => note.OrganisationId,
        ["organisationName"] = note => note.OrganisationName,
        ["reprocessorExporterAgency"] = note => note.ReprocessorExporterAgency,
        ["prnStatusId"] = note => note.PrnStatusId,
        ["prnStatus"] = note => note.PrnStatus,
        ["tonnageValue"] = note => note.TonnageValue,
        ["materialName"] = note => note.MaterialName,
        ["issuerNotes"] = note => note.IssuerNotes,
        ["prnSignatory"] = note => note.PrnSignatory,
        ["prnSignatoryPosition"] = note => note.PrnSignatoryPosition,
        ["issueDate"] = note => note.IssueDate,
        ["processToBeUsed"] = note => note.ProcessToBeUsed,
        ["decemberWaste"] = note => note.DecemberWaste,
        ["issuedByOrg"] = note => note.IssuedByOrg,
        ["accreditationNumber"] = note => note.AccreditationNumber,
        ["reprocessingSite"] = note => note.ReprocessingSite,
        ["accreditationYear"] = note => note.AccreditationYear,
        ["obligationYear"] = note => note.ObligationYear,
        ["createdOn"] = note => note.CreatedOn,
        ["lastUpdatedDate"] = note => note.LastUpdatedDate,
        ["statusUpdatedOn"] = note => note.StatusUpdatedOn,
        ["isExport"] = note => note.IsExport,
    };

    private static readonly HashSet<string> Sortable =
    [
        "issueDate",
        "prnNumber",
        "tonnageValue",
        "issuedByOrg",
        "organisationName",
        "accreditationNumber",
        "decemberWaste",
        "obligationYear",
        "accreditationYear",
        "createdOn",
        "lastUpdatedDate",
    ];

    public static bool Valid(string[] fields, string? sort = null)
    {
        if (fields.Length == 0 || !fields.All(Columns.ContainsKey) || fields.Distinct().Count() != fields.Length)
            return false;

        if (sort is null)
            return true;

        var seen = new HashSet<string>();
        foreach (var term in sort.Split(','))
        {
            var start = term.IndexOf('[');
            if (start <= 0 || term[start..] is not ("[asc]" or "[desc]") ||
                !Sortable.Contains(term[..start]) || !seen.Add(term[..start]))
                return false;
        }

        return true;
    }

    public static IEnumerable<object?[]> Project(IEnumerable<PrnResponse> notes, string[] fields, string? sort)
    {
        IOrderedEnumerable<PrnResponse>? ordered = null;
        foreach (var term in (sort ?? "issueDate[desc],prnNumber[asc]").Split(','))
        {
            var key = Columns[term[..term.IndexOf('[')]];
            var descending = term.EndsWith("[desc]", StringComparison.Ordinal);
            ordered = ordered is null
                ? (descending ? notes.OrderByDescending(key) : notes.OrderBy(key))
                : (descending ? ordered.ThenByDescending(key) : ordered.ThenBy(key));
        }

        var selectors = fields.Select(field => Columns[field]).ToArray();
        yield return fields;
        foreach (var note in ordered!.ThenBy(note => note.ExternalId))
            yield return selectors.Select(select => select(note)).ToArray();
    }
}

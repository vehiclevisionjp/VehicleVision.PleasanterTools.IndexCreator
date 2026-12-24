namespace VehicleVision.PleasanterTools.IndexCreator;

internal static class BinarySizePlanner
{
    public static IndexSpec Candidate { get; } = new("Binaries", [new("TenantId"), new("Size")], 0);

    public static bool Covers(ExistingIndex existing, IndexSpec desired) =>
        desired.Signature == Candidate.Signature && existing.Table == Candidate.Table &&
        existing.Keys.FirstOrDefault() is { Column: "TenantId", Prefix: 0, Pattern: false } &&
        (existing.Keys.Any(k => k is { Column: "Size", Prefix: 0, Pattern: false }) ||
            existing.IncludedColumns.Contains("Size", StringComparer.Ordinal));
}

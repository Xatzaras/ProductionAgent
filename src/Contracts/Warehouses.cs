namespace ProductionAgent;

public record Warehouse(int Id, string Name);

public static class Warehouses
{
    public const string DefaultIds = "1,4,6,7,8";
    public static readonly IReadOnlyList<Warehouse> All = new List<Warehouse>
    {
        new(1, "ΕΔΡΑ"), new(4, "ΘΕΣΣΑΛΟΝΙΚΗ"), new(6, "ΑΘΗΝΑ"),
        new(7, "ΛΑΓΚΑΔΑΣ"), new(8, "ΜΥΤΙΛΗΝΗ")
    }.AsReadOnly();

    public static Warehouse[] Select(string? configuredIds)
    {
        var ids = (configuredIds ?? DefaultIds).Split(',', StringSplitOptions.TrimEntries).Select(int.Parse).ToHashSet();
        if (ids.Count == 0 || ids.Any(id => !All.Any(w => w.Id == id)))
            throw new ArgumentException("Unknown warehouse in configured IDs.");
        return All.Where(w => ids.Contains(w.Id)).ToArray();
    }
    public static string Label(int id) => All.FirstOrDefault(w => w.Id == id) is { } w ? $"{w.Id} · {w.Name}" : id.ToString();
}

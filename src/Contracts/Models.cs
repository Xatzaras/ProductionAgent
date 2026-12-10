namespace ProductionAgent;

public record QueryScope(DateOnly Date, int StoreId);
public record Job(Guid Id, string Operation, QueryScope Scope, DateTimeOffset ExpiresAt, Guid Lease, SavedQuery? Query = null, string Source = "production");
public record SavedQuery(string Id, string Title, string Sql, string Revision, Dictionary<string,string> Parameters, KnownTable[]? GeneratedSchema = null, bool RequireCompanyScope = true);
public record QueryTable(QueryScope Scope, string QueryId, string Revision, DateTimeOffset RetrievedAt, string[] Columns, string[] Types, List<string?[]> Rows);
public record Stock(string ItemId, string Code, string Description, string Unit, decimal Quantity);
public record Demand(string LineId, string OrderNumber, string ItemId, string Unit, decimal Quantity);
public record Snapshot(QueryScope Scope, string Source, DateTimeOffset RetrievedAt,
    DateTimeOffset? SourceUpdatedAt, bool CoverageReady, string StockMeaning,
    List<Stock> Stocks, List<Demand> Demands, List<string> Warnings);
public record JobResult(Guid Lease, Snapshot? Data, string? Error, QueryTable? Table = null);
public record ChatTurn(string Role, string Text, string? Sql = null, string? Kind = null, int? RowCount = null, string[]? Columns = null, string[]? SampleRows = null);
public record AskRequest(string Question, DateOnly Date, int StoreId, string? Operation, Dictionary<string,string>? Parameters = null, ChatTurn[]? History = null, string Source = "production");
public record CoverageRow(string ItemId, string Code, string Description, string Unit,
    decimal? Stock, decimal? Demand, decimal? Shortage, string Status, string[] Orders);
public record Report(Guid RequestId, string Operation, QueryScope Scope, string Source,
    DateTimeOffset RetrievedAt, DateTimeOffset? SourceUpdatedAt, string Summary,
    bool CoverageReady, List<CoverageRow> Rows, List<string> Warnings, string Router);

public static class DataSources
{
    public const string Production = "production";
    public const string Entersoft = "entersoft";
    public static bool IsValid(string? source) => string.IsNullOrWhiteSpace(source) ||
        string.Equals(source, Production, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(source, Entersoft, StringComparison.OrdinalIgnoreCase);
    public static string Normalize(string? source) =>
        string.Equals(source, Entersoft, StringComparison.OrdinalIgnoreCase) ? Entersoft : Production;
}

public static class Operations
{
    public static bool Valid(string? op) => op is "stock" or "coverage" or "shortages";
}

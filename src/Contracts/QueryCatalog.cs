using System.Security.Cryptography;
using System.Text;

namespace ProductionAgent;

public record QueryDefinition(string Id, string Title, string Summary, string Sql, string Documentation, string Source, string Revision);

public static class QueryCatalog
{
    public static IReadOnlyList<QueryDefinition> All { get; } = Array.AsReadOnly(new[]
    {
        Load("stock", "Stock"), Load("inspect-scopes", "InspectScopes"), Load("schema", "Schema")
    });
    public static QueryDefinition Get(string id) => All.SingleOrDefault(x => x.Id == id)
        ?? throw new ArgumentException("Unknown registered query.", nameof(id));

    private static QueryDefinition Load(string id, string file)
    {
        string Read(string extension)
        {
            using var stream = typeof(QueryCatalog).Assembly.GetManifestResourceStream($"ProductionAgent.Queries.{file}.{extension}")
                ?? throw new InvalidOperationException($"Missing query catalog resource: {file}.{extension}");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd().Trim();
        }
        var sql = Read("sql");
        var doc = Read("md");
        var lines = doc.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
        if (lines.Length < 2 || !lines[0].StartsWith("# ")) throw new InvalidOperationException("Query documentation requires a title and summary.");
        var revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql + "\n" + doc)))[..12];
        return new(id, lines[0][2..], lines[1], sql, doc, $"src/Connector/Queries/{file}.sql + {file}.md", revision);
    }

    public static string AsMarkdown() => "## Κατάλογος queries του connector\n\n" +
        "Περιγράφει τα queries της τρέχουσας έκδοσης εφαρμογής, όχι αρχείο καταγραφής πραγματικών εκτελέσεων. Δεν περιλαμβάνει αποτελέσματα βάσης. Απαιτείται ίδια έκδοση server και connector.\n\n" +
        string.Join("\n\n", All.Select(x => $"### Query {x.Id}\nΠηγή: {x.Source}\nΈκδοση: {x.Revision}\n\n{x.Documentation}\n\n```sql\n{x.Sql}\n```"));
}

using System.Security.Cryptography;
using System.Text;
using ProductionAgent;

namespace ProductionAgent.Server;

public record DocumentCode(string Code, string Abbreviation, string Description, int StoreId, string StoreName);
public record KnowledgeSnapshot(string Source, string Revision, string Markdown, Warehouse[] Stores, DocumentCode[] Documents);

public sealed class CompanyKnowledge(IWebHostEnvironment environment, KnowledgeLibrary library)
{
    public const string RelativePath = "knowledge/company-knowledge.md";

    // Read a fresh, validated snapshot for each question. No silent stale cache or fallback.
    public async Task<KnowledgeSnapshot> Read(CancellationToken ct = default)
    {
        var path = Path.Combine(environment.ContentRootPath, "knowledge", "company-knowledge.md");
        var companyText = await File.ReadAllTextAsync(path, Encoding.UTF8, ct);
        var baseline = Parse(companyText);
        var additions = await library.Read(ct);
        var combined = companyText + "\n\n" + QueryCatalog.AsMarkdown() + "\n\n" + additions.Markdown;
        return baseline with
        {
            Markdown = combined,
            Revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(combined)))[..12],
            Source = RelativePath + " + src/Connector/Queries/*.sql, *.md + user-knowledge.md (" + additions.Revision + ")"
        };
    }

    public async Task<KnowledgeSnapshot> ReadCore(CancellationToken ct = default) => Parse(await File.ReadAllTextAsync(Path.Combine(environment.ContentRootPath,"knowledge","company-knowledge.md"),ct));

    public static KnowledgeSnapshot Parse(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            throw new InvalidDataException("Missing or oversized company knowledge.");
        var documents = new List<DocumentCode>();
        var stores = new List<Warehouse>();
        var section = "";
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("## ")) { section = line[3..].Trim(); continue; }
            if (!line.StartsWith('|') || section is not ("Αποθηκευτικοί χώροι" or "Κωδικοί παραστατικών")) continue;
            var cells = line.Trim('|').Split('|').Select(x => x.Trim()).ToArray();
            if (cells[0] == "Κωδικός" || cells.All(x => x.Length > 0 && x.All(c => c is '-' or ':'))) continue;
            if (!int.TryParse(cells[0], out var code) || code <= 0) throw new InvalidDataException("Invalid knowledge code.");
            if (section == "Αποθηκευτικοί χώροι")
            {
                if (cells.Length != 2 || !Warehouses.All.Any(w => w.Id == code && w.Name == cells[1]))
                    throw new InvalidDataException("Knowledge warehouse differs from application catalog.");
                stores.Add(new(code, cells[1]));
            }
            else
            {
                if (cells.Length != 4 || cells.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("Invalid document table row.");
                var store = Warehouses.All.SingleOrDefault(w => w.Name == cells[3])
                    ?? throw new InvalidDataException("Unknown warehouse in document mapping.");
                documents.Add(new(cells[0], cells[1], cells[2], store.Id, store.Name));
            }
        }
        if (stores.Count != Warehouses.All.Count || stores.Select(x => x.Id).Distinct().Count() != stores.Count ||
            documents.Count == 0 || documents.Select(x => x.Code).Distinct().Count() != documents.Count)
            throw new InvalidDataException("Missing or duplicate company knowledge records.");
        var revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(markdown)))[..12];
        return new(RelativePath, revision, markdown, stores.ToArray(), documents.ToArray());
    }
}

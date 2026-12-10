using System.Security.Cryptography;
using System.Text;
using ProductionAgent;

namespace ProductionAgent.Server;

/// <summary>
/// Provides isolated schema catalog, user knowledge library, and baseline context
/// per ERP source ("production" vs "entersoft").
/// </summary>
public sealed class SourceRegistry
{
    public sealed record Context(string Source, SchemaCatalog Schema, KnowledgeLibrary Library, CompanyKnowledge? Company);

    private const string EntersoftCoreMarkdown = """
        # Entersoft ERP · Βάση γνώσης

        Αυτός ο χώρος αφορά αποκλειστικά ερωτήματα, σχήμα βάσης και αποθηκευμένες γνώσεις για το **Entersoft ERP** (ξεχωριστό από το σύστημα παραγωγής `OdyKasidis24_db`).
        Χρησιμοποιείτε μόνο τους πίνακες, views, στήλες και σχέσεις που περιλαμβάνονται στο συγχρονισμένο σχήμα του Entersoft ERP.
        """;

    private readonly Context production;
    private readonly Context entersoft;

    public SourceRegistry(
        IWebHostEnvironment environment,
        IConfiguration configuration,
        SchemaCatalog productionSchema,
        KnowledgeLibrary productionLibrary,
        CompanyKnowledge companyKnowledge)
    {
        var baseDir = Path.GetFullPath(configuration["Knowledge:Directory"] ??
            Path.Combine(environment.ContentRootPath, "App_Data", "knowledge"));
        production = new(DataSources.Production, productionSchema, productionLibrary, companyKnowledge);
        entersoft = new(
            DataSources.Entersoft,
            new SchemaCatalog(environment, configuration, DataSources.Entersoft),
            new KnowledgeLibrary(environment, configuration, Path.Combine(baseDir, "entersoft", "knowledge"), SavedQueryPolicy.DatabaseName),
            null);
    }

    public Context Get(string? source) =>
        DataSources.Normalize(source) == DataSources.Entersoft ? entersoft : production;

    public async Task<KnowledgeSnapshot> ReadCore(string? source, CancellationToken ct = default)
    {
        var ctx = Get(source);
        if (ctx.Company is not null) return await ctx.Company.ReadCore(ct);
        var rev = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(EntersoftCoreMarkdown)))[..12];
        return new("entersoft-core", rev, EntersoftCoreMarkdown, [], []);
    }

    public async Task<KnowledgeSnapshot> ReadCombined(string? source, CancellationToken ct = default)
    {
        var ctx = Get(source);
        if (ctx.Company is not null) return await ctx.Company.Read(ct);
        var additions = await ctx.Library.Read(ct);
        var combined = EntersoftCoreMarkdown + "\n\n" + additions.Markdown;
        var rev = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(combined)))[..12];
        return new($"entersoft-core + user-knowledge.md ({additions.Revision})", rev, combined, [], []);
    }
}

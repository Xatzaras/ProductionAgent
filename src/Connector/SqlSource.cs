using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using ProductionAgent;

namespace ProductionAgent.Connector;

internal sealed class ConnectorRuleException(string message, string code) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

public static class SqlSource
{
    public static async Task<QueryTable> ReadQuery(IConfiguration config, Job job, CancellationToken ct)
    {
        var isEntersoft = DataSources.Normalize(job.Source) == DataSources.Entersoft;
        var connKey = isEntersoft ? "EntersoftSql:ConnectionString" : "Sql:ConnectionString";
        if (isEntersoft)
        {
            if (string.IsNullOrWhiteSpace(config[connKey]))
                throw new ArgumentException("Δεν έχουν ρυθμιστεί τα στοιχεία σύνδεσης για το Entersoft ERP.");
        }
        else
        {
            ValidateConfiguration(config);
        }
        var query=job.Query ?? throw new ArgumentException("Missing query.");
        var connString = config[connKey]!;
        var connectedDatabase = new SqlConnectionStringBuilder(connString).InitialCatalog;
        SavedQueryPolicy.ValidateValues(query.Sql,query.Parameters,connectedDatabase);
        if(query.GeneratedSchema is not null) GeneratedQueryPolicy.Prepare(query.Sql,query.GeneratedSchema,query.Parameters,connectedDatabase,requireCompanyScope:!isEntersoft && query.RequireCompanyScope);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        ct=deadline.Token;
        var settings=new SqlConnectionStringBuilder(connString) { ApplicationName="ProductionAgentSavedQuery", ConnectTimeout=8, ApplicationIntent=ApplicationIntent.ReadOnly };
        await using var connection=new SqlConnection(settings.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command=connection.CreateCommand();
        command.CommandText=query.Sql; command.CommandTimeout=20;
        foreach(var name in SavedQueryPolicy.Validate(query.Sql,connectedDatabase))
        {
            object value; SqlDbType type;
            switch(name.ToLowerInvariant())
            {
                case "@date": case "@from": value=job.Scope.Date.ToDateTime(TimeOnly.MinValue);type=SqlDbType.DateTime2;break;
                case "@to": value=job.Scope.Date.AddDays(1).ToDateTime(TimeOnly.MinValue);type=SqlDbType.DateTime2;break;
                case "@storeid": value=job.Scope.StoreId;type=SqlDbType.Int;break;
                case "@companyid": value=config.GetValue<int>("Sql:CompanyId");type=SqlDbType.Int;break;
                case "@fiscalyearid": value=config.GetValue<int>("Sql:FiscalYearId");type=SqlDbType.Int;break;
                default: value=query.Parameters.First(kv=>kv.Key.Equals(name,StringComparison.OrdinalIgnoreCase)).Value;type=SqlDbType.NVarChar;break;
            }
            command.Parameters.Add(name,type,type==SqlDbType.NVarChar?4000:0).Value=value;
        }
        await using var reader=await command.ExecuteReaderAsync(ct);
        if(reader.FieldCount <1 || reader.FieldCount > SavedQueryPolicy.MaxColumns) throw new ConnectorRuleException($"Το αποτέλεσμα έχει μη υποστηριζόμενο πλήθος στηλών ({reader.FieldCount}· επιτρέπονται 1–{SavedQueryPolicy.MaxColumns}).","UnsupportedWidth");
        var columns=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();
        var types=Enumerable.Range(0,reader.FieldCount).Select(reader.GetDataTypeName).ToArray();
        var rows=new List<string?[]>();var size=0;
        while(await reader.ReadAsync(ct))
        {
            if(rows.Count>=SavedQueryPolicy.MaxRows) throw new ConnectorRuleException($"Το αποτέλεσμα ξεπέρασε το όριο των {SavedQueryPolicy.MaxRows:N0} γραμμών. Περιορίστε το ερώτημα (π.χ. ημερομηνία, ομαδοποίηση/DISTINCT ή TOP).","TooManyRows");
            var row=new string?[reader.FieldCount];
            for(var i=0;i<row.Length;i++)
            {
                var value=reader.GetValue(i);
                row[i]=value switch { DBNull=>null, byte[]=>throw new ConnectorRuleException($"Η στήλη «{columns[i]}» είναι δυαδικού τύπου ({types[i]}) και δεν υποστηρίζεται. Αφαιρέστε την από το SELECT.","BinaryColumn"), DateTime d=>d.ToString("O"), DateTimeOffset d=>d.ToString("O"), _=>Convert.ToString(value,CultureInfo.InvariantCulture) };
                size+=row[i]?.Length ?? 0;
                if(size>SavedQueryPolicy.MaxResultChars) throw new ConnectorRuleException($"Το αποτέλεσμα ξεπέρασε το όριο των {SavedQueryPolicy.MaxResultChars:N0} χαρακτήρων. Επιλέξτε λιγότερες στήλες ή πιο στενό φίλτρο.","TextLimitExceeded");
            }
            rows.Add(row);
        }
        if(await reader.NextResultAsync(ct)) throw new ConnectorRuleException("Υποστηρίζεται μόνο ένα σύνολο αποτελεσμάτων ανά ερώτημα.","MultipleResults");
        return new(job.Scope,query.Id,query.Revision,DateTimeOffset.UtcNow,columns,types,rows);
    }
    public record SqlScope(int CompanyId, int FiscalYearId, long DocumentCount, DateTime FirstDocument, DateTime LastDocument);

    public static async Task<List<SqlScope>> Inspect(IConfiguration config, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(config["Sql:ConnectionString"])) throw new InvalidOperationException("SQL connection is required.");
        var settings = new SqlConnectionStringBuilder(config["Sql:ConnectionString"])
        { ApplicationName = "ProductionAgentSetup", ConnectTimeout = 8, ApplicationIntent = ApplicationIntent.ReadOnly };
        await using var connection = new SqlConnection(settings.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 20;
        command.CommandText = QueryCatalog.Get("inspect-scopes").Sql;
        var scopes = new List<SqlScope>();
        await using var rows = await command.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct))
            scopes.Add(new(Convert.ToInt32(rows.GetValue(0)), Convert.ToInt32(rows.GetValue(1)),
                rows.GetInt64(2), rows.GetDateTime(3), rows.GetDateTime(4)));
        if (scopes.Count > 100) throw new InvalidOperationException("Too many company/year combinations; narrow setup query.");
        return scopes;
    }

    public static void ValidateConfiguration(IConfiguration config)
    {
        if (string.IsNullOrWhiteSpace(config["Sql:ConnectionString"]) || config.GetValue<int>("Sql:CompanyId") <= 0 || config.GetValue<int>("Sql:FiscalYearId") <= 0)
            throw new InvalidOperationException("Sql mode requires connection string, CompanyId and FiscalYearId.");
    }

    public static async Task<Snapshot> Read(IConfiguration config, QueryScope scope, CancellationToken ct)
    {
        ValidateConfiguration(config);
        var settings = new SqlConnectionStringBuilder(config["Sql:ConnectionString"])
        {
            ApplicationName = "ProductionAgentConnector", ConnectTimeout = 8,
            // ReadOnly expresses intent; actual protection MUST come from database permissions.
            ApplicationIntent = ApplicationIntent.ReadOnly
        };
        await using var connection = new SqlConnection(settings.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = QueryCatalog.Get("stock").Sql;
        command.CommandTimeout = 20;
        command.Parameters.Add("@From", SqlDbType.DateTime2).Value = scope.Date.ToDateTime(TimeOnly.MinValue);
        command.Parameters.Add("@To", SqlDbType.DateTime2).Value = scope.Date.AddDays(1).ToDateTime(TimeOnly.MinValue);
        command.Parameters.Add("@StoreId", SqlDbType.Int).Value = scope.StoreId;
        command.Parameters.Add("@CompanyId", SqlDbType.Int).Value = config.GetValue<int>("Sql:CompanyId");
        command.Parameters.Add("@FiscalYearId", SqlDbType.Int).Value = config.GetValue<int>("Sql:FiscalYearId");
        var stocks = new List<Stock>();
        await using var rows = await command.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct))
        {
            if (stocks.Count >= 10000) throw new InvalidOperationException("Too many stock rows; result would be incomplete.");
            string Value(int ordinal) => Convert.ToString(rows.GetValue(ordinal), CultureInfo.InvariantCulture)?.Trim() ?? "";
            if (rows.IsDBNull(3)) throw new InvalidOperationException("Missing counting unit.");
            stocks.Add(new(Value(0), Value(1), Value(2), "ΜΜ#" + Value(3), Convert.ToDecimal(rows.GetValue(4), CultureInfo.InvariantCulture)));
        }
        return new(scope, "SQL / ERP", DateTimeOffset.UtcNow, null, false,
            "Λογιστικό υπόλοιπο εισαγωγών μείον εξαγωγών της ρυθμισμένης οικονομικής χρήσης, για είδη παραστατικών ενότητας 19 της επιλεγμένης ημερομηνίας.", stocks, [],
            ["Δεν έχουν επιβεβαιωθεί εκκρεμείς ποσότητες, ακυρώσεις, κλεισμένες παραγγελίες, ημερομηνίες παράδοσης ή δεσμεύσεις. Δεν εξάγεται συμπέρασμα επάρκειας.",
             "Η ημερομηνία φιλτράρει το BZDATE των παραστατικών, όχι το υπόλοιπο αποθήκης. Το απόθεμα δεν είναι ιστορικό στιγμιότυπο εκείνης της ημερομηνίας.",
             "Τα φίλτρα μεγέθους και χρώματος παραμένουν 0, όπως στο αρχικό query. Οι μονάδες εμφανίζονται ως αναγνωριστικά και δεν μετατρέπονται.",
             $"Εταιρεία ID {config.GetValue<int>("Sql:CompanyId")}, οικονομική χρήση ID {config.GetValue<int>("Sql:FiscalYearId")}. Το όνομα της βάσης δεν ορίζει αυτόματα την οικονομική χρήση."]);
    }
}

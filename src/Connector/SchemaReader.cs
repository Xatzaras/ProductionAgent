using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using ProductionAgent;

namespace ProductionAgent.Connector;
public static class SchemaReader
{
    public static async Task<DatabaseSchema> Read(IConfiguration config,CancellationToken ct,string connectionKey="Sql:ConnectionString")
    {
        var connString=config[connectionKey];
        if(string.IsNullOrWhiteSpace(connString)) throw new InvalidOperationException($"Missing connection string for {connectionKey}.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(90));ct=timeout.Token;
        var settings=new SqlConnectionStringBuilder(connString){ConnectTimeout=8,ApplicationIntent=ApplicationIntent.ReadOnly,ApplicationName="ProductionAgentSchema"};
        await using var connection=new SqlConnection(settings.ConnectionString);await connection.OpenAsync(ct);
        await using var command=connection.CreateCommand();command.CommandText=QueryCatalog.Get("schema").Sql;command.CommandTimeout=60;
        await using var rows=await command.ExecuteReaderAsync(ct);
        if(!await rows.ReadAsync(ct))throw new InvalidOperationException("Missing database identity.");
        var database=rows.GetString(0);var full=!rows.IsDBNull(1)&&Convert.ToInt32(rows.GetValue(1))==1;
        if(!full)throw new InvalidOperationException("VIEW DEFINITION is required for complete metadata.");
        var objects=new Dictionary<(string,string),SchemaObject>();
        if(!await rows.NextResultAsync(ct))throw new InvalidOperationException();
        while(await rows.ReadAsync(ct)) {var item=new SchemaObject(rows.GetString(0),rows.GetString(1),rows.GetString(2).Trim()=="V"?"VIEW":"TABLE",rows.IsDBNull(3)?"":rows.GetString(3),[],rows.IsDBNull(4)?null:rows.GetString(4));objects.Add((item.Schema,item.Name),item);}
        var columns=new Dictionary<(string,string),List<SchemaColumn>>();
        if(!await rows.NextResultAsync(ct))throw new InvalidOperationException();
        while(await rows.ReadAsync(ct)) {var key=(rows.GetString(0),rows.GetString(1));if(!columns.TryGetValue(key,out var list))columns[key]=list=[];list.Add(new(rows.GetString(2),rows.GetString(3),rows.GetBoolean(4),Convert.ToInt32(rows.GetValue(5)),rows.IsDBNull(6)?"":rows.GetString(6)));}
        var relations=new List<SchemaRelation>();
        if(!await rows.NextResultAsync(ct))throw new InvalidOperationException();
        while(await rows.ReadAsync(ct))relations.Add(new(rows.GetString(0),rows.GetString(1),rows.GetString(2),rows.GetString(3),rows.GetString(4),rows.GetString(5),rows.GetString(6),rows.GetInt32(7)));
        var allObjects=objects.Select(k=>k.Value with {Columns=columns.GetValueOrDefault(k.Key)?.ToArray() ?? []}).ToArray();
        var result=allObjects.Where(o=>o.Columns.Length>0).ToArray();
        if(result.Length==0)throw new InvalidOperationException("Incomplete schema.");
        var warnings=new List<string>();
        var skipped=allObjects.Length-result.Length;
        if(skipped>0)warnings.Add($"{skipped} αντικείμενα χωρίς διαθέσιμες στήλες (π.χ. μη έγκυρα views) παραλείφθηκαν κατά τον συγχρονισμό.");
        var missing=result.Count(o=>o.Kind=="VIEW" && o.Definition is null);
        if(missing>0)warnings.Add($"{missing} views έχουν διαθέσιμες στήλες αλλά μη διαθέσιμο SQL ορισμό (κρυπτογράφηση ή δικαιώματα).");
        if(relations.Count==0)warnings.Add("Δεν βρέθηκαν δηλωμένα foreign keys. Οι επιχειρησιακές σχέσεις χρειάζονται τεκμηρίωση.");
        return new(database,DateTimeOffset.UtcNow,full,result,relations.ToArray(),warnings.ToArray());
    }
}

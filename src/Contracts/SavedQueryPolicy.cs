using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace ProductionAgent;

public static class SavedQueryPolicy
{
    public const string DatabaseName = "OdyKasidis24_db";
    public const int MaxColumns = 256;
    public const int MaxRows = 10_000;
    public const int MaxResultChars = 2_000_000;
    public static readonly string[] Reserved = ["@Date", "@From", "@To", "@StoreId", "@CompanyId", "@FiscalYearId"];
    public static string[] Validate(string sql, string allowedDatabase = DatabaseName)
    {
        if (string.IsNullOrWhiteSpace(sql) || sql.Length > 10000) throw new ArgumentException("Το SQL πρέπει να περιέχει έως 10.000 χαρακτήρες.");
        var fragment = new TSql160Parser(true).Parse(new StringReader(sql), out var errors);
        if (errors.Count != 0) throw new ArgumentException($"Μη έγκυρο SQL, γραμμή {errors[0].Line}, στήλη {errors[0].Column}.");
        if (fragment is not TSqlScript script || script.Batches.Count != 1 || script.Batches[0].Statements.Count != 1 || script.Batches[0].Statements[0] is not SelectStatement)
            throw new ArgumentException("Υποστηρίζεται ένα SELECT (και WITH/CTE) ανά query.");
        var visitor = new ReadVisitor(allowedDatabase); fragment.Accept(visitor);
        if (visitor.OtherDatabase) throw new ArgumentException("Το query αναφέρεται σε διαφορετική βάση ή server. Χρησιμοποιήστε [dbo].[Πίνακας] ή τη βάση της σύνδεσης του connector.");
        if (visitor.Invalid) throw new ArgumentException("Το query περιέχει μη υποστηριζόμενη ενέργεια ή πρόσβαση εκτός της τοπικής βάσης. Απαιτείται SELECT χωρίς INTO, αναθέσεις, εξωτερικές πηγές ή custom functions.");
        if(visitor.Parameters.Count > 20) throw new ArgumentException("Υποστηρίζονται έως 20 παράμετροι.");
        return visitor.Parameters.OrderBy(x=>x, StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public static void ValidateValues(string sql, Dictionary<string,string> values, string allowedDatabase = DatabaseName)
    {
        var required = Validate(sql, allowedDatabase).Where(p=>!Reserved.Contains(p,StringComparer.OrdinalIgnoreCase)).ToArray();
        var lookup = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var kv in values)
            if(!lookup.TryAdd(kv.Key,kv.Value))
                throw new ArgumentException($"Διπλή παράμετρος query: {kv.Key}.");
        var missing = required.Where(p=>!lookup.ContainsKey(p)).ToArray();
        var extra = lookup.Keys.Where(k=>!required.Contains(k,StringComparer.OrdinalIgnoreCase)).ToArray();
        if (missing.Length > 0 || extra.Length > 0 || lookup.Any(p=>p.Value is null || p.Value.Length > 4000))
        {
            var details = new List<string>();
            if(missing.Length > 0) details.Add("λείπουν: " + string.Join(", ", missing));
            if(extra.Length > 0) details.Add("μη αναμενόμενες: " + string.Join(", ", extra));
            var suffix = details.Count > 0 ? $" ({string.Join(" · ", details)})" : "";
            throw new ArgumentException("Συμπληρώστε ακριβώς τις παραμέτρους του query (έως 4.000 χαρακτήρες ανά τιμή)." + suffix);
        }
    }
    private sealed class ReadVisitor(string allowedDatabase) : TSqlFragmentVisitor
    {
        public bool Invalid;
        public bool OtherDatabase;
        public HashSet<string> Parameters = new(StringComparer.OrdinalIgnoreCase);
        public override void Visit(TSqlFragment node)
        {
            var name=node.GetType().Name;
            if(name.StartsWith("Open",StringComparison.Ordinal) || name.Contains("AdHoc") || name.Contains("Bulk") || name is "NextValueForExpression" or "SelectSetVariable" or "SchemaObjectFunctionTableReference" or "OdbcFunctionCall") Invalid=true;
        }
        public override void ExplicitVisit(SelectStatement node) { if(node.Into is not null) Invalid=true; base.ExplicitVisit(node); }
        public override void ExplicitVisit(SchemaObjectName node) { if(node.ServerIdentifier is not null || (node.DatabaseIdentifier is not null && !string.Equals(node.DatabaseIdentifier.Value,allowedDatabase,StringComparison.OrdinalIgnoreCase))) OtherDatabase=true; base.ExplicitVisit(node); }
        public override void ExplicitVisit(FunctionCall node) { if(node.CallTarget is not null) Invalid=true; base.ExplicitVisit(node); }
        public override void ExplicitVisit(VariableReference node) { Parameters.Add(node.Name); base.ExplicitVisit(node); }
    }
}

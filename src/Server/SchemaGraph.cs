using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace ProductionAgent.Server;

public record InferredJoinEdge(string ChildSchema, string ChildTable, string ChildColumn, string ParentSchema, string ParentTable, string ParentColumn, string Source);

public sealed class SchemaGraph
{
    public IReadOnlyList<InferredJoinEdge> ViewJoins { get; }
    public IReadOnlyList<InferredJoinEdge> SuggestedJoins { get; }

    private SchemaGraph(IReadOnlyList<InferredJoinEdge> viewJoins, IReadOnlyList<InferredJoinEdge> suggestedJoins)
    {
        ViewJoins = viewJoins;
        SuggestedJoins = suggestedJoins;
    }

    public static SchemaGraph Build(DatabaseSchema schema)
    {
        var byKey = schema.Objects.ToDictionary(o => o.Schema + "." + o.Name, StringComparer.OrdinalIgnoreCase);
        var byName = schema.Objects
            .GroupBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(o => o.Kind == "TABLE" ? 0 : 1).First(), StringComparer.OrdinalIgnoreCase);

        var declaredSet = schema.Relations
            .Select(r => EdgeKey(r.ChildSchema, r.ChildTable, r.ChildColumn, r.ParentSchema, r.ParentTable, r.ParentColumn))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var viewJoins = ExtractViewJoins(schema, byKey, byName, declaredSet);
        var knownViewSet = viewJoins
            .Select(e => EdgeKey(e.ChildSchema, e.ChildTable, e.ChildColumn, e.ParentSchema, e.ParentTable, e.ParentColumn))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var suggestedJoins = InferKeyJoins(schema, byKey, byName, declaredSet, knownViewSet);
        return new SchemaGraph(viewJoins, suggestedJoins);
    }

    private static List<InferredJoinEdge> ExtractViewJoins(
        DatabaseSchema schema,
        Dictionary<string, SchemaObject> byKey,
        Dictionary<string, SchemaObject> byName,
        HashSet<string> declaredSet)
    {
        var result = new List<InferredJoinEdge>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parser = new TSql160Parser(true);

        foreach (var view in schema.Objects.Where(o => o.Kind == "VIEW" && !string.IsNullOrWhiteSpace(o.Definition)))
        {
            var fragment = parser.Parse(new StringReader(view.Definition!), out var errors);
            if (errors.Count != 0) continue;

            var collector = new ViewJoinCollector();
            fragment.Accept(collector);
            if (collector.Joins.Count == 0 || collector.Tables.Count == 0) continue;

            var aliases = new Dictionary<string, SchemaObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var tbl in collector.Tables)
            {
                var tSchema = tbl.SchemaObject.SchemaIdentifier?.Value ?? "dbo";
                var tName = tbl.SchemaObject.BaseIdentifier.Value;
                if (!byKey.TryGetValue(tSchema + "." + tName, out var obj) && !byName.TryGetValue(tName, out obj))
                    continue;
                var refName = tbl.Alias?.Value ?? tName;
                aliases.TryAdd(refName, obj);
                if (tbl.Alias is null) aliases.TryAdd(tName, obj);
            }

            foreach (var join in collector.Joins)
            {
                foreach (var (left, right) in ExtractEqualityColumns(join.SearchCondition))
                {
                    var a = Resolve(left, aliases);
                    var b = Resolve(right, aliases);
                    if (a is null || b is null || a.Value.Obj == b.Value.Obj) continue;
                    var leftObj = a.Value.Obj;
                    var rightObj = b.Value.Obj;
                    var leftCol = a.Value.Col;
                    var rightCol = b.Value.Col;
                    if (!HasColumn(leftObj, leftCol) || !HasColumn(rightObj, rightCol)) continue;

                    var leftIsPk = leftObj.Columns.Any(c => c.Name.Equals(leftCol, StringComparison.OrdinalIgnoreCase) && c.PrimaryKeyOrdinal > 0);
                    var rightIsPk = rightObj.Columns.Any(c => c.Name.Equals(rightCol, StringComparison.OrdinalIgnoreCase) && c.PrimaryKeyOrdinal > 0);
                    if (leftIsPk && !rightIsPk)
                    {
                        (leftObj, rightObj) = (rightObj, leftObj);
                        (leftCol, rightCol) = (rightCol, leftCol);
                    }

                    var key = EdgeKey(leftObj.Schema, leftObj.Name, leftCol, rightObj.Schema, rightObj.Name, rightCol);
                    if (declaredSet.Contains(key) || !seen.Add(key)) continue;
                    result.Add(new InferredJoinEdge(leftObj.Schema, leftObj.Name, leftCol, rightObj.Schema, rightObj.Name, rightCol, view.Name));
                }
            }
        }
        return result;
    }

    private static List<InferredJoinEdge> InferKeyJoins(
        DatabaseSchema schema,
        Dictionary<string, SchemaObject> byKey,
        Dictionary<string, SchemaObject> byName,
        HashSet<string> declaredSet,
        HashSet<string> knownViewSet)
    {
        var result = new List<InferredJoinEdge>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Learn dominant parent targets for recurring ERP foreign-key column names (e.g. BZITEMID -> COMITEMS.BZID).
        var columnTargets = schema.Relations
            .Where(r => !r.ChildColumn.Equals("BZCOMPID", StringComparison.OrdinalIgnoreCase) &&
                        !r.ChildColumn.Equals("BZFYEARID", StringComparison.OrdinalIgnoreCase) &&
                        !r.ChildColumn.Equals("BZBRAID", StringComparison.OrdinalIgnoreCase))
            .GroupBy(r => r.ChildColumn, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(r => (r.ParentSchema, r.ParentTable, r.ParentColumn))
                      .OrderByDescending(p => p.Count())
                      .Select(p => (p.Key, Count: p.Count()))
                      .ToArray(),
                StringComparer.OrdinalIgnoreCase);

        // Map single-column primary key tables (e.g. PRDTRADES.BZID, PRDTRADESSTATUS.BZCODEID).
        var singlePkTables = new Dictionary<string, (SchemaObject Table, string PkColumn)>(StringComparer.OrdinalIgnoreCase);
        foreach (var obj in schema.Objects.Where(o => o.Kind == "TABLE"))
        {
            var pkCols = obj.Columns.Where(c => c.PrimaryKeyOrdinal > 0).ToArray();
            if (pkCols.Length == 1)
                singlePkTables.TryAdd(obj.Name, (obj, pkCols[0].Name));
        }

        var codeTargets = new Dictionary<string, (string Table, string Col)>(StringComparer.OrdinalIgnoreCase)
        {
            ["BZITEMCODE"] = ("COMITEMS", "BZCODE"),
            ["BZTRADERCODE"] = ("COMCUSTOMER", "BZCODE")
        };

        void TryAdd(SchemaObject child, string childCol, SchemaObject parent, string parentCol, string source)
        {
            if (child == parent) return;
            if (!HasColumn(parent, parentCol)) return;
            var key = EdgeKey(child.Schema, child.Name, childCol, parent.Schema, parent.Name, parentCol);
            if (declaredSet.Contains(key) || knownViewSet.Contains(key) || !seen.Add(key)) return;
            result.Add(new InferredJoinEdge(child.Schema, child.Name, childCol, parent.Schema, parent.Name, parentCol, source));
        }

        foreach (var obj in schema.Objects)
        {
            var objPkCols = obj.Columns.Where(c => c.PrimaryKeyOrdinal > 0).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var col in obj.Columns)
            {
                if (obj.Kind == "TABLE" && objPkCols.Contains(col.Name)) continue;
                if (col.Name.Equals("BZID", StringComparison.OrdinalIgnoreCase) ||
                    col.Name.Equals("GID", StringComparison.OrdinalIgnoreCase) ||
                    col.Name.Equals("BZCODEID", StringComparison.OrdinalIgnoreCase) ||
                    col.Name.Equals("BZCOMPID", StringComparison.OrdinalIgnoreCase) ||
                    col.Name.Equals("BZFYEARID", StringComparison.OrdinalIgnoreCase) ||
                    col.Name.Equals("BZINSUSERID", StringComparison.OrdinalIgnoreCase) ||
                    col.Name.Equals("BZMODUSERID", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (codeTargets.TryGetValue(col.Name, out var codeTarget) && byName.TryGetValue(codeTarget.Table, out var codeParent))
                {
                    TryAdd(obj, col.Name, codeParent, codeTarget.Col, "αντιστοίχιση κωδικού");
                    continue;
                }

                // Match Entersoft <Name>GID or f<Name>GID against single-PK tables (e.g. fItemGID -> ESFIItem.GID).
                if (col.Name.EndsWith("GID", StringComparison.OrdinalIgnoreCase) && col.Name.Length > 4)
                {
                    var rawStem = col.Name[..^3];
                    var candidatesGid = rawStem.StartsWith("f", StringComparison.OrdinalIgnoreCase) && rawStem.Length > 3
                        ? new[] { rawStem[1..], rawStem }
                        : new[] { rawStem };
                    var matchedGid = false;
                    foreach (var s in candidatesGid)
                    {
                        if (s.Length < 3) continue;
                        foreach (var candidateName in new[] { s, "ESFI" + s, "ESGO" + s, "ES" + s })
                        {
                            if (singlePkTables.TryGetValue(candidateName, out var esPk))
                            {
                                TryAdd(obj, col.Name, esPk.Table, esPk.PkColumn, "αντιστοίχιση Entersoft GID");
                                matchedGid = true;
                                break;
                            }
                        }
                        if (matchedGid) break;
                        if (s.Length >= 4)
                        {
                            var suffixMatches = singlePkTables.Values
                                .Where(x => x.PkColumn.Equals("GID", StringComparison.OrdinalIgnoreCase) &&
                                            x.Table.Name.EndsWith(s, StringComparison.OrdinalIgnoreCase))
                                .ToArray();
                            if (suffixMatches.Length == 1)
                            {
                                TryAdd(obj, col.Name, suffixMatches[0].Table, suffixMatches[0].PkColumn, "αντιστοίχιση Entersoft GID");
                                matchedGid = true;
                                break;
                            }
                        }
                    }
                    if (matchedGid) continue;
                }

                // Match BZ<TableName>ID or <TableName>ID against single-PK tables (e.g. BZPRDTRADESID -> PRDTRADES.BZID).
                if (col.Name.EndsWith("ID", StringComparison.OrdinalIgnoreCase) && col.Name.Length > 4)
                {
                    var stem = col.Name[..^2];
                    if (stem.StartsWith("BZ", StringComparison.OrdinalIgnoreCase)) stem = stem[2..];
                    if (stem.Length >= 3 && singlePkTables.TryGetValue(stem, out var directPk))
                    {
                        TryAdd(obj, col.Name, directPk.Table, directPk.PkColumn, "αντιστοίχιση ID/PK");
                        continue;
                    }
                    if (stem.Length >= 3 && singlePkTables.TryGetValue("PRD" + stem, out var prdPk))
                    {
                        TryAdd(obj, col.Name, prdPk.Table, prdPk.PkColumn, "αντιστοίχιση ID/PK");
                        continue;
                    }
                }

                if (columnTargets.TryGetValue(col.Name, out var candidates) && candidates.Length > 0)
                {
                    var top = candidates[0];
                    var total = candidates.Sum(c => c.Count);
                    if (top.Count * 100 >= total * 65 && byKey.TryGetValue(top.Key.ParentSchema + "." + top.Key.ParentTable, out var parentObj))
                        TryAdd(obj, col.Name, parentObj, top.Key.ParentColumn, "κοινή στήλη FK");
                }
            }
        }
        return result;
    }

    private static string EdgeKey(string cs, string ct, string cc, string ps, string pt, string pc)
    {
        var a = $"{cs}.{ct}.{cc}";
        var b = $"{ps}.{pt}.{pc}";
        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase) <= 0 ? a + "=" + b : b + "=" + a;
    }

    private static bool HasColumn(SchemaObject obj, string colName) =>
        obj.Columns.Any(c => c.Name.Equals(colName, StringComparison.OrdinalIgnoreCase));

    private static (SchemaObject Obj, string Col)? Resolve(ColumnReferenceExpression col, Dictionary<string, SchemaObject> aliases)
    {
        var ids = col.MultiPartIdentifier?.Identifiers.Select(x => x.Value).ToArray();
        if (ids is null || ids.Length < 2 || col.ColumnType != ColumnType.Regular) return null;
        var tableRef = ids.Length == 2 ? ids[0] : ids[^2];
        return aliases.TryGetValue(tableRef, out var obj) ? (obj, ids[^1]) : null;
    }

    private static IEnumerable<(ColumnReferenceExpression Left, ColumnReferenceExpression Right)> ExtractEqualityColumns(BooleanExpression? expr)
    {
        while (expr is BooleanParenthesisExpression p) expr = p.Expression;
        if (expr is BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.And } bin)
        {
            foreach (var item in ExtractEqualityColumns(bin.FirstExpression)) yield return item;
            foreach (var item in ExtractEqualityColumns(bin.SecondExpression)) yield return item;
        }
        else if (expr is BooleanComparisonExpression { ComparisonType: BooleanComparisonType.Equals, FirstExpression: ColumnReferenceExpression l, SecondExpression: ColumnReferenceExpression r })
        {
            yield return (l, r);
        }
    }

    private sealed class ViewJoinCollector : TSqlFragmentVisitor
    {
        public readonly List<NamedTableReference> Tables = [];
        public readonly List<QualifiedJoin> Joins = [];
        public override void ExplicitVisit(NamedTableReference node) { Tables.Add(node); base.ExplicitVisit(node); }
        public override void ExplicitVisit(QualifiedJoin node) { Joins.Add(node); base.ExplicitVisit(node); }
    }
}

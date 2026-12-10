using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace ProductionAgent;

public record KnownTable(string Schema, string Name, string[] Columns);
public static class GeneratedQueryPolicy
{
    public const int MaxTables = 20;

    // Conservative schema evidence from explicit examples, not guessed ERP field names.
    public static KnownTable[] Discover(IEnumerable<string> examples)
    {
        var known=new Dictionary<string,(string Schema,string Name,HashSet<string> Columns)>(StringComparer.OrdinalIgnoreCase);
        foreach(var sql in examples)
        {
            try { SavedQueryPolicy.Validate(sql); } catch(ArgumentException) { continue; }
            var fragment=new TSql160Parser(true).Parse(new StringReader(sql),out _);
            var scan=new Scan();fragment.Accept(scan);
            if(scan.Specifications.Count!=1 || scan.Complex || scan.Tables.Count==0) continue;
            var spec=scan.Specifications[0];
            if(spec.FromClause is null || spec.FromClause.TableReferences.Count!=1) continue;
            List<TableBinding> bindings;
            try { bindings=CollectBindings(spec.FromClause.TableReferences[0]); } catch(ArgumentException) { continue; }
            foreach(var column in scan.Columns)
            {
                if(column.ColumnType!=ColumnType.Regular) continue;
                var ids=column.MultiPartIdentifier?.Identifiers.Select(x=>x.Value).ToArray();
                if(ids is null || ids.Length==0) continue;
                TableBinding? target=null;
                if(ids.Length==1 && bindings.Count==1) target=bindings[0];
                else if(ids.Length>=2) target=MatchQualifier(ids,bindings);
                if(target is null) continue;
                var key=target.Schema+"."+target.Name;
                if(!known.TryGetValue(key,out var item)) item=(target.Schema,target.Name,new(StringComparer.OrdinalIgnoreCase));
                item.Columns.Add(ids[^1]);
                known[key]=item;
            }
        }
        return known.Values.Where(x=>x.Columns.Count>0).Select(x=>new KnownTable(x.Schema,x.Name,x.Columns.OrderBy(c=>c,StringComparer.OrdinalIgnoreCase).ToArray())).ToArray();
    }

    public static string Prepare(string sql, KnownTable[] known, Dictionary<string,string> parameters, string database=SavedQueryPolicy.DatabaseName, bool requireCompanyScope=false)
    {
        SavedQueryPolicy.Validate(sql,database);
        var fragment=new TSql160Parser(true).Parse(new StringReader(sql),out _);
        var scan=new Scan();fragment.Accept(scan);
        if(scan.Complex || scan.Specifications.Count!=1 || scan.Star)
            throw new ArgumentException("Το αυτόματο query πρέπει να είναι SELECT συγκεκριμένων στηλών από τεκμηριωμένους πίνακες/views (επιτρέπονται INNER/LEFT JOIN με ON), χωρίς υποερωτήματα, CTE, CROSS JOIN ή SELECT *.");
        var spec=scan.Specifications[0];
        if(spec.FromClause is null || spec.FromClause.TableReferences.Count!=1)
            throw new ArgumentException("Το αυτόματο query πρέπει να χρησιμοποιεί ρητό FROM με INNER/LEFT JOIN και ON.");
        var bindings=CollectBindings(spec.FromClause.TableReferences[0]);
        if(bindings.Count is <1 or >MaxTables)
            throw new ArgumentException($"Το αυτόματο query υποστηρίζει από 1 έως {MaxTables} πίνακες/views.");
        foreach(var binding in bindings)
        {
            binding.Definition=known.FirstOrDefault(t=>t.Schema.Equals(binding.Schema,StringComparison.OrdinalIgnoreCase) && t.Name.Equals(binding.Name,StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Ο πίνακας/view [{binding.Schema}].[{binding.Name}] δεν έχει τεκμηριωθεί για το ερώτημα.");
        }
        foreach(var column in scan.Columns)
        {
            if(column.ColumnType==ColumnType.Wildcard) continue; // COUNT(*)
            ResolveColumn(column,bindings,scan.OrderByColumns.Contains(column),scan.OutputAliases,database);
        }
        // Always scope company data independently of the model's predicate (including OR branches and LEFT JOINs).
        foreach(var binding in bindings)
        {
            if(!binding.Definition!.Columns.Contains("BZCOMPID",StringComparer.OrdinalIgnoreCase)) continue;
            var company=CreateCompanyComparison(binding);
            if(binding.OptionalJoinScope is { } leftJoin)
            {
                var alreadyScoped=HasTopLevelAndEquals(leftJoin.SearchCondition,binding,bindings,"BZCOMPID","@CompanyId",database);
                if(requireCompanyScope && !alreadyScoped) throw new ArgumentException("Λείπει το υποχρεωτικό φίλτρο εταιρείας από το αυτόματο query.");
                if(!alreadyScoped)
                    leftJoin.SearchCondition=new BooleanBinaryExpression {BinaryExpressionType=BooleanBinaryExpressionType.And,FirstExpression=new BooleanParenthesisExpression{Expression=leftJoin.SearchCondition},SecondExpression=company};
            }
            else
            {
                var alreadyScoped=HasTopLevelAndEquals(spec.WhereClause?.SearchCondition,binding,bindings,"BZCOMPID","@CompanyId",database);
                if(requireCompanyScope && !alreadyScoped) throw new ArgumentException("Λείπει το υποχρεωτικό φίλτρο εταιρείας από το αυτόματο query.");
                spec.WhereClause ??= new WhereClause();
                if(!alreadyScoped) spec.WhereClause.SearchCondition=spec.WhereClause.SearchCondition is { } existing
                    ? new BooleanBinaryExpression {BinaryExpressionType=BooleanBinaryExpressionType.And,FirstExpression=new BooleanParenthesisExpression{Expression=existing},SecondExpression=company}
                    : company;
            }
        }
        new Sql160ScriptGenerator().GenerateScript(fragment,out var prepared);
        SavedQueryPolicy.ValidateValues(prepared,parameters,database);
        return prepared;
    }

    public static string[] FindUnverifiedJoins(string sql, SchemaRelation[] relations, string database=SavedQueryPolicy.DatabaseName)
    {
        var fragment=new TSql160Parser(true).Parse(new StringReader(sql),out var errors);
        if(errors.Count!=0) return [];
        var scan=new Scan();fragment.Accept(scan);
        if(scan.Specifications.Count!=1 || scan.Joins.Count==0 || scan.Specifications[0].FromClause is not { TableReferences.Count: 1 } from) return [];
        List<TableBinding> bindings;
        try { bindings=CollectBindings(from.TableReferences[0]); } catch(ArgumentException) { return []; }
        var unverified=new List<string>();
        foreach(var join in scan.Joins)
        {
            var rightBindings=CollectBindings(join.SecondTableReference);
            var pairs=ExtractEqualityPairs(join.SearchCondition);
            var matchedFk=pairs.Any(pair=>{
                var left=TryResolveBinding(pair.Left,bindings,database);
                var right=TryResolveBinding(pair.Right,bindings,database);
                if(left is null || right is null || left.Value.Binding==right.Value.Binding) return false;
                var a=left.Value;var b=right.Value;
                return relations.Any(r=>
                    (r.ChildSchema.Equals(a.Binding.Schema,StringComparison.OrdinalIgnoreCase) && r.ChildTable.Equals(a.Binding.Name,StringComparison.OrdinalIgnoreCase) && r.ChildColumn.Equals(a.Column,StringComparison.OrdinalIgnoreCase) &&
                     r.ParentSchema.Equals(b.Binding.Schema,StringComparison.OrdinalIgnoreCase) && r.ParentTable.Equals(b.Binding.Name,StringComparison.OrdinalIgnoreCase) && r.ParentColumn.Equals(b.Column,StringComparison.OrdinalIgnoreCase)) ||
                    (r.ChildSchema.Equals(b.Binding.Schema,StringComparison.OrdinalIgnoreCase) && r.ChildTable.Equals(b.Binding.Name,StringComparison.OrdinalIgnoreCase) && r.ChildColumn.Equals(b.Column,StringComparison.OrdinalIgnoreCase) &&
                     r.ParentSchema.Equals(a.Binding.Schema,StringComparison.OrdinalIgnoreCase) && r.ParentTable.Equals(a.Binding.Name,StringComparison.OrdinalIgnoreCase) && r.ParentColumn.Equals(a.Column,StringComparison.OrdinalIgnoreCase)));
            });
            if(!matchedFk)
            {
                var names=string.Join(", ",rightBindings.Select(b=>$"[{b.Schema}].[{b.Name}]"));
                unverified.Add($"Η σύνδεση (JOIN) με {names} δεν αντιστοιχεί σε δηλωμένο Foreign Key της βάσης.");
            }
        }
        return unverified.Distinct().ToArray();
    }

    private static List<TableBinding> CollectBindings(TableReference root)
    {
        var bindings=new List<TableBinding>();
        Walk(root,null,bindings);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var b in bindings)
            if(!seen.Add(b.EffectiveName))
                throw new ArgumentException($"Ο πίνακας ή το alias '{b.EffectiveName}' εμφανίζεται περισσότερες από μία φορές· χρησιμοποιήστε μοναδικά aliases.");
        return bindings;

        static void Walk(TableReference node, QualifiedJoin? optionalJoinScope, List<TableBinding> list)
        {
            switch(node)
            {
                case NamedTableReference named:
                    list.Add(new TableBinding(named,optionalJoinScope));
                    break;
                case QualifiedJoin join:
                    Walk(join.FirstTableReference,optionalJoinScope,list);
                    var rightScope=join.QualifiedJoinType==QualifiedJoinType.LeftOuter ? join : optionalJoinScope;
                    Walk(join.SecondTableReference,rightScope,list);
                    break;
                case JoinParenthesisTableReference paren:
                    Walk(paren.Join,optionalJoinScope,list);
                    break;
                default:
                    throw new ArgumentException("Μη υποστηριζόμενη δομή FROM/JOIN στο αυτόματο query.");
            }
        }
    }

    private static BooleanComparisonExpression CreateCompanyComparison(TableBinding binding)
    {
        var column=new ColumnReferenceExpression {MultiPartIdentifier=new MultiPartIdentifier()};
        column.MultiPartIdentifier.Identifiers.Add(new Identifier {Value=binding.Table.Alias?.Value ?? binding.Definition!.Name,QuoteType=QuoteType.SquareBracket});
        column.MultiPartIdentifier.Identifiers.Add(new Identifier {Value="BZCOMPID",QuoteType=QuoteType.SquareBracket});
        return new BooleanComparisonExpression {ComparisonType=BooleanComparisonType.Equals,FirstExpression=column,SecondExpression=new VariableReference{Name="@CompanyId"}};
    }

    private static bool HasTopLevelAndEquals(BooleanExpression? expr, TableBinding target, List<TableBinding> bindings, string columnName, string paramName, string database)
    {
        while(expr is BooleanParenthesisExpression paren) expr=paren.Expression;
        if(expr is BooleanBinaryExpression {BinaryExpressionType:BooleanBinaryExpressionType.And} bin)
            return HasTopLevelAndEquals(bin.FirstExpression,target,bindings,columnName,paramName,database) || HasTopLevelAndEquals(bin.SecondExpression,target,bindings,columnName,paramName,database);
        if(expr is BooleanComparisonExpression {ComparisonType:BooleanComparisonType.Equals} cmp)
        {
            if(cmp.FirstExpression is ColumnReferenceExpression leftCol && cmp.SecondExpression is VariableReference rightVar && rightVar.Name.Equals(paramName,StringComparison.OrdinalIgnoreCase))
                return TryResolveBinding(leftCol,bindings,database) is { } r && r.Binding==target && r.Column.Equals(columnName,StringComparison.OrdinalIgnoreCase);
            if(cmp.SecondExpression is ColumnReferenceExpression rightCol && cmp.FirstExpression is VariableReference leftVar && leftVar.Name.Equals(paramName,StringComparison.OrdinalIgnoreCase))
                return TryResolveBinding(rightCol,bindings,database) is { } r && r.Binding==target && r.Column.Equals(columnName,StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static (TableBinding Binding, string Column)? TryResolveBinding(ColumnReferenceExpression column, List<TableBinding> bindings, string database)
    {
        var ids=column.MultiPartIdentifier?.Identifiers.Select(x=>x.Value).ToArray();
        if(ids is null || ids.Length==0 || column.ColumnType!=ColumnType.Regular) return null;
        if(ids.Length==1)
        {
            if(bindings.Count==1) return (bindings[0],ids[0]);
            var matches=bindings.Where(b=>b.Definition is not null && b.Definition.Columns.Contains(ids[0],StringComparer.OrdinalIgnoreCase)).ToList();
            return matches.Count==1 ? (matches[0],ids[0]) : null;
        }
        var target=MatchQualifier(ids,bindings,database);
        return target is not null ? (target,ids[^1]) : null;
    }

    private static void ResolveColumn(ColumnReferenceExpression column, List<TableBinding> bindings, bool inOrderBy, HashSet<string> outputAliases, string database)
    {
        var ids=column.MultiPartIdentifier?.Identifiers.Select(x=>x.Value).ToArray();
        if(ids is null || ids.Length==0 || column.ColumnType!=ColumnType.Regular)
            throw new ArgumentException("Το αυτόματο query περιέχει μη έγκυρη αναφορά στήλης.");
        if(ids.Length==1)
        {
            var matches=bindings.Where(b=>b.Definition!.Columns.Contains(ids[0],StringComparer.OrdinalIgnoreCase)).ToList();
            if(matches.Count==1) return;
            if(matches.Count==0 && inOrderBy && outputAliases.Contains(ids[0])) return;
            if(matches.Count>1) throw new ArgumentException($"Η στήλη '{ids[0]}' υπάρχει σε περισσότερους από έναν πίνακες· χρησιμοποιήστε alias πίνακα.");
            throw new ArgumentException($"Η στήλη '{ids[0]}' δεν έχει τεκμηριωθεί για τους επιλεγμένους πίνακες.");
        }
        var target=MatchQualifier(ids,bindings,database)
            ?? throw new ArgumentException($"Ο προσδιορισμός πίνακα στη στήλη '{string.Join(".",ids)}' δεν αντιστοιχεί σε πίνακα του query.");
        if(!target.Definition!.Columns.Contains(ids[^1],StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"Η στήλη '{ids[^1]}' δεν έχει τεκμηριωθεί για τον πίνακα [{target.Schema}].[{target.Name}].");
    }

    private static TableBinding? MatchQualifier(string[] ids, List<TableBinding> bindings, string database=SavedQueryPolicy.DatabaseName)
    {
        var matches=bindings.Where(b=>
            (ids.Length==2 && (b.Table.Alias is not null ? b.Table.Alias.Value.Equals(ids[0],StringComparison.OrdinalIgnoreCase) : b.Name.Equals(ids[0],StringComparison.OrdinalIgnoreCase))) ||
            (ids.Length==3 && b.Table.Alias is null && b.Schema.Equals(ids[0],StringComparison.OrdinalIgnoreCase) && b.Name.Equals(ids[1],StringComparison.OrdinalIgnoreCase)) ||
            (ids.Length==4 && b.Table.Alias is null && ids[0].Equals(database,StringComparison.OrdinalIgnoreCase) && b.Schema.Equals(ids[1],StringComparison.OrdinalIgnoreCase) && b.Name.Equals(ids[2],StringComparison.OrdinalIgnoreCase))
        ).ToList();
        return matches.Count==1 ? matches[0] : null;
    }

    private static IEnumerable<(ColumnReferenceExpression Left, ColumnReferenceExpression Right)> ExtractEqualityPairs(BooleanExpression? expr)
    {
        while(expr is BooleanParenthesisExpression paren) expr=paren.Expression;
        if(expr is BooleanBinaryExpression {BinaryExpressionType:BooleanBinaryExpressionType.And} bin)
        {
            foreach(var item in ExtractEqualityPairs(bin.FirstExpression)) yield return item;
            foreach(var item in ExtractEqualityPairs(bin.SecondExpression)) yield return item;
        }
        else if(expr is BooleanComparisonExpression {ComparisonType:BooleanComparisonType.Equals,FirstExpression:ColumnReferenceExpression left,SecondExpression:ColumnReferenceExpression right})
        {
            yield return (left,right);
        }
    }

    private sealed class TableBinding(NamedTableReference table, QualifiedJoin? optionalJoinScope)
    {
        public NamedTableReference Table { get; } = table;
        public QualifiedJoin? OptionalJoinScope { get; } = optionalJoinScope;
        public string Schema => Table.SchemaObject.SchemaIdentifier?.Value ?? "dbo";
        public string Name => Table.SchemaObject.BaseIdentifier.Value;
        public string EffectiveName => Table.Alias?.Value ?? Name;
        public KnownTable? Definition { get; set; }
    }

    private sealed class Scan : TSqlFragmentVisitor
    {
        public readonly List<NamedTableReference> Tables=[];
        public readonly List<QuerySpecification> Specifications=[];
        public readonly List<ColumnReferenceExpression> Columns=[];
        public readonly List<QualifiedJoin> Joins=[];
        public readonly HashSet<ColumnReferenceExpression> OrderByColumns=[];
        public readonly HashSet<string> OutputAliases=new(StringComparer.OrdinalIgnoreCase);
        public bool Complex,Star;
        private int orderByDepth;
        public override void ExplicitVisit(NamedTableReference node){Tables.Add(node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(QuerySpecification node){Specifications.Add(node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(ColumnReferenceExpression node){Columns.Add(node);if(orderByDepth>0)OrderByColumns.Add(node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(SelectScalarExpression node){if(node.ColumnName?.Value is { } alias)OutputAliases.Add(alias);base.ExplicitVisit(node);}
        public override void ExplicitVisit(OrderByClause node){orderByDepth++;base.ExplicitVisit(node);orderByDepth--;}
        public override void ExplicitVisit(SelectStarExpression node){Star=true;base.ExplicitVisit(node);}
        public override void ExplicitVisit(CommonTableExpression node){Complex=true;base.ExplicitVisit(node);}
        public override void ExplicitVisit(QueryDerivedTable node){Complex=true;base.ExplicitVisit(node);}
        public override void ExplicitVisit(QualifiedJoin node)
        {
            Joins.Add(node);
            if(node.QualifiedJoinType is not (QualifiedJoinType.Inner or QualifiedJoinType.LeftOuter) || node.SearchCondition is null) Complex=true;
            base.ExplicitVisit(node);
        }
        public override void ExplicitVisit(UnqualifiedJoin node){Complex=true;base.ExplicitVisit(node);}
        public override void ExplicitVisit(OdbcQualifiedJoinTableReference node){Complex=true;base.ExplicitVisit(node);}
    }
}

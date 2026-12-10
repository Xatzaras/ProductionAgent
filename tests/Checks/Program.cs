using ProductionAgent;
using ProductionAgent.Server;
using Microsoft.Extensions.Configuration;
using System.IO.Compression;
using System.Text.Json;

var passed = 0;
void Check(string name, Action action) { action(); Console.WriteLine("PASS " + name); passed++; }
void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed."); }
void Reject(Action action) { try { action(); } catch (ArgumentException) { return; } throw new Exception("Expected rejection."); }
var scope = new QueryScope(new DateOnly(2026, 12, 8), 4);
Snapshot Sample() => new(scope, "Test", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true, "Available",
    [new("A", "A", "Item", "kg", 100)],
    [new("L1", "ORDER-1", "A", "kg", 70), new("L2", "ORDER-2", "A", "kg", 60)], []);
Report Report(Snapshot data, string op = "coverage") => Coverage.Calculate(Guid.NewGuid(), op, data, "test");
Check("Aggregate demand without multiplying stock", () => { var row = Report(Sample()).Rows.Single(); Assert(row.Stock == 100 && row.Demand == 130 && row.Shortage == 30); Assert(row.Orders.Length == 2); });
Check("Duplicate stock rows rejected", () => { var s = Sample(); s.Stocks.Add(s.Stocks[0]); Reject(() => Report(s)); });
Check("Duplicate order lines rejected", () => { var s = Sample(); s.Demands.Add(s.Demands[0]); Reject(() => Report(s)); });
Check("Different units never combined", () => { var s=Sample(); s.Stocks.Add(new("A","A","Item","pcs",5)); s.Demands.Add(new("L3","ORDER-3","A","pcs",5)); var r=Report(s); Assert(r.Rows.Count==2 && r.Rows.Single(x=>x.Unit=="pcs").Shortage==0); });
Check("Missing stock is unknown, not zero", () => { var s=Sample(); s.Stocks.Clear(); var row=Report(s).Rows.Single(); Assert(row.Status=="unknown" && row.Stock is null && row.Shortage is null); });
Check("SQL preview cannot claim coverage", () => { var s=Sample() with { CoverageReady=false }; var r=Report(s); Assert(!r.CoverageReady && r.Rows.Single().Demand is null && r.Rows.Single().Status=="unknown"); });
Check("Exact equality is covered", () => { var s=Sample(); s.Stocks[0]=s.Stocks[0] with {Quantity=130}; Assert(Report(s).Rows.Single().Status=="covered"); });
Check("Empty demand is not universal coverage", () => { var s=Sample(); s.Demands.Clear(); Assert(Report(s).Rows.Count==0); });
Check("Negative stock increases shortage", () => { var s=Sample(); s.Stocks[0]=s.Stocks[0] with {Quantity=-5}; Assert(Report(s).Rows.Single().Shortage==135); });
Check("Negative demand rejected", () => { var s=Sample(); s.Demands[0]=s.Demands[0] with {Quantity=-1}; Reject(()=>Report(s)); });
Check("Stale retrieval rejected", () => Reject(()=>Report(Sample() with {RetrievedAt=DateTimeOffset.UtcNow.AddMinutes(-10)})));
Check("Unknown source freshness disclosed", () => Assert(Report(Sample() with {SourceUpdatedAt=null}).Warnings.Any(x=>x.Contains("δεν είναι γνωστός"))));
Check("Old source data disclosed", () => Assert(Report(Sample() with {SourceUpdatedAt=DateTimeOffset.UtcNow.AddHours(-2)}).Warnings.Any(x=>x.Contains("15 λεπτά"))));
Check("Shortage filter omits covered items", () => { var s=Sample(); s.Stocks[0]=s.Stocks[0] with {Quantity=130}; Assert(Report(s,"shortages").Rows.Count==0); });
Check("Broker enforces claim and lease; duplicate delivery blocked", () => {var b=new JobBroker();var p=b.Add("coverage",scope);Assert(!b.Complete(p.Job.Id,new(p.Job.Lease,Sample(),null)));var claimed=b.Claim()!;Assert(!b.Complete(claimed.Id,new(Guid.NewGuid(),Sample(),null)));Assert(b.Complete(claimed.Id,new(claimed.Lease,Sample(),null)));Assert(!b.Complete(claimed.Id,new(claimed.Lease,Sample(),null)));Assert(p.Result.IsCompletedSuccessfully);});
Check("Broker rejects cross-scope result", () => {var b=new JobBroker();var p=b.Add("coverage",scope);var job=b.Claim()!;Reject(()=>b.Complete(job.Id,new(job.Lease,Sample() with {Scope=scope with {StoreId=210}},null)));});
Check("Queue bounded", () => {var b=new JobBroker();for(var i=0;i<30;i++)b.Add("stock",scope);try{b.Add("stock",scope);}catch(InvalidOperationException){return;}throw new Exception("Queue should reject overflow");});
var knowledgeText = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, CompanyKnowledge.RelativePath)) + "\n\n" + QueryCatalog.AsMarkdown();
var knowledge = CompanyKnowledge.Parse(knowledgeText);
Check("Knowledge preserves all supplied mappings", () => {
    Assert(knowledge.Documents.Length == 6);
    Assert(knowledge.Documents.Single(x=>x.Code=="8054").Description=="ΕΝΤΟΛΗ ΦΟΡΤΩΣΗΣ ΡΑΜΠΑ ΕΝΔΟΔΙΑΚΙΝΗΣΗΣ ΤΥΠ");
    Assert(knowledge.Documents.Count(x=>x.StoreId==1)==4);
    Assert(knowledge.Documents.Single(x=>x.Code=="9395").StoreId==4);
    Assert(knowledge.Documents.Single(x=>x.Code=="9495").StoreId==6);
    Assert(!knowledge.Documents.Any(x=>x.StoreId is 7 or 8));
});
void RejectKnowledge(string markdown) {try{CompanyKnowledge.Parse(markdown);}catch(InvalidDataException){return;}throw new Exception("Expected invalid knowledge rejection.");}
Check("Duplicate document codes rejected",()=>RejectKnowledge(knowledgeText.Replace("| 9495 |","| 9395 |")));
Check("Unknown warehouse mapping rejected",()=>RejectKnowledge(knowledgeText.Replace("| 9495 | 3-495-PDA | (ΑΘΗ) ΠΑΡΑΓΓΕΛΙΑ ΑΠΟ ΦΟΡΗΤΗ ΣΥΣΚΕΥΗ | ΑΘΗΝΑ |","| 9495 | 3-495-PDA | (ΑΘΗ) ΠΑΡΑΓΓΕΛΙΑ ΑΠΟ ΦΟΡΗΤΗ ΣΥΣΚΕΥΗ | UNKNOWN |")));
Check("Knowledge revision changes when facts change",()=>Assert(CompanyKnowledge.Parse(knowledgeText+"\nΝέο στοιχείο.\n").Revision!=knowledge.Revision));
var aiConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["AI:ApiKey"]="test-only",["AI:Model"]="mock-model"}).Build();
Check("AI request includes current Markdown; grounded knowledge answer accepted",()=>{
    var factory=new FakeAiClients(async request=>{
        using var payload=JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        var sent=payload.RootElement.GetProperty("input").GetString()!;
        using var input=JsonDocument.Parse(sent);
        Assert(input.RootElement.GetProperty("knowledgeMarkdown").GetString()==knowledgeText);
        Assert(!payload.RootElement.GetProperty("store").GetBoolean());
        return FakeAiClients.Response(new {operation="knowledge",answer="Ο κωδικός 9395 αφορά τη ΘΕΣΣΑΛΟΝΙΚΗ, χώρο 4.",evidence=new[]{"Ο κωδικός 9395 αντιστοιχεί στη ΘΕΣΣΑΛΟΝΙΚΗ, αποθηκευτικό χώρο 4."}});
    });
    var result=new IntentRouter(aiConfig,factory).Route(new("Τι είναι το 9395;",scope.Date,4,null),knowledge,CancellationToken.None).GetAwaiter().GetResult();
    Assert(result.Operation=="knowledge" && result.Evidence.Length==1);
});
Check("Fabricated AI source excerpt rejected",()=>{
    var factory=new FakeAiClients(_=>Task.FromResult(FakeAiClients.Response(new {operation="knowledge",answer="Υπάρχουν 200 κιλά.",evidence=new[]{"Υπάρχουν 200 κιλά διαθέσιμα."}})));
    try {new IntentRouter(aiConfig,factory).Route(new("Ερώτηση",scope.Date,4,null),knowledge,CancellationToken.None).GetAwaiter().GetResult();}
    catch(InvalidOperationException){return;}
    throw new Exception("Ungrounded source must not be accepted.");
});
Check("AI operational route remains separate from reference answers",()=>{
    var factory=new FakeAiClients(_=>Task.FromResult(FakeAiClients.Response(new {operation="coverage",answer="",evidence=Array.Empty<string>()})));
    var result=new IntentRouter(aiConfig,factory).Route(new("Επάρκεια;",scope.Date,4,null),knowledge,CancellationToken.None).GetAwaiter().GetResult();
    Assert(result.Operation=="coverage" && result.Answer=="");
});

Check("Saved SELECT supports CTE and detects only real parameters",()=>{
    var names=SavedQueryPolicy.Validate("WITH a AS (SELECT @StoreId AS n) SELECT n, '@fake' AS literal FROM a -- @ignored");
    Assert(names.SequenceEqual(new[]{"@StoreId"}));
});
Check("Saved SQL rejects writes, batches, external access and side effects",()=>{
    foreach(var sql in new[]{"DELETE FROM COMITEMS","SELECT 1; DELETE FROM COMITEMS","SELECT * INTO copied FROM COMITEMS","SELECT NEXT VALUE FOR seq","SELECT * FROM other.dbo.COMITEMS","SELECT * FROM OPENQUERY(remote, 'SELECT 1')","SELECT @x=1","SELECT dbo.customFn()","EXEC procname"})
    { try {SavedQueryPolicy.Validate(sql);} catch(ArgumentException) {continue;} throw new Exception("Accepted: "+sql); }
});
Check("Saved SQL requires exact parameter bindings",()=>{
    SavedQueryPolicy.ValidateValues("SELECT @StoreId, @ItemId",new(){["@ItemId"]="A' OR 1=1 --"});
    try{SavedQueryPolicy.ValidateValues("SELECT @ItemId",new());}catch(ArgumentException){return;}throw new Exception("Missing value accepted");
});
Check("AI can select only registered saved query with values",()=>{
    var entry=new LibraryEntry(Guid.NewGuid(),"query","Item lookup","Lookup item","SELECT @ItemId AS Code","@ItemId item code","Code","","Test",DateTimeOffset.UtcNow,true);
    var id="user-"+entry.Id.ToString("N");
    var factory=new FakeAiClients(_=>Task.FromResult(FakeAiClients.Response(new {operation=id,answer="",evidence=Array.Empty<string>(),parameters=new[]{new {name="@ItemId",value="ABC"}}})));
    var result=new IntentRouter(aiConfig,factory).Route(new("Κωδικός ABC",scope.Date,4,null),knowledge,CancellationToken.None,[entry]).GetAwaiter().GetResult();
    Assert(result.Operation==id && result.Parameters!["@ItemId"]=="ABC");
});
Check("Generic query results preserve scope and version",()=>{
    var b=new JobBroker();var query=new SavedQuery("user-test","Test","SELECT 1","rev",new());var pending=b.Add("saved-query",scope,query);var job=b.Claim()!;
    var table=new QueryTable(scope,query.Id,"rev",DateTimeOffset.UtcNow,["Value"],["int"],new(){new[]{"1"}});
    Reject(()=>b.Complete(job.Id,new(job.Lease,null,null,table with {Revision="wrong"})));
    Assert(b.Complete(job.Id,new(job.Lease,null,null,table)));
});


Check("AI summary receives exact SQL result including null and decimal text",()=>{
    var entry=new LibraryEntry(Guid.NewGuid(),"query","Totals","Total quantity in kg","SELECT 1","","kg","No coverage inference","Test",DateTimeOffset.UtcNow,true);
    var table=new QueryTable(scope,"user-test","rev",DateTimeOffset.UtcNow,["Quantity","Missing"],["decimal","int"],new(){new string?[]{"12.50",null}});
    var factory=new FakeAiClients(async request=>{
        using var payload=JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        using var input=JsonDocument.Parse(payload.RootElement.GetProperty("input").GetString()!);
        var rows=input.RootElement.GetProperty("result").GetProperty("Rows");
        Assert(rows[0][0].GetString()=="12.50" && rows[0][1].ValueKind==JsonValueKind.Null);
        return FakeAiClients.Response(new {operation="knowledge",answer="test",evidence=Array.Empty<string>()});
    });
    var answer=new QueryAnswer(aiConfig,factory).Summarize("Ποσότητα;",entry,table,CancellationToken.None).GetAwaiter().GetResult();
    Assert(answer.Length>0);
});

Check("Same database qualified COMITEMS SELECT is accepted without rewriting",()=>{
    const string sql="SELECT [BZID], [BZCODE], [BZDESC] FROM [OdyKasidis24_db].[dbo].[COMITEMS]";
    Assert(SavedQueryPolicy.Validate(sql).Length==0);
    Assert(SavedQueryPolicy.Validate("SELECT * FROM [odykasidis24_DB].[dbo].[COMITEMS]").Length==0);
    Assert(SavedQueryPolicy.Validate("SELECT * FROM [dbo].[COMITEMS]").Length==0);
    foreach(var other in new[]{"SELECT * FROM [OtherDb].[dbo].[COMITEMS]", "SELECT * FROM [Server].[OdyKasidis24_db].[dbo].[COMITEMS]"})
    { try { SavedQueryPolicy.Validate(other); } catch(ArgumentException) {continue;} throw new Exception("Cross database/server accepted"); }
    try {SavedQueryPolicy.Validate(sql,"DifferentConnectorDatabase");} catch(ArgumentException) {return;} throw new Exception("Connector database mismatch accepted");
});
Check("Wide item queries fit the result contract",()=>{
    var b=new JobBroker();var q=new SavedQuery("items","Items","SELECT * FROM dbo.COMITEMS","rev",new());
    var pending=b.Add("saved-query",scope,q);var job=b.Claim()!;
    var columns=Enumerable.Range(1,200).Select(i=>"Column"+i).ToArray();
    var table=new QueryTable(scope,q.Id,q.Revision,DateTimeOffset.UtcNow,columns,columns.Select(_=>"int").ToArray(),new(){columns.Select(_=>(string?)"1").ToArray()});
    Assert(b.Complete(job.Id,new(job.Lease,null,null,table)));
});

var schemaExample="SELECT [BZID], [BZCOMPID], [BZCODE], [BZDESC], [BZITEMISSET], [BZISPACKITEM] FROM [OdyKasidis24_db].[dbo].[COMITEMS]";
var knownSchema=GeneratedQueryPolicy.Discover([schemaExample]);
var descriptionValues=new Dictionary<string,string>{["@Description"]="%σετ συσκευασιας%"};
Check("Generated description search uses known columns and enforced company scope",()=>{
    Assert(knownSchema.Length==1 && knownSchema[0].Columns.Contains("BZDESC"));
    var sql=GeneratedQueryPolicy.Prepare("SELECT i.BZCODE, i.BZDESC FROM dbo.COMITEMS AS i WHERE i.BZDESC COLLATE Greek_CI_AI LIKE @Description OR i.BZID=1 ORDER BY i.BZCODE",knownSchema,descriptionValues);
    Assert(sql.Contains("@CompanyId") && sql.Contains("AND") && sql.Contains("Greek_CI_AI"));
    Assert(GeneratedQueryPolicy.Prepare(sql,knownSchema,descriptionValues,requireCompanyScope:true)==sql);
});
Check("Generated SQL rejects unknown tables, columns, unsafe joins and writes",()=>{
    foreach(var sql in new[]{"SELECT BZCODE FROM dbo.COMCUSTOMER", "SELECT Password FROM dbo.COMITEMS", "SELECT * FROM dbo.COMITEMS", "SELECT a.BZCODE FROM dbo.COMITEMS a CROSS JOIN dbo.COMITEMS b", "SELECT a.BZCODE FROM dbo.COMITEMS a RIGHT JOIN dbo.COMITEMS b ON a.BZID=b.BZID", "SELECT a.BZCODE FROM dbo.COMITEMS a, dbo.COMITEMS b", "SELECT BZCODE FROM dbo.COMITEMS a JOIN dbo.COMITEMS b ON a.BZID=b.BZID", "SELECT COMITEMS.BZCODE FROM dbo.COMITEMS JOIN dbo.COMITEMS ON COMITEMS.BZID=COMITEMS.BZID", "SELECT BZCODE FROM dbo.COMITEMS; DELETE FROM dbo.COMITEMS", "SELECT BZCODE FROM dbo.COMITEMS WHERE BZID IN (SELECT BZID FROM dbo.COMITEMS)"})
    { try{GeneratedQueryPolicy.Prepare(sql,knownSchema,new());}catch(ArgumentException){continue;}throw new Exception("Unexpected generated SQL acceptance: "+sql); }
});
Check("Connector rejects generated query without mandatory scope",()=>{
    try{GeneratedQueryPolicy.Prepare("SELECT BZCODE FROM dbo.COMITEMS",knownSchema,new(),requireCompanyScope:true);}catch(ArgumentException){return;}throw new Exception("Missing company scope accepted");
});
Check("AI generates a bound description search from supplied examples",()=>{
    var entry=new LibraryEntry(Guid.NewGuid(),"query","Είδη","Κατάλογος ειδών",schemaExample,"","","","Test",DateTimeOffset.UtcNow,true);
    var factory=new FakeAiClients(async request=>{
        using var payload=JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        using var input=JsonDocument.Parse(payload.RootElement.GetProperty("input").GetString()!);
        Assert(input.RootElement.GetProperty("knownSchema")[0].GetProperty("Name").GetString()=="COMITEMS");
        return FakeAiClients.Response(new {operation="generated-query",answer="",evidence=Array.Empty<string>(),parameters=new[]{new {name="@Description",value="%σετ συσκευασιας%"}},sql="SELECT BZCODE, BZDESC FROM dbo.COMITEMS WHERE BZDESC COLLATE Greek_CI_AI LIKE @Description"});
    });
    var result=new IntentRouter(aiConfig,factory).Route(new("Φέρε είδη σετ συσκευασίας",scope.Date,4,null),knowledge,CancellationToken.None,[entry]).GetAwaiter().GetResult();
    Assert(result.Operation=="generated-query" && result.Sql!.Contains("@CompanyId") && result.Parameters!["@Description"].Contains("σετ"));
});

var schemaFixture=new DatabaseSchema(SavedQueryPolicy.DatabaseName,DateTimeOffset.UtcNow,true,[new SchemaObject("dbo","vPackingItems","VIEW","Packaging item catalog",[new SchemaColumn("BZCOMPID","int",false,0,"Company"),new SchemaColumn("BZCODE","nvarchar(30)",false,0,"Item code"),new SchemaColumn("BZDESC","nvarchar(100)",true,0,"Description")],"CREATE VIEW dbo.vPackingItems AS SELECT BZCOMPID,BZCODE,BZDESC FROM dbo.COMITEMS")],[],[]);
var testDirectory=Path.Combine(Path.GetTempPath(),"production-schema-check-"+Guid.NewGuid().ToString("N"));
var libraryConfig=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["Knowledge:Directory"]=testDirectory}).Build();
var testEnvironment=new TestEnvironment();
var persistentSchema=new SchemaCatalog(testEnvironment,libraryConfig);
Check("Schema with view definition survives restart and rejects partial replacements",()=>{
    var saved=persistentSchema.Save(schemaFixture).GetAwaiter().GetResult();
    var after=new SchemaCatalog(testEnvironment,libraryConfig).Read().GetAwaiter().GetResult();
    Assert(after!.Revision==saved.Revision && after.Data.Objects[0].Definition!.Contains("CREATE VIEW"));
    try{persistentSchema.Save(schemaFixture with {FullVisibility=false}).GetAwaiter().GetResult();}catch(ArgumentException){Assert(persistentSchema.Read().GetAwaiter().GetResult()!.Revision==saved.Revision);return;}throw new Exception("Partial schema accepted");
});
var largeLibrary=new KnowledgeLibrary(testEnvironment,libraryConfig);
Check("Library persists more than 100 entries and 48000 characters",()=>{
    var revision="empty";
    for(var i=0;i<105;i++)
    {
        var snapshot=largeLibrary.Save(new(Guid.NewGuid(),"knowledge","Record "+i,i==104?"Ειδική γνώση μάνγκο":new string('x',550),null,null,null,null,"test",revision),CancellationToken.None).GetAwaiter().GetResult();revision=snapshot.Revision;
    }
    var loaded=new KnowledgeLibrary(testEnvironment,libraryConfig).Read().GetAwaiter().GetResult();Assert(loaded.Entries.Length==105 && loaded.Markdown.Length>48000);
    var combined=new CompanyKnowledge(testEnvironment,largeLibrary).Read().GetAwaiter().GetResult();Assert(combined.Markdown.Length>48000);
});
Check("Retrieval selects late knowledge and synchronized view without examples",()=>{
    var service=new KnowledgeRetrieval(libraryConfig,new FakeAiClients(_=>throw new Exception("No AI needed")));
    var core=new CompanyKnowledge(testEnvironment,largeLibrary).ReadCore().GetAwaiter().GetResult();
    var context=service.Select("μάνγκο vPackingItems",core,largeLibrary.Read().GetAwaiter().GetResult(),persistentSchema.Read().GetAwaiter().GetResult(),CancellationToken.None,false).GetAwaiter().GetResult();
    Assert(context.Knowledge.Markdown.Contains("Ειδική γνώση μάνγκο"));
    Assert(context.Knowledge.Markdown.Length<=KnowledgeRetrieval.ContextBudget);
    Assert(context.Schema.Any(t=>t.Name=="vPackingItems"));
    var query=GeneratedQueryPolicy.Prepare("SELECT BZCODE,BZDESC FROM dbo.vPackingItems",context.Schema,new());Assert(query.Contains("@CompanyId"));
});

var joinSchema = new KnownTable[]
{
    new("dbo", "CMPTRADES", ["BZID", "BZCOMPID", "BZDATE", "BZSECTION"]),
    new("dbo", "COMCUSTITEMTRADELINES", ["BZID", "BZCOMPID", "BZTRADEID", "BZITEMID", "BZQTY"]),
    new("dbo", "COMITEMS", ["BZID", "BZCOMPID", "BZCODE", "BZDESC"])
};
var joinRelations = new SchemaRelation[]
{
    new("FK_LINES_TRADES", "dbo", "COMCUSTITEMTRADELINES", "BZTRADEID", "dbo", "CMPTRADES", "BZID", 1),
    new("FK_LINES_ITEMS", "dbo", "COMCUSTITEMTRADELINES", "BZITEMID", "dbo", "COMITEMS", "BZID", 1)
};
Check("Generated JOIN enforces company scope on every joined table and keeps LEFT JOIN scope in ON",()=>{
    var innerSql=GeneratedQueryPolicy.Prepare("SELECT t.BZDATE, i.BZCODE, SUM(l.BZQTY) AS TotalQty FROM dbo.CMPTRADES t INNER JOIN dbo.COMCUSTITEMTRADELINES l ON l.BZTRADEID=t.BZID INNER JOIN dbo.COMITEMS i ON i.BZID=l.BZITEMID WHERE t.BZSECTION=19 OR t.BZDATE=@Date GROUP BY t.BZDATE, i.BZCODE ORDER BY TotalQty DESC",joinSchema,new());
    Assert(innerSql.Contains("[t].[BZCOMPID] = @CompanyId") && innerSql.Contains("[l].[BZCOMPID] = @CompanyId") && innerSql.Contains("[i].[BZCOMPID] = @CompanyId"));
    Assert(GeneratedQueryPolicy.Prepare(innerSql,joinSchema,new(),requireCompanyScope:true)==innerSql);
    var leftSql=GeneratedQueryPolicy.Prepare("SELECT i.BZCODE, l.BZQTY FROM dbo.COMITEMS i LEFT JOIN dbo.COMCUSTITEMTRADELINES l ON l.BZITEMID=i.BZID",joinSchema,new());
    var wherePos=leftSql.IndexOf("WHERE",StringComparison.OrdinalIgnoreCase);
    var onScopePos=leftSql.IndexOf("[l].[BZCOMPID] = @CompanyId",StringComparison.OrdinalIgnoreCase);
    Assert(onScopePos>0 && wherePos>onScopePos);
    Assert(GeneratedQueryPolicy.Prepare(leftSql,joinSchema,new(),requireCompanyScope:true)==leftSql);
    Reject(()=>GeneratedQueryPolicy.Prepare("SELECT t.BZDATE, l.BZQTY FROM dbo.CMPTRADES t INNER JOIN dbo.COMCUSTITEMTRADELINES l ON l.BZTRADEID=t.BZID WHERE t.BZCOMPID=@CompanyId",joinSchema,new(),requireCompanyScope:true));
});
Check("FindUnverifiedJoins distinguishes FK-backed joins from unverified joins",()=>{
    Assert(GeneratedQueryPolicy.FindUnverifiedJoins("SELECT t.BZDATE, i.BZCODE FROM dbo.CMPTRADES t INNER JOIN dbo.COMCUSTITEMTRADELINES l ON l.BZTRADEID=t.BZID INNER JOIN dbo.COMITEMS i ON i.BZID=l.BZITEMID",joinRelations).Length==0);
    Assert(GeneratedQueryPolicy.FindUnverifiedJoins("SELECT t.BZDATE, i.BZCODE FROM dbo.CMPTRADES t INNER JOIN dbo.COMITEMS i ON i.BZID=t.BZID",joinRelations).Length==1);
});
Check("Retrieval expands seed tables across FK bridge tables for JOINs",()=>{
    var multiSchema=new DatabaseSchema(SavedQueryPolicy.DatabaseName,DateTimeOffset.UtcNow,true,[
        new SchemaObject("dbo","CMPTRADES","TABLE","Trade headers",[new SchemaColumn("BZID","int",false,1,""),new SchemaColumn("BZCOMPID","int",false,0,""),new SchemaColumn("BZDATE","datetime",false,0,""),new SchemaColumn("BZSECTION","int",false,0,"")],null),
        new SchemaObject("dbo","COMCUSTITEMTRADELINES","TABLE","Trade lines",[new SchemaColumn("BZID","int",false,1,""),new SchemaColumn("BZCOMPID","int",false,0,""),new SchemaColumn("BZTRADEID","int",false,0,""),new SchemaColumn("BZITEMID","int",false,0,""),new SchemaColumn("BZQTY","decimal",false,0,"")],null),
        new SchemaObject("dbo","COMITEMS","TABLE","Items",[new SchemaColumn("BZID","int",false,1,""),new SchemaColumn("BZCOMPID","int",false,0,""),new SchemaColumn("BZCODE","nvarchar(30)",false,0,""),new SchemaColumn("BZDESC","nvarchar(100)",true,0,"")],null)
    ],joinRelations,[]);
    var service=new KnowledgeRetrieval(libraryConfig,new FakeAiClients(_=>throw new Exception("No AI needed")));
    var core=new CompanyKnowledge(testEnvironment,largeLibrary).ReadCore().GetAwaiter().GetResult();
    var context=service.Select("CMPTRADES COMITEMS",core,new("empty",[],""),new("rev1",multiSchema),CancellationToken.None,false).GetAwaiter().GetResult();
    Assert(context.Schema.Any(t=>t.Name=="CMPTRADES") && context.Schema.Any(t=>t.Name=="COMITEMS") && context.Schema.Any(t=>t.Name=="COMCUSTITEMTRADELINES"));
    Assert(context.Knowledge.Markdown.Contains("FK_LINES_TRADES") && context.Knowledge.Markdown.Contains("FK_LINES_ITEMS"));
});
Check("AI can generate multi-table JOIN query validated by GeneratedQueryPolicy",()=>{
    var factory=new FakeAiClients(_=>Task.FromResult(FakeAiClients.Response(new {operation="generated-query",answer="",evidence=Array.Empty<string>(),parameters=Array.Empty<object>(),sql="SELECT t.BZDATE, i.BZCODE, SUM(l.BZQTY) AS TotalQty FROM dbo.CMPTRADES t INNER JOIN dbo.COMCUSTITEMTRADELINES l ON l.BZTRADEID=t.BZID INNER JOIN dbo.COMITEMS i ON i.BZID=l.BZITEMID WHERE t.BZDATE>=@From AND t.BZDATE<@To GROUP BY t.BZDATE, i.BZCODE"})));
    var result=new IntentRouter(aiConfig,factory).Route(new("Ποσότητες ειδών στα παραστατικά σήμερα",scope.Date,4,null),knowledge,CancellationToken.None,[],joinSchema).GetAwaiter().GetResult();
    Assert(result.Operation=="generated-query" && result.Sql!.Contains("INNER JOIN") && result.Sql.Contains("[l].[BZCOMPID] = @CompanyId"));
});
Check("AI parameter normalization handles missing @, case differences and echoed reserved params",()=>{
    var factory=new FakeAiClients(_=>Task.FromResult(FakeAiClients.Response(new {operation="generated-query",answer="",evidence=Array.Empty<string>(),parameters=new[]{new {name="description",value="%σετ%"}, new {name="@CompanyId",value="1"}},sql="SELECT i.BZCODE FROM dbo.COMITEMS i WHERE i.BZDESC LIKE @Description"})));
    var result=new IntentRouter(aiConfig,factory).Route(new("Είδη σετ",scope.Date,4,null),knowledge,CancellationToken.None,[],joinSchema).GetAwaiter().GetResult();
    Assert(result.Operation=="generated-query" && result.Parameters!.ContainsKey("@Description") && result.Parameters["@Description"]=="%σετ%" && !result.Parameters.ContainsKey("@CompanyId"));
});
Check("Large query tables up to MaxResultChars are accepted and summarized safely",()=>{
    var b=new JobBroker();var q=new SavedQuery("large","Large","SELECT 1","rev",new());var pending=b.Add("saved-query",scope,q);var job=b.Claim()!;
    var rows=Enumerable.Range(1,2500).Select(i=>new string?[]{"R"+i,new string('Α',90)}).ToList();
    var table=new QueryTable(scope,q.Id,q.Revision,DateTimeOffset.UtcNow,["Code","Description"],["varchar","varchar"],rows);
    Assert(b.Complete(job.Id,new(job.Lease,null,null,table)));
    var entry=new LibraryEntry(Guid.NewGuid(),"query","Recipes","List","SELECT 1","","","","Test",DateTimeOffset.UtcNow,true);
    var factory=new FakeAiClients(async request=>{
        using var payload=JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        using var input=JsonDocument.Parse(payload.RootElement.GetProperty("input").GetString()!);
        Assert(input.RootElement.GetProperty("totalRows").GetInt32()==2500);
        Assert(input.RootElement.GetProperty("shownRowsInSummary").GetInt32()==QueryAnswer.SummaryRowLimit);
        Assert(input.RootElement.GetProperty("truncatedForSummary").GetBoolean());
        return FakeAiClients.Response(new {operation="knowledge",answer="Βρέθηκαν 2500 εγγραφές.",evidence=Array.Empty<string>()});
    });
    var summary=new QueryAnswer(aiConfig,factory).Summarize("Συνταγές;",entry,table,CancellationToken.None).GetAwaiter().GetResult();
    Assert(summary.Contains("2500"));
});
Check("ExcelExport builds valid .xlsx archive preserving text codes and numeric cells",()=>{
    var bytes=ExcelExport.BuildXlsx(new("Συνταγές: [Test]",["RecipeCode","RecipeDescription","Qty"],["varchar","varchar","decimal"],[new string?[]{"8051.010","ΓΥΡΟΣ & ΣΕΤ\u0001","12.50"}]));
    using var ms=new MemoryStream(bytes);
    using var zip=new ZipArchive(ms,ZipArchiveMode.Read);
    Assert(zip.GetEntry("[Content_Types].xml") is not null && zip.GetEntry("xl/workbook.xml") is not null && zip.GetEntry("xl/worksheets/sheet1.xml") is not null);
    using var reader=new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
    var xml=reader.ReadToEnd();
    Assert(xml.Contains("8051.010") && xml.Contains("ΓΥΡΟΣ &amp; ΣΕΤ") && xml.Contains("<v>12.5</v>"));
});
Check("Retrieval uses recent conversation history and IntentRouter supports conversation follow-ups",()=>{
    var history=new ChatTurn[]{new("user","Θέλω συνταγές με σετ συσκευασίας"),new("assistant","Βρέθηκαν 2896 γραμμές.","SELECT DISTINCT b.BZCODE FROM dbo.PRDBOM b","query",2896,["BZCODE"],["8051.010"])};
    var multiSchema=new DatabaseSchema(SavedQueryPolicy.DatabaseName,DateTimeOffset.UtcNow,true,[
        new SchemaObject("dbo","PRDBOM","TABLE","Recipes",[new SchemaColumn("BZID","int",false,1,""),new SchemaColumn("BZCOMPID","smallint",false,0,""),new SchemaColumn("BZCODE","varchar(25)",false,0,"")],null)
    ],[],[]);
    var service=new KnowledgeRetrieval(libraryConfig,new FakeAiClients(_=>throw new Exception("No AI needed")));
    var core=new CompanyKnowledge(testEnvironment,largeLibrary).ReadCore().GetAwaiter().GetResult();
    var context=service.Select("φέρε μόνο τις ενεργές",core,new("empty",[],""),new("rev1",multiSchema),CancellationToken.None,false,history).GetAwaiter().GetResult();
    Assert(context.Schema.Any(t=>t.Name=="PRDBOM"));
    var factory=new FakeAiClients(async request=>{
        using var payload=JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        using var input=JsonDocument.Parse(payload.RootElement.GetProperty("input").GetString()!);
        Assert(input.RootElement.GetProperty("conversationHistory").GetArrayLength()==2);
        return FakeAiClients.Response(new {operation="conversation",answer="Το προηγούμενο query έφερε 2.896 συνδυασμούς από το PRDBOM.",evidence=Array.Empty<string>(),parameters=Array.Empty<object>(),sql=""});
    });
    var decision=new IntentRouter(aiConfig,factory).Route(new("Εξήγησέ μου τι έφερες πριν",scope.Date,4,null,null,history),knowledge,CancellationToken.None,[],joinSchema).GetAwaiter().GetResult();
    Assert(decision.Operation=="conversation" && decision.Answer.Contains("2.896"));
});
Check("Retrieval prioritizes views mentioned in knowledge notes and expands view base tables",()=>{
    var salesObjects=Enumerable.Range(1,10).Select(i=>new SchemaObject("dbo",$"SalesNoise{i:00}","TABLE","Sales noise table",[new SchemaColumn("SalesCol1","int",false,1,""),new SchemaColumn("SalesCol2","int",false,0,"")],null))
        .Concat([
            new SchemaObject("dbo","BZSalesForLogOn","VIEW","",[new SchemaColumn("BZDATE","datetime",false,0,""),new SchemaColumn("BZITEMCODE","varchar(25)",false,0,""),new SchemaColumn("BZQUANTITY","float",true,0,"")], "CREATE VIEW dbo.BZSalesForLogOn AS SELECT BZDATE, COMITEMS.BZCODE AS BZITEMCODE, BZQUANTITY FROM COMITEMS"),
            new SchemaObject("dbo","COMITEMS","TABLE","",[new SchemaColumn("BZCODE","varchar(25)",false,1,""),new SchemaColumn("BZDESC","varchar(100)",true,0,"")],null)
        ]).ToArray();
    var bigSchema=new DatabaseSchema(SavedQueryPolicy.DatabaseName,DateTimeOffset.UtcNow,true,salesObjects,[],[]);
    var salesEntry=new LibraryEntry(Guid.NewGuid(),"knowledge","BZSalesForLogOn","Το view BZSalesForLogOn έχει τις πωλήσεις.","","","","","user",DateTimeOffset.UtcNow,false);
    var service=new KnowledgeRetrieval(libraryConfig,new FakeAiClients(_=>throw new Exception("No AI needed")));
    var core=new CompanyKnowledge(testEnvironment,largeLibrary).ReadCore().GetAwaiter().GetResult();
    var context=service.Select("πωλήσεις salescol1",core,new("rev",[salesEntry],""),new("srev",bigSchema),CancellationToken.None,false).GetAwaiter().GetResult();
    Assert(context.Schema.Any(t=>t.Name=="BZSalesForLogOn"));
    Assert(context.Schema.Any(t=>t.Name=="COMITEMS"));
});
Check("SchemaGraph extracts View joins and infers PK/ID/Code joins without declared FKs",()=>{
    var noFkSchema=new DatabaseSchema(SavedQueryPolicy.DatabaseName,DateTimeOffset.UtcNow,true,[
        new SchemaObject("dbo","PRDTRADES","TABLE","Production headers",[new SchemaColumn("BZID","int",false,1,""),new SchemaColumn("BZCOMPID","smallint",false,0,""),new SchemaColumn("BZDATE","datetime",false,0,""),new SchemaColumn("BZBOMID","int",true,0,"")],null),
        new SchemaObject("dbo","PRDTRADELINES","TABLE","Production lines",[new SchemaColumn("BZID","int",false,1,""),new SchemaColumn("BZPRDTRADESID","int",false,0,""),new SchemaColumn("BZITEMID","int",false,0,"")],null),
        new SchemaObject("dbo","PRDBOM","TABLE","BOM",[new SchemaColumn("BZID","int",false,1,""),new SchemaColumn("BZCODE","varchar(25)",false,0,"")],null),
        new SchemaObject("dbo","COMITEMS","TABLE","Items",[new SchemaColumn("BZID","int",false,1,""),new SchemaColumn("BZCODE","varchar(25)",false,0,""),new SchemaColumn("BZDESC","varchar(100)",true,0,"")],null),
        new SchemaObject("dbo","vProdHelper","VIEW","",[new SchemaColumn("BZCODE","varchar(25)",false,0,"")], "CREATE VIEW dbo.vProdHelper AS SELECT i.BZCODE FROM dbo.PRDTRADELINES l INNER JOIN dbo.COMITEMS i ON i.BZID = l.BZITEMID")
    ],[],[]);
    var graph=SchemaGraph.Build(noFkSchema);
    Assert(graph.ViewJoins.Any(e=>e.ChildTable=="PRDTRADELINES" && e.ChildColumn=="BZITEMID" && e.ParentTable=="COMITEMS" && e.ParentColumn=="BZID" && e.Source=="vProdHelper"));
    Assert(graph.SuggestedJoins.Any(e=>e.ChildTable=="PRDTRADELINES" && e.ChildColumn=="BZPRDTRADESID" && e.ParentTable=="PRDTRADES" && e.ParentColumn=="BZID"));
    Assert(graph.SuggestedJoins.Any(e=>e.ChildTable=="PRDTRADES" && e.ChildColumn=="BZBOMID" && e.ParentTable=="PRDBOM" && e.ParentColumn=="BZID"));
    var service=new KnowledgeRetrieval(libraryConfig,new FakeAiClients(_=>throw new Exception("No AI needed")));
    var core=new CompanyKnowledge(testEnvironment,largeLibrary).ReadCore().GetAwaiter().GetResult();
    var context=service.Select("PRDTRADES",core,new("empty",[],""),new("no-fk-rev",noFkSchema),CancellationToken.None,false).GetAwaiter().GetResult();
    Assert(context.Schema.Any(t=>t.Name=="PRDTRADELINES") && context.Schema.Any(t=>t.Name=="PRDBOM"));
    Assert(context.Knowledge.Markdown.Contains("SUGGESTED JOIN") && context.Knowledge.Markdown.Contains("VIEW JOIN"));
});
Check("Wide 200-column ERP tables fit within retrieval budget without dropping COMITEMS or trade lines",()=>{
    SchemaColumn[] WideCols(params string[] keyCols)=>keyCols.Select(k=>new SchemaColumn(k,"int",false,0,""))
        .Concat(Enumerable.Range(1,195).Select(i=>new SchemaColumn($"COL_{i}","nvarchar(100)",true,0,""))).ToArray();
    var wideSchema=new DatabaseSchema(SavedQueryPolicy.DatabaseName,DateTimeOffset.UtcNow,true,[
        new SchemaObject("dbo","CMPTRADES","TABLE","",WideCols("BZID","BZCOMPID","BZDATE","BZSECTION","BZDOCSERID"),null),
        new SchemaObject("dbo","COMCUSTDOCSERIES","TABLE","",WideCols("BZCODEID","BZCOMPID","BZSHORTCUT"),null),
        new SchemaObject("dbo","COMCUSTITEMTRADELINES","TABLE","",WideCols("BZID","BZCOMPID","BZTRADEID","BZITEMID","BZQUANTITY"),null),
        new SchemaObject("dbo","COMITEMS","TABLE","",WideCols("BZID","BZCOMPID","BZCODE","BZDESC"),null),
        new SchemaObject("dbo","CMPCOMPANIES","TABLE","",WideCols("BZCODEID","BZNAME"),null)
    ],[
        new SchemaRelation("FK_CMP_TRADES","dbo","CMPTRADES","BZCOMPID","dbo","CMPCOMPANIES","BZCODEID",1),
        new SchemaRelation("FK_CMP_SERIES","dbo","COMCUSTDOCSERIES","BZCOMPID","dbo","CMPCOMPANIES","BZCODEID",1),
        new SchemaRelation("FK_CMP_ITEMS","dbo","COMITEMS","BZCOMPID","dbo","CMPCOMPANIES","BZCODEID",1),
        new SchemaRelation("FK_LINES_TRADE","dbo","COMCUSTITEMTRADELINES","BZTRADEID","dbo","CMPTRADES","BZID",1),
        new SchemaRelation("FK_LINES_ITEM","dbo","COMCUSTITEMTRADELINES","BZITEMID","dbo","COMITEMS","BZID",1)
    ],[]);
    var service=new KnowledgeRetrieval(libraryConfig,new FakeAiClients(_=>throw new Exception("No AI needed")));
    var core=new CompanyKnowledge(testEnvironment,largeLibrary).ReadCore().GetAwaiter().GetResult();
    var context=service.Select("παραγγελίες έδρα κωδικούς σουβλάκι",core,new("empty",[],""),new("wide-rev",wideSchema),CancellationToken.None,false).GetAwaiter().GetResult();
    Assert(context.Schema.Any(t=>t.Name=="CMPTRADES") && context.Schema.Any(t=>t.Name=="COMCUSTITEMTRADELINES") && context.Schema.Any(t=>t.Name=="COMITEMS"));
    Assert(!context.Schema.Any(t=>t.Name=="CMPCOMPANIES"));
});
Check("QueryKnowledgeSuggester infers tables, joins, parameters and falls back deterministically",()=>{
    var sql="SELECT i.BZCODE, i.BZDESC, u.BZDESCR AS UnitName FROM dbo.COMITEMS i INNER JOIN dbo.COMUNITS u ON u.BZID = i.BZMUNITID WHERE i.BZCOMPID = @CompanyId AND i.BZDESC LIKE @SearchTerm";
    var req=new SuggestKnowledgeRequest("Φέρε είδη με μονάδα μέτρησης", "Επιστράφηκαν 12 είδη με μονάδα KG/TEM.", sql, new(){["@SearchTerm"]="%σουβλάκι%"}, ["BZCODE","BZDESC","UnitName"], ["nvarchar","nvarchar","nvarchar"], [["100","ΣΟΥΒΛΑΚΙ","ΤΕΜ"]], 12, ["Το JOIN COMUNITS δεν έχει δηλωμένο FK."], "2026-12-10", 1, "Αυτόματη αναζήτηση", [new("user","Ποιες παραγγελίες έχουν σουβλάκι;",null,null,null,null,null)]);
    var core=new CompanyKnowledge(testEnvironment,largeLibrary).ReadCore().GetAwaiter().GetResult();

    var offlineConfig=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>()).Build();
    var fallback=new QueryKnowledgeSuggester(offlineConfig,new FakeAiClients(_=>throw new Exception("Should not call AI")))
        .Suggest(req,core,null,CancellationToken.None).GetAwaiter().GetResult();
    Assert(!fallback.UsedAi && fallback.Kind=="query");
    Assert(fallback.Content.Contains("COMITEMS") && fallback.Content.Contains("COMUNITS") && fallback.Content.Contains("COMUNITS.BZID = COMITEMS.BZMUNITID"));
    Assert(fallback.Parameters.Contains("@SearchTerm") && fallback.Results.Contains("UnitName"));
    Assert(fallback.Limitations.Contains("FK"));

    var aiSuggester=new QueryKnowledgeSuggester(aiConfig,new FakeAiClients(async httpReq=>{
        using var payload=JsonDocument.Parse(await httpReq.Content!.ReadAsStringAsync());
        Assert(payload.RootElement.GetProperty("input").GetString()!.Contains("COMUNITS"));
        return FakeAiClients.Response(new { kind="query", title="Είδη με μονάδα μέτρησης (COMUNITS)", content="Το query ενώνει COMITEMS και COMUNITS μέσω BZMUNITID = BZID για να εμφανίζει τη μονάδα μέτρησης.", parameters="@SearchTerm: φίλτρο περιγραφής, @CompanyId: εταιρεία", results="Κωδικός, περιγραφή και μονάδα μέτρησης (UnitName)", limitations="Join COMUNITS χωρίς δηλωμένο FK." });
    }));
    var aiResult=aiSuggester.Suggest(req,core,null,CancellationToken.None).GetAwaiter().GetResult();
    Assert(aiResult.UsedAi && aiResult.Title=="Είδη με μονάδα μέτρησης (COMUNITS)" && aiResult.Content.Contains("BZMUNITID = BZID"));
});
Check("AiUsageTracker persists daily tokens and estimates USD cost from OpenAI usage payloads",()=>{
    var usageDir=Path.Combine(testDirectory,"usage-test");
    var usageCfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["Usage:Directory"]=usageDir,["AI:Model"]="gpt-4.1-mini"}).Build();
    var tracker=new AiUsageTracker(testEnvironment,usageCfg);
    using var doc=JsonDocument.Parse("""{"status":"completed","usage":{"input_tokens":1000000,"input_tokens_details":{"cached_tokens":200000},"output_tokens":500000,"total_tokens":1500000}}""");
    tracker.RecordFromResponse("gpt-4.1-mini",doc.RootElement);
    var summary=tracker.GetTodaySummary("gpt-4.1-mini");
    Assert(summary.Requests==1 && summary.InputTokens==1000000 && summary.CachedTokens==200000 && summary.OutputTokens==500000 && summary.TotalTokens==1500000);
    // 800k uncached * $0.40/M + 200k cached * $0.10/M + 500k output * $1.60/M = $0.32 + $0.02 + $0.80 = $1.14
    Assert(summary.PricingKnown && summary.EstimatedCostUsd==1.14m);
    var reloaded=new AiUsageTracker(testEnvironment,usageCfg).GetTodaySummary("gpt-4.1-mini");
    Assert(reloaded.TotalTokens==1500000 && reloaded.EstimatedCostUsd==1.14m);
    using var stored=JsonDocument.Parse(File.ReadAllText(Path.Combine(usageDir,"daily-usage.json")));
    var modelUsage=stored.RootElement[0].GetProperty("modelUsage")[0];
    Assert(modelUsage.GetProperty("model").GetString()=="gpt-4.1-mini" && modelUsage.GetProperty("cachedTokens").GetInt64()==200000);
    using var actualModel=JsonDocument.Parse("""{"model":"different-model","usage":{"input_tokens":10,"output_tokens":5,"total_tokens":15}}""");
    tracker.RecordFromResponse("requested-model",actualModel.RootElement);
    using var updated=JsonDocument.Parse(File.ReadAllText(Path.Combine(usageDir,"daily-usage.json")));
    Assert(updated.RootElement[0].GetProperty("modelUsage").GetArrayLength()==2);
    Assert(updated.RootElement[0].GetProperty("modelUsage")[1].GetProperty("model").GetString()=="different-model");
});
Check("SqlRetoucher generates aligned SSMS DECLARE scripts and rejects unsafe AI output",()=>{
    const string sql="SELECT v.BZTRADEID, i.BZDESC FROM dbo.CustSumItemOrdersRepView AS v INNER JOIN dbo.COMITEMS AS i ON i.BZID = v.BZITEMID WHERE v.BZCOMPID = @CompanyId AND v.BZFYEARID = @FiscalYearId AND v.BZSTOREID = @AthensStoreId AND v.BZDATE >= @From AND v.BZDATE < @To AND i.BZDESC COLLATE Greek_CI_AI LIKE @Gyro";
    var req=new SqlRetouchRequest(sql,new(){["@AthensStoreId"]="6",["@Gyro"]="%ΓΥΡΟ%"},"2026-12-10",6);
    var offline=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>()).Build();
    var det=new SqlRetoucher(offline,new FakeAiClients(_=>throw new Exception("No AI"))).Retouch(req,CancellationToken.None).GetAwaiter().GetResult();
    Assert(!det.UsedAi);
    Assert(det.Sql.Contains("DECLARE @CompanyId") && det.Sql.Contains("DECLARE @FiscalYearId") && det.Sql.Contains("2026"));
    Assert(det.Sql.Contains("DECLARE @AthensStoreId") && det.Sql.Contains("INT") && det.Sql.Contains("= 6;"));
    Assert(det.Sql.Contains("DECLARE @From") && det.Sql.Contains("'2026-12-10'") && det.Sql.Contains("'2026-12-11'"));
    Assert(det.Sql.Contains("N'%ΓΥΡΟ%'"));

    var unsafeAi=new SqlRetoucher(aiConfig,new FakeAiClients(_=>Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=System.Net.Http.Json.JsonContent.Create(new{status="completed",output=new[]{new{type="message",content=new[]{new{type="output_text",text=JsonSerializer.Serialize(new{sql="DELETE FROM dbo.COMITEMS;"})}}}}})})));
    var safeFallback=unsafeAi.Retouch(req,CancellationToken.None).GetAwaiter().GetResult();
    Assert(!safeFallback.UsedAi && !safeFallback.Sql.Contains("DELETE"));

    var goodAi=new SqlRetoucher(aiConfig,new FakeAiClients(_=>Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=System.Net.Http.Json.JsonContent.Create(new{status="completed",output=new[]{new{type="message",content=new[]{new{type="output_text",text=JsonSerializer.Serialize(new{sql="DECLARE @CompanyId INT = 1;\nSELECT 1;"})}}}}})})));
    var retouched=goodAi.Retouch(req,CancellationToken.None).GetAwaiter().GetResult();
    Assert(retouched.UsedAi && retouched.Sql.StartsWith("DECLARE @CompanyId"));
});
Check("GeneratedQueryPolicy accepts multi-unit conditional SUM(CASE WHEN ...) pivot queries",()=>{
    var known=new KnownTable[]{
        new("dbo","CustSumItemOrdersRepView",["BZCOMPID","BZTRADEID","BZINVO","BZDATE","BZTRADER","BZITEMID","BZQUANTITY","BZCNTUNITSHORT","BZLINENUM"]),
        new("dbo","COMITEMS",["BZID","BZCOMPID","BZCODE","BZDESC"])
    };
    const string sql="SELECT v.BZTRADEID, v.BZINVO, v.BZTRADER, i.BZCODE, i.BZDESC, SUM(CASE WHEN v.BZCNTUNITSHORT = @UnitKil THEN v.BZQUANTITY ELSE 0 END) AS QtyKil, SUM(CASE WHEN v.BZCNTUNITSHORT = @UnitTem THEN v.BZQUANTITY ELSE 0 END) AS QtyTem FROM dbo.CustSumItemOrdersRepView AS v INNER JOIN dbo.COMITEMS AS i ON i.BZID = v.BZITEMID WHERE v.BZCOMPID = @CompanyId AND i.BZCOMPID = @CompanyId GROUP BY v.BZTRADEID, v.BZINVO, v.BZTRADER, i.BZCODE, i.BZDESC";
    var prepared=GeneratedQueryPolicy.Prepare(sql,known,new(){["@UnitKil"]="ΚΙΛ",["@UnitTem"]="ΤΕΜ"},requireCompanyScope:true);
    Assert(prepared.Contains("QtyKil") && prepared.Contains("QtyTem") && prepared.Contains("GROUP BY"));
});
Check("Entersoft source isolates schema catalog and routes queries without BZCOMPID scope",()=>{
    var entSchemaCat=new SchemaCatalog(testEnvironment,libraryConfig,DataSources.Entersoft);
    var esDb=new DatabaseSchema("ES00Kasidis",DateTimeOffset.UtcNow,true,[
        new SchemaObject("dbo","ESFIItem","TABLE","", [new("GID","uniqueidentifier",false,1,""),new("Code","nvarchar(50)",false,0,""),new("Description","nvarchar(120)",true,0,"")],null)
    ],[],[]);
    var saved=entSchemaCat.Save(esDb).GetAwaiter().GetResult();
    Assert(saved.Data.Database=="ES00Kasidis");
    var reloaded=new SchemaCatalog(testEnvironment,libraryConfig,DataSources.Entersoft).Read().GetAwaiter().GetResult();
    Assert(reloaded is not null && reloaded.Data.Database=="ES00Kasidis");

    var core=new KnowledgeSnapshot("entersoft-core","rev","# Entersoft ERP",[],[ ]);
    var router=new IntentRouter(aiConfig,new FakeAiClients(async req=>{
        using var payload=JsonDocument.Parse(await req.Content!.ReadAsStringAsync());
        var instr=payload.RootElement.GetProperty("instructions").GetString()!;
        Assert(!instr.Contains("stock, coverage, shortages") && !instr.Contains("BZPRDTRADESID") && !instr.Contains("BZCNTUNITSHORT"));
        Assert(instr.Contains($"up to {GeneratedQueryPolicy.MaxTables} tables/views"));
        return FakeAiClients.Response(new{operation="generated-query",parameters=new[]{new{name="@Search",value="%ΚΟΤ%"}},sql="SELECT i.Code, i.Description FROM [ES00Kasidis].[dbo].[ESFIItem] AS i WHERE i.Description LIKE @Search",answer="",evidence=Array.Empty<string>()});
    }));
    var decision=router.Route(new AskRequest("Είδη Entersoft",new DateOnly(2026,12,10),4,null,null,null,DataSources.Entersoft),core,CancellationToken.None,[],[new("dbo","ESFIItem",["GID","Code","Description"])],"ES00Kasidis").GetAwaiter().GetResult();
    Assert(decision.Operation=="generated-query" && !decision.Sql!.Contains("BZCOMPID"));
});
Check("GeneratedQueryPolicy supports 16-table self-joined Entersoft fulfillment chains up to MaxTables",()=>{
    var esTables=new KnownTable[]{
        new("dbo","ESFILineItem",["GID","fDocumentGID","fItemGID","fItemMUGID","Quantity","QtyBaseMU","QtyAlternateMU","fCompanyCode"]),
        new("dbo","ESFIDocumentTrade",["GID","ADCode","ADRegistrationDate","TradeAccountType","ADCancelState","fTradeAccountGID","fADDocumentTypeGID"]),
        new("dbo","ESFIItem",["GID","Code","Description"]),
        new("dbo","ESFITradeAccount",["GID","Code","Name"]),
        new("dbo","ESMMItemMU",["GID","fMUCode"]),
        new("dbo","ESMMZMeasurementUnit",["Code"]),
        new("dbo","ESFIDocumentType",["GID"]),
        new("dbo","ESFILineItemFulfillment",["fSourceLineItemGID","fTargetLineItemGID","fSourceDocumentGID"])
    };
    const string sql16="""
SELECT t0.ADCode AS DeliveryCode, c.Name AS CustomerName, i.Code AS ItemCode, i.Description,
       l0.QtyBaseMU AS DeliveryQty, l3.QtyBaseMU AS OrderQty, t3.ADCode AS OrderCode,
       ISNULL(l0.QtyBaseMU, 0) - ISNULL(l3.QtyBaseMU, 0) AS DiffQty
FROM dbo.ESFILineItem AS l0
LEFT JOIN dbo.ESFIItem AS i ON l0.fItemGID = i.GID
INNER JOIN dbo.ESFIDocumentTrade AS t0 ON l0.fDocumentGID = t0.GID
LEFT JOIN dbo.ESMMItemMU AS imu ON l0.fItemMUGID = imu.GID
LEFT JOIN dbo.ESFILineItemFulfillment AS f1 ON l0.GID = f1.fTargetLineItemGID
LEFT JOIN dbo.ESFIDocumentType AS dt ON t0.fADDocumentTypeGID = dt.GID
LEFT JOIN dbo.ESMMZMeasurementUnit AS mu ON imu.fMUCode = mu.Code
INNER JOIN dbo.ESFITradeAccount AS c ON t0.fTradeAccountGID = c.GID
LEFT JOIN dbo.ESFILineItem AS l1 ON f1.fSourceLineItemGID = l1.GID
LEFT JOIN dbo.ESFIDocumentTrade AS t1 ON f1.fSourceDocumentGID = t1.GID
LEFT JOIN dbo.ESFILineItemFulfillment AS f2 ON l1.GID = f2.fTargetLineItemGID
LEFT JOIN dbo.ESFIDocumentTrade AS t2 ON f2.fSourceDocumentGID = t2.GID
LEFT JOIN dbo.ESFILineItem AS l2 ON f2.fSourceLineItemGID = l2.GID
LEFT JOIN dbo.ESFILineItemFulfillment AS f3 ON l2.GID = f3.fTargetLineItemGID
INNER JOIN dbo.ESFILineItem AS l3 ON f3.fSourceLineItemGID = l3.GID
LEFT JOIN dbo.ESFIDocumentTrade AS t3 ON l3.fDocumentGID = t3.GID
WHERE t0.ADRegistrationDate BETWEEN @FromDate AND @ToDate
  AND l0.fCompanyCode = @EsCompany
  AND c.Name COLLATE Greek_CI_AI LIKE @Customer
  AND ISNULL(l0.QtyBaseMU, 0) - ISNULL(l3.QtyBaseMU, 0) <> 0
""";
    var prepared=GeneratedQueryPolicy.Prepare(sql16,esTables,new(){["@FromDate"]="2026-12-10",["@ToDate"]="2026-12-10 23:59:59",["@EsCompany"]="001",["@Customer"]="%ΜΕΤΡΟ%"},"ES00Kasidis");
    Assert(prepared.Contains("CustomerName") && prepared.Contains("DiffQty"));

    var joins21=string.Join("\n",Enumerable.Range(1,GeneratedQueryPolicy.MaxTables).Select(n=>$"INNER JOIN dbo.ESFIItem AS i{n} ON i{n}.GID = l0.fItemGID"));
    Reject(()=>GeneratedQueryPolicy.Prepare($"SELECT l0.GID FROM dbo.ESFILineItem AS l0\n{joins21}",esTables,new(),"ES00Kasidis"));
});
Check("SchemaGraph infers Entersoft GID and f*GID key joins without declared FKs",()=>{
    var esSchema=new DatabaseSchema("ES00Kasidis",DateTimeOffset.UtcNow,true,[
        new("dbo","ESFIItem","TABLE","", [new("GID","uniqueidentifier",false,1,""),new("Code","nvarchar(50)",false,0,"")],null),
        new("dbo","ESFITradeAccount","TABLE","", [new("GID","uniqueidentifier",false,1,""),new("Name","nvarchar(120)",true,0,"")],null),
        new("dbo","ESFILineItem","TABLE","", [new("GID","uniqueidentifier",false,1,""),new("fItemGID","uniqueidentifier",false,0,""),new("fTradeAccountGID","uniqueidentifier",true,0,"")],null)
    ],[],[]);
    var graph=SchemaGraph.Build(esSchema);
    Assert(graph.SuggestedJoins.Any(e=>e.ChildTable=="ESFILineItem" && e.ChildColumn=="fItemGID" && e.ParentTable=="ESFIItem" && e.ParentColumn=="GID"));
    Assert(graph.SuggestedJoins.Any(e=>e.ChildTable=="ESFILineItem" && e.ChildColumn=="fTradeAccountGID" && e.ParentTable=="ESFITradeAccount" && e.ParentColumn=="GID"));
});
Check("KnowledgeLibrary ParseImportDocument and SaveBatch import Markdown and SQL files safely",()=>{
    var batchLib=new KnowledgeLibrary(testEnvironment,libraryConfig,Path.Combine(testDirectory,"batch-es"));
    var md="## Κανόνας Entersoft\nΤα κλειδιά είναι GID.\n\n## Είδη Entersoft\nΦέρνει είδη.\n```sql\nSELECT Code FROM dbo.ESFIItem;\n```";
    var drafts=KnowledgeLibrary.ParseImportDocument(md,"empty",null,"entersoft-pack.md");
    Assert(drafts.Length==2 && drafts[0].Kind=="knowledge" && drafts[1].Kind=="query");
    var (snap,added)=batchLib.SaveBatch(drafts,"empty",CancellationToken.None,"ES00Kasidis").GetAwaiter().GetResult();
    Assert(added==2 && snap.Entries.Length==2);
    var (snap2,added2)=batchLib.SaveBatch(KnowledgeLibrary.ParseImportDocument(md,snap.Revision,null,"entersoft-pack.md"),snap.Revision,CancellationToken.None,"ES00Kasidis").GetAwaiter().GetResult();
    Assert(added2==0 && snap2.Revision==snap.Revision);
});
Check("ColumnPresenter and QueryAnswer produce user-friendly Greek headers and hover descriptions",()=>{
    var entry=new LibraryEntry(Guid.NewGuid(),"query","Πωλήσεις vs Παραγγελίες","Σύγκριση παραγγελίας και παράδοσης πελάτη","SELECT Name, ADCode2, LgnDiffBasicMU1 FROM dbo.ESFILineItem","","","Test","",DateTimeOffset.UtcNow,true);
    var tbl=new QueryTable(scope,"user-test","rev",DateTimeOffset.UtcNow,["Name","ADCode2","LgnDiffBasicMU1","CustomAmountKg"],["nvarchar","nvarchar","decimal","decimal"],new(){new string?[]{"ΜΕΤΡΟ","ΤΔΑ-1","-2.50","10"}});
    var defaults=ColumnPresenter.BuildDefaults(entry,tbl);
    Assert(defaults[0].Label=="Επωνυμία Πελάτη" && defaults[1].Label.Contains("ΠΔΣ") && defaults[2].Label.Contains("Διαφ.") && defaults[3].Description.Contains("CustomAmountKg"));
    var aiJson=FakeAiClients.Response(new {
        summary="Βρέθηκε 1 απόκλιση για τον πελάτη ΜΕΤΡΟ.",
        columns=new[]{
            new {name="Name",label="Πελάτης",description="Επωνυμία του πελάτη στο Entersoft."},
            new {name="LgnDiffBasicMU1",label="Απόκλιση Πώλησης–Παραγγελίας (ΚΙΛ)",description="Διαφορά ποσότητας στη βασική μονάδα μέτρησης."}
        }
    });
    var summaryRes=new QueryAnswer(aiConfig,new FakeAiClients(_=>Task.FromResult(aiJson))).SummarizeDetailed("Πελάτης ΜΕΤΡΟ",entry,tbl,CancellationToken.None).GetAwaiter().GetResult();
    Assert(summaryRes.Summary.Contains("ΜΕΤΡΟ") && summaryRes.Columns[0].Label=="Πελάτης" && summaryRes.Columns[1].Label.Contains("ΠΔΣ") && summaryRes.Columns[2].Label=="Απόκλιση Πώλησης–Παραγγελίας (ΚΙΛ)");
});
Check("EntersoftCatalog preset validates under SavedQueryPolicy with reserved date bounds only",()=>{
    var preset=EntersoftCatalog.TryGetPreset(EntersoftCatalog.ParPdsoTimDiffsId);
    Assert(preset is not null && preset.Title=="Διαφορές μεταξύ ΠΑΡ-ΠΔΣΟ-ΤΙΜ");
    var reqParams=SavedQueryPolicy.Validate(preset!.Sql,"ES00Kasidis").Where(p=>!SavedQueryPolicy.Reserved.Contains(p,StringComparer.OrdinalIgnoreCase)).ToArray();
    Assert(reqParams.Length==0 && preset.Sql.Contains("@From") && preset.Sql.Contains("@To"));
});
Console.WriteLine($"{passed} checks passed.");

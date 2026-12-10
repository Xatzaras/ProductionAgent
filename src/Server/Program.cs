using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using ProductionAgent;
using ProductionAgent.Server;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<JobBroker>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<IntentRouter>();
builder.Services.AddSingleton<CompanyKnowledge>();
builder.Services.AddSingleton<KnowledgeLibrary>();
builder.Services.AddSingleton<QueryAnswer>();
builder.Services.AddSingleton<SchemaCatalog>();
builder.Services.AddSingleton<KnowledgeRetrieval>();
builder.Services.AddSingleton<QueryKnowledgeSuggester>();
builder.Services.AddSingleton<AiUsageTracker>();
builder.Services.AddSingleton<SqlRetoucher>();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddFixedWindowLimiter("ask", options => { options.PermitLimit = 12; options.Window = TimeSpan.FromMinutes(1); options.QueueLimit = 0; });
    o.AddFixedWindowLimiter("write", options => { options.PermitLimit = 30; options.Window = TimeSpan.FromMinutes(1); options.QueueLimit = 0; });
});
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 8 * 1024 * 1024);
var config = builder.Configuration;
var userKey = config["Security:UserKey"] ?? "";
var connectorKey = config["Security:ConnectorKey"] ?? "";
if (userKey.Length < 32 || connectorKey.Length < 32 || userKey == connectorKey)
    throw new InvalidOperationException("Set distinct Security__UserKey and Security__ConnectorKey, at least 32 characters each.");
var stores = Warehouses.Select(config["AllowedStoreIds"]);
var storeId = stores.Any(w => w.Id == 4) ? 4 : stores[0].Id;
var app = builder.Build();
await app.Services.GetRequiredService<CompanyKnowledge>().ReadCore();
await app.Services.GetRequiredService<SchemaCatalog>().Read();
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps && !(config.GetValue<bool>("AllowLocalHttp") && context.Connection.RemoteIpAddress is not null && System.Net.IPAddress.IsLoopback(context.Connection.RemoteIpAddress)))
        { context.Response.StatusCode = 400; await context.Response.WriteAsJsonAsync(new { error = "HTTPS required." }); return; }
        var expected = context.Request.Path.StartsWithSegments("/api/connector") ? connectorKey : userKey;
        var supplied = context.Request.Headers.Authorization.ToString();
        if (!supplied.StartsWith("Bearer ", StringComparison.Ordinal) || !Equal(supplied[7..], expected))
        { context.Response.StatusCode = 401; await context.Response.WriteAsJsonAsync(new { error = "Μη έγκυρο κλειδί πρόσβασης." }); return; }
    }
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache, must-revalidate"
});
app.UseRateLimiter();
app.MapGet("/api/connector/schema-request", (SchemaCatalog catalog)=>new{token=catalog.RequestToken});
app.MapPost("/api/connector/schema",async(DatabaseSchema schema,SchemaCatalog catalog,HttpContext context)=>{
    try {var saved=await catalog.Save(schema,context.RequestAborted);return Results.Ok(new{saved.Revision});}
    catch(ArgumentException ex){return Results.BadRequest(new{error=ex.Message});}
}).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(64*1024*1024));
app.MapPost("/api/connector/schema-error",(SchemaCatalog catalog)=>{catalog.Failed();return Results.Ok();});
app.MapPost("/api/schema/refresh",(SchemaCatalog catalog)=>{catalog.RequestSync();return Results.Ok(new{message="Ζητήθηκε συγχρονισμός. Ο SQL connector θα τον ξεκινήσει στον επόμενο έλεγχο (έως περίπου 30 δευτερόλεπτα)."});}).RequireRateLimiting("write");
app.MapGet("/api/schema",async(SchemaCatalog catalog,HttpContext context)=>{
    var snapshot=await catalog.Read(context.RequestAborted);
    return Results.Ok(new{available=snapshot is not null,revision=snapshot?.Revision,capturedAt=snapshot?.Data.CapturedAt,database=snapshot?.Data.Database,
        tables=snapshot?.Data.Objects.Count(o=>o.Kind=="TABLE")??0,views=snapshot?.Data.Objects.Count(o=>o.Kind=="VIEW")??0,
        columns=snapshot?.Data.Objects.Sum(o=>o.Columns.Length)??0,relations=snapshot?.Data.Relations.Length??0,warnings=snapshot?.Data.Warnings??[],error=catalog.LastError});
});
app.MapGet("/api/schema/markdown",async(SchemaCatalog catalog,HttpContext context)=>{
    var snapshot=await catalog.Read(context.RequestAborted);
    return snapshot is null ? Results.NotFound(new{error="Δεν έχει συγχρονιστεί ακόμη το σχήμα."}) : Results.File(Encoding.UTF8.GetBytes(SchemaCatalog.Markdown(snapshot.Data)),"text/markdown; charset=utf-8","database-schema.md");
});
app.MapGet("/api/status", (JobBroker broker, IntentRouter router, AiUsageTracker usage, IConfiguration cfg) => new
{
    connectorLastSeen = broker.LastPoll,
    connected = broker.LastPoll is { } time && DateTimeOffset.UtcNow - time < TimeSpan.FromSeconds(15),
    aiEnabled = router.Enabled, storeId, stores,
    aiUsage = usage.GetTodaySummary(router.Enabled ? cfg["AI:Model"] : null),
    today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTimeOffset.UtcNow, "Europe/Athens").DateTime)
});
app.MapGet("/api/connector/jobs/next", (JobBroker broker) =>
{
    var job = broker.Claim();
    return job is null ? Results.NoContent() : Results.Ok(job);
});
app.MapGet("/api/knowledge", async (CompanyKnowledge knowledge, HttpContext context) =>
{
    try { return Results.Ok(await knowledge.Read(context.RequestAborted)); }
    catch (Exception ex) when (ex is IOException or InvalidDataException) { return Results.Json(new { error = "Το αρχείο εταιρικής γνώσης δεν είναι διαθέσιμο ή περιέχει μη έγκυρες εγγραφές." }, statusCode: 503); }
});
app.MapGet("/api/queries", async (KnowledgeLibrary library, HttpContext context) =>
{
    var saved = await library.Read(context.RequestAborted);
    var queries = QueryCatalog.All.Select(q => new { q.Id, q.Title, q.Summary, q.Sql, q.Documentation, q.Source, q.Revision, execution = "connector" })
        .Concat(saved.Entries.Where(e => e.Kind == "query").Select(e => new {
            Id = "user-" + e.Id.ToString("N"), e.Title, Summary = e.Content, e.Sql, Documentation = KnowledgeLibrary.RenderEntry(e),
            Source = "user-knowledge.md", Revision = saved.Revision, execution = e.Executable ? "saved" : "reference" }));
    return Results.Ok(new { queries, note = "Τα αποθηκευμένα SELECT είναι άμεσα διαθέσιμα στο AI και στον connector. Η εκτέλεση γίνεται όταν ζητηθούν δεδομένα, όχι κατά την αποθήκευση." });
});
app.MapGet("/api/library", async (KnowledgeLibrary library, HttpContext context) =>
{
    try { return Results.Ok(await library.Read(context.RequestAborted)); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { return Results.Json(new { error = "Η αποθηκευμένη γνώση δεν είναι διαθέσιμη. Ελέγξτε τον φάκελο δεδομένων." }, statusCode: 503); }
});
app.MapPost("/api/library/preview", (LibraryDraft draft) =>
{
    try { return Results.Ok(new { markdown = KnowledgeLibrary.RenderEntry(KnowledgeLibrary.Normalize(draft)) }); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
}).RequireRateLimiting("write");
app.MapPost("/api/library/suggest", async (SuggestKnowledgeRequest request, QueryKnowledgeSuggester suggester, CompanyKnowledge knowledge, SchemaCatalog schemaCatalog, HttpContext context) =>
{
    var core = await knowledge.ReadCore(context.RequestAborted);
    var currentSchema = await schemaCatalog.Read(context.RequestAborted);
    return Results.Ok(await suggester.Suggest(request, core, currentSchema, context.RequestAborted));
}).RequireRateLimiting("write");
app.MapPost("/api/sql/retouch", async (SqlRetouchRequest request, SqlRetoucher retoucher, HttpContext context) =>
{
    try { return Results.Ok(await retoucher.Retouch(request, context.RequestAborted)); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
}).RequireRateLimiting("write");
app.MapPost("/api/library", async (LibraryDraft draft, KnowledgeLibrary library, HttpContext context) =>
{
    try { return Results.Ok(await library.Save(draft, context.RequestAborted)); }
    catch (LibraryConflictException) { return Results.Conflict(new { error = "Η γνώση άλλαξε από άλλη καταχώριση. Ανανεώστε τη λίστα και αποθηκεύστε ξανά· το κείμενό σας παραμένει στη φόρμα." }); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (IOException) { return Results.Json(new { error = "Δεν επιβεβαιώθηκε αποθήκευση. Ανανεώστε τη λίστα και επαναλάβετε με την ίδια καταχώριση." }, statusCode: 503); }
}).RequireRateLimiting("write");
app.MapGet("/api/library/markdown", async (CompanyKnowledge knowledge, HttpContext context) =>
    Results.File(Encoding.UTF8.GetBytes((await knowledge.Read(context.RequestAborted)).Markdown), "text/markdown; charset=utf-8", "ai-knowledge.md"));
app.MapPost("/api/export/excel", (ExcelExportRequest request) =>
{
    try
    {
        var bytes = ExcelExport.BuildXlsx(request);
        return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "production-results.xlsx");
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
});
app.MapPost("/api/connector/jobs/{id:guid}/result", (Guid id, JobResult result, JobBroker broker) =>
{
    try { return broker.Complete(id, result) ? Results.Ok() : Results.Conflict(new { error = "Expired, unknown or already completed job." }); }
    catch (ArgumentException) { return Results.BadRequest(new { error = "Invalid result data or scope." }); }
});
app.MapPost("/api/ask", async (AskRequest request, JobBroker broker, IntentRouter router, CompanyKnowledge knowledge, KnowledgeLibrary library, QueryAnswer queryAnswer, SchemaCatalog schemaCatalog, KnowledgeRetrieval retrieval, HttpContext context) =>
{
    if (!stores.Any(w => w.Id == request.StoreId) || request.Date.Year < 2020 || request.Date.Year > 2100 || request.Question is null || request.Question.Length > 2000)
        return Results.BadRequest(new { error = "Μη έγκυρη ημερομηνία, αποθήκη ή ερώτημα." });
    var librarySnapshot=await library.Read(context.RequestAborted);
    var queries=librarySnapshot.Entries.Where(q=>q.Kind=="query" && q.Executable).Where(q=>{try { SavedQueryPolicy.Validate(q.Sql);return true; } catch(ArgumentException) { return false; }}).ToArray();
    var parameters=request.Parameters ?? new Dictionary<string,string>();
    LibraryEntry? generatedEntry=null;
    KnownTable[]? generatedSchema=null;
    string[] queryWarnings=[];
    var generationRevision=librarySnapshot.Revision;
    var operation = request.Operation;
    var routedBy = "Έτοιμη λειτουργία — χωρίς AI";
    if (operation is null)
    {
        if (string.IsNullOrWhiteSpace(request.Question)) return Results.BadRequest(new { error = "Γράψτε ένα ερώτημα." });
        try
        {
            var core = await knowledge.ReadCore(context.RequestAborted);
            var currentSchema = await schemaCatalog.Read(context.RequestAborted);
            var retrieved=await retrieval.Select(request.Question,core,librarySnapshot,currentSchema,context.RequestAborted,history:request.History);
            var snapshot=retrieved.Knowledge;
            generationRevision=snapshot.Revision;
            queries=retrieved.Queries;
            var decision = await router.Route(request, snapshot, context.RequestAborted, queries,retrieved.Schema);
            if (decision.Operation == "knowledge")
                return Results.Ok(new { kind = "knowledge", summary = decision.Answer, source = snapshot.Source,
                    revision = snapshot.Revision, evidence = decision.Evidence });
            if (decision.Operation == "conversation")
                return Results.Ok(new { kind = "conversation", summary = decision.Answer, source = "Συνομιλία & Εταιρική Γνώση",
                    revision = snapshot.Revision });
            if(decision.Operation=="unsupported" && !string.IsNullOrWhiteSpace(decision.Answer))
                return Results.Ok(new {kind="clarification",summary=decision.Answer});
            if(decision.Operation=="generated-query")
            {
                generatedSchema=decision.Schema;
                queryWarnings=GeneratedQueryPolicy.FindUnverifiedJoins(decision.Sql!,currentSchema?.Data.Relations ?? []);
                var limitations=string.Join(" ",new[]{"Το query βασίζεται στην τελευταία διαθέσιμη απογραφή σχήματος ή στα τεκμηριωμένα παραδείγματα."}.Concat(queryWarnings));
                generatedEntry=new LibraryEntry(Guid.NewGuid(),"query","Αυτόματη αναζήτηση",request.Question,decision.Sql!,"Αυτόματο SELECT για το συγκεκριμένο ερώτημα.","Οι στήλες του αποτελέσματος.",limitations,"AI / αποθηκευμένα παραδείγματα",DateTimeOffset.UtcNow,true);
            }
            operation = decision.Operation;
            parameters = decision.Parameters ?? new();
            routedBy = "AI αναγνώριση ερωτήματος / υπολογισμοί C#";
        }
        catch (ArgumentException ex) { return Results.Json(new {error="Το προτεινόμενο query δεν εκτελέστηκε: "+ex.Message},statusCode:422); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or TaskCanceledException or IOException or InvalidDataException or KeyNotFoundException or ArgumentException)
        { return Results.Json(new { error = "Δεν ήταν δυνατή η τεκμηριωμένη απάντηση AI. Ελέγξτε τη ρύθμιση AI και το αρχείο γνώσης ή χρησιμοποιήστε μια έτοιμη λειτουργία." }, statusCode: 503); }
    }
    var selected=generatedEntry ?? queries.FirstOrDefault(q=>"user-"+q.Id.ToString("N")==operation);
    SavedQuery? savedQuery=null;
    if(selected is not null)
    {
        try { SavedQueryPolicy.ValidateValues(selected.Sql,parameters); }
        catch(ArgumentException ex) { return Results.BadRequest(new {error=ex.Message}); }
        savedQuery=new(generatedEntry is null ? operation! : "generated-"+generatedEntry.Id.ToString("N"),selected.Title,selected.Sql,generatedEntry is null ? librarySnapshot.Revision : generationRevision,parameters,generatedSchema);
    }
    if (selected is null && !Operations.Valid(operation)) return Results.BadRequest(new { error = "Δεν βρέθηκε κατάλληλο ενεργό query ή λείπουν απαραίτητες τιμές. Δώστε τις παραμέτρους στην ερώτηση και ελέγξτε την περιγραφή του query." });
    (Job Job, Task<JobResult> Result) pending;
    try { pending = broker.Add(savedQuery is null ? operation! : "saved-query", new(request.Date, request.StoreId), savedQuery); }
    catch (InvalidOperationException) { return Results.Json(new { error = "Η υπηρεσία είναι απασχολημένη." }, statusCode: 429); }
    try
    {
        var result = await pending.Result.WaitAsync(TimeSpan.FromSeconds(50), context.RequestAborted);
        if (result.Error is not null) return Results.Json(new { error = result.Error, requestId = pending.Job.Id, sql = generatedEntry is not null ? selected?.Sql : null, parameters = generatedEntry is not null ? parameters : null, generated = generatedEntry is not null, scope = request.Date.ToString("yyyy-MM-dd"), storeId = request.StoreId }, statusCode: 422);
        if(selected is not null && result.Table is not null)
        {
            var summary=$"Το query «{selected.Title}» επέστρεψε {result.Table.Rows.Count} εγγραφές.";
            var aiSummary=false;
            if(router.Enabled && !string.IsNullOrWhiteSpace(request.Question))
            {
                try { summary=await queryAnswer.Summarize(request.Question,selected,result.Table,context.RequestAborted,request.History);aiSummary=true; }
                catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException) { summary+=" Η σύνοψη AI δεν ήταν διαθέσιμη· εμφανίζονται τα αποτελέσματα SQL."; }
            }
            return Results.Ok(new {kind="query",summary,source="SQL / ERP",requestId=pending.Job.Id,queryTitle=selected.Title,table=result.Table,aiSummary,generated=generatedEntry is not null,sql=selected.Sql,parameters,scope=request.Date.ToString("yyyy-MM-dd"),storeId=request.StoreId,warnings=queryWarnings});
        }
        return Results.Ok(Coverage.Calculate(pending.Job.Id, operation!, result.Data!, routedBy));
    }
    catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
    { return Results.Json(new { error = "Ο connector δεν απάντησε εγκαίρως. Ελέγξτε ότι εκτελείται και επαναλάβετε.", requestId = pending.Job.Id }, statusCode: 504); }
    finally { broker.Remove(pending.Job.Id); }
}).RequireRateLimiting("ask");
app.Run();

static bool Equal(string a, string b) => CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

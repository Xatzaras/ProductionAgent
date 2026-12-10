using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ProductionAgent;

namespace ProductionAgent.Connector;

public sealed class ConnectorWorker(IConfiguration config, ILogger<ConnectorWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var uri = new Uri(config["Connector:ServerUrl"] ?? "http://127.0.0.1:5188");
        if (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback && config.GetValue<bool>("Connector:AllowLocalHttp")))
            throw new InvalidOperationException("Connector requires HTTPS (except explicitly enabled local demo).");
        var key = config["Connector:Key"] ?? "";
        if (key.Length < 32) throw new InvalidOperationException("Set Connector__Key to the server connector key.");
        var mode = config["Connector:Mode"] ?? "Demo";
        if (mode is not ("Demo" or "Sql")) throw new InvalidOperationException("Mode must be Demo or Sql.");
        if (mode == "Sql") SqlSource.ValidateConfiguration(config);
        var stores = Warehouses.Select(config["Connector:StoreIds"]);
        var hasEntersoft = !string.IsNullOrWhiteSpace(config["EntersoftSql:ConnectionString"]);
        var jobsPath = hasEntersoft ? "/api/connector/jobs/next?entersoft=1" : "/api/connector/jobs/next";
        using var client = new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        logger.LogInformation("Connector running in {Mode} mode (Entersoft={Entersoft}). Only outbound requests; no listener.", mode, hasEntersoft);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var response = await client.GetAsync(jobsPath, stoppingToken);
                if (response.StatusCode == HttpStatusCode.NoContent) { await Task.Delay(1500, stoppingToken); continue; }
                response.EnsureSuccessStatusCode();
                var job = await response.Content.ReadFromJsonAsync<Job>(stoppingToken) ?? throw new InvalidOperationException("Empty job.");
                JobResult result;
                try
                {
                    if (!(Operations.Valid(job.Operation) || (job.Operation == "saved-query" && job.Query is not null)) || !stores.Any(w => w.Id == job.Scope.StoreId) || job.ExpiresAt <= DateTimeOffset.UtcNow)
                        throw new InvalidOperationException("Unsupported operation, scope or expired job.");
                    if(job.Operation == "saved-query")
                    {
                        var isEntersoftJob = DataSources.Normalize(job.Source) == DataSources.Entersoft;
                        if(mode != "Sql" && !(isEntersoftJob && hasEntersoft)) result=new(job.Lease,null,"Τα αποθηκευμένα queries απαιτούν πραγματικό SQL connector. Δεν εκτελούνται με δοκιμαστικά δεδομένα.");
                        else result=new(job.Lease,null,null,await SqlSource.ReadQuery(config,job,stoppingToken));
                    }
                    else
                    {
                        var data = mode == "Demo" ? DemoSource.Read(job.Scope) : await SqlSource.Read(config, job.Scope, stoppingToken);
                        result = new(job.Lease, data, null);
                    }
                }
                catch (ConnectorRuleException ex)
                {
                    logger.LogWarning("Query {JobId} rejected ({Code}).", job.Id, ex.Code);
                    result = new(job.Lease, null, ex.Message);
                }
                catch (ArgumentException ex)
                {
                    logger.LogWarning("Query {JobId} invalid ({ErrorType}).", job.Id, ex.GetType().Name);
                    result = new(job.Lease, null, ex.Message);
                }
                catch (SqlException ex)
                {
                    // Log only error number, never SQL text, connection string or database exception details.
                    logger.LogWarning("Query {JobId} failed (SqlException #{SqlNumber}).", job.Id, ex.Number);
                    var sqlError = ex.Number switch
                    {
                        207 => "Μη έγκυρο όνομα στήλης στο SQL query (SQL #207).",
                        208 => "Ο πίνακας ή το view δεν βρέθηκε στη βάση ή δεν υπάρχει πρόσβαση (SQL #208).",
                        229 or 230 => "Δεν υπάρχουν δικαιώματα SELECT στον επιλεγμένο πίνακα/στήλη (SQL #229).",
                        468 => "Σύγκρουση collation στο ερώτημα SQL (SQL #468).",
                        -2 => "Το ερώτημα ξεπέρασε το χρονικό όριο (20 δευτερόλεπτα) στον SQL Server.",
                        _ => $"Η εκτέλεση SQL στον connector απέτυχε (SQL #{ex.Number}). Ελέγξτε σύνδεση, εταιρεία, οικονομική χρήση, δικαιώματα SELECT και σχήμα βάσης."
                    };
                    result = new(job.Lease, null, sqlError);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // Log only type, never SQL text/connection string or database exception details.
                    logger.LogWarning("Query {JobId} failed ({ErrorType}).", job.Id, ex.GetType().Name);
                    result = new(job.Lease, null, "Η ανάκτηση από την πηγή απέτυχε. Ελέγξτε σύνδεση, εταιρεία, οικονομική χρήση, δικαιώματα SELECT και σχήμα βάσης στον connector.");
                }
                // Retry a completed read's delivery without re-running SQL.
                for (var attempt = 0; attempt < 3 && DateTimeOffset.UtcNow < job.ExpiresAt; attempt++)
                {
                    try
                    {
                        using var sent = await client.PostAsJsonAsync($"/api/connector/jobs/{job.Id}/result", result, stoppingToken);
                        if (sent.StatusCode == HttpStatusCode.Conflict) break;
                        sent.EnsureSuccessStatusCode();
                        logger.LogInformation("Completed job {JobId} ({Operation}).", job.Id, job.Operation);
                        break;
                    }
                    catch (HttpRequestException) when (attempt < 2) { await Task.Delay(1000, stoppingToken); }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogWarning("Server communication failed ({ErrorType}); retrying in 5s.", ex.GetType().Name);
                try { await Task.Delay(5000, stoppingToken); } catch (OperationCanceledException) { break; }
            }
        }
    }
}

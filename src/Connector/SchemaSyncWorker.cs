using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ProductionAgent.Connector;

public record SchemaRequest(string Token);

public sealed class SchemaSyncWorker(IConfiguration config, ILogger<SchemaSyncWorker> logger) : BackgroundService
{
    private sealed class SyncState
    {
        public string? Token;
        public DateTimeOffset LastSynced = DateTimeOffset.MinValue;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var mode = config["Connector:Mode"] ?? "Demo";
        var hasEntersoft = !string.IsNullOrWhiteSpace(config["EntersoftSql:ConnectionString"]);
        if (mode != "Sql" && !hasEntersoft) return;

        var uri = new Uri(config["Connector:ServerUrl"] ?? "http://127.0.0.1:5188");
        if (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback && config.GetValue<bool>("Connector:AllowLocalHttp")))
            throw new InvalidOperationException("Schema sync requires HTTPS.");

        using var client = new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(120) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", config["Connector:Key"]);

        var states = new Dictionary<string, SyncState>(StringComparer.OrdinalIgnoreCase)
        {
            [DataSources.Production] = new(),
            [DataSources.Entersoft] = new()
        };

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (mode == "Sql" && !string.IsNullOrWhiteSpace(config["Sql:ConnectionString"]))
                    await SyncOne(client, DataSources.Production, "Sql:ConnectionString", states[DataSources.Production], stoppingToken);

                if (!string.IsNullOrWhiteSpace(config["EntersoftSql:ConnectionString"]))
                    await SyncOne(client, DataSources.Entersoft, "EntersoftSql:ConnectionString", states[DataSources.Entersoft], stoppingToken);

                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task SyncOne(HttpClient client, string source, string connKey, SyncState state, CancellationToken ct)
    {
        var suffix = source == DataSources.Production ? "" : "?source=" + Uri.EscapeDataString(source);
        try
        {
            using var request = await client.GetAsync("/api/connector/schema-request" + suffix, ct);
            request.EnsureSuccessStatusCode();
            var requested = await request.Content.ReadFromJsonAsync<SchemaRequest>(ct);
            if (requested is not null && (requested.Token != state.Token || DateTimeOffset.UtcNow - state.LastSynced > TimeSpan.FromHours(24)))
            {
                var schema = await SchemaReader.Read(config, ct, connKey);
                using var upload = await client.PostAsJsonAsync("/api/connector/schema" + suffix, schema, ct);
                upload.EnsureSuccessStatusCode();
                state.Token = requested.Token;
                state.LastSynced = DateTimeOffset.UtcNow;
                logger.LogInformation("Schema synchronized for {Source} ({Objects} objects).", source, schema.Objects.Length);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Schema sync failed for {Source} ({ErrorType}); keeping previous snapshot.", source, ex.GetType().Name);
            try
            {
                using var failed = await client.PostAsJsonAsync("/api/connector/schema-error" + suffix, new { }, ct);
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
        }
    }
}

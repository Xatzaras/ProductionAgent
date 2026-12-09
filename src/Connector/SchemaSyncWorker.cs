using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
namespace ProductionAgent.Connector;
public record SchemaRequest(string Token);
public sealed class SchemaSyncWorker(IConfiguration config,ILogger<SchemaSyncWorker> logger):BackgroundService
{
 protected override async Task ExecuteAsync(CancellationToken stoppingToken)
 {
  var mode=config["Connector:Mode"] ?? "Demo";if(mode!="Sql")return;
  var uri=new Uri(config["Connector:ServerUrl"] ?? "http://127.0.0.1:5188");
  if(uri.Scheme!="https" && !(uri.Scheme=="http" && uri.IsLoopback && config.GetValue<bool>("Connector:AllowLocalHttp")))throw new InvalidOperationException("Schema sync requires HTTPS.");
  using var client=new HttpClient{BaseAddress=uri,Timeout=TimeSpan.FromSeconds(120)};
  client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",config["Connector:Key"]);
  string? schemaToken=null;var schemaChecked=DateTimeOffset.MinValue;var schemaSynced=DateTimeOffset.MinValue;
  while(!stoppingToken.IsCancellationRequested)
  {
   try {
                if(mode=="Sql" && DateTimeOffset.UtcNow-schemaChecked>TimeSpan.FromSeconds(30))
                {
                    schemaChecked=DateTimeOffset.UtcNow;
                    try
                    {
                        using var request=await client.GetAsync("/api/connector/schema-request",stoppingToken);
                        request.EnsureSuccessStatusCode();
                        var requested=await request.Content.ReadFromJsonAsync<SchemaRequest>(stoppingToken);
                        if(requested is not null && (requested.Token!=schemaToken || DateTimeOffset.UtcNow-schemaSynced>TimeSpan.FromHours(24)))
                        {
                            var schema=await SchemaReader.Read(config,stoppingToken);
                            using var upload=await client.PostAsJsonAsync("/api/connector/schema",schema,stoppingToken);upload.EnsureSuccessStatusCode();
                            schemaToken=requested.Token;schemaSynced=DateTimeOffset.UtcNow;
                            logger.LogInformation("Schema synchronized ({Objects} objects).",schema.Objects.Length);
                        }
                    }
                    catch(Exception ex) when(!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning("Schema sync failed ({ErrorType}); keeping previous snapshot.",ex.GetType().Name);
                        try {using var failed=await client.PostAsJsonAsync("/api/connector/schema-error",new{},stoppingToken);}catch(HttpRequestException){}catch(TaskCanceledException) when(!stoppingToken.IsCancellationRequested){}
                    }
                }

    await Task.Delay(TimeSpan.FromSeconds(30),stoppingToken);
   }catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
  }
 }
}

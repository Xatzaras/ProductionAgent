using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using ProductionAgent.Connector;
using Microsoft.Data.SqlClient;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

var inspectSql = args.Contains("--inspect-sql", StringComparer.Ordinal);
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args.Where(x => x != "--inspect-sql").ToArray(), ContentRootPath = AppContext.BaseDirectory });
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
var secretPath = Path.Combine(AppContext.BaseDirectory, "connector-settings.dpapi");
if (File.Exists(secretPath))
{
    if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("This encrypted connector profile requires Windows.");
    var encrypted = Convert.FromBase64String(File.ReadAllText(secretPath));
    var clear = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
    try { using var stream = new MemoryStream(clear); builder.Configuration.AddJsonStream(stream); }
    finally { CryptographicOperations.ZeroMemory(clear); }
}
builder.Configuration.AddEnvironmentVariables();
if (inspectSql)
{
    try { Console.WriteLine(JsonSerializer.Serialize(new { ok = true,
        selectedCompanyId = builder.Configuration.GetValue<int>("Sql:CompanyId"),
        selectedFiscalYearId = builder.Configuration.GetValue<int>("Sql:FiscalYearId"),
        scopes = await SqlSource.Inspect(builder.Configuration, CancellationToken.None) })); }
    catch (Exception ex)
    {
        // Never emit passwords, connection strings or provider exception messages.
        Console.WriteLine(JsonSerializer.Serialize(new { ok = false, errorType = ex.GetType().Name,
            sqlErrorNumber = ex is SqlException sql ? sql.Number : (int?)null }));
        Environment.ExitCode = 1;
    }
    return;
}
builder.Services.AddWindowsService(options => options.ServiceName = "ProductionAgentConnector");
builder.Services.AddHostedService<ConnectorWorker>();
builder.Services.AddHostedService<SchemaSyncWorker>();
await builder.Build().RunAsync();

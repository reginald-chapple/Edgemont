using System.Reflection;
using Edgemont.Host.Middleware;
using Edgemont.Host.Services;
using Edgemont.Modules.Ledger;
using Edgemont.Modules.MarketEvents;
using Edgemont.Modules.Planning;
using Edgemont.Modules.Playbooks;
using Edgemont.Modules.Research;
using Edgemont.Modules.Settlements;
using Edgemont.Modules.Strategies;
using Edgemont.Persistence;
using Edgemont.Planning.Native;
using Edgemont.SharedKernel;
using Npgsql;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

builder.Services.AddControllersWithViews();
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddSingleton<IPlanningMathEngine, NativePlanningMathEngine>();
builder.Services.AddSingleton<IWheelMathEngine, NativeWheelMathEngine>();
builder.Services.AddSingleton<IArtifactObjectStore, InMemoryArtifactObjectStore>();
builder.Services.AddScoped<WorkspaceDashboardAggregator>();

string? postgresConnectionString = builder.Configuration.GetConnectionString("Edgemont");
if (string.IsNullOrWhiteSpace(postgresConnectionString) &&
    builder.Environment.IsDevelopment() &&
    string.Equals(Assembly.GetEntryAssembly()?.GetName().Name, "Edgemont.Host", StringComparison.Ordinal))
{
    postgresConnectionString = LocalPostgresEnvLoader.TryLoadConnectionString(builder.Environment.ContentRootPath);
}
bool enableLiveVenues = builder.Configuration.GetValue<bool>("MarketEvents:EnableLiveVenues");
builder.Services.AddLedgerModule(postgresConnectionString);
builder.Services.AddStrategiesModule(postgresConnectionString);
builder.Services.AddMarketEventsModule(postgresConnectionString, enableLiveVenues);
string? searxngBaseUrl = builder.Configuration["Research:LocalSearchBaseUrl"];
builder.Services.AddPlanningModule(postgresConnectionString);
builder.Services.AddPlaybooksModule(postgresConnectionString);
builder.Services.AddResearchModule(postgresConnectionString, searxngBaseUrl);
builder.Services.AddSettlementsModule(postgresConnectionString);

WebApplication app = builder.Build();

// Apply embedded PostgreSQL 19 SQL migrations idempotently before serving traffic
// whenever a PostgreSQL connection string is configured.
if (!string.IsNullOrWhiteSpace(postgresConnectionString))
{
    NpgsqlDataSource dataSource = app.Services.GetRequiredService<NpgsqlDataSource>();
    SqlMigrationRunner migrationRunner = new(dataSource);
    await migrationRunner.MigrateAsync().ConfigureAwait(false);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseStaticFiles();
app.UseRouting();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();

/// <summary>
/// Public entry-point marker class for ASP.NET Core <c>WebApplicationFactory&lt;Program&gt;</c> integration tests.
/// </summary>
public partial class Program;

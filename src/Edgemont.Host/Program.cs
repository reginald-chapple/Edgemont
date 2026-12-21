using Edgemont.Host.Middleware;
using Edgemont.Modules.Ledger;
using Edgemont.Persistence;
using Edgemont.Planning.Native;
using Edgemont.SharedKernel;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllersWithViews();
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddSingleton<IPlanningMathEngine, NativePlanningMathEngine>();
builder.Services.AddSingleton<IWheelMathEngine, NativeWheelMathEngine>();
builder.Services.AddSingleton<IArtifactObjectStore, InMemoryArtifactObjectStore>();
builder.Services.AddLedgerModule(builder.Configuration.GetConnectionString("Edgemont"));

WebApplication app = builder.Build();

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

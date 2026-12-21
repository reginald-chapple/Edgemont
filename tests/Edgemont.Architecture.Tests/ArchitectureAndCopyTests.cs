using System.Net;
using System.Reflection;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Edgemont.Architecture.Tests;

public sealed class ArchitectureAndCopyTests
{
    private static readonly string[] ForbiddenUiTokens =
    [
        "CVaR",
        "MILP",
        "Sobol",
        "EVPI",
        "Kelly",
        "PostgreSQL",
        "RustFS",
        "SearXNG",
        "Debit",
        "Credit",
    ];

    [Fact]
    public void SharedKernelHasZeroFrameworkOrPersistenceDependencies()
    {
        Assembly asm = typeof(Money).Assembly;
        string[] referenced = asm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(referenced, r => r.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referenced, r => r.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LedgerModuleRespectsModularMonolithBoundaries()
    {
        Assembly contractsAsm = typeof(Edgemont.Modules.Ledger.Contracts.ILedgerModule).Assembly;
        string[] contractRefs = contractsAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.Equals("Edgemont.Persistence", StringComparison.OrdinalIgnoreCase));

        Assembly implAsm = typeof(Edgemont.Modules.Ledger.LedgerModuleExtensions).Assembly;
        string[] implRefs = implAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(
            implRefs,
            r => r.StartsWith("Edgemont.Modules.", StringComparison.OrdinalIgnoreCase) &&
                 !r.EndsWith(".Contracts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void StrategiesModuleReferencesLedgerContractsOnlyNeverLedgerImplementation()
    {
        Assembly contractsAsm = typeof(Edgemont.Modules.Strategies.Contracts.IStrategiesModule).Assembly;
        string[] contractRefs = contractsAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.Equals("Edgemont.Persistence", StringComparison.OrdinalIgnoreCase));

        Assembly implAsm = typeof(Edgemont.Modules.Strategies.StrategiesModuleExtensions).Assembly;
        string[] implRefs = implAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.Ledger.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Ledger", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            implRefs,
            r => r.StartsWith("Edgemont.Modules.", StringComparison.OrdinalIgnoreCase) &&
                 !r.EndsWith(".Contracts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MarketEventsModuleReferencesStrategiesContractsOnlyNeverSiblingImplementations()
    {
        Assembly contractsAsm = typeof(Edgemont.Modules.MarketEvents.Contracts.IMarketEventsModule).Assembly;
        string[] contractRefs = contractsAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.Equals("Edgemont.Persistence", StringComparison.OrdinalIgnoreCase));

        Assembly implAsm = typeof(Edgemont.Modules.MarketEvents.MarketEventsModuleExtensions).Assembly;
        string[] implRefs = implAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.Strategies.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Strategies", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Ledger", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            implRefs,
            r => r.StartsWith("Edgemont.Modules.", StringComparison.OrdinalIgnoreCase) &&
                 !r.EndsWith(".Contracts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void PlanningModuleReferencesSiblingContractsOnlyNeverSiblingImplementations()
    {
        Assembly contractsAsm = typeof(Edgemont.Modules.Planning.Contracts.IPlanningModule).Assembly;
        string[] contractRefs = contractsAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.Equals("Edgemont.Persistence", StringComparison.OrdinalIgnoreCase));

        Assembly implAsm = typeof(Edgemont.Modules.Planning.PlanningModuleExtensions).Assembly;
        string[] implRefs = implAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.Strategies.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.Ledger.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.MarketEvents.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Strategies", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Ledger", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.MarketEvents", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            implRefs,
            r => r.StartsWith("Edgemont.Modules.", StringComparison.OrdinalIgnoreCase) &&
                 !r.EndsWith(".Contracts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void PlaybooksModuleReferencesSiblingContractsOnlyNeverSiblingImplementations()
    {
        Assembly contractsAsm = typeof(Edgemont.Modules.Playbooks.Contracts.IPlaybooksModule).Assembly;
        string[] contractRefs = contractsAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.Equals("Edgemont.Persistence", StringComparison.OrdinalIgnoreCase));

        Assembly implAsm = typeof(Edgemont.Modules.Playbooks.PlaybooksModuleExtensions).Assembly;
        string[] implRefs = implAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.Strategies.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.Planning.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.Ledger.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.MarketEvents.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Strategies", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Planning", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Ledger", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.MarketEvents", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            implRefs,
            r => r.StartsWith("Edgemont.Modules.", StringComparison.OrdinalIgnoreCase) &&
                 !r.EndsWith(".Contracts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ResearchModuleReferencesSiblingContractsOnlyNeverSiblingImplementations()
    {
        Assembly contractsAsm = typeof(Edgemont.Modules.Research.Contracts.IResearchModule).Assembly;
        string[] contractRefs = contractsAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.Equals("Edgemont.Persistence", StringComparison.OrdinalIgnoreCase));

        Assembly implAsm = typeof(Edgemont.Modules.Research.ResearchModuleExtensions).Assembly;
        string[] implRefs = implAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.MarketEvents.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.Playbooks.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.MarketEvents", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Playbooks", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            implRefs,
            r => r.StartsWith("Edgemont.Modules.", StringComparison.OrdinalIgnoreCase) &&
                 !r.EndsWith(".Contracts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SettlementsModuleReferencesSiblingContractsOnlyNeverSiblingImplementations()
    {
        Assembly contractsAsm = typeof(Edgemont.Modules.Settlements.Contracts.ISettlementsModule).Assembly;
        string[] contractRefs = contractsAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(contractRefs, r => r.Equals("Edgemont.Persistence", StringComparison.OrdinalIgnoreCase));

        Assembly implAsm = typeof(Edgemont.Modules.Settlements.SettlementsModuleExtensions).Assembly;
        string[] implRefs = implAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.Strategies.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.Playbooks.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(implRefs, r => r.Equals("Edgemont.Modules.Ledger.Contracts", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Strategies", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Planning", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Playbooks", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.Ledger", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(implRefs, r => r.Equals("Edgemont.Modules.MarketEvents", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            implRefs,
            r => r.StartsWith("Edgemont.Modules.", StringComparison.OrdinalIgnoreCase) &&
                 !r.EndsWith(".Contracts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WorkspaceHomeRendersPlainEnglishWithSecurityHeaders()
    {
        await using WebApplicationFactory<Program> factory = new();
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync("/", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.Contains("X-Frame-Options"));
        Assert.True(response.Headers.Contains("X-Content-Type-Options"));
        Assert.True(response.Headers.Contains("Content-Security-Policy"));
        Assert.Contains("HX-Request", response.Headers.Vary, StringComparer.OrdinalIgnoreCase);

        string html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        foreach (string token in ForbiddenUiTokens)
        {
            Assert.DoesNotContain(token, html, StringComparison.OrdinalIgnoreCase);
        }

        using HttpResponseMessage health = await client.GetAsync("/health", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public void HostControllersAndServicesDependOnlyOnModuleContractsNeverImplementations()
    {
        Assembly hostAsm = typeof(Program).Assembly;
        Type[] hostTypes = hostAsm
            .GetTypes()
            .Where(t =>
                t.Namespace is not null &&
                (t.Namespace.StartsWith("Edgemont.Host.Controllers", StringComparison.Ordinal) ||
                 t.Namespace.StartsWith("Edgemont.Host.Services", StringComparison.Ordinal)))
            .ToArray();

        Assert.NotEmpty(hostTypes);

        foreach (Type type in hostTypes)
        {
            IEnumerable<Type> referencedTypes = type
                .GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .SelectMany(c => c.GetParameters().Select(p => p.ParameterType))
                .Concat(type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static).Select(f => f.FieldType));

            foreach (Type dep in referencedTypes)
            {
                string asmName = dep.Assembly.GetName().Name ?? string.Empty;
                bool isForbiddenModuleImpl =
                    asmName.StartsWith("Edgemont.Modules.", StringComparison.OrdinalIgnoreCase) &&
                    !asmName.EndsWith(".Contracts", StringComparison.OrdinalIgnoreCase);

                Assert.False(
                    isForbiddenModuleImpl,
                    $"Host type {type.FullName} directly depends on module implementation assembly {asmName} via {dep.FullName}.");
            }
        }
    }
}

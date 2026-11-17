using System.Reflection;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.Adapters.Identity;
using IoTPlatform.Adapters.PostgreSql;
using IoTPlatform.Adapters.NewLifeIoT;
using IoTPlatform.Adapters.ModbusTcp;
using IoTPlatform.Adapters.ModbusRtu;
using IoTPlatform.Adapters.OpcUa;
using IoTPlatform.Adapters.Bacnet;
using IoTPlatform.Adapters.S7;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Devices;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.BuildingBlocks.Drivers;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Audit;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;
using Xunit;

namespace IoTPlatform.Architecture.Tests;

public sealed class DependencyRulesTests
{
    [Fact]
    public void Domain_and_contracts_do_not_reference_technology_packages()
    {
        AssertNoForbiddenReferences(
            typeof(DomainRuleException).Assembly,
            "AspNetCore", "SqlSugar", "Npgsql", "Mqtt", "SignalR", "Casdoor", "Adapters", "Modules");
        AssertNoForbiddenReferences(
            typeof(DeviceResponse).Assembly,
            "AspNetCore", "SqlSugar", "Npgsql", "Mqtt", "SignalR", "Casdoor", "Adapters", "Modules");
        AssertNoForbiddenReferences(
            typeof(DriverManifest).Assembly,
            "AspNetCore", "SqlSugar", "Npgsql", "Mqtt", "SignalR", "Casdoor", "NewLife", "Adapters", "Modules");
    }

    [Fact]
    public void Application_does_not_reference_adapters_or_hosts()
    {
        AssertNoForbiddenReferences(typeof(IIdGenerator).Assembly, "Adapters", "Hosts", "WebApi", "SqlSugar");
    }

    [Fact]
    public void Business_modules_do_not_reference_each_other_or_adapters()
    {
        AssertNoForbiddenReferences(typeof(ProductProfile).Assembly, "Modules.Devices", "Adapters", "WebApi", "SqlSugar");
        AssertNoForbiddenReferences(typeof(Device).Assembly, "Modules.Products", "Adapters", "WebApi", "SqlSugar");
        AssertNoForbiddenReferences(typeof(Tenant).Assembly, "Modules.Products", "Modules.Devices", "Adapters", "WebApi", "SqlSugar");
        AssertNoForbiddenReferences(typeof(AuditEvent).Assembly, "Modules.Products", "Modules.Devices", "Adapters", "WebApi", "SqlSugar");
    }

    [Fact]
    public void Adapter_is_allowed_to_implement_module_ports()
    {
        var references = typeof(InMemoryDeviceStore).Assembly.GetReferencedAssemblies().Select(name => name.Name).ToArray();
        Assert.Contains("IoTPlatform.Modules.Devices", references);
        Assert.Contains("IoTPlatform.Modules.Products", references);

        var postgreSqlReferences = typeof(PostgreSqlDeviceStore).Assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name)
            .ToArray();
        Assert.Contains("SqlSugar", postgreSqlReferences);
        Assert.Contains("Npgsql", postgreSqlReferences);
        Assert.Contains("IoTPlatform.Modules.Devices", postgreSqlReferences);

        var identityReferences = typeof(PlatformIdentityOptions).Assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name)
            .ToArray();
        Assert.Contains("Microsoft.AspNetCore.Authentication.JwtBearer", identityReferences);
        Assert.Contains("IoTPlatform.BuildingBlocks.Application", identityReferences);

        var newLifeReferences = typeof(NewLifeIoTDriverAdapter).Assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name)
            .ToArray();
        Assert.Contains("NewLife.IoT", newLifeReferences);
        Assert.Contains("IoTPlatform.BuildingBlocks.Drivers", newLifeReferences);

        var modbusReferences = typeof(ModbusTcpDriver).Assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name)
            .ToArray();
        Assert.Contains("IoTPlatform.BuildingBlocks.Drivers", modbusReferences);
        Assert.DoesNotContain(modbusReferences, reference =>
            reference is not null && (reference.Contains("Modules", StringComparison.OrdinalIgnoreCase)
                || reference.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
                || reference.Contains("AspNetCore", StringComparison.OrdinalIgnoreCase)));

        AssertProtocolAdapterBoundary(typeof(ModbusRtuDriver).Assembly);
        AssertProtocolAdapterBoundary(typeof(OpcUaDriver).Assembly);
        AssertProtocolAdapterBoundary(typeof(BacnetDriver).Assembly);
        AssertProtocolAdapterBoundary(typeof(S7Driver).Assembly);
    }

    private static void AssertNoForbiddenReferences(Assembly assembly, params string[] fragments)
    {
        var references = assembly.GetReferencedAssemblies().Select(name => name.Name ?? string.Empty).ToArray();
        foreach (var fragment in fragments)
        {
            Assert.DoesNotContain(references, reference => reference.Contains(fragment, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static void AssertProtocolAdapterBoundary(Assembly assembly)
    {
        var references = assembly.GetReferencedAssemblies().Select(name => name.Name ?? string.Empty).ToArray();
        Assert.Contains("IoTPlatform.BuildingBlocks.Drivers", references);
        Assert.DoesNotContain(references, reference => reference.Contains("Modules", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(references, reference => reference.Contains("Npgsql", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(references, reference => reference.Contains("AspNetCore", StringComparison.OrdinalIgnoreCase));
    }
}

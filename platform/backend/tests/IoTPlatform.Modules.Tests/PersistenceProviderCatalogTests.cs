using IoTPlatform.BuildingBlocks.Application;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class PersistenceProviderCatalogTests
{
    [Theory]
    [InlineData("InMemory", PersistenceCertificationLevel.DevelopmentOnly)]
    [InlineData("PostgreSql", PersistenceCertificationLevel.ReferenceCertified)]
    public void Implemented_provider_can_be_selected(string id, PersistenceCertificationLevel expected)
    {
        var active = PersistenceProviderCatalog.ResolveConfigured(id.ToLowerInvariant());

        Assert.Equal(id, active.Descriptor.Id);
        Assert.Equal(expected, active.Descriptor.Certification);
        Assert.True(active.Descriptor.Selectable);
    }

    [Theory]
    [InlineData("OpenGauss")]
    [InlineData("KingbaseES")]
    [InlineData("Dameng")]
    [InlineData("MySql")]
    [InlineData("TiDB")]
    [InlineData("SqlServer")]
    [InlineData("Oracle")]
    [InlineData("Sqlite")]
    public void Planned_provider_is_visible_but_fails_closed(string id)
    {
        var descriptor = Assert.Single(PersistenceProviderCatalog.All, value => value.Id == id);

        Assert.False(descriptor.Selectable);
        Assert.Equal(PersistenceCertificationLevel.AdapterRequired, descriptor.Certification);
        var error = Assert.Throws<InvalidOperationException>(() => PersistenceProviderCatalog.ResolveConfigured(id));
        Assert.Contains("尚无通过契约测试的适配器", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_provider_is_rejected_with_catalog_values()
    {
        var error = Assert.Throws<InvalidOperationException>(() => PersistenceProviderCatalog.ResolveConfigured("mystery-db"));

        Assert.Contains("未知", error.Message, StringComparison.Ordinal);
        Assert.Contains("PostgreSql", error.Message, StringComparison.Ordinal);
    }
}

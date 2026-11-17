namespace IoTPlatform.BuildingBlocks.Application;

public enum PersistenceCertificationLevel
{
    DevelopmentOnly,
    ReferenceCertified,
    AdapterRequired,
}

public sealed record PersistenceProviderDescriptor(
    string Id,
    string DisplayName,
    string EngineFamily,
    PersistenceCertificationLevel Certification,
    bool Selectable,
    string TestedVersion,
    string CompatibilityContract,
    IReadOnlyList<string> RequiredEvidence);

public sealed record ActivePersistenceProvider(PersistenceProviderDescriptor Descriptor);

public static class PersistenceProviderCatalog
{
    private static readonly string[] RelationalEvidence =
    [
        "完整仓储端口实现",
        "前向迁移与升级回滚演练",
        "租户隔离/幂等/并发/Outbox 契约测试",
        "备份恢复与目标版本故障恢复",
        "目标负载容量与长稳测试",
    ];

    public static IReadOnlyList<PersistenceProviderDescriptor> All { get; } =
    [
        new("InMemory", "内存存储", "Volatile", PersistenceCertificationLevel.DevelopmentOnly, true,
            ".NET 10 process memory", "本地开发、自动测试；进程退出后数据丢失", ["模块契约测试"]),
        new("PostgreSql", "PostgreSQL", "PostgreSQL", PersistenceCertificationLevel.ReferenceCertified, true,
            "17", "当前生产参考实现；原生迁移、约束、JSONB、时序和可靠队列", RelationalEvidence),
        Planned("OpenGauss", "openGauss", "PostgreSQL-compatible", "待独立验证兼容语法、驱动、迁移和 HA 行为"),
        Planned("KingbaseES", "人大金仓 KingbaseES", "PostgreSQL-compatible", "待独立验证兼容模式、驱动、迁移和授权版本"),
        Planned("Dameng", "达梦 DM8", "Oracle-compatible", "需要独立 SQL 方言、驱动、迁移和契约实现"),
        Planned("MySql", "MySQL", "MySQL", "需要独立 SQL 方言、驱动、迁移和契约实现"),
        Planned("TiDB", "TiDB", "MySQL-compatible", "不能以 MySQL 兼容名义跳过事务和分布式语义验证"),
        Planned("SqlServer", "Microsoft SQL Server", "T-SQL", "需要独立 SQL 方言、驱动、迁移和契约实现"),
        Planned("Oracle", "Oracle Database", "Oracle", "需要独立 SQL 方言、驱动、迁移和契约实现"),
        Planned("Sqlite", "SQLite", "SQLite", "仅适合边缘/单机场景，仍需独立迁移和并发边界测试"),
    ];

    public static ActivePersistenceProvider ResolveConfigured(string? configuredProvider)
    {
        var requested = string.IsNullOrWhiteSpace(configuredProvider) ? "InMemory" : configuredProvider.Trim();
        var descriptor = All.FirstOrDefault(value =>
            string.Equals(value.Id, requested, StringComparison.OrdinalIgnoreCase));
        if (descriptor is null)
        {
            throw new InvalidOperationException(
                $"未知 Persistence:Provider={requested}。已登记值：{string.Join("、", All.Select(value => value.Id))}。");
        }

        if (!descriptor.Selectable)
        {
            throw new InvalidOperationException(
                $"Persistence:Provider={descriptor.Id} 已登记但尚无通过契约测试的适配器，不能在生产路径中选择。"
                + "请实现独立 Adapter、迁移和数据库契约测试后再启用。");
        }

        return new ActivePersistenceProvider(descriptor);
    }

    private static PersistenceProviderDescriptor Planned(
        string id,
        string displayName,
        string family,
        string compatibilityContract) =>
        new(id, displayName, family, PersistenceCertificationLevel.AdapterRequired, false,
            "未认证", compatibilityContract, RelationalEvidence);
}

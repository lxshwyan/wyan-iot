using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Tenancy;
using Npgsql;
using SqlSugar;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlTenantAccessStore(
    ISqlSugarClient database,
    PostgreSqlOptions options) : ITenantAccessStore
{
    public async ValueTask CreateTenantWithOwnerAsync(
        Tenant tenant,
        TenantMembership owner,
        CancellationToken cancellationToken = default)
    {
        if (owner.TenantId != tenant.Id || owner.Role != TenantRole.Owner || !owner.Active)
        {
            throw new DomainRuleException("tenant.owner_invalid", "租户创建时必须指定有效的所有者。");
        }

        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await using (var tenantCommand = new NpgsqlCommand(
                """
                INSERT INTO tenants (id, name, status, created_at)
                VALUES ($1, $2, $3, $4)
                """,
                connection,
                transaction))
            {
                tenantCommand.Parameters.AddWithValue(tenant.Id);
                tenantCommand.Parameters.AddWithValue(tenant.Name);
                tenantCommand.Parameters.AddWithValue((short)tenant.Status);
                tenantCommand.Parameters.AddWithValue(tenant.CreatedAt);
                await tenantCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var ownerCommand = new NpgsqlCommand(
                """
                INSERT INTO tenant_memberships
                    (tenant_id, subject_id, role, active, created_at)
                VALUES ($1, $2, $3, $4, $5)
                """,
                connection,
                transaction))
            {
                ownerCommand.Parameters.AddWithValue(owner.TenantId);
                ownerCommand.Parameters.AddWithValue(owner.SubjectId);
                ownerCommand.Parameters.AddWithValue((short)owner.Role);
                ownerCommand.Parameters.AddWithValue(owner.Active);
                ownerCommand.Parameters.AddWithValue(owner.CreatedAt);
                await ownerCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw new DomainRuleException("tenant.name_duplicate", "租户名称已存在。");
        }
    }

    public async ValueTask AddTenantAsync(Tenant tenant, CancellationToken cancellationToken = default)
    {
        try
        {
            await database.Insertable(new TenantRecord
            {
                Id = tenant.Id,
                Name = tenant.Name,
                Status = (short)tenant.Status,
                CreatedAt = tenant.CreatedAt,
            }).ExecuteCommandAsync(cancellationToken);
        }
        catch (Exception exception) when (IsUniqueViolation(exception))
        {
            throw new DomainRuleException("tenant.name_duplicate", "租户名称已存在。");
        }
    }

    public async ValueTask<Tenant?> FindTenantAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var record = await database.Queryable<TenantRecord>()
            .Where(tenant => tenant.Id == tenantId)
            .FirstAsync(cancellationToken);
        return record is null ? null : ToDomain(record);
    }

    public async ValueTask<IReadOnlyList<Tenant>> ListTenantsAsync(
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        var tenantIds = await database.Queryable<TenantMembershipRecord>()
            .Where(membership => membership.SubjectId == subjectId && membership.Active)
            .Select(membership => membership.TenantId)
            .ToListAsync(cancellationToken);
        if (tenantIds.Count == 0)
        {
            return [];
        }

        var records = await database.Queryable<TenantRecord>()
            .Where(tenant => tenantIds.Contains(tenant.Id))
            .OrderBy(tenant => tenant.Name)
            .ToListAsync(cancellationToken);
        return records.Select(ToDomain).ToArray();
    }

    public async ValueTask<IReadOnlyList<Tenant>> ListAllTenantsAsync(
        CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<TenantRecord>()
            .OrderBy(tenant => tenant.Name)
            .ToListAsync(cancellationToken);
        return records.Select(ToDomain).ToArray();
    }

    public async ValueTask UpsertMembershipAsync(
        TenantMembership membership,
        CancellationToken cancellationToken = default)
    {
        var record = new TenantMembershipRecord
        {
            TenantId = membership.TenantId,
            SubjectId = membership.SubjectId,
            Role = (short)membership.Role,
            Active = membership.Active,
            CreatedAt = membership.CreatedAt,
        };
        var exists = await database.Queryable<TenantMembershipRecord>()
            .AnyAsync(existing => existing.TenantId == membership.TenantId
                && existing.SubjectId == membership.SubjectId, cancellationToken);
        if (exists)
        {
            await database.Updateable(record)
                .Where(existing => existing.TenantId == membership.TenantId
                    && existing.SubjectId == membership.SubjectId)
                .ExecuteCommandAsync(cancellationToken);
        }
        else
        {
            await database.Insertable(record).ExecuteCommandAsync(cancellationToken);
        }
    }

    public async ValueTask<TenantMembership?> FindMembershipAsync(
        Guid tenantId,
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        var record = await database.Queryable<TenantMembershipRecord>()
            .Where(membership => membership.TenantId == tenantId && membership.SubjectId == subjectId)
            .FirstAsync(cancellationToken);
        return record is null
            ? null
            : new TenantMembership(
                record.TenantId,
                record.SubjectId,
                (TenantRole)record.Role,
                record.Active,
                record.CreatedAt);
    }

    public async ValueTask<IReadOnlyList<TenantMembership>> ListMembershipsAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<TenantMembershipRecord>()
            .Where(membership => membership.TenantId == tenantId)
            .OrderBy(membership => membership.SubjectId)
            .ToListAsync(cancellationToken);
        return records.Select(record => new TenantMembership(
            record.TenantId,
            record.SubjectId,
            (TenantRole)record.Role,
            record.Active,
            record.CreatedAt)).ToArray();
    }

    public ValueTask AddGrantAsync(ResourceGrant grant, CancellationToken cancellationToken = default) =>
        new(database.Insertable(new ResourceGrantRecord
        {
            Id = grant.Id,
            TenantId = grant.TenantId,
            SubjectId = grant.SubjectId,
            ResourceType = grant.ResourceType,
            ResourceId = grant.ResourceId,
            Action = grant.Action,
            Effect = (short)grant.Effect,
            CreatedAt = grant.CreatedAt,
        }).ExecuteCommandAsync(cancellationToken));

    public async ValueTask<IReadOnlyList<ResourceGrant>> ListGrantsAsync(
        Guid tenantId,
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<ResourceGrantRecord>()
            .Where(grant => grant.TenantId == tenantId && grant.SubjectId == subjectId)
            .ToListAsync(cancellationToken);
        return records.Select(record => new ResourceGrant(
            record.Id,
            record.TenantId,
            record.SubjectId,
            record.ResourceType,
            record.ResourceId,
            record.Action,
            (GrantEffect)record.Effect,
            record.CreatedAt)).ToArray();
    }

    public async ValueTask<IReadOnlyList<ResourceGrant>> ListAllGrantsAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<ResourceGrantRecord>()
            .Where(grant => grant.TenantId == tenantId)
            .OrderBy(grant => grant.SubjectId)
            .OrderBy(grant => grant.CreatedAt)
            .ToListAsync(cancellationToken);
        return records.Select(record => new ResourceGrant(
            record.Id,
            record.TenantId,
            record.SubjectId,
            record.ResourceType,
            record.ResourceId,
            record.Action,
            (GrantEffect)record.Effect,
            record.CreatedAt)).ToArray();
    }

    public async ValueTask<bool> RemoveGrantAsync(
        Guid tenantId,
        Guid grantId,
        CancellationToken cancellationToken = default) =>
        await database.Deleteable<ResourceGrantRecord>()
            .Where(grant => grant.TenantId == tenantId && grant.Id == grantId)
            .ExecuteCommandAsync(cancellationToken) > 0;

    private static Tenant ToDomain(TenantRecord record) =>
        new(record.Id, record.Name, (TenantStatus)record.Status, record.CreatedAt);

    private static bool IsUniqueViolation(Exception exception) =>
        PostgreSqlExceptionMapper.FindPostgresException(exception)?.SqlState
            == PostgresErrorCodes.UniqueViolation;
}

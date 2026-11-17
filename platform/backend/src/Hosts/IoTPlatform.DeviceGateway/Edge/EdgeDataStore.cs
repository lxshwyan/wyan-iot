using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.DriverRuntime;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace IoTPlatform.DeviceGateway;

public sealed record EdgeStorageOptions(string Directory, int MaximumMessages = 50_000,
    long MaximumBytes = 268_435_456, int RetentionHours = 72, int ConfigurationAgeHours = 72);
public sealed record EdgeConfiguration(IReadOnlyList<Device> Devices, IReadOnlyList<ProductProfile> Profiles,
    DateTimeOffset ConfirmedAt)
{
    public IReadOnlyDictionary<Guid, GatewayExecutionLease>? ExecutionLeases { get; init; }
}
public sealed record EdgePendingMessage(string Id, DeviceMessageEnvelope Message, int Attempts,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DataPipelineRecord? Diagnostic = null);
public sealed record EdgeStoredPayload(DeviceMessageEnvelope Message, DataPipelineRecord? Diagnostic);
public sealed record EdgeDeviceBufferState(Guid TenantId, Guid DeviceId, int Pending, int Quarantined,
    int Expired, long Bytes, DateTimeOffset? OldestAt, string? LastError, long Rejected = 0);
public sealed record EdgeBufferState(IReadOnlyList<EdgeDeviceBufferState> Devices, long Rejected,
    DateTimeOffset? ConfigurationConfirmedAt, string? LastTransportError);

// One process owns this state directory. Payloads/configuration are protected separately from queryable metadata.
public sealed class EdgeDataStore : IDisposable
{
    private readonly object _gate = new();
    private readonly SqliteConnection _connection;
    private readonly FileStream _processLock;
    private readonly IDataProtector _protector;
    private readonly TimeProvider _clock;
    private readonly EdgeStorageOptions _options;
    private long _executionClock;
    public int ConfigurationAgeHours => _options.ConfigurationAgeHours;

    public EdgeDataStore(EdgeStorageOptions options, TimeProvider clock, IDataProtectionProvider protection)
    {
        if (options.MaximumMessages is < 1 or > 1_000_000 || options.MaximumBytes < 1024
            || options.RetentionHours is < 1 or > 168 || options.ConfigurationAgeHours is < 1 or > 168)
            throw new InvalidOperationException("边缘缓存容量或保留时间配置无效。");
        _options = options; _clock = clock; _protector = protection.CreateProtector("IoTPlatform.Edge.State.v1");
        var directory = Path.GetFullPath(options.Directory);
        if (directory == Path.GetPathRoot(directory) || new DirectoryInfo(directory).LinkTarget is not null)
            throw new InvalidOperationException("边缘状态必须使用独立的私有目录。");
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _processLock = new FileStream(Path.Combine(directory, "edge.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(directory, "edge.db"), Pooling = false, DefaultTimeout = 5 }.ToString());
        try
        {
            _connection.Open();
            Execute("PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;");
            Execute("""
                CREATE TABLE IF NOT EXISTS metadata(key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS outbox(
                    id TEXT PRIMARY KEY, tenant_id TEXT NOT NULL, device_id TEXT NOT NULL, message_id TEXT NOT NULL,
                    created_at INTEGER NOT NULL, expires_at INTEGER NOT NULL, next_attempt_at INTEGER NOT NULL,
                    attempts INTEGER NOT NULL DEFAULT 0, state TEXT NOT NULL DEFAULT 'Pending',
                    payload TEXT NOT NULL, bytes INTEGER NOT NULL, last_error TEXT);
                CREATE INDEX IF NOT EXISTS outbox_pending ON outbox(state,next_attempt_at,created_at);
                CREATE INDEX IF NOT EXISTS outbox_device ON outbox(tenant_id,device_id,state);
                CREATE TABLE IF NOT EXISTS diagnostic_traces(id TEXT PRIMARY KEY, tenant_id TEXT NOT NULL, device_id TEXT NOT NULL,
                    created_at INTEGER NOT NULL, expires_at INTEGER NOT NULL, payload TEXT NOT NULL, bytes INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS diagnostic_device ON diagnostic_traces(tenant_id,device_id,created_at);
                CREATE TABLE IF NOT EXISTS device_counters(tenant_id TEXT NOT NULL, device_id TEXT NOT NULL, rejected INTEGER NOT NULL,
                    PRIMARY KEY(tenant_id,device_id));
                CREATE TABLE IF NOT EXISTS actions(id TEXT PRIMARY KEY, affected INTEGER NOT NULL, created_at INTEGER NOT NULL);
                PRAGMA user_version=1;
                """);
            var check = Scalar<string>("SELECT value FROM metadata WHERE key='encryption-check'");
            if (check is null) Put("encryption-check", _protector.Protect("IoTPlatform.Edge.v1"));
            else if (_protector.Unprotect(check) != "IoTPlatform.Edge.v1") throw new InvalidDataException("边缘状态密钥不匹配。");
            _executionClock = long.TryParse(Scalar<string>("SELECT value FROM metadata WHERE key='execution-clock'"), out var checkpoint) ? checkpoint : 0;
        }
        catch { _connection.Dispose(); _processLock.Dispose(); throw; }
    }

    public string ExecutionSession()
    {
        lock (_gate)
        {
            if (_clock.GetUtcNow().ToUnixTimeMilliseconds() + 1000 < _executionClock) throw new InvalidOperationException("系统时间早于网关已确认的执行时间，请校准系统时间后启动。 ");
            var value = Scalar<string>("SELECT value FROM metadata WHERE key='execution-session'");
            if (value is not null) return _protector.Unprotect(value);
            var session = Guid.NewGuid().ToString("N"); Put("execution-session", _protector.Protect(session)); return session;
        }
    }

    public bool Enqueue(DeviceMessageEnvelope message, DataPipelineRecord? diagnostic = null)
    {
        if (message.Kind == DeviceMessageKind.CommandResult)
            throw new DomainRuleException("edge.command_result_not_bufferable", "命令回执不能进入遥测补传队列。");
        var id = MessageKey(message.TenantId, message.MessageId);
        lock (_gate)
        {
            if (Scalar<long>("SELECT count(*) FROM outbox WHERE id=$id", ("$id", id)) > 0) return false;
            var payload = _protector.Protect(JsonSerializer.Serialize(new EdgeStoredPayload(message, diagnostic), DocumentData.Options));
            var bytes = System.Text.Encoding.UTF8.GetByteCount(payload);
            if (Scalar<long>("SELECT count(*) FROM outbox") >= _options.MaximumMessages
                || Scalar<long>("SELECT coalesce(sum(bytes),0) FROM outbox") + bytes > _options.MaximumBytes)
            {
                Increment("rejected");
                Execute("INSERT INTO device_counters(tenant_id,device_id,rejected) VALUES($tenant,$device,1) ON CONFLICT(tenant_id,device_id) DO UPDATE SET rejected=rejected+1",
                    ("$tenant", message.TenantId.ToString("D")), ("$device", message.DeviceId.ToString("D")));
                throw new DomainRuleException("edge.capacity_exceeded", "边缘缓存已满；已有数据保留，新增数据未接受，请恢复连接或处理隔离记录。");
            }
            var now = _clock.GetUtcNow();
            using var transaction = _connection.BeginTransaction();
            using var command = Command("""
                INSERT INTO outbox(id,tenant_id,device_id,message_id,created_at,expires_at,next_attempt_at,payload,bytes)
                VALUES($id,$tenant,$device,$message,$now,$expiry,$now,$payload,$bytes)
                """, ("$id", id), ("$tenant", message.TenantId.ToString("D")), ("$device", message.DeviceId.ToString("D")),
                ("$message", message.MessageId), ("$now", now.ToUnixTimeMilliseconds()),
                ("$expiry", now.AddHours(_options.RetentionHours).ToUnixTimeMilliseconds()), ("$payload", payload), ("$bytes", bytes));
            command.Transaction = transaction; command.ExecuteNonQuery();
            if (now.ToUnixTimeMilliseconds() > _executionClock)
            { _executionClock = now.ToUnixTimeMilliseconds(); Put("execution-clock", _executionClock.ToString(System.Globalization.CultureInfo.InvariantCulture), transaction); }
            transaction.Commit();
            return true;
        }
    }

    public IReadOnlyList<EdgePendingMessage> Pending(int limit = 100)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow().ToUnixTimeMilliseconds();
            Execute("UPDATE outbox SET state='Expired',last_error='edge.retention_exceeded' WHERE state!='Expired' AND expires_at<=$now", ("$now", now));
            using var command = Command("""
                SELECT id,payload,attempts,created_at,expires_at FROM outbox
                WHERE state='Pending' AND next_attempt_at<=$now ORDER BY created_at,id LIMIT $limit
                """, ("$now", now), ("$limit", Math.Clamp(limit, 1, 500)));
            using var reader = command.ExecuteReader(); var rows = new List<EdgePendingMessage>();
            var invalid = new List<string>();
            while (reader.Read())
            {
                try
                {
                    var data = JsonSerializer.Deserialize<EdgeStoredPayload>(_protector.Unprotect(reader.GetString(1)), DocumentData.Options)
                        ?? throw new InvalidDataException("边缘消息无法读取。");
                    rows.Add(new(reader.GetString(0), data.Message, reader.GetInt32(2),
                        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)), data.Diagnostic));
                }
                catch (Exception exception) when (exception is JsonException or System.Security.Cryptography.CryptographicException or InvalidDataException)
                { invalid.Add(reader.GetString(0)); }
            }
            reader.Close();
            foreach (var id in invalid) Execute("UPDATE outbox SET state='Quarantined',last_error='edge.payload_corrupt' WHERE id=$id", ("$id", id));
            return rows;
        }
    }

    public void SaveDiagnostic(DataPipelineRecord record)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow().ToUnixTimeMilliseconds();
            Execute("DELETE FROM diagnostic_traces WHERE expires_at<=$now", ("$now", now));
            var last = Scalar<long>("SELECT max(created_at) FROM diagnostic_traces WHERE tenant_id=$tenant AND device_id=$device",
                ("$tenant", record.TenantId.ToString("D")), ("$device", record.DeviceId!.Value.ToString("D")));
            // Local diagnostics have their own small quota and cannot evict accepted telemetry.
            if (now - last < 1000) return;
            var payload = _protector.Protect(JsonSerializer.Serialize(record, DocumentData.Options));
            var bytes = System.Text.Encoding.UTF8.GetByteCount(payload);
            Execute("""
                INSERT INTO diagnostic_traces(id,tenant_id,device_id,created_at,expires_at,payload,bytes)
                VALUES($id,$tenant,$device,$now,$expiry,$payload,$bytes) ON CONFLICT(id) DO NOTHING
                """, ("$id", record.Id.ToString("N")), ("$tenant", record.TenantId.ToString("D")),
                ("$device", record.DeviceId.Value.ToString("D")), ("$now", now),
                ("$expiry", _clock.GetUtcNow().AddHours(24).ToUnixTimeMilliseconds()), ("$payload", payload), ("$bytes", bytes));
            Execute("DELETE FROM diagnostic_traces WHERE id IN (SELECT id FROM diagnostic_traces WHERE tenant_id=$tenant AND device_id=$device ORDER BY created_at DESC LIMIT -1 OFFSET 500)",
                ("$tenant", record.TenantId.ToString("D")), ("$device", record.DeviceId.Value.ToString("D")));
            Execute("DELETE FROM diagnostic_traces WHERE id IN (SELECT id FROM diagnostic_traces ORDER BY created_at DESC LIMIT -1 OFFSET 10000)");
            while (Scalar<long>("SELECT coalesce(sum(bytes),0) FROM diagnostic_traces") > 33_554_432)
                Execute("DELETE FROM diagnostic_traces WHERE id=(SELECT id FROM diagnostic_traces ORDER BY created_at,id LIMIT 1)");
        }
    }

    public IReadOnlyList<DataPipelineRecord> PendingDiagnostics()
    {
        lock (_gate)
        {
            Execute("DELETE FROM diagnostic_traces WHERE expires_at<=$now", ("$now", _clock.GetUtcNow().ToUnixTimeMilliseconds()));
            using var command = Command("SELECT id,payload FROM diagnostic_traces ORDER BY created_at,id LIMIT 20");
            using var reader = command.ExecuteReader(); var records = new List<DataPipelineRecord>();
            var invalid = new List<string>();
            while (reader.Read())
            {
                try
                {
                    var record = JsonSerializer.Deserialize<DataPipelineRecord>(_protector.Unprotect(reader.GetString(1)), DocumentData.Options);
                    if (record is not null) records.Add(record);
                }
                catch (Exception error) when (error is JsonException or System.Security.Cryptography.CryptographicException) { invalid.Add(reader.GetString(0)); }
            }
            reader.Close();
            foreach (var id in invalid) { Execute("DELETE FROM diagnostic_traces WHERE id=$id", ("$id", id)); Increment("diagnostic-corrupt"); }
            return records;
        }
    }

    public void ConfirmDiagnostic(Guid id)
    { lock (_gate) Execute("DELETE FROM diagnostic_traces WHERE id=$id", ("$id", id.ToString("N"))); }

    public void Confirm(string id)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            using var command = Command("DELETE FROM outbox WHERE id=$id", ("$id", id));
            command.Transaction = transaction; command.ExecuteNonQuery(); transaction.Commit();
        }
    }

    public void Fail(string id, string code, bool quarantine)
    {
        lock (_gate)
        {
            var attempts = Scalar<long>("SELECT coalesce(attempts,0) FROM outbox WHERE id=$id", ("$id", id));
            var delay = Math.Min(60, Math.Pow(2, Math.Min(6, attempts)));
            Execute("UPDATE outbox SET attempts=attempts+1,state=$state,last_error=$error,next_attempt_at=$next WHERE id=$id",
                ("$id", id), ("$state", quarantine ? "Quarantined" : "Pending"),
                ("$error", code[..Math.Min(code.Length, 200)]), ("$next", _clock.GetUtcNow().AddSeconds(delay).ToUnixTimeMilliseconds()));
            Put("last-transport-error", code);
        }
    }

    public bool Retry(Guid tenantId, Guid deviceId)
    {
        lock (_gate)
        {
            var result = Execute("""
                UPDATE outbox SET state='Pending',next_attempt_at=$now,last_error=NULL
                WHERE tenant_id=$tenant AND device_id=$device AND state='Quarantined' AND expires_at>$now
                """, ("$now", _clock.GetUtcNow().ToUnixTimeMilliseconds()), ("$tenant", tenantId.ToString("D")), ("$device", deviceId.ToString("D")));
            return result > 0;
        }
    }

    // Retry/discard and its receipt commit together, so a restarted gateway cannot repeat a destructive action.
    public int ApplyAction(Guid id, Guid tenantId, Guid deviceId, string action)
    {
        if (action is not ("RetryQuarantined" or "DiscardExpired")) throw new DomainRuleException("edge.action_invalid", "缓存操作无效。");
        lock (_gate)
        {
            using var lookup = Command("SELECT affected FROM actions WHERE id=$id", ("$id", id.ToString("N")));
            if (lookup.ExecuteScalar() is long previous) return (int)previous;
            using var transaction = _connection.BeginTransaction();
            var now = _clock.GetUtcNow().ToUnixTimeMilliseconds();
            using var command = Command(action == "RetryQuarantined"
                ? "UPDATE outbox SET state='Pending',next_attempt_at=$now,last_error=NULL WHERE tenant_id=$tenant AND device_id=$device AND state='Quarantined' AND expires_at>$now"
                : "DELETE FROM outbox WHERE tenant_id=$tenant AND device_id=$device AND expires_at<=$now",
                ("$tenant", tenantId.ToString("D")), ("$device", deviceId.ToString("D")), ("$now", now));
            command.Transaction = transaction; var count = command.ExecuteNonQuery();
            using var receipt = Command("INSERT INTO actions(id,affected,created_at) VALUES($id,$count,$now)",
                ("$id", id.ToString("N")), ("$count", count), ("$now", now));
            receipt.Transaction = transaction; receipt.ExecuteNonQuery(); transaction.Commit();
            Execute("DELETE FROM actions WHERE created_at<$before", ("$before", _clock.GetUtcNow().AddDays(-8).ToUnixTimeMilliseconds()));
            return count;
        }
    }

    public GatewayEdgeReport Report(bool usingCachedConfiguration)
    {
        var status = Status(); long disk = 0; long? free = null;
        foreach (var name in new[] { "edge.db", "edge.db-wal", "edge.db-shm" })
        { var file = new FileInfo(Path.Combine(_options.Directory, name)); if (file.Exists) disk += file.Length; }
        try { var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_options.Directory))!); if (drive.IsReady) free = drive.AvailableFreeSpace; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new(status.Devices.Select(d => new GatewayEdgeDeviceReport(d.TenantId, d.DeviceId, d.Pending, d.Quarantined,
            d.Expired, d.Bytes, d.OldestAt, d.LastError, d.Rejected)).ToArray(), status.ConfigurationConfirmedAt,
            usingCachedConfiguration, _options.MaximumBytes, _options.MaximumMessages, _options.RetentionHours, disk, free);
    }

    public void SaveConfiguration(EdgeConfiguration configuration)
    {
        var json = JsonSerializer.Serialize(configuration, DocumentData.Options);
        if (json.Length > 32_000_000) throw new InvalidDataException("边缘配置快照超过容量限制。");
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            Put("configuration", _protector.Protect(json), transaction);
            Put("configuration-confirmed", configuration.ConfirmedAt.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture), transaction);
            transaction.Commit();
        }
    }

    public EdgeConfiguration? Configuration()
    {
        lock (_gate)
        {
            var protectedValue = Scalar<string>("SELECT value FROM metadata WHERE key='configuration'");
            if (protectedValue is null) return null;
            var snapshot = JsonSerializer.Deserialize<EdgeConfiguration>(_protector.Unprotect(protectedValue), DocumentData.Options);
            return snapshot?.ConfirmedAt >= _clock.GetUtcNow().AddHours(-_options.ConfigurationAgeHours) ? snapshot : null;
        }
    }

    public EdgeBufferState Status()
    {
        lock (_gate)
        {
            using var command = Command("""
                SELECT tenant_id,device_id,sum(state='Pending'),sum(state='Quarantined'),sum(state='Expired'),sum(bytes),
                    min(created_at),max(last_error) FROM outbox GROUP BY tenant_id,device_id
                """);
            using var reader = command.ExecuteReader(); var devices = new List<EdgeDeviceBufferState>();
            while (reader.Read()) devices.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)),
                reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4), reader.GetInt64(5),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)), reader.IsDBNull(7) ? null : reader.GetString(7)));
            reader.Close();
            using (var counters = Command("SELECT tenant_id,device_id,rejected FROM device_counters"))
            using (var counts = counters.ExecuteReader())
            {
                while (counts.Read())
                {
                    var tenant = Guid.Parse(counts.GetString(0)); var device = Guid.Parse(counts.GetString(1));
                    var index = devices.FindIndex(d => d.TenantId == tenant && d.DeviceId == device);
                    if (index >= 0) devices[index] = devices[index] with { Rejected = counts.GetInt64(2) };
                    else devices.Add(new(tenant, device, 0, 0, 0, 0, null, "edge.capacity_exceeded", counts.GetInt64(2)));
                }
            }
            var confirmed = Scalar<string>("SELECT value FROM metadata WHERE key='configuration-confirmed'");
            return new(devices, long.TryParse(Scalar<string>("SELECT value FROM metadata WHERE key='rejected'"), out var rejected) ? rejected : 0,
                long.TryParse(confirmed, out var timestamp) ? DateTimeOffset.FromUnixTimeMilliseconds(timestamp) : null,
                Scalar<string>("SELECT value FROM metadata WHERE key='last-transport-error'"));
        }
    }

    private static string MessageKey(Guid tenantId, string messageId) => DocumentData.StableId($"{tenantId:N}/{messageId}").ToString("N");
    private void Increment(string key) => Put(key, (long.TryParse(Scalar<string>("SELECT value FROM metadata WHERE key=$key", ("$key", key)), out var current) ? current + 1 : 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
    private void Put(string key, string value, SqliteTransaction? transaction = null)
    {
        using var command = Command("INSERT INTO metadata(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=$value", ("$key", key), ("$value", value));
        command.Transaction = transaction; command.ExecuteNonQuery();
    }
    private T? Scalar<T>(string sql, params (string Name, object Value)[] parameters)
    {
        using var command = Command(sql, parameters); var value = command.ExecuteScalar();
        return value is null or DBNull ? default : (T)Convert.ChangeType(value, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }
    private int Execute(string sql, params (string Name, object Value)[] parameters)
    { using var command = Command(sql, parameters); return command.ExecuteNonQuery(); }
    private SqliteCommand Command(string sql, params (string Name, object Value)[] parameters)
    {
        var command = _connection.CreateCommand(); command.CommandText = sql;
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        return command;
    }
    public void Dispose() { lock (_gate) { _connection.Dispose(); _processLock.Dispose(); } }
}
